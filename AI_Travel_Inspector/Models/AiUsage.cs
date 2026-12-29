namespace AI_Travel_Inspector.Models;

public class AiUsage
{
    public DateOnly Date { get; set; }
    public Dictionary<string, int> CallsByUser { get; set; } = new();
}

public enum AiCallResult
{
    Allowed,
    UserLimitReached,
    TotalLimitReached,
    Paused,
    AccountRemoved,
}
