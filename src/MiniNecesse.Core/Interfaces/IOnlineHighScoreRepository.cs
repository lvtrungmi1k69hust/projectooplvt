using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using MiniNecesse.Core.Enums;
using MiniNecesse.Core.Rules;

namespace MiniNecesse.Core.Interfaces;

/// <summary>
/// Extended persistence abstraction (ISP/DIP) supporting asynchronous shared online leaderboard
/// synchronization, offline pending-upload flushing, connectivity checks, and runtime endpoint updates.
/// </summary>
public interface IOnlineHighScoreRepository : IHighScoreRepository
{
    /// <summary>Gets whether a remote shared leaderboard endpoint URL is currently configured.</summary>
    bool IsOnlineConfigured { get; }

    /// <summary>Gets the active normalized endpoint URL, or an empty string if running locally only.</summary>
    string ActiveEndpointUrl { get; }

    /// <summary>Gets the bundled default endpoint URL resolved from DataAssets, or an empty string if unset.</summary>
    string BundledEndpointUrl { get; }

    /// <summary>Gets the most recent synchronization state.</summary>
    LeaderboardSyncStatus LastSyncStatus { get; }

    /// <summary>Gets a concise diagnostic status message describing the most recent sync attempt.</summary>
    string LastSyncMessage { get; }

    /// <summary>Gets the number of locally queued scores awaiting upload to the shared backend.</summary>
    int PendingUploadCount { get; }

    /// <summary>
    /// Asynchronously fetches Top 10 shared rankings for (<paramref name="mode"/>, <paramref name="difficulty"/>, <paramref name="mapId"/>),
    /// flushing pending uploads first and falling back safely to local cache when offline.
    /// </summary>
    Task<LeaderboardFetchResult> LoadTopScoresAsync(
        GameMode mode,
        Difficulty difficulty,
        string mapId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Records a new score locally and attempts to publish it to the shared online leaderboard,
    /// queueing it for automatic retry if offline.
    /// </summary>
    Task<LeaderboardSubmitResult> RecordScoreAsync(
        HighScoreEntry entry,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Attempts to upload any locally queued offline scores to the shared backend.
    /// Returns the number of entries successfully uploaded in this pass.
    /// </summary>
    Task<int> SyncPendingScoresAsync(CancellationToken cancellationToken = default);

    /// <summary>
    /// Probes connectivity against <paramref name="candidateUrl"/> (or the active/bundled URL when null or empty).
    /// </summary>
    Task<LeaderboardConnectionTestResult> TestConnectionAsync(
        string? candidateUrl = null,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates the active endpoint URL at runtime (blank reverts to the bundled default URL).
    /// </summary>
    void UpdateEndpointUrl(string? newEndpointUrl);
}
