namespace AI_Travel_Inspector.Services;

public class UsageLimits
{
    public int AiCallsPerUser { get; init; } = 10;
    public int AiCallsTotal { get; init; } = 45;
    public long StorageBytesPerUser { get; init; } = 50 * 1024 * 1024;
    public long StorageBytesTotal { get; init; } = 5L * 1024 * 1024 * 1024;

    public static UsageLimits FromEnvironment()
    {
        var defaults = new UsageLimits();
        return new UsageLimits
        {
            AiCallsPerUser = Read("AI_DAILY_LIMIT_PER_USER") ?? defaults.AiCallsPerUser,
            AiCallsTotal = Read("AI_DAILY_LIMIT_TOTAL") ?? defaults.AiCallsTotal,
            StorageBytesPerUser = Read("STORAGE_LIMIT_MB_PER_USER") * 1024L * 1024L ?? defaults.StorageBytesPerUser,
            StorageBytesTotal = Read("STORAGE_LIMIT_MB_TOTAL") * 1024L * 1024L ?? defaults.StorageBytesTotal,
        };
    }

    private static int? Read(string name)
    {
        var value = Environment.GetEnvironmentVariable(name);
        if (string.IsNullOrWhiteSpace(value))
            return null;

        return int.TryParse(value, out var limit) && limit > 0
            ? limit
            : throw new InvalidOperationException($"{name} must be a positive whole number");
    }
}
