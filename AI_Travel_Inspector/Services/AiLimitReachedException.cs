namespace AI_Travel_Inspector.Services;

public class AiLimitReachedException : InvalidOperationException
{
    public AiLimitReachedException(string message) : base(message)
    {
    }
}
