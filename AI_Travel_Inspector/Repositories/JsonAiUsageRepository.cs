using System.Text.Json;
using AI_Travel_Inspector.Models;
using AI_Travel_Inspector.Services;

namespace AI_Travel_Inspector.Repositories;

public class JsonAiUsageRepository : IAiUsageRepository
{
    private readonly string _filePath;
    private readonly JsonSerializerOptions _options = new() { WriteIndented = true };
    private readonly SemaphoreSlim _lock = new(1, 1);
    private readonly SettingsStore _settings;
    private readonly TimeProvider _timeProvider;
    private readonly ILogger<JsonAiUsageRepository> _logger;

    public JsonAiUsageRepository(
        IWebHostEnvironment env,
        SettingsStore settings,
        TimeProvider timeProvider,
        ILogger<JsonAiUsageRepository> logger)
    {
        var dataDirectory = Path.Combine(env.ContentRootPath, "Data");
        Directory.CreateDirectory(dataDirectory);
        _filePath = Path.Combine(dataDirectory, "ai-usage.json");
        _settings = settings;
        _timeProvider = timeProvider;
        _logger = logger;
    }

    public async Task<AiCallResult> TryAddCallAsync(string userId)
    {
        var settings = _settings.Current;
        if (settings.AiPaused)
            return AiCallResult.Paused;

        await _lock.WaitAsync();
        try
        {
            var usage = await LoadTodayAsync();

            var userCalls = usage.CallsByUser.GetValueOrDefault(userId);
            if (userCalls >= settings.AiCallsPerUser)
                return AiCallResult.UserLimitReached;
            if (usage.CallsByUser.Values.Sum() >= settings.AiCallsTotal)
                return AiCallResult.TotalLimitReached;

            usage.CallsByUser[userId] = userCalls + 1;
            await SaveAsync(usage);
            return AiCallResult.Allowed;
        }
        finally { _lock.Release(); }
    }

    public async Task<int> GetCallsTodayAsync()
    {
        await _lock.WaitAsync();
        try { return (await LoadTodayAsync()).CallsByUser.Values.Sum(); }
        finally { _lock.Release(); }
    }

    private async Task<AiUsage> LoadTodayAsync()
    {
        var today = DateOnly.FromDateTime(_timeProvider.GetUtcNow().UtcDateTime);
        var usage = await LoadAsync();
        return usage.Date == today ? usage : new AiUsage { Date = today };
    }

    private async Task<AiUsage> LoadAsync()
    {
        if (!File.Exists(_filePath))
            return new AiUsage();

        try
        {
            var json = await File.ReadAllTextAsync(_filePath);
            return JsonSerializer.Deserialize<AiUsage>(json) ?? new AiUsage();
        }
        catch (JsonException ex)
        {
            // A damaged counter must not turn off the AI until someone repairs the file.
            _logger.LogWarning(ex, "The AI usage file is damaged, so today's count starts over");
            return new AiUsage();
        }
    }

    private async Task SaveAsync(AiUsage usage)
    {
        var temporaryPath = _filePath + ".tmp";
        await File.WriteAllTextAsync(temporaryPath, JsonSerializer.Serialize(usage, _options));
        File.Move(temporaryPath, _filePath, overwrite: true);
    }
}
