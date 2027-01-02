using System.Text.Json;
using AI_Travel_Inspector.Models;

namespace AI_Travel_Inspector.Repositories;

public class JsonUserRepository : IUserRepository
{
    private readonly string _filePath;
    private readonly JsonSerializerOptions _options = new() { WriteIndented = true };
    private readonly SemaphoreSlim _lock = new(1, 1);

    public JsonUserRepository(IWebHostEnvironment env)
    {
        var dataDirectory = Path.Combine(env.ContentRootPath, "Data");
        Directory.CreateDirectory(dataDirectory);
        _filePath = Path.Combine(dataDirectory, "users.json");
    }

    public async Task<User?> GetAsync(string id)
    {
        await _lock.WaitAsync();
        try { return (await LoadAsync()).FirstOrDefault(user => user.Id == id); }
        finally { _lock.Release(); }
    }

    public async Task<User?> GetByLoginAsync(string emailOrUsername)
    {
        await _lock.WaitAsync();
        try
        {
            var users = await LoadAsync();
            // A username cannot contain @, so the two never match different accounts.
            return emailOrUsername.Contains('@')
                ? FindByEmail(users, emailOrUsername)
                : FindByUsername(users, emailOrUsername);
        }
        finally { _lock.Release(); }
    }

    public async Task<UserSaveResult> TryAddAsync(User user)
    {
        await _lock.WaitAsync();
        try
        {
            var users = await LoadAsync();
            if (FindByUsername(users, user.Username) is not null)
                return UserSaveResult.UsernameTaken;
            if (user.Email is not null && FindByEmail(users, user.Email) is not null)
                return UserSaveResult.EmailTaken;

            users.Add(user);
            await SaveAsync(users);
            return UserSaveResult.Saved;
        }
        finally { _lock.Release(); }
    }

    public async Task<UserSaveResult> TrySetEmailAsync(string id, string email)
    {
        await _lock.WaitAsync();
        try
        {
            var users = await LoadAsync();
            var user = users.FirstOrDefault(user => user.Id == id);
            if (user is null)
                return UserSaveResult.AccountRemoved;
            if (FindByEmail(users, email) is { } owner && owner != user)
                return UserSaveResult.EmailTaken;

            user.Email = email;
            await SaveAsync(users);
            return UserSaveResult.Saved;
        }
        finally { _lock.Release(); }
    }

    public async Task<List<User>> GetAllAsync()
    {
        await _lock.WaitAsync();
        try { return await LoadAsync(); }
        finally { _lock.Release(); }
    }

    public async Task<bool> ExistsAsync(string id)
    {
        await _lock.WaitAsync();
        try { return (await LoadAsync()).Any(user => user.Id == id); }
        finally { _lock.Release(); }
    }

    public async Task DeleteAsync(string id)
    {
        await _lock.WaitAsync();
        try
        {
            var users = await LoadAsync();
            if (users.RemoveAll(user => user.Id == id) > 0)
                await SaveAsync(users);
        }
        finally { _lock.Release(); }
    }

    private static User? FindByUsername(List<User> users, string username)
        => users.FirstOrDefault(user => user.Username.Equals(username, StringComparison.OrdinalIgnoreCase));

    private static User? FindByEmail(List<User> users, string email)
        => users.FirstOrDefault(user => email.Equals(user.Email, StringComparison.OrdinalIgnoreCase));

    private async Task<List<User>> LoadAsync()
    {
        if (!File.Exists(_filePath))
            return new List<User>();

        var json = await File.ReadAllTextAsync(_filePath);
        return JsonSerializer.Deserialize<List<User>>(json) ?? new List<User>();
    }

    private async Task SaveAsync(List<User> users)
    {
        var temporaryPath = _filePath + ".tmp";
        await File.WriteAllTextAsync(temporaryPath, JsonSerializer.Serialize(users, _options));
        File.Move(temporaryPath, _filePath, overwrite: true);
    }
}
