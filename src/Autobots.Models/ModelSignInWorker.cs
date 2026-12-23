using System.Collections.Concurrent;
using System.Text.Json;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Autobots.Models;

public sealed class ModelSignInWorker(IServiceScopeFactory scopes, ILogger<ModelSignInWorker> logger) : BackgroundService
{
    private readonly ConcurrentDictionary<Guid, byte> _running = new();
    private CancellationToken _stopping;

    public void Start(Guid id)
    {
        if (_running.TryAdd(id, 0))
        {
            _ = RunAsync(id);
        }
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _stopping = stoppingToken;
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
                var now = DateTimeOffset.UtcNow;
                await db.ModelSignIns.Where(s => s.ExpiresAt < now.AddDays(-1)).ExecuteDeleteAsync(stoppingToken);
                await db.ModelSignIns.Where(s => s.Provider == SubscriptionOAuth.Claude && s.Status == "pending" && s.ExpiresAt <= now)
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.Status, "failed").SetProperty(x => x.EncryptedState, ""), stoppingToken);
                var ids = await db.ModelSignIns.AsNoTracking().Where(s => s.Provider == SubscriptionOAuth.Copilot
                    && s.Status == "pending" && (s.LeaseExpiresAt == null || s.LeaseExpiresAt < now))
                    .Select(s => s.Id).ToListAsync(stoppingToken);
                foreach (var id in ids)
                {
                    Start(id);
                }
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                logger.LogWarning("Could not recover subscription sign-ins.");
            }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    private async Task RunAsync(Guid id)
    {
        var lease = Guid.NewGuid();
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AutobotsDbContext>();
            var now = DateTimeOffset.UtcNow;
            var acquired = await db.ModelSignIns.Where(s => s.Id == id && s.Status == "pending"
                && (s.LeaseExpiresAt == null || s.LeaseExpiresAt < now))
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.LeaseId, lease)
                    .SetProperty(x => x.LeaseExpiresAt, now.AddMinutes(2)), _stopping);
            if (acquired == 0)
            {
                return;
            }

            var oauth = scope.ServiceProvider.GetRequiredService<SubscriptionOAuth>();
            var secrets = scope.ServiceProvider.GetRequiredService<SecretProtector>();
            var service = scope.ServiceProvider.GetRequiredService<ModelSignInService>();
            var row = await db.ModelSignIns.SingleAsync(s => s.Id == id, _stopping);
            var state = JsonSerializer.Deserialize<SignInState>(secrets.Unprotect(row.EncryptedState))!;
            var interval = state.Interval;
            while (DateTimeOffset.UtcNow < row.ExpiresAt)
            {
                DeviceTokenResult result;
                if (state.GitHubToken is not null)
                {
                    result = new(state.GitHubToken, null, null);
                }
                else
                {
                    await Task.Delay(TimeSpan.FromSeconds(interval), _stopping);
                    if (DateTimeOffset.UtcNow >= row.ExpiresAt)
                    {
                        break;
                    }

                    result = await oauth.PollDeviceAsync(state.DeviceCode!, state.EnterpriseDomain, _stopping);
                }

                if (result.AccessToken is not null)
                {
                    if (state.GitHubToken is null)
                    {
                        var tokenSaved = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                        {
                            db.ChangeTracker.Clear();
                            await using var tokenTx = await db.Database.BeginTransactionAsync(_stopping);
                            var locked = await db.ModelSignIns.FromSql($"SELECT * FROM model_sign_ins WHERE id = {id} FOR UPDATE").SingleOrDefaultAsync(_stopping);
                            if (locked is null || locked.Status != "pending" || locked.LeaseId != lease || locked.LeaseExpiresAt <= DateTimeOffset.UtcNow)
                            {
                                return false;
                            }

                            row = locked;
                            state = state with { GitHubToken = result.AccessToken, DeviceCode = null };
                            row.EncryptedState = secrets.Protect(JsonSerializer.Serialize(state));
                            row.LeaseExpiresAt = DateTimeOffset.UtcNow.AddMinutes(2);
                            await db.SaveChangesAsync(_stopping);
                            await tokenTx.CommitAsync(_stopping);
                            return true;
                        });
                        if (!tokenSaved)
                        {
                            return;
                        }
                    }

                    var credential = await oauth.RefreshCopilotAsync(result.AccessToken, state.EnterpriseDomain, _stopping);
                    var completed = await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                    {
                        db.ChangeTracker.Clear();
                        await using var tx = await db.Database.BeginTransactionAsync(_stopping);
                        var locked = await db.ModelSignIns.FromSql($"SELECT * FROM model_sign_ins WHERE id = {id} FOR UPDATE").SingleOrDefaultAsync(_stopping);
                        if (locked is null)
                        {
                            return false;
                        }

                        row = locked;
                        if (locked.Status != "pending" || locked.LeaseId != lease || locked.LeaseExpiresAt <= DateTimeOffset.UtcNow)
                        {
                            return locked.Status == "connected";
                        }

                        service.Complete(locked, credential);
                        await db.SaveChangesAsync(_stopping);
                        await tx.CommitAsync(_stopping);
                        return true;
                    });
                    if (completed)
                    {
                        await new PostgresSignalPublisher(db).PublishAsync(ModelSignInService.Topic(row.AccountId, row.Id), _stopping);
                    }

                    return;
                }

                if (result.Error == "slow_down")
                {
                    interval = Math.Min(60, Math.Max(interval + 5, result.Interval ?? 0));
                }
                else if (result.Error != "authorization_pending")
                {
                    break;
                }

                now = DateTimeOffset.UtcNow;
                var renewed = await db.ModelSignIns.Where(s => s.Id == id && s.LeaseId == lease && s.Status == "pending")
                    .ExecuteUpdateAsync(s => s.SetProperty(x => x.LeaseExpiresAt, now.AddMinutes(2)), _stopping);
                if (renewed == 0)
                {
                    return;
                }
            }

            await FailAsync(db, id, lease, _stopping);
        }
        catch (OperationCanceledException) when (_stopping.IsCancellationRequested)
        {
        }
        catch (Exception)
        {
            // A transient failure leaves the lease to expire so the recovery sweep can resume it.
            logger.LogWarning("Subscription sign-in could not continue; it will be retried.");
        }
        finally
        {
            _running.TryRemove(id, out _);
        }
    }

    private static async Task FailAsync(AutobotsDbContext db, Guid id, Guid lease, CancellationToken ct)
    {
        var result = await db.Database.CreateExecutionStrategy().ExecuteAsync(async token =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(token);
            var row = await db.ModelSignIns.FromSql($"SELECT * FROM model_sign_ins WHERE id = {id} FOR UPDATE").SingleOrDefaultAsync(token);
            if (row is null)
            {
                return (Failed: false, AccountId: Guid.Empty, LoginId: Guid.Empty);
            }

            if (row.LeaseId != lease || row.Status != "pending" || row.LeaseExpiresAt <= DateTimeOffset.UtcNow)
            {
                return (Failed: row.Status == "failed", AccountId: row.AccountId, LoginId: row.Id);
            }

            row.Status = "failed";
            row.EncryptedState = "";
            row.LeaseId = null;
            row.LeaseExpiresAt = null;
            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
            return (Failed: true, AccountId: row.AccountId, LoginId: row.Id);
        }, ct);
        if (result.Failed)
        {
            await new PostgresSignalPublisher(db).PublishAsync(ModelSignInService.Topic(result.AccountId, result.LoginId), ct);
        }
    }
}
