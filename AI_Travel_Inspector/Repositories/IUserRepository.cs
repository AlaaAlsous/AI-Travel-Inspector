using AI_Travel_Inspector.Models;

namespace AI_Travel_Inspector.Repositories;

public interface IUserRepository
{
    Task<User?> GetByUsernameAsync(string username);
    Task<bool> TryAddAsync(User user);
    Task<List<User>> GetAllAsync();
    Task<bool> ExistsAsync(string id);
    Task DeleteAsync(string id);
}
