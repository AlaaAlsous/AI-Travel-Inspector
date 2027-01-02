using AI_Travel_Inspector.Models;

namespace AI_Travel_Inspector.Repositories;

public interface IUserRepository
{
    Task<User?> GetAsync(string id);
    Task<User?> GetByLoginAsync(string emailOrUsername);
    Task<UserSaveResult> TryAddAsync(User user);
    Task<UserSaveResult> TrySetEmailAsync(string id, string email);
    Task<List<User>> GetAllAsync();
    Task<bool> ExistsAsync(string id);
    Task DeleteAsync(string id);
}
