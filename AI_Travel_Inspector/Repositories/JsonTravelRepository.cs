using System.Text.Json;
using AI_Travel_Inspector.Models;
using AI_Travel_Inspector.Services;

namespace AI_Travel_Inspector.Repositories;

public class JsonTravelRepository : ITravelRepository
{
    private const string OldCopyPrefix = "travel-old-";

    private readonly string _dataDirectory;
    private readonly string _directory;
    private readonly JsonSerializerOptions _options = new() { WriteIndented = true };
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly SettingsStore _settings;
    private readonly IUserRepository _users;
    private readonly ILogger<JsonTravelRepository> _logger;

    public JsonTravelRepository(
        IWebHostEnvironment env,
        SettingsStore settings,
        IUserRepository users,
        ILogger<JsonTravelRepository> logger)
    {
        _dataDirectory = Path.Combine(env.ContentRootPath, "Data");
        _directory = Path.Combine(_dataDirectory, "trips");
        Directory.CreateDirectory(_directory);
        _settings = settings;
        _users = users;
        _logger = logger;
        MoveTripsFromSharedFile();
    }

    public async Task<List<TravelPlan>> GetAllAsync(string userId)
    {
        await _lock.WaitAsync();
        try { return await LoadAsync(userId); }
        finally { _lock.Release(); }
    }

    public async Task<TravelPlan?> GetAsync(string userId, string id)
    {
        await _lock.WaitAsync();
        try { return (await LoadAsync(userId)).FirstOrDefault(x => x.Id == id); }
        finally { _lock.Release(); }
    }

    public async Task<StorageResult> CheckSpaceAsync(TravelPlan plan)
    {
        await _lock.WaitAsync();
        try
        {
            var plans = await LoadAsync(plan.UserId);
            var index = plans.FindIndex(x => x.Id == plan.Id);
            if (index < 0)
                plans.Add(plan);
            else
                plans[index] = plan;
            return CheckSpace(plan.UserId, Serialize(plans).Length);
        }
        finally { _lock.Release(); }
    }

    public async Task<StorageResult> AddAsync(TravelPlan plan)
    {
        await _lock.WaitAsync();
        try
        {
            var plans = await LoadAsync(plan.UserId);
            plans.Add(plan);
            return await SaveIfSpaceAsync(plan.UserId, plans);
        }
        finally { _lock.Release(); }
    }

    // The change gets the saved trip, so an AI answer that took long does not undo what was saved meanwhile.
    public async Task<StorageResult> UpdateAsync(string userId, string id, Func<TravelPlan, TravelPlan> change)
    {
        await _lock.WaitAsync();
        try
        {
            var plans = await LoadAsync(userId);
            var index = plans.FindIndex(x => x.Id == id);
            if (index < 0)
                return await _users.ExistsAsync(userId) ? StorageResult.TripRemoved : StorageResult.AccountRemoved;

            plans[index] = change(plans[index]);
            return await SaveIfSpaceAsync(userId, plans);
        }
        finally { _lock.Release(); }
    }

    public async Task DeleteAsync(string userId, string id)
    {
        await _lock.WaitAsync();
        try
        {
            var plans = await LoadAsync(userId);
            if (plans.RemoveAll(x => x.Id == id) == 0)
                return;

            if (plans.Count == 0)
                File.Delete(GetFilePath(userId));
            else
                await SaveAsync(userId, Serialize(plans));
        }
        finally { _lock.Release(); }
    }

    public async Task DeleteAllAsync(string userId)
    {
        await _lock.WaitAsync();
        try
        {
            File.Delete(GetFilePath(userId));
            File.Delete(GetFilePath(userId) + ".tmp");
            await DeleteFromOldCopiesAsync(userId);
        }
        finally { _lock.Release(); }
    }

    public async Task<Dictionary<string, long>> GetStoredBytesByUserAsync()
    {
        await _lock.WaitAsync();
        try { return GetFiles().ToDictionary(file => Path.GetFileNameWithoutExtension(file.Name), file => file.Length); }
        finally { _lock.Release(); }
    }

    private async Task DeleteFromOldCopiesAsync(string userId)
    {
        foreach (var path in Directory.GetFiles(_dataDirectory, OldCopyPrefix + "*.json"))
        {
            var plans = Deserialize(await File.ReadAllBytesAsync(path));
            if (plans.RemoveAll(plan => plan.UserId == userId) == 0)
                continue;

            if (plans.Count == 0)
                File.Delete(path);
            else
                await WriteAsync(path, Serialize(plans));
        }
    }

    private IEnumerable<FileInfo> GetFiles() => new DirectoryInfo(_directory).EnumerateFiles("*.json");

    private async Task<StorageResult> SaveIfSpaceAsync(string userId, List<TravelPlan> plans)
    {
        // Checked inside the lock, so a request that is already running cannot bring back a removed file.
        if (!await _users.ExistsAsync(userId))
            return StorageResult.AccountRemoved;

        var content = Serialize(plans);
        var result = CheckSpace(userId, content.Length);
        if (result == StorageResult.Allowed)
            await SaveAsync(userId, content);
        return result;
    }

    // A change that makes the saved data smaller is always allowed, also when a limit has been lowered.
    private StorageResult CheckSpace(string userId, long newBytes)
    {
        var file = new FileInfo(GetFilePath(userId));
        var currentBytes = file.Exists ? file.Length : 0;
        if (newBytes <= currentBytes)
            return StorageResult.Allowed;

        var settings = _settings.Current;
        if (newBytes > settings.StorageBytesPerUser)
            return StorageResult.UserLimitReached;

        var totalBytes = GetFiles().Sum(x => x.Length);
        return totalBytes - currentBytes + newBytes > settings.StorageBytesTotal
            ? StorageResult.TotalLimitReached
            : StorageResult.Allowed;
    }

    private async Task<List<TravelPlan>> LoadAsync(string userId)
    {
        var filePath = GetFilePath(userId);
        return File.Exists(filePath)
            ? Deserialize(await File.ReadAllBytesAsync(filePath))
            : new List<TravelPlan>();
    }

    private Task SaveAsync(string userId, byte[] content) => WriteAsync(GetFilePath(userId), content);

    private static async Task WriteAsync(string filePath, byte[] content)
    {
        await File.WriteAllBytesAsync(filePath + ".tmp", content);
        File.Move(filePath + ".tmp", filePath, overwrite: true);
    }

    // Earlier versions kept the trips of all users in one file. It is renamed and kept as a copy.
    private void MoveTripsFromSharedFile()
    {
        var sharedPath = Path.Combine(_dataDirectory, "travel.json");
        if (!File.Exists(sharedPath))
            return;

        var sharedPlans = Deserialize(File.ReadAllBytes(sharedPath));
        foreach (var group in sharedPlans.GroupBy(plan => plan.UserId))
        {
            if (!Guid.TryParse(group.Key, out _))
            {
                _logger.LogWarning("{Count} trips without a valid user stay in the old file", group.Count());
                continue;
            }

            var filePath = GetFilePath(group.Key);
            var plans = File.Exists(filePath) ? Deserialize(File.ReadAllBytes(filePath)) : new List<TravelPlan>();
            plans.AddRange(group.Where(plan => plans.All(x => x.Id != plan.Id)).ToList());
            File.WriteAllBytes(filePath + ".tmp", Serialize(plans));
            File.Move(filePath + ".tmp", filePath, overwrite: true);
        }

        File.Move(sharedPath, Path.Combine(_dataDirectory, $"{OldCopyPrefix}{DateTime.UtcNow:yyyyMMddHHmmssfff}.json"));
        _logger.LogInformation("Moved {Count} trips to one file per user", sharedPlans.Count);
    }

    private string GetFilePath(string userId) => Path.Combine(_directory, userId + ".json");

    private byte[] Serialize(List<TravelPlan> plans) => JsonSerializer.SerializeToUtf8Bytes(plans, _options);

    private static List<TravelPlan> Deserialize(byte[] content)
        => JsonSerializer.Deserialize<List<TravelPlan>>(content) ?? new List<TravelPlan>();
}
