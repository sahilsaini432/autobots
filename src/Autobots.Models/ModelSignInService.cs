using System.Text.Json;
using Autobots.Auth;
using Autobots.Data.Entities;
using Autobots.Data.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Autobots.Models;

public sealed record ModelSignInRequest(string? Provider, string? Name, string? DefaultModelId, string? EnterpriseDomain = null);
public sealed record ModelSignInStart(string LoginId, string Provider, string Mode, string VerificationUri, string? UserCode, DateTimeOffset ExpiresAt);
public sealed record ModelSignInResult(string Status, ConnectionDto? Connection);
public sealed record ModelSignInComplete(string? Code);

internal sealed record SignInState(string? Verifier = null, string? State = null, string? DeviceCode = null, int Interval = 5, string? GitHubToken = null, string? EnterpriseDomain = null);

public sealed class ModelSignInService(AutobotsDbContext db, SecretProtector secrets, SubscriptionOAuth oauth, ModelSignInWorker worker)
{
    public async Task<ModelSignInStart> StartAsync(Guid accountId, ModelSignInRequest request, CancellationToken ct)
    {
        var name = string.IsNullOrWhiteSpace(request.Name) ? null : request.Name.Trim();
        if (name is not null && name.Length > ModelConnectionService.MaxName)
        {
            throw new InvalidRequestException($"A connection needs a name of up to {ModelConnectionService.MaxName} characters.");
        }

        SignInState state;
        string uri;
        string? userCode = null;
        DateTimeOffset expires;
        if (request.Provider == SubscriptionOAuth.Claude)
        {
            state = new(Verifier: SubscriptionOAuth.RandomValue(), State: SubscriptionOAuth.RandomValue());
            uri = SubscriptionOAuth.ClaudeAuthorizationUrl(state.Verifier!, state.State!);
            expires = DateTimeOffset.UtcNow.AddMinutes(10);
            name ??= SubscriptionOAuth.ClaudeLabel;
        }
        else if (request.Provider == SubscriptionOAuth.Copilot)
        {
            var domain = SubscriptionOAuth.ParseEnterpriseDomain(request.EnterpriseDomain);
            var device = await oauth.StartDeviceAsync(domain, ct);
            state = new(DeviceCode: device.DeviceCode, Interval: device.Interval, EnterpriseDomain: domain);
            uri = $"https://{domain ?? "github.com"}/login/device";
            userCode = device.UserCode;
            expires = DateTimeOffset.UtcNow.AddSeconds(device.ExpiresIn);
            name ??= domain is null ? SubscriptionOAuth.CopilotLabel : $"GitHub Copilot ({domain})";
        }
        else
        {
            throw new InvalidRequestException("Choose a supported subscription provider.");
        }

        // A default name is cut to the limit instead of refused.
        if (name.Length > ModelConnectionService.MaxName)
        {
            name = name[..ModelConnectionService.MaxName];
        }

        var row = new ModelSignIn
        {
            AccountId = accountId,
            Provider = request.Provider,
            Name = name,
            DefaultModelId = string.IsNullOrWhiteSpace(request.DefaultModelId) ? null : request.DefaultModelId.Trim(),
            EncryptedState = secrets.Protect(JsonSerializer.Serialize(state)),
            VerificationUri = uri,
            UserCode = userCode,
            ExpiresAt = expires,
        };
        db.ModelSignIns.Add(row);
        await db.SaveChangesAsync(ct);
        if (row.Provider == SubscriptionOAuth.Copilot)
        {
            worker.Start(row.Id);
        }

        return new(row.Id.ToString(), row.Provider, row.Provider == SubscriptionOAuth.Claude ? "auth-url" : "device-code", uri, userCode, expires);
    }

    public async Task<ModelSignInResult> GetAsync(Guid accountId, Guid id, CancellationToken ct)
    {
        var row = await db.ModelSignIns.AsNoTracking().FirstOrDefaultAsync(s => s.Id == id && s.AccountId == accountId, ct)
            ?? throw new NotFoundException("This sign-in does not exist.");
        return await ResultAsync(row, ct);
    }

    public async Task<ModelSignInResult> CompleteAsync(Guid accountId, Guid id, ModelSignInComplete request, CancellationToken ct)
    {
        SubscriptionCredential? credential = null;
        var row = await db.Database.CreateExecutionStrategy().ExecuteAsync(async token =>
        {
            db.ChangeTracker.Clear();
            await using var tx = await db.Database.BeginTransactionAsync(token);
            var locked = await db.ModelSignIns.FromSql($"SELECT * FROM model_sign_ins WHERE id = {id} AND account_id = {accountId} FOR UPDATE")
                .SingleOrDefaultAsync(token) ?? throw new NotFoundException("This sign-in does not exist.");
            if (locked.Provider != SubscriptionOAuth.Claude)
            {
                throw new InvalidRequestException("This sign-in does not use a pasted code.");
            }

            if (locked.Status != "pending")
            {
                await tx.CommitAsync(token);
                return locked;
            }

            if (locked.ExpiresAt <= DateTimeOffset.UtcNow)
            {
                throw new InvalidRequestException("This sign-in expired. Start again.");
            }

            var state = JsonSerializer.Deserialize<SignInState>(secrets.Unprotect(locked.EncryptedState))!;
            credential ??= await oauth.ExchangeClaudeAsync(request.Code ?? "", state.Verifier!, state.State!, token);
            Complete(locked, credential);
            await db.SaveChangesAsync(token);
            await tx.CommitAsync(token);
            return locked;
        }, ct);
        if (row.Status == "connected")
        {
            await new PostgresSignalPublisher(db).PublishAsync(Topic(row.AccountId, row.Id), ct);
        }

        return await ResultAsync(row, ct);
    }

    internal void Complete(ModelSignIn row, SubscriptionCredential credential)
    {
        var connection = new ModelConnection
        {
            AccountId = row.AccountId,
            Name = row.Name,
            Kind = row.Provider,
            DefaultModelId = row.DefaultModelId,
            EncryptedApiKey = secrets.Protect(JsonSerializer.Serialize(credential)),
        };
        db.ModelConnections.Add(connection);
        row.ConnectionId = connection.Id;
        row.Status = "connected";
        row.EncryptedState = secrets.Protect("{}");
        row.LeaseId = null;
        row.LeaseExpiresAt = null;
    }

    private async Task<ModelSignInResult> ResultAsync(ModelSignIn row, CancellationToken ct)
    {
        var connection = row.ConnectionId is { } id
            ? await db.ModelConnections.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id && c.AccountId == row.AccountId, ct)
            : null;
        var status = row.Status == "pending" && row.ExpiresAt <= DateTimeOffset.UtcNow ? "failed" : row.Status;
        return new(status, connection is null ? null : ModelConnectionService.ToDto(connection));
    }

    public static string Topic(Guid accountId, Guid loginId) => $"model-sign-in:{accountId:D}:{loginId:D}";
}
