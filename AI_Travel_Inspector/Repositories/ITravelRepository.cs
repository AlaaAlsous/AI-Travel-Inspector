using AI_Travel_Inspector.Models;

namespace AI_Travel_Inspector.Repositories;

public interface ITravelRepository
{
    Task<List<TravelPlan>> GetAllAsync(string userId);
    Task<TravelPlan?> GetAsync(string userId, string id);
    Task<StorageResult> CheckSpaceAsync(TravelPlan plan);
    Task<StorageResult> AddAsync(TravelPlan plan);
    Task<StorageResult> UpdateAsync(string userId, string id, Func<TravelPlan, TravelPlan> change);
    Task DeleteAsync(string userId, string id);
    Task DeleteAllAsync(string userId);
    Task<Dictionary<string, long>> GetStoredBytesByUserAsync();
}
