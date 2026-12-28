using AI_Travel_Inspector.Services;

namespace AI_Travel_Inspector.Tests;

public class UsageLimitsTests : IDisposable
{
    private static readonly string[] Names =
        ["AI_DAILY_LIMIT_PER_USER", "AI_DAILY_LIMIT_TOTAL", "STORAGE_LIMIT_MB_PER_USER", "STORAGE_LIMIT_MB_TOTAL"];

    public void Dispose() => SetAll(null);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    public void FromEnvironment_UsesDefaultsWhenEmpty(string? value)
    {
        SetAll(value);

        var limits = UsageLimits.FromEnvironment();

        Assert.Equal(10, limits.AiCallsPerUser);
        Assert.Equal(45, limits.AiCallsTotal);
        Assert.Equal(50 * 1024 * 1024, limits.StorageBytesPerUser);
        Assert.Equal(5L * 1024 * 1024 * 1024, limits.StorageBytesTotal);
    }

    [Fact]
    public void FromEnvironment_ReadsValues()
    {
        SetAll("5000");

        var limits = UsageLimits.FromEnvironment();

        Assert.Equal(5000, limits.AiCallsPerUser);
        Assert.Equal(5000, limits.AiCallsTotal);
        Assert.Equal(5000L * 1024 * 1024, limits.StorageBytesPerUser);
        Assert.Equal(5000L * 1024 * 1024, limits.StorageBytesTotal);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("ten")]
    public void FromEnvironment_RejectsInvalidValues(string value)
    {
        Environment.SetEnvironmentVariable(Names[0], value);

        Assert.Throws<InvalidOperationException>(UsageLimits.FromEnvironment);
    }

    private static void SetAll(string? value)
    {
        foreach (var name in Names)
            Environment.SetEnvironmentVariable(name, value);
    }
}
