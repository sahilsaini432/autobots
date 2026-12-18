using Autobots.Agent.Computers;
using Autobots.Agent.Tools;
using Autobots.Auth;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Api.Screens;

/// <summary>The capability URL of a screen and whether it carries control.</summary>
public sealed record ScreenView(string Url, bool Interactive);

/// <summary>
/// The screens of the bots: the capability URLs the web app proxies, and the control leases that
/// let one person drive a screen at a time. The api holds the capability secret; the web app only
/// forwards and asks this service about a path before it forwards it.
/// </summary>
public sealed class ScreenService(AutobotsDbContext db, SandboxHost host, ComputerService computers, IConfiguration configuration)
{
    /// <summary>A control lease lasts this long; the screen page renews it while the person watches.</summary>
    public static readonly TimeSpan LeaseTtl = TimeSpan.FromMinutes(10);

    private readonly string _secret = configuration["SCREEN_PROXY_SECRET"] ?? "";

    /// <summary>A screen of a computer that is ready for a command.</summary>
    private sealed record OpenScreen(IScreenProvider Screens, string Handle, Guid ComputerId, string ScreenId);

    /// <summary>True when computers with screens are set and the capability secret is set.</summary>
    public bool Enabled => host.HasScreens && _secret.Length > 0;

    /// <summary>
    /// The URL of the screen of a bot: the control URL when the caller holds a live lease, so a
    /// page reload keeps the control, and the view URL otherwise. The screen starts when it is not
    /// running. A view request never touches a control that runs, so a second viewer does not end it.
    /// </summary>
    public async Task<ScreenView?> ViewAsync(Guid spaceId, Guid botId, Guid accountId, bool wake, CancellationToken cancellationToken)
    {
        if (!wake && !await IsRunningAsync(spaceId, botId, cancellationToken))
        {
            return null;
        }

        var screen = await OpenScreenAsync(spaceId, botId, cancellationToken);
        var lease = await db.ScreenControlLeases.AsNoTracking()
            .FirstOrDefaultAsync(l => l.ComputerId == screen.ComputerId && l.AccountId == accountId, cancellationToken);
        if (lease is not null && lease.ExpiresAt > DateTimeOffset.UtcNow)
        {
            var token = lease.Id.ToString("N");
            var controlUrl = await screen.Screens.SetScreenModeAsync(screen.Handle, screen.ScreenId, true, token, cancellationToken);
            return View(controlUrl.Url, botId, screen, token);
        }

        var url = await screen.Screens.SetScreenModeAsync(screen.Handle, screen.ScreenId, false, null, cancellationToken);
        return View(url.Url, botId, screen, null);
    }

    /// <summary>
    /// Takes control of the screen of a bot and returns its control URL. One account holds a
    /// computer at a time: a lease that another account holds is refused, and an expired lease is
    /// replaced. A repeat by the holder renews the lease and keeps the running control.
    /// </summary>
    public async Task<ScreenView> TakeoverAsync(Guid spaceId, Guid botId, Guid accountId, CancellationToken cancellationToken)
    {
        var screen = await OpenScreenAsync(spaceId, botId, cancellationToken);
        var now = DateTimeOffset.UtcNow;
        var lease = await db.ScreenControlLeases.FirstOrDefaultAsync(l => l.ComputerId == screen.ComputerId, cancellationToken);
        if (lease is not null && lease.ExpiresAt <= now)
        {
            db.ScreenControlLeases.Remove(lease);
            lease = null;
        }

        if (lease is not null)
        {
            if (lease.AccountId != accountId)
            {
                throw new ConflictException("Another person is controlling this screen.");
            }

            lease.ExpiresAt = now + LeaseTtl;
            await db.SaveChangesAsync(cancellationToken);
        }
        else
        {
            lease = new ScreenControlLease { ComputerId = screen.ComputerId, AccountId = accountId, ExpiresAt = now + LeaseTtl };
            db.ScreenControlLeases.Add(lease);
            try
            {
                await db.SaveChangesAsync(cancellationToken);
            }
            catch (DbUpdateException)
            {
                // Another takeover won the unique row of the computer.
                throw new ConflictException("Another person is controlling this screen.");
            }

            await screen.Screens.SetScreenModeAsync(screen.Handle, screen.ScreenId, true, lease.Id.ToString("N"), cancellationToken);
        }

        var token = lease.Id.ToString("N");
        var url = await screen.Screens.SetScreenModeAsync(screen.Handle, screen.ScreenId, true, token, cancellationToken);
        return View(url.Url, botId, screen, token);
    }

    /// <summary>
    /// Gives the screen back: it stops the control in the supervisor and ends the lease of the
    /// holder, then returns the view URL. A lease of another account is refused. The stop runs
    /// before the row goes, so a failed stop leaves the lease for a retry.
    /// </summary>
    public async Task<ScreenView> ReleaseAsync(Guid spaceId, Guid botId, Guid accountId, CancellationToken cancellationToken)
    {
        var screen = await OpenScreenAsync(spaceId, botId, cancellationToken);
        var lease = await db.ScreenControlLeases.FirstOrDefaultAsync(l => l.ComputerId == screen.ComputerId, cancellationToken);
        if (lease is not null && lease.AccountId != accountId)
        {
            throw new ForbiddenException("Another person is controlling this screen.");
        }

        var url = await screen.Screens.SetScreenModeAsync(screen.Handle, screen.ScreenId, false, lease?.Id.ToString("N"), cancellationToken);
        if (lease is not null)
        {
            db.ScreenControlLeases.Remove(lease);
            await db.SaveChangesAsync(cancellationToken);
        }

        return View(url.Url, botId, screen, null);
    }

    /// <summary>
    /// Starts a shell on the computer of a bot for the holder of the control lease and returns its
    /// capability URL. The capability is a control capability, so the shell ends with the lease.
    /// </summary>
    public async Task<ScreenView> TerminalAsync(Guid spaceId, Guid botId, Guid accountId, CancellationToken cancellationToken)
    {
        var screen = await OpenScreenAsync(spaceId, botId, cancellationToken);
        var lease = await db.ScreenControlLeases.AsNoTracking()
            .FirstOrDefaultAsync(l => l.ComputerId == screen.ComputerId && l.AccountId == accountId, cancellationToken);
        if (lease is null || lease.ExpiresAt <= DateTimeOffset.UtcNow)
        {
            throw new ForbiddenException("Take control first.");
        }

        var token = lease.Id.ToString("N");
        var url = await screen.Screens.OpenTerminalAsync(screen.Handle, screen.ScreenId, token, cancellationToken);
        return View(url.Url, botId, screen, token);
    }

    /// <summary>
    /// Renews the lease of the screen a person controls. A bot without a lease renews nothing:
    /// the heartbeat of a closed page is not an error.
    /// </summary>
    public async Task RenewAsync(Guid spaceId, Guid botId, Guid accountId, CancellationToken cancellationToken)
    {
        var bot = await db.Bots.AsNoTracking().FirstOrDefaultAsync(b => b.Id == botId && b.SpaceId == spaceId, cancellationToken)
            ?? throw new NotFoundException("The bot was not found.");
        if (bot.ComputerId is not { } computerId)
        {
            return;
        }

        await db.ScreenControlLeases
            .Where(l => l.ComputerId == computerId && l.AccountId == accountId)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.ExpiresAt, DateTimeOffset.UtcNow + LeaseTtl), cancellationToken);
    }

    /// <summary>
    /// The forward target of a screen route path, for the authority check of the web app. Returns
    /// null when the capability is invalid or expired, when the computer does not run, or when the
    /// control lease is gone. The web app refuses fail closed.
    /// </summary>
    public async Task<string?> ResolveTargetAsync(string path, string? query, CancellationToken cancellationToken)
    {
        if (_secret.Length == 0)
        {
            return null;
        }

        // The path has the shape /novnc/session/{policy}/{expiresAt}.{token}/{rest}.
        var prefix = "/novnc/session/".Length;
        if (!path.StartsWith("/novnc/session/", StringComparison.Ordinal))
        {
            return null;
        }

        var remainder = path[prefix..];
        var firstSlash = remainder.IndexOf('/');
        if (firstSlash < 0)
        {
            return null;
        }

        var policy = remainder[..firstSlash];
        var capability = remainder[(firstSlash + 1)..];
        var secondSlash = capability.IndexOf('/');
        var rest = secondSlash < 0 ? "" : capability[secondSlash..];
        if (secondSlash >= 0)
        {
            capability = capability[..secondSlash];
        }

        var opened = ScreenCapability.Open(policy, capability, _secret, DateTimeOffset.UtcNow);
        if (opened is null)
        {
            return null;
        }

        var computer = await db.Computers.AsNoTracking()
            .FirstOrDefaultAsync(c => c.Id == opened.Target.Scope.ComputerId, cancellationToken);
        if (computer is null || computer.State != "running" || computer.ExternalId is not { Length: > 0 })
        {
            return null;
        }

        if (opened.Policy == "control")
        {
            if (opened.Target.Scope.ControlLeaseId is not { } leaseId || !Guid.TryParse(leaseId, out var lease))
            {
                return null;
            }

            var now = DateTimeOffset.UtcNow;
            var held = await db.ScreenControlLeases.AsNoTracking()
                .AnyAsync(l => l.Id == lease && l.ComputerId == computer.Id && l.ExpiresAt > now, cancellationToken);
            if (!held)
            {
                return null;
            }
        }

        return MapTarget(opened.Target.Url, rest, query);
    }

    /// <summary>
    /// Maps the requested path of a screen to the gateway URL. The websockify path maps to the
    /// nested socket URL of the sealed target, so the VNC token stays server-side. A path that
    /// escapes its folder is refused.
    /// </summary>
    private static string? MapTarget(string url, string rest, string? query)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var target))
        {
            return null;
        }

        // The query comes without its leading question mark.
        var search = query is { Length: > 0 } q ? (q.StartsWith('?') ? q : $"?{q}") : "";
        var authority = target.GetLeftPart(UriPartial.Authority);
        if (rest is "" or "/" or "/embed.html")
        {
            return $"{authority}/embed.html{search}";
        }

        if (rest == "/websockify")
        {
            // The nested path parameter of the target holds the socket and the VNC token.
            var nested = QueryHelpers.ParseQuery(target.Query).TryGetValue("path", out var path) ? path.ToString() : null;
            return nested is null ? null : new Uri(target, nested).ToString();
        }

        if (rest.Split('/', '.').Contains("..", StringComparer.Ordinal))
        {
            return null;
        }

        return $"{authority}{rest}{search}";
    }

    /// <summary>True when the bot has a computer in the running state. It never starts a computer.</summary>
    private async Task<bool> IsRunningAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken) =>
        host.HasScreens && await db.Bots.AsNoTracking()
            .Where(b => b.Id == botId && b.SpaceId == spaceId && b.ComputerId != null)
            .AnyAsync(b => db.Computers.Any(c => c.Id == b.ComputerId && c.State == "running"), cancellationToken);

    private ScreenView View(string url, Guid botId, OpenScreen screen, string? controlLeaseId) =>
        new(ScreenCapability.Seal(url, _secret, controlLeaseId is null ? "view" : "control",
            new ScreenScope(botId, screen.ComputerId, controlLeaseId), DateTimeOffset.UtcNow),
            controlLeaseId is not null);

    private async Task<OpenScreen> OpenScreenAsync(Guid spaceId, Guid botId, CancellationToken cancellationToken)
    {
        if (!host.HasScreens)
        {
            throw new NotFoundException("This server has no computers with screens.");
        }

        if (!await db.Bots.AsNoTracking().AnyAsync(b => b.Id == botId && b.SpaceId == spaceId, cancellationToken))
        {
            throw new NotFoundException("The bot was not found.");
        }

        Autobots.Agent.Computers.OpenComputer computer;
        try
        {
            computer = await computers.OpenAsync(botId, cancellationToken);
        }
        catch (ToolInputException e)
        {
            throw new InvalidRequestException(e.Message);
        }

        if (computer.Provider is not IScreenProvider screens)
        {
            throw new InvalidRequestException($"The {computer.Provider.Id} computer of this bot has no screen.");
        }

        var screen = await screens.EnsureScreenAsync(computer.Handle, botId, cancellationToken);
        return new OpenScreen(screens, computer.Handle, computer.ComputerId, screen.ScreenId);
    }
}
