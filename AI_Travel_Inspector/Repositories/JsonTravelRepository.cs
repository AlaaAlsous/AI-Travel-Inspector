using System.Text.Json;
using AI_Travel_Inspector.Models;
using AI_Travel_Inspector.Services;

namespace AI_Travel_Inspector.Repositories;

public class JsonTravelRepository : ITravelRepository
{
    private readonly string _directory;
    private readonly JsonSerializerOptions _options = new() { WriteIndented = true };
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly SettingsStore _settings;
    private readonly ILogger<JsonTravelRepository> _logger;

    public JsonTravelRepository(IWebHostEnvironment env, SettingsStore settings, ILogger<JsonTravelRepository> logger)
    {
        var dataDirectory = Path.Combine(env.ContentRootPath, "Data");
        _directory = Path.Combine(dataDirectory, "trips");
        Directory.CreateDirectory(_directory);
        _settings = settings;
        _logger = logger;
        MoveTripsFromSharedFile(dataDirectory);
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

    public async Task<StorageResult> UpdateAsync(TravelPlan plan)
    {
        await _lock.WaitAsync();
        try
        {
            var plans = await LoadAsync(plan.UserId);
            var index = plans.FindIndex(x => x.Id == plan.Id);
            if (index < 0)
                return StorageResult.Allowed;

            plans[index] = plan;
            return await SaveIfSpaceAsync(plan.UserId, plans);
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

    public async Task<(long Total, long LargestUser)> GetStoredBytesAsync()
    {
        await _lock.WaitAsync();
        try
        {
            var sizes = GetFileSizes().ToList();
            return (sizes.Sum(), sizes.DefaultIfEmpty().Max());
        }
        finally { _lock.Release(); }
    }

    private IEnumerable<long> GetFileSizes()
        => new DirectoryInfo(_directory).EnumerateFiles("*.json").Select(file => file.Length);

    private async Task<StorageResult> SaveIfSpaceAsync(string userId, List<TravelPlan> plans)
    {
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

        var totalBytes = GetFileSizes().Sum();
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

    private async Task SaveAsync(string userId, byte[] content)
    {
        var filePath = GetFilePath(userId);
        await File.WriteAllBytesAsync(filePath + ".tmp", content);
        File.Move(filePath + ".tmp", filePath, overwrite: true);
    }

    // Earlier versions kept the trips of all users in one file. It is renamed and kept as a copy.
    private void MoveTripsFromSharedFile(string dataDirectory)
    {
        var sharedPath = Path.Combine(dataDirectory, "travel.json");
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

        File.Move(sharedPath, Path.Combine(dataDirectory, $"travel-old-{DateTime.UtcNow:yyyyMMddHHmmssfff}.json"));
        _logger.LogInformation("Moved {Count} trips to one file per user", sharedPlans.Count);
    }

    private string GetFilePath(string userId) => Path.Combine(_directory, userId + ".json");

    private byte[] Serialize(List<TravelPlan> plans) => JsonSerializer.SerializeToUtf8Bytes(plans, _options);

    private static List<TravelPlan> Deserialize(byte[] content)
        => JsonSerializer.Deserialize<List<TravelPlan>>(content) ?? new List<TravelPlan>();
}
