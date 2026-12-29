namespace AI_Travel_Inspector.Admin;

public record AdminSettings(
    string Registration,
    long StoragePerUserBytes,
    long StorageTotalBytes,
    int AiPerUser,
    int AiTotal,
    bool AiPaused);

public record AdminUsage(int Accounts, int NewAccounts, long StorageBytes, long LargestUserBytes, int AiToday);

public record AdminStatus(AdminSettings Settings, AdminUsage Usage);

public record AdminInvite(Guid Id, string Note, DateTime CreatedAt, DateTime ExpiresAt, DateTime? UsedAt);

public record AdminAccount(string Id, string Name, DateTime CreatedAt, long StorageBytes);

public record AdminInviteCreated(string Code, DateTime ExpiresAt);
