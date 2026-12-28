using AI_Travel_Inspector.Models;

namespace AI_Travel_Inspector.Repositories;

public interface IInviteRepository
{
    /// <summary>The newest first.</summary>
    Task<List<Invite>> GetLatestAsync(int count);
    Task<bool> IsUsableAsync(string code);
    Task AddAsync(Invite invite);
    Task DeleteAsync(Guid id);

    /// <summary>
    /// Runs the action and uses up the code when it returns true. Null when the code no longer works.
    /// </summary>
    Task<bool?> UseAsync(string code, Func<Task<bool>> action);
}
