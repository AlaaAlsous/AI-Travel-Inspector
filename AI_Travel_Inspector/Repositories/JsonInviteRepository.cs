using System.Text.Json;
using AI_Travel_Inspector.Models;
using AI_Travel_Inspector.Services;

namespace AI_Travel_Inspector.Repositories;

public class JsonInviteRepository : IInviteRepository
{
    private readonly string _filePath;
    private readonly JsonSerializerOptions _options = new() { WriteIndented = true };
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly TimeProvider _timeProvider;

    public JsonInviteRepository(IWebHostEnvironment env, TimeProvider timeProvider)
    {
        var dataDirectory = Path.Combine(env.ContentRootPath, "Data");
        Directory.CreateDirectory(dataDirectory);
        _filePath = Path.Combine(dataDirectory, "invites.json");
        _timeProvider = timeProvider;
    }

    public async Task<List<Invite>> GetLatestAsync(int count)
    {
        await _lock.WaitAsync();
        try { return (await LoadAsync()).AsEnumerable().Reverse().Take(count).ToList(); }
        finally { _lock.Release(); }
    }

    public async Task<bool> IsUsableAsync(string code)
    {
        await _lock.WaitAsync();
        try { return FindUsable(await LoadAsync(), code) >= 0; }
        finally { _lock.Release(); }
    }

    public async Task AddAsync(Invite invite)
    {
        await _lock.WaitAsync();
        try
        {
            var invites = await LoadAsync();
            invites.Add(invite);
            await SaveAsync(invites);
        }
        finally { _lock.Release(); }
    }

    public async Task DeleteAsync(Guid id)
    {
        await _lock.WaitAsync();
        try
        {
            var invites = await LoadAsync();
            if (invites.RemoveAll(invite => invite.Id == id) > 0)
                await SaveAsync(invites);
        }
        finally { _lock.Release(); }
    }

    public async Task<bool?> UseAsync(string code, Func<Task<bool>> action)
    {
        await _lock.WaitAsync();
        try
        {
            var invites = await LoadAsync();
            var index = FindUsable(invites, code);
            if (index < 0)
                return null;

            // Saved as used first: if the app stops here, the code is lost but can never be used twice.
            var unused = invites[index];
            invites[index] = unused with { UsedAt = _timeProvider.GetUtcNow().UtcDateTime };
            await SaveAsync(invites);

            var isDone = false;
            try { return isDone = await action(); }
            finally
            {
                if (!isDone)
                {
                    invites[index] = unused;
                    await SaveAsync(invites);
                }
            }
        }
        finally { _lock.Release(); }
    }

    private int FindUsable(List<Invite> invites, string code)
    {
        var hash = InviteCode.Hash(code);
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        return invites.FindIndex(invite =>
            invite.UsedAt is null && invite.ExpiresAt > now && invite.CodeHash.AsSpan().SequenceEqual(hash));
    }

    private async Task<List<Invite>> LoadAsync()
    {
        if (!File.Exists(_filePath))
            return new List<Invite>();

        var json = await File.ReadAllTextAsync(_filePath);
        return JsonSerializer.Deserialize<List<Invite>>(json) ?? new List<Invite>();
    }

    private async Task SaveAsync(List<Invite> invites)
    {
        var temporaryPath = _filePath + ".tmp";
        await File.WriteAllTextAsync(temporaryPath, JsonSerializer.Serialize(invites, _options));
        File.Move(temporaryPath, _filePath, overwrite: true);
    }
}
