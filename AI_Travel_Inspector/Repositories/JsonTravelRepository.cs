using System.Text.Json;
using AI_Travel_Inspector.Models;
using AI_Travel_Inspector.Services;

namespace AI_Travel_Inspector.Repositories;

public class JsonTravelRepository : ITravelRepository
{
    private readonly string _filePath;
    private readonly JsonSerializerOptions _options = new() { WriteIndented = true };
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly UsageLimits _limits;

    public JsonTravelRepository(IWebHostEnvironment env, UsageLimits limits)
    {
        var dataDirectory = Path.Combine(env.ContentRootPath, "Data");
        Directory.CreateDirectory(dataDirectory);
        _filePath = Path.Combine(dataDirectory, "travel.json");
        _limits = limits;
    }

    public async Task<List<TravelPlan>> GetAllAsync(string userId)
    {
        await _lock.WaitAsync();
        try { return (await LoadAsync()).Where(x => x.UserId == userId).ToList(); }
        finally { _lock.Release(); }
    }

    public async Task<TravelPlan?> GetAsync(string userId, string id)
    {
        await _lock.WaitAsync();
        try
        {
            var plans = await LoadAsync();
            return plans.FirstOrDefault(x => x.Id == id && x.UserId == userId);
        }
        finally { _lock.Release(); }
    }

    public async Task<bool> HasSpaceForAsync(TravelPlan plan)
    {
        await _lock.WaitAsync();
        try { return HasSpaceFor(await LoadAsync(), plan); }
        finally { _lock.Release(); }
    }

    public async Task<bool> TryAddAsync(TravelPlan plan)
    {
        await _lock.WaitAsync();
        try
        {
            var plans = await LoadAsync();
            if (!HasSpaceFor(plans, plan))
                return false;

            plans.Add(plan);
            await SaveAsync(plans);
            return true;
        }
        finally { _lock.Release(); }
    }

    public async Task<bool> TryUpdateAsync(TravelPlan plan)
    {
        await _lock.WaitAsync();
        try
        {
            var plans = await LoadAsync();
            var index = plans.FindIndex(x => x.Id == plan.Id && x.UserId == plan.UserId);
            if (index < 0)
                return true;
            if (!HasSpaceFor(plans, plan))
                return false;

            plans[index] = plan;
            await SaveAsync(plans);
            return true;
        }
        finally { _lock.Release(); }
    }

    public async Task DeleteAsync(string userId, string id)
    {
        await _lock.WaitAsync();
        try
        {
            var plans = await LoadAsync();
            plans.RemoveAll(x => x.Id == id && x.UserId == userId);
            await SaveAsync(plans);
        }
        finally { _lock.Release(); }
    }

    // A change that makes the saved data smaller is always allowed, also when the limit has been lowered.
    private bool HasSpaceFor(List<TravelPlan> plans, TravelPlan plan)
    {
        var ownPlans = plans.Where(x => x.UserId == plan.UserId).ToList();
        var otherBytes = ownPlans.Where(x => x.Id != plan.Id).Sum(GetSize);
        var currentBytes = ownPlans.Where(x => x.Id == plan.Id).Sum(GetSize);
        var newBytes = GetSize(plan);

        return newBytes <= currentBytes || otherBytes + newBytes <= _limits.StorageBytesPerUser;
    }

    private long GetSize(TravelPlan plan)
        => JsonSerializer.SerializeToUtf8Bytes(plan, _options).Length;

    private async Task<List<TravelPlan>> LoadAsync()
    {
        if (!File.Exists(_filePath))
            return new List<TravelPlan>();

        var json = await File.ReadAllTextAsync(_filePath);
        return JsonSerializer.Deserialize<List<TravelPlan>>(json)
            ?? new List<TravelPlan>();
    }

    private async Task SaveAsync(List<TravelPlan> plans)
    {
        var temporaryPath = _filePath + ".tmp";
        await File.WriteAllTextAsync(temporaryPath, JsonSerializer.Serialize(plans, _options));
        File.Move(temporaryPath, _filePath, overwrite: true);
    }
}
