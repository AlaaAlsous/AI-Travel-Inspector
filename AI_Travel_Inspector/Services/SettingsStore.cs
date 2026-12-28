using System.Text.Json;
using AI_Travel_Inspector.Models;

namespace AI_Travel_Inspector.Services;

// The environment decides until the settings are changed for the first time. After that, the file does.
public class SettingsStore
{
    private readonly string _filePath;
    private readonly JsonSerializerOptions _options = new() { WriteIndented = true };
    private readonly SemaphoreSlim _lock = new(1, 1);
    private volatile AppSettings _current;

    public SettingsStore(IWebHostEnvironment env, UsageLimits limits, ILogger<SettingsStore> logger)
    {
        var dataDirectory = Path.Combine(env.ContentRootPath, "Data");
        Directory.CreateDirectory(dataDirectory);
        _filePath = Path.Combine(dataDirectory, "app-settings.json");
        SharedCode = Environment.GetEnvironmentVariable("REGISTRATION_CODE")?.Trim();

        var fromEnvironment = new AppSettings
        {
            Registration = string.IsNullOrEmpty(SharedCode) ? RegistrationMode.Open : RegistrationMode.Code,
            StorageBytesPerUser = limits.StorageBytesPerUser,
            StorageBytesTotal = limits.StorageBytesTotal,
            AiCallsPerUser = limits.AiCallsPerUser,
            AiCallsTotal = limits.AiCallsTotal,
        };
        _current = Load(fromEnvironment, logger);
    }

    public AppSettings Current => _current;

    /// <summary>The code from REGISTRATION_CODE, which works any number of times.</summary>
    public string? SharedCode { get; }

    /// <summary>Saves nothing when the change returns null.</summary>
    public async Task<AppSettings?> TryChangeAsync(Func<AppSettings, AppSettings?> change)
    {
        await _lock.WaitAsync();
        try
        {
            if (change(_current) is not { } changed)
                return null;

            var temporaryPath = _filePath + ".tmp";
            await File.WriteAllTextAsync(temporaryPath, JsonSerializer.Serialize(changed, _options));
            File.Move(temporaryPath, _filePath, overwrite: true);
            return _current = changed;
        }
        finally { _lock.Release(); }
    }

    private AppSettings Load(AppSettings fallback, ILogger logger)
    {
        if (!File.Exists(_filePath))
            return fallback;

        try
        {
            if (JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(_filePath)) is { } saved
                && RegistrationMode.IsValid(saved.Registration))
                return saved;
        }
        catch (JsonException ex)
        {
            logger.LogError(ex, "The settings file could not be read");
        }

        // A damaged file must not stop the app, and must not open it for new accounts either.
        logger.LogError("The settings file is damaged. New accounts are closed until the settings are saved again");
        return fallback with { Registration = RegistrationMode.Closed };
    }
}
