using AI_Travel_Inspector.Models;

namespace AI_Travel_Inspector.Repositories;

public interface IAiUsageRepository
{
    Task<AiCallResult> TryAddCallAsync(string userId);
    Task<int> GetCallsTodayAsync();
    Task DeleteUserAsync(string userId);
}
