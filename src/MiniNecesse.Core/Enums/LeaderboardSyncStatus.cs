namespace MiniNecesse.Core.Enums;

/// <summary>
/// Represents the synchronization state of the shared leaderboard repository.
/// </summary>
public enum LeaderboardSyncStatus
{
    /// <summary>No remote leaderboard URL is configured; using local machine storage only.</summary>
    LocalOnly = 0,

    /// <summary>Successfully synchronized with the shared online leaderboard backend.</summary>
    OnlineSynced = 1,

    /// <summary>Remote backend was unreachable; displaying local cached rankings and queueing pending uploads.</summary>
    OfflineFallback = 2
}
