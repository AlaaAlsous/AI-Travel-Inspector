using System.Text.Json;
using AI_Travel_Inspector.Models;
using AI_Travel_Inspector.Repositories;
using AI_Travel_Inspector.Services;

namespace AI_Travel_Inspector.Admin;

public class AdminService(
    SettingsStore settingsStore,
    IInviteRepository invites,
    IUserRepository users,
    ITravelRepository trips,
    IAiUsageRepository aiUsage,
    TimeProvider timeProvider)
{
    public const string UnsupportedError = "unsupported";
    public const string InvalidError = "invalid_request";

    private const int MaxInvites = 100;

    private static readonly TimeSpan InviteLifetime = TimeSpan.FromDays(7);
    private static readonly TimeSpan NewAccountPeriod = TimeSpan.FromDays(7);

    private DateTime Now => timeProvider.GetUtcNow().UtcDateTime;

    public async Task<AdminStatus> GetStatusAsync()
    {
        var accounts = await users.GetAllAsync();
        var storedBytes = (await trips.GetStoredBytesByUserAsync()).Values;
        var newSince = Now - NewAccountPeriod;

        return new AdminStatus(ToDto(settingsStore.Current), new AdminUsage(
            accounts.Count,
            accounts.Count(user => user.CreatedAt >= newSince),
            storedBytes.Sum(),
            storedBytes.DefaultIfEmpty().Max(),
            await aiUsage.GetCallsTodayAsync()));
    }

    public async Task<(AdminSettings? Settings, string? Error)> ChangeSettingsAsync(JsonElement changes)
    {
        if (changes.ValueKind != JsonValueKind.Object)
            return (null, InvalidError);

        string? error = null;
        var saved = await settingsStore.TryChangeAsync(settings =>
        {
            (var changed, error) = Apply(settings, changes);
            return changed;
        });
        return saved is null ? (null, error) : (ToDto(saved), null);
    }

    public async Task<IEnumerable<AdminInvite>> GetInvitesAsync()
        => (await invites.GetLatestAsync(MaxInvites))
            .Select(x => new AdminInvite(x.Id, x.Note, x.CreatedAt, x.ExpiresAt, x.UsedAt));

    public async Task<AdminInviteCreated?> CreateInviteAsync(JsonElement request)
    {
        if (request.ValueKind != JsonValueKind.Object)
            return null;

        var note = "";
        if (request.TryGetProperty("note", out var value))
        {
            if (value.ValueKind != JsonValueKind.String)
                return null;
            note = value.GetString()!.Trim();
        }

        if (note.Length > Invite.MaxNoteLength || note.Contains('\0'))
            return null;

        var code = InviteCode.New();
        var invite = new Invite
        {
            Id = Guid.CreateVersion7(),
            CodeHash = InviteCode.Hash(code),
            Note = note,
            CreatedAt = Now,
            ExpiresAt = Now + InviteLifetime,
        };
        await invites.AddAsync(invite);
        return new AdminInviteCreated(code, invite.ExpiresAt);
    }

    public Task DeleteInviteAsync(Guid id) => invites.DeleteAsync(id);

    public async Task<IEnumerable<AdminAccount>> GetAccountsAsync()
    {
        var storedBytes = await trips.GetStoredBytesByUserAsync();
        return (await users.GetAllAsync())
            .OrderByDescending(user => user.CreatedAt)
            .Select(user => new AdminAccount(
                user.Id, user.Email ?? user.Username, user.CreatedAt, storedBytes.GetValueOrDefault(user.Id)));
    }

    public async Task DeleteAccountAsync(Guid id)
    {
        // The account goes first: that logs the person out and stops running requests from saving again.
        // The rest is removed also when the account is gone, so a new try finishes an interrupted removal.
        var userId = id.ToString();
        await users.DeleteAsync(userId);
        await trips.DeleteAllAsync(userId);
        await aiUsage.DeleteUserAsync(userId);
    }

    private static (AppSettings? Settings, string? Error) Apply(AppSettings settings, JsonElement changes)
    {
        var changesStorage = false;
        var changesAi = false;

        foreach (var change in changes.EnumerateObject())
        {
            var value = change.Value;
            switch (change.Name)
            {
                case "registration":
                    if (value.ValueKind != JsonValueKind.String || !RegistrationMode.IsValid(value.GetString()))
                        return (null, InvalidError);
                    settings = settings with { Registration = value.GetString()! };
                    break;

                case "storagePerUserBytes" or "storageTotalBytes":
                    if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt64(out var bytes) || bytes <= 0)
                        return (null, InvalidError);
                    changesStorage = true;
                    settings = change.Name == "storagePerUserBytes"
                        ? settings with { StorageBytesPerUser = bytes }
                        : settings with { StorageBytesTotal = bytes };
                    break;

                case "aiPerUser" or "aiTotal":
                    if (value.ValueKind != JsonValueKind.Number || !value.TryGetInt32(out var calls) || calls <= 0)
                        return (null, InvalidError);
                    changesAi = true;
                    settings = change.Name == "aiPerUser"
                        ? settings with { AiCallsPerUser = calls }
                        : settings with { AiCallsTotal = calls };
                    break;

                case "aiPaused":
                    if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                        return (null, InvalidError);
                    settings = settings with { AiPaused = value.GetBoolean() };
                    break;

                default:
                    return (null, UnsupportedError);
            }
        }

        return (changesStorage && settings.StorageBytesPerUser > settings.StorageBytesTotal)
            || (changesAi && settings.AiCallsPerUser > settings.AiCallsTotal)
                ? (null, InvalidError)
                : (settings, null);
    }

    private static AdminSettings ToDto(AppSettings settings) => new(
        settings.Registration,
        settings.StorageBytesPerUser,
        settings.StorageBytesTotal,
        settings.AiCallsPerUser,
        settings.AiCallsTotal,
        settings.AiPaused);
}
