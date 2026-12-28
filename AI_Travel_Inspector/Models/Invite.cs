namespace AI_Travel_Inspector.Models;

public record Invite
{
    public const int MaxNoteLength = 60;

    public Guid Id { get; init; }
    public byte[] CodeHash { get; init; } = [];
    public string Note { get; init; } = "";
    public DateTime CreatedAt { get; init; }
    public DateTime ExpiresAt { get; init; }
    public DateTime? UsedAt { get; init; }
}
