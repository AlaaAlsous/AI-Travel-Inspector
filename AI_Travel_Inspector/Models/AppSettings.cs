namespace AI_Travel_Inspector.Models;

public record AppSettings
{
    // One of the values in RegistrationMode.
    public required string Registration { get; init; }

    public required long StorageBytesPerUser { get; init; }
    public required long StorageBytesTotal { get; init; }
    public required int AiCallsPerUser { get; init; }
    public required int AiCallsTotal { get; init; }
    public bool AiPaused { get; init; }
}

public static class RegistrationMode
{
    public const string Open = "open";
    public const string Code = "code";
    public const string Closed = "closed";

    public static bool IsValid(string? value) => value is Open or Code or Closed;
}
