using AI_Travel_Inspector.Models;

namespace AI_Travel_Inspector.Repositories;

public interface ITravelRepository
{
    Task<List<TravelPlan>> GetAllAsync(string userId);
    Task<TravelPlan?> GetAsync(string userId, string id);
    Task AddAsync(TravelPlan plan);
    Task UpdateAsync(TravelPlan plan);
    Task DeleteAsync(string userId, string id);
}
