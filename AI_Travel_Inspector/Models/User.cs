namespace AI_Travel_Inspector.Models;

public class User
{
    public string Id { get; set; } = Guid.NewGuid().ToString();
    public string Username { get; set; } = "";
    // Null for accounts from before email was asked for.
    public string? Email { get; set; }
    public string PasswordHash { get; set; } = "";
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}

public enum UserSaveResult
{
    Saved,
    UsernameTaken,
    EmailTaken,
    AccountRemoved,
}
