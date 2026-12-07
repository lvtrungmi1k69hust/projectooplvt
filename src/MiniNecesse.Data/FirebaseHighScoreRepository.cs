using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MiniNecesse.Core.Enums;
using MiniNecesse.Core.Interfaces;
using MiniNecesse.Core.Rules;

namespace MiniNecesse.Data;

/// <summary>
/// GoF Decorator over an <see cref="IHighScoreRepository"/> local cache that synchronizes
/// all 40 leaderboard buckets (<c>2 Modes × 4 Difficulties × 5 Maps</c>) with a shared
/// Firebase Realtime Database REST endpoint, with crash-safe offline queueing and auto-sync.
/// </summary>
public sealed class FirebaseHighScoreRepository : IOnlineHighScoreRepository, IDisposable
{
    private const int MAX_LEADERBOARD_ENTRIES = 10;
    private const int MAX_PLAYER_NAME_LENGTH = 32;
    private const int MAX_ISLAND_ID_LENGTH = 40;
    private const string DEFAULT_PENDING_FILE_NAME = "highscore_pending.json";

    private static readonly JsonSerializerOptions JSON_OPTIONS = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true
    };

    private readonly IHighScoreRepository _localCache;
    private readonly string _rootPath;
    private readonly string _pendingQueueFilePath;
    private readonly string _bundledEndpointUrl;
    private readonly HttpClient _httpClient;
    private readonly SemaphoreSlim _queueLock = new(1, 1);
    private readonly object _stateLock = new();

    private string _activeEndpointUrl;
    private LeaderboardSyncStatus _lastSyncStatus;
    private string _lastSyncMessage;
    private int _pendingUploadCount;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="FirebaseHighScoreRepository"/> class.</summary>
    public FirebaseHighScoreRepository(
        IHighScoreRepository localCache,
        LeaderboardConfig? config = null,
        string? pendingQueueFilePath = null,
        HttpMessageHandler? httpMessageHandler = null)
    {
        ArgumentNullException.ThrowIfNull(localCache);

        LeaderboardConfig resolvedConfig = config ?? LeaderboardConfig.Load();
        _localCache = localCache;
        _rootPath = LeaderboardConfig.NormalizeRootPath(resolvedConfig.RootPath);
        _bundledEndpointUrl = resolvedConfig.BundledFirebaseDatabaseUrl;
        _activeEndpointUrl = resolvedConfig.FirebaseDatabaseUrl;
        _pendingQueueFilePath = ResolvePendingQueuePath(pendingQueueFilePath, localCache);

        _httpClient = httpMessageHandler is null
            ? new HttpClient()
            : new HttpClient(httpMessageHandler, disposeHandler: false);
        _httpClient.Timeout = TimeSpan.FromSeconds(
            Math.Clamp(resolvedConfig.TimeoutSeconds, LeaderboardConfig.MIN_TIMEOUT_SECONDS, LeaderboardConfig.MAX_TIMEOUT_SECONDS));

        _pendingUploadCount = LoadPendingQueueSafe().Count;
        if (string.IsNullOrWhiteSpace(_activeEndpointUrl))
        {
            _lastSyncStatus = LeaderboardSyncStatus.LocalOnly;
            _lastSyncMessage = "Local leaderboard only (online URL not set).";
        }
        else
        {
            _lastSyncStatus = LeaderboardSyncStatus.OnlineSynced;
            _lastSyncMessage = "Shared online leaderboard configured.";
        }
    }

    /// <inheritdoc />
    public bool IsOnlineConfigured
    {
        get
        {
            lock (_stateLock)
            {
                return !string.IsNullOrWhiteSpace(_activeEndpointUrl);
            }
        }
    }

    /// <inheritdoc />
    public string ActiveEndpointUrl
    {
        get
        {
            lock (_stateLock)
            {
                return _activeEndpointUrl;
            }
        }
    }

    /// <inheritdoc />
    public string BundledEndpointUrl => _bundledEndpointUrl;

    /// <inheritdoc />
    public LeaderboardSyncStatus LastSyncStatus
    {
        get
        {
            lock (_stateLock)
            {
                return _lastSyncStatus;
            }
        }
    }

    /// <inheritdoc />
    public string LastSyncMessage
    {
        get
        {
            lock (_stateLock)
            {
                return _lastSyncMessage;
            }
        }
    }

    /// <inheritdoc />
    public int PendingUploadCount
    {
        get
        {
            lock (_stateLock)
            {
                return _pendingUploadCount;
            }
        }
    }

    /// <inheritdoc />
    public void UpdateEndpointUrl(string? newEndpointUrl)
    {
        string nextUrl;
        if (string.IsNullOrWhiteSpace(newEndpointUrl))
        {
            nextUrl = _bundledEndpointUrl;
        }
        else
        {
            if (!LeaderboardConfig.TryNormalizeFirebaseUrl(newEndpointUrl, out string normalized, out string? error))
            {
                throw new ArgumentException(error ?? "Invalid Firebase Realtime Database URL.", nameof(newEndpointUrl));
            }

            nextUrl = normalized;
        }

        lock (_stateLock)
        {
            _activeEndpointUrl = nextUrl;
            if (string.IsNullOrWhiteSpace(_activeEndpointUrl))
            {
                _lastSyncStatus = LeaderboardSyncStatus.LocalOnly;
                _lastSyncMessage = "Local leaderboard only (online URL not set).";
            }
            else
            {
                _lastSyncStatus = LeaderboardSyncStatus.OnlineSynced;
                _lastSyncMessage = "Online endpoint updated; ready to sync.";
            }
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<HighScoreEntry> LoadTopScores()
    {
        return Task.Run(() => LoadAllRemoteOrLocalAsync(modeFilter: null, difficultyFilter: null, CancellationToken.None))
            .GetAwaiter()
            .GetResult();
    }

    /// <inheritdoc />
    public IReadOnlyList<HighScoreEntry> LoadTopScores(GameMode mode, Difficulty difficulty)
    {
        return Task.Run(() => LoadAllRemoteOrLocalAsync(mode, difficulty, CancellationToken.None))
            .GetAwaiter()
            .GetResult();
    }

    /// <inheritdoc />
    public IReadOnlyList<HighScoreEntry> LoadTopScores(GameMode mode, Difficulty difficulty, string mapId)
    {
        return Task.Run(() => LoadTopScoresAsync(mode, difficulty, mapId, CancellationToken.None))
            .GetAwaiter()
            .GetResult()
            .Entries;
    }

    /// <inheritdoc />
    public void RecordScore(HighScoreEntry entry)
    {
        Task.Run(() => RecordScoreAsync(entry, CancellationToken.None))
            .GetAwaiter()
            .GetResult();
    }

    /// <inheritdoc />
    public void Clear()
    {
        // Only clears local cache & offline pending queue; never deletes shared remote global entries.
        _localCache.Clear();

        _queueLock.Wait();
        try
        {
            if (File.Exists(_pendingQueueFilePath))
            {
                File.Delete(_pendingQueueFilePath);
            }

            SetPendingCount(0);
        }
        catch (IOException ex)
        {
            Debug.WriteLine($"Failed to clear pending queue '{_pendingQueueFilePath}': {ex.Message}");
        }
        finally
        {
            _queueLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<LeaderboardFetchResult> LoadTopScoresAsync(
        GameMode mode,
        Difficulty difficulty,
        string mapId,
        CancellationToken cancellationToken = default)
    {
        string baseUrl = ActiveEndpointUrl;
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            IReadOnlyList<HighScoreEntry> localEntries = _localCache.LoadTopScores(mode, difficulty, mapId);
            const string localMsg = "Local leaderboard only (set Firebase URL in Settings to share globally).";
            SetSyncState(LeaderboardSyncStatus.LocalOnly, localMsg);
            return new LeaderboardFetchResult(localEntries, LeaderboardSyncStatus.LocalOnly, localMsg, null, PendingUploadCount);
        }

        await SyncPendingScoresAsync(cancellationToken).ConfigureAwait(false);

        string bucketKey = JsonHighScoreRepository.BuildBucketKey(mode.ToString(), difficulty.ToString(), mapId);
        string requestUrl = $"{baseUrl}/{_rootPath}/{bucketKey}.json";

        try
        {
            using HttpResponseMessage response = await _httpClient.GetAsync(requestUrl, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return await BuildOfflineFallbackResultAsync(
                    mode,
                    difficulty,
                    mapId,
                    bucketKey,
                    $"HTTP {(int)response.StatusCode} ({response.ReasonPhrase})",
                    cancellationToken).ConfigureAwait(false);
            }

            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            List<HighScoreEntry> remoteEntries = ParseRemoteBucketEntries(body, mode.ToString(), difficulty.ToString(), mapId);

            List<PendingScoreRecord> pendingForBucket = await GetPendingRecordsForBucketAsync(bucketKey, cancellationToken).ConfigureAwait(false);
            var combined = new List<HighScoreEntry>(remoteEntries.Count + pendingForBucket.Count);
            combined.AddRange(remoteEntries);
            for (int i = 0; i < pendingForBucket.Count; i++)
            {
                combined.Add(pendingForBucket[i].ToHighScoreEntry());
            }

            IReadOnlyList<HighScoreEntry> top10 = DeduplicateSortAndTrimTop10(combined);

            if (_localCache is JsonHighScoreRepository jsonCache)
            {
                jsonCache.ReplaceBucketCache(mode, difficulty, mapId, top10);
            }

            int remainingPending = PendingUploadCount;
            DateTime syncedAtUtc = DateTime.UtcNow;
            string okMessage = remainingPending > 0
                ? $"Synced with global leaderboard ({remainingPending} pending upload)."
                : "Synced with global leaderboard.";
            SetSyncState(LeaderboardSyncStatus.OnlineSynced, okMessage);

            return new LeaderboardFetchResult(top10, LeaderboardSyncStatus.OnlineSynced, okMessage, syncedAtUtc, remainingPending);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException ||
                                   (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            return await BuildOfflineFallbackResultAsync(
                mode,
                difficulty,
                mapId,
                bucketKey,
                DescribeFailure(ex),
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async Task<LeaderboardSubmitResult> RecordScoreAsync(
        HighScoreEntry entry,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ValidateEntry(entry);

        HighScoreEntry normalized = NormalizeEntry(entry);
        _localCache.RecordScore(normalized);

        string baseUrl = ActiveEndpointUrl;
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            const string localMsg = "Saved locally (online leaderboard URL not configured).";
            SetSyncState(LeaderboardSyncStatus.LocalOnly, localMsg);
            return new LeaderboardSubmitResult(
                SyncedOnline: false,
                SavedLocally: true,
                PendingUploadCount: PendingUploadCount,
                StatusMessage: localMsg);
        }

        string bucketKey = JsonHighScoreRepository.BuildBucketKey(normalized.Mode, normalized.Difficulty, normalized.IslandId);
        string entryId = BuildEntryId(normalized);
        var pendingItem = PendingScoreRecord.FromEntry(entryId, bucketKey, normalized);

        bool targetUploaded = false;
        string failureReason = string.Empty;

        await _queueLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<PendingScoreRecord> queue = LoadPendingQueueSafe();
            queue.Add(pendingItem);
            WritePendingQueueAtomically(queue);
            SetPendingCount(queue.Count);

            var remaining = new List<PendingScoreRecord>(queue.Count);
            for (int i = 0; i < queue.Count; i++)
            {
                PendingScoreRecord current = queue[i];
                if (cancellationToken.IsCancellationRequested)
                {
                    for (int j = i; j < queue.Count; j++)
                    {
                        remaining.Add(queue[j]);
                    }

                    WritePendingQueueAtomically(remaining);
                    SetPendingCount(remaining.Count);
                    cancellationToken.ThrowIfCancellationRequested();
                }

                (bool ok, string err) = await TryUploadPendingItemAsync(baseUrl, current, cancellationToken).ConfigureAwait(false);
                if (ok)
                {
                    if (string.Equals(current.EntryId, entryId, StringComparison.Ordinal))
                    {
                        targetUploaded = true;
                    }
                }
                else
                {
                    if (string.Equals(current.EntryId, entryId, StringComparison.Ordinal))
                    {
                        failureReason = err;
                    }

                    remaining.Add(current);
                }
            }

            WritePendingQueueAtomically(remaining);
            SetPendingCount(remaining.Count);

            if (targetUploaded)
            {
                string okMsg = remaining.Count > 0
                    ? $"Uploaded to global leaderboard ({remaining.Count} older score(s) queued)."
                    : "Uploaded to global leaderboard!";
                SetSyncState(LeaderboardSyncStatus.OnlineSynced, okMsg);
                return new LeaderboardSubmitResult(true, true, remaining.Count, okMsg);
            }

            string offlineMsg = $"Saved locally; queued for global sync ({failureReason}).";
            SetSyncState(LeaderboardSyncStatus.OfflineFallback, offlineMsg);
            return new LeaderboardSubmitResult(false, true, remaining.Count, offlineMsg);
        }
        finally
        {
            _queueLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<int> SyncPendingScoresAsync(CancellationToken cancellationToken = default)
    {
        string baseUrl = ActiveEndpointUrl;
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return 0;
        }

        await _queueLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<PendingScoreRecord> queue = LoadPendingQueueSafe();
            if (queue.Count == 0)
            {
                SetPendingCount(0);
                return 0;
            }

            int uploadedCount = 0;
            var remaining = new List<PendingScoreRecord>(queue.Count);

            for (int i = 0; i < queue.Count; i++)
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    for (int j = i; j < queue.Count; j++)
                    {
                        remaining.Add(queue[j]);
                    }

                    WritePendingQueueAtomically(remaining);
                    SetPendingCount(remaining.Count);
                    cancellationToken.ThrowIfCancellationRequested();
                }

                PendingScoreRecord item = queue[i];
                (bool ok, _) = await TryUploadPendingItemAsync(baseUrl, item, cancellationToken).ConfigureAwait(false);
                if (ok)
                {
                    uploadedCount++;
                }
                else
                {
                    remaining.Add(item);
                }
            }

            if (uploadedCount > 0 || remaining.Count != queue.Count)
            {
                WritePendingQueueAtomically(remaining);
            }

            SetPendingCount(remaining.Count);
            return uploadedCount;
        }
        finally
        {
            _queueLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task<LeaderboardConnectionTestResult> TestConnectionAsync(
        string? candidateUrl = null,
        CancellationToken cancellationToken = default)
    {
        string rawTarget = !string.IsNullOrWhiteSpace(candidateUrl)
            ? candidateUrl
            : (!string.IsNullOrWhiteSpace(ActiveEndpointUrl) ? ActiveEndpointUrl : _bundledEndpointUrl);

        if (string.IsNullOrWhiteSpace(rawTarget))
        {
            return new LeaderboardConnectionTestResult(false, "Firebase Database URL is not configured.");
        }

        if (!LeaderboardConfig.TryNormalizeFirebaseUrl(rawTarget, out string normalizedUrl, out string? validationError))
        {
            return new LeaderboardConnectionTestResult(false, validationError ?? "Invalid Firebase Database URL.");
        }

        string probeUrl = $"{normalizedUrl}/{_rootPath}.json?shallow=true";
        try
        {
            using HttpResponseMessage response = await _httpClient.GetAsync(probeUrl, cancellationToken).ConfigureAwait(false);
            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
            {
                string trimmed = body.TrimStart();
                if (trimmed.StartsWith("<", StringComparison.Ordinal))
                {
                    return new LeaderboardConnectionTestResult(
                        false,
                        "Received HTML instead of JSON — check that your URL ends in .firebaseio.com or .firebasedatabase.app.");
                }

                return new LeaderboardConnectionTestResult(true, $"Connected to {normalizedUrl}.");
            }

            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                return new LeaderboardConnectionTestResult(
                    false,
                    "Permission denied (HTTP 401/403). Paste docs/firebase_database_rules.json into Firebase Realtime Database Rules.");
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new LeaderboardConnectionTestResult(
                    false,
                    "Database not found (HTTP 404). Verify your Firebase Realtime Database URL.");
            }

            return new LeaderboardConnectionTestResult(
                false,
                $"Connection failed: HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new LeaderboardConnectionTestResult(false, "Connection timed out. Check internet access or URL.");
        }
        catch (HttpRequestException ex)
        {
            return new LeaderboardConnectionTestResult(false, $"Network error: {ex.Message}");
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _httpClient.Dispose();
        _queueLock.Dispose();
    }

    private async Task<IReadOnlyList<HighScoreEntry>> LoadAllRemoteOrLocalAsync(
        GameMode? modeFilter,
        Difficulty? difficultyFilter,
        CancellationToken cancellationToken)
    {
        string baseUrl = ActiveEndpointUrl;
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return modeFilter.HasValue && difficultyFilter.HasValue
                ? _localCache.LoadTopScores(modeFilter.Value, difficultyFilter.Value)
                : _localCache.LoadTopScores();
        }

        await SyncPendingScoresAsync(cancellationToken).ConfigureAwait(false);

        try
        {
            string url = $"{baseUrl}/{_rootPath}.json";
            using HttpResponseMessage response = await _httpClient.GetAsync(url, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return LoadLocalFallbackFiltered(modeFilter, difficultyFilter);
            }

            string body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            List<HighScoreEntry> entries = ParseAllBucketsEntries(body);
            List<PendingScoreRecord> pending = await GetAllPendingRecordsAsync(cancellationToken).ConfigureAwait(false);
            for (int i = 0; i < pending.Count; i++)
            {
                entries.Add(pending[i].ToHighScoreEntry());
            }

            if (modeFilter.HasValue && difficultyFilter.HasValue)
            {
                string targetMode = modeFilter.Value.ToString();
                string targetDiff = difficultyFilter.Value.ToString();
                entries.RemoveAll(e =>
                    !string.Equals(e.Mode, targetMode, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(e.Difficulty, targetDiff, StringComparison.OrdinalIgnoreCase));
            }

            SetSyncState(LeaderboardSyncStatus.OnlineSynced, "Synced with global leaderboard.");
            return DeduplicateSortAndTrimTop10(entries);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or IOException ||
                                   (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
        {
            SetSyncState(LeaderboardSyncStatus.OfflineFallback, $"Offline (cached): {DescribeFailure(ex)}");
            return LoadLocalFallbackFiltered(modeFilter, difficultyFilter);
        }
    }

    private IReadOnlyList<HighScoreEntry> LoadLocalFallbackFiltered(GameMode? modeFilter, Difficulty? difficultyFilter)
    {
        IReadOnlyList<HighScoreEntry> cached = modeFilter.HasValue && difficultyFilter.HasValue
            ? _localCache.LoadTopScores(modeFilter.Value, difficultyFilter.Value)
            : _localCache.LoadTopScores();

        List<PendingScoreRecord> pending = LoadPendingQueueSafe();
        if (pending.Count == 0)
        {
            return cached;
        }

        var combined = new List<HighScoreEntry>(cached.Count + pending.Count);
        combined.AddRange(cached);
        for (int i = 0; i < pending.Count; i++)
        {
            HighScoreEntry e = pending[i].ToHighScoreEntry();
            if (modeFilter.HasValue && difficultyFilter.HasValue)
            {
                if (!string.Equals(e.Mode, modeFilter.Value.ToString(), StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(e.Difficulty, difficultyFilter.Value.ToString(), StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
            }

            combined.Add(e);
        }

        return DeduplicateSortAndTrimTop10(combined);
    }

    private async Task<LeaderboardFetchResult> BuildOfflineFallbackResultAsync(
        GameMode mode,
        Difficulty difficulty,
        string mapId,
        string bucketKey,
        string reason,
        CancellationToken cancellationToken)
    {
        IReadOnlyList<HighScoreEntry> localBucket = _localCache.LoadTopScores(mode, difficulty, mapId);
        List<PendingScoreRecord> pending = await GetPendingRecordsForBucketAsync(bucketKey, cancellationToken).ConfigureAwait(false);

        IReadOnlyList<HighScoreEntry> merged;
        if (pending.Count == 0)
        {
            merged = localBucket;
        }
        else
        {
            var combined = new List<HighScoreEntry>(localBucket.Count + pending.Count);
            combined.AddRange(localBucket);
            for (int i = 0; i < pending.Count; i++)
            {
                combined.Add(pending[i].ToHighScoreEntry());
            }

            merged = DeduplicateSortAndTrimTop10(combined);
        }

        int pendingCount = PendingUploadCount;
        string msg = pendingCount > 0
            ? $"Offline cache ({reason}) — {pendingCount} score(s) waiting to sync."
            : $"Offline cache ({reason}).";
        SetSyncState(LeaderboardSyncStatus.OfflineFallback, msg);
        return new LeaderboardFetchResult(merged, LeaderboardSyncStatus.OfflineFallback, msg, null, pendingCount);
    }

    private async Task<(bool Succeeded, string ErrorMessage)> TryUploadPendingItemAsync(
        string baseUrl,
        PendingScoreRecord item,
        CancellationToken cancellationToken)
    {
        string itemUrl = $"{baseUrl}/{_rootPath}/{item.BucketKey}/{item.EntryId}.json";
        var payload = new FirebaseScorePayload
        {
            EntryId = item.EntryId,
            PlayerName = item.PlayerName,
            Score = item.Score,
            IslandId = item.IslandId,
            Difficulty = item.Difficulty,
            Mode = item.Mode,
            PlayTimeSeconds = item.PlayTimeSeconds,
            AchievedAtUtc = item.AchievedAtUtc.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)
        };

        try
        {
            string json = JsonSerializer.Serialize(payload, JSON_OPTIONS);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using HttpResponseMessage response = await _httpClient.PutAsync(itemUrl, content, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return (true, string.Empty);
            }

            // Under append-only "!data.exists()" Firebase rules, a retry after an earlier timed-out
            // PUT returns 401/403. Confirm via GET whether the entry is already present remotely.
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                using HttpResponseMessage check = await _httpClient.GetAsync(itemUrl, cancellationToken).ConfigureAwait(false);
                if (check.IsSuccessStatusCode)
                {
                    string existingBody = await check.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    if (IsValidRemoteEntryJson(existingBody))
                    {
                        return (true, string.Empty);
                    }
                }
            }

            return (false, $"HTTP {(int)response.StatusCode} ({response.ReasonPhrase})");
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return (false, "Request timed out");
        }
        catch (HttpRequestException ex)
        {
            return (false, ex.Message);
        }
    }

    private static bool IsValidRemoteEntryJson(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return false;
        }

        string trimmed = body.Trim();
        if (string.Equals(trimmed, "null", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            FirebaseScorePayload? parsed = JsonSerializer.Deserialize<FirebaseScorePayload>(trimmed, JSON_OPTIONS);
            return parsed is not null && !string.IsNullOrWhiteSpace(parsed.PlayerName) && parsed.Score >= 0;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static List<HighScoreEntry> ParseRemoteBucketEntries(
        string body,
        string fallbackMode,
        string fallbackDifficulty,
        string fallbackMapId)
    {
        var result = new List<HighScoreEntry>();
        if (string.IsNullOrWhiteSpace(body))
        {
            return result;
        }

        string trimmed = body.Trim();
        if (string.Equals(trimmed, "null", StringComparison.OrdinalIgnoreCase))
        {
            return result;
        }

        using JsonDocument doc = JsonDocument.Parse(trimmed);
        ExtractEntriesFromBucketElement(doc.RootElement, fallbackMode, fallbackDifficulty, fallbackMapId, result);
        return result;
    }

    private static List<HighScoreEntry> ParseAllBucketsEntries(string body)
    {
        var result = new List<HighScoreEntry>();
        if (string.IsNullOrWhiteSpace(body))
        {
            return result;
        }

        string trimmed = body.Trim();
        if (string.Equals(trimmed, "null", StringComparison.OrdinalIgnoreCase))
        {
            return result;
        }

        using JsonDocument doc = JsonDocument.Parse(trimmed);
        if (doc.RootElement.ValueKind != JsonValueKind.Object)
        {
            return result;
        }

        foreach (JsonProperty bucketProp in doc.RootElement.EnumerateObject())
        {
            ExtractEntriesFromBucketElement(bucketProp.Value, "Campaign", "Normal", "ISLAND_01", result);
        }

        return result;
    }

    private static void ExtractEntriesFromBucketElement(
        JsonElement bucketElement,
        string fallbackMode,
        string fallbackDifficulty,
        string fallbackMapId,
        List<HighScoreEntry> target)
    {
        if (bucketElement.ValueKind == JsonValueKind.Object)
        {
            foreach (JsonProperty entryProp in bucketElement.EnumerateObject())
            {
                if (TryDeserializeEntryElement(entryProp.Value, fallbackMode, fallbackDifficulty, fallbackMapId, out HighScoreEntry? entry))
                {
                    target.Add(entry!);
                }
            }
        }
        else if (bucketElement.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in bucketElement.EnumerateArray())
            {
                if (TryDeserializeEntryElement(item, fallbackMode, fallbackDifficulty, fallbackMapId, out HighScoreEntry? entry))
                {
                    target.Add(entry!);
                }
            }
        }
    }

    private static bool TryDeserializeEntryElement(
        JsonElement element,
        string fallbackMode,
        string fallbackDifficulty,
        string fallbackMapId,
        out HighScoreEntry? entry)
    {
        entry = null;
        if (element.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        try
        {
            FirebaseScorePayload? dto = element.Deserialize<FirebaseScorePayload>(JSON_OPTIONS);
            if (dto is null || string.IsNullOrWhiteSpace(dto.PlayerName) || dto.Score < 0)
            {
                return false;
            }

            string islandId = string.IsNullOrWhiteSpace(dto.IslandId) ? fallbackMapId : dto.IslandId.Trim();
            string mode = string.IsNullOrWhiteSpace(dto.Mode) ? fallbackMode : dto.Mode.Trim();
            string difficulty = string.IsNullOrWhiteSpace(dto.Difficulty) ? fallbackDifficulty : dto.Difficulty.Trim();
            double playTime = double.IsNaN(dto.PlayTimeSeconds) || double.IsInfinity(dto.PlayTimeSeconds) || dto.PlayTimeSeconds < 0.0
                ? 0.0
                : dto.PlayTimeSeconds;

            DateTime achievedUtc = DateTime.UnixEpoch;
            if (!string.IsNullOrWhiteSpace(dto.AchievedAtUtc) &&
                DateTime.TryParse(
                    dto.AchievedAtUtc,
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal,
                    out DateTime parsedDate) &&
                parsedDate != default)
            {
                achievedUtc = parsedDate.ToUniversalTime();
            }

            entry = NormalizeEntry(new HighScoreEntry(
                dto.PlayerName,
                dto.Score,
                islandId,
                difficulty,
                achievedUtc,
                mode,
                playTime));
            return true;
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private async Task<List<PendingScoreRecord>> GetPendingRecordsForBucketAsync(string bucketKey, CancellationToken cancellationToken)
    {
        await _queueLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            List<PendingScoreRecord> queue = LoadPendingQueueSafe();
            var matched = new List<PendingScoreRecord>();
            for (int i = 0; i < queue.Count; i++)
            {
                if (string.Equals(queue[i].BucketKey, bucketKey, StringComparison.OrdinalIgnoreCase))
                {
                    matched.Add(queue[i]);
                }
            }

            return matched;
        }
        finally
        {
            _queueLock.Release();
        }
    }

    private async Task<List<PendingScoreRecord>> GetAllPendingRecordsAsync(CancellationToken cancellationToken)
    {
        await _queueLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return LoadPendingQueueSafe();
        }
        finally
        {
            _queueLock.Release();
        }
    }

    private List<PendingScoreRecord> LoadPendingQueueSafe()
    {
        if (!File.Exists(_pendingQueueFilePath))
        {
            return new List<PendingScoreRecord>();
        }

        try
        {
            string json = File.ReadAllText(_pendingQueueFilePath);
            if (string.IsNullOrWhiteSpace(json))
            {
                return new List<PendingScoreRecord>();
            }

            List<PendingScoreRecord>? raw = JsonSerializer.Deserialize<List<PendingScoreRecord>>(json, JSON_OPTIONS);
            if (raw is null || raw.Count == 0)
            {
                return new List<PendingScoreRecord>();
            }

            var valid = new List<PendingScoreRecord>(raw.Count);
            for (int i = 0; i < raw.Count; i++)
            {
                PendingScoreRecord rec = raw[i];
                if (rec is null ||
                    string.IsNullOrWhiteSpace(rec.EntryId) ||
                    string.IsNullOrWhiteSpace(rec.BucketKey) ||
                    string.IsNullOrWhiteSpace(rec.PlayerName) ||
                    rec.Score < 0)
                {
                    continue;
                }

                valid.Add(rec);
            }

            return valid;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            Debug.WriteLine($"Ignoring corrupted pending leaderboard queue '{_pendingQueueFilePath}': {ex.Message}");
            return new List<PendingScoreRecord>();
        }
    }

    private void WritePendingQueueAtomically(IReadOnlyList<PendingScoreRecord> items)
    {
        try
        {
            if (items.Count == 0)
            {
                if (File.Exists(_pendingQueueFilePath))
                {
                    File.Delete(_pendingQueueFilePath);
                }

                return;
            }

            string? dir = Path.GetDirectoryName(_pendingQueueFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
            {
                Directory.CreateDirectory(dir);
            }

            string tempPath = $"{_pendingQueueFilePath}.tmp";
            string json = JsonSerializer.Serialize(items, JSON_OPTIONS);
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, _pendingQueueFilePath, overwrite: true);
        }
        catch (IOException ex)
        {
            Debug.WriteLine($"Failed to persist pending leaderboard queue '{_pendingQueueFilePath}': {ex.Message}");
        }
    }

    private void SetSyncState(LeaderboardSyncStatus status, string message)
    {
        lock (_stateLock)
        {
            _lastSyncStatus = status;
            _lastSyncMessage = message;
        }
    }

    private void SetPendingCount(int count)
    {
        lock (_stateLock)
        {
            _pendingUploadCount = Math.Max(0, count);
        }
    }

    private static IReadOnlyList<HighScoreEntry> DeduplicateSortAndTrimTop10(List<HighScoreEntry> entries)
    {
        if (entries.Count == 0)
        {
            return Array.Empty<HighScoreEntry>();
        }

        var unique = new List<HighScoreEntry>(entries.Count);
        for (int i = 0; i < entries.Count; i++)
        {
            HighScoreEntry candidate = NormalizeEntry(entries[i]);
            bool duplicate = false;
            for (int j = 0; j < unique.Count; j++)
            {
                if (AreEquivalentEntries(unique[j], candidate))
                {
                    duplicate = true;
                    break;
                }
            }

            if (!duplicate)
            {
                unique.Add(candidate);
            }
        }

        unique.Sort(CompareEntries);
        if (unique.Count > MAX_LEADERBOARD_ENTRIES)
        {
            unique.RemoveRange(MAX_LEADERBOARD_ENTRIES, unique.Count - MAX_LEADERBOARD_ENTRIES);
        }

        return unique.AsReadOnly();
    }

    private static bool AreEquivalentEntries(HighScoreEntry a, HighScoreEntry b)
    {
        return a.Score == b.Score &&
               string.Equals(a.PlayerName, b.PlayerName, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(a.Mode, b.Mode, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(a.Difficulty, b.Difficulty, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(
                   JsonHighScoreRepository.NormalizeMapKey(a.Mode, a.IslandId),
                   JsonHighScoreRepository.NormalizeMapKey(b.Mode, b.IslandId),
                   StringComparison.OrdinalIgnoreCase) &&
               Math.Abs((a.AchievedAtUtc - b.AchievedAtUtc).TotalSeconds) <= 1.0;
    }

    private static int CompareEntries(HighScoreEntry a, HighScoreEntry b)
    {
        int scoreCmp = b.Score.CompareTo(a.Score);
        if (scoreCmp != 0)
        {
            return scoreCmp;
        }

        return a.AchievedAtUtc.CompareTo(b.AchievedAtUtc);
    }

    private static HighScoreEntry NormalizeEntry(HighScoreEntry entry)
    {
        string trimmedIsland = entry.IslandId.Trim();
        if (trimmedIsland.Length > MAX_ISLAND_ID_LENGTH)
        {
            trimmedIsland = trimmedIsland[..MAX_ISLAND_ID_LENGTH];
        }

        string canonicalMode = string.Equals(entry.Mode?.Trim(), "Endless", StringComparison.OrdinalIgnoreCase) ||
                               (string.IsNullOrWhiteSpace(entry.Mode) && trimmedIsland.StartsWith("ENDLESS_", StringComparison.OrdinalIgnoreCase))
            ? "Endless"
            : "Campaign";

        string canonicalDifficulty = (entry.Difficulty?.Trim().ToUpperInvariant()) switch
        {
            "TUTORIAL" => "Tutorial",
            "EASY" => "Easy",
            "HARD" => "Hard",
            _ => "Normal"
        };

        string playerName = SanitizePlayerName(entry.PlayerName);
        double playTime = double.IsNaN(entry.PlayTimeSeconds) || double.IsInfinity(entry.PlayTimeSeconds) || entry.PlayTimeSeconds < 0.0
            ? 0.0
            : entry.PlayTimeSeconds;
        DateTime achievedUtc = entry.AchievedAtUtc == default ? DateTime.UtcNow : entry.AchievedAtUtc.ToUniversalTime();

        return new HighScoreEntry(
            playerName,
            entry.Score,
            trimmedIsland,
            canonicalDifficulty,
            achievedUtc,
            canonicalMode,
            playTime);
    }

    private static string SanitizePlayerName(string name)
    {
        string trimmed = string.IsNullOrWhiteSpace(name) ? string.Empty : name.Trim();
        if (trimmed.Length == 0)
        {
            return "Survivor";
        }

        var sb = new StringBuilder(Math.Min(MAX_PLAYER_NAME_LENGTH, trimmed.Length));
        for (int i = 0; i < trimmed.Length && sb.Length < MAX_PLAYER_NAME_LENGTH; i++)
        {
            char c = trimmed[i];
            if (!char.IsControl(c))
            {
                sb.Append(c);
            }
        }

        string cleaned = sb.ToString().Trim();
        return cleaned.Length == 0 ? "Survivor" : cleaned;
    }

    private static string BuildEntryId(HighScoreEntry entry)
    {
        string timestamp = entry.AchievedAtUtc.ToUniversalTime().ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture);
        string uniqueSuffix = Guid.NewGuid().ToString("N")[..14];
        return $"{timestamp}_{uniqueSuffix}";
    }

    private static void ValidateEntry(HighScoreEntry entry)
    {
        if (string.IsNullOrWhiteSpace(entry.PlayerName))
        {
            throw new ArgumentException("High score PlayerName cannot be empty.", nameof(entry));
        }

        if (entry.Score < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(entry), "High score cannot be negative.");
        }

        if (string.IsNullOrWhiteSpace(entry.IslandId))
        {
            throw new ArgumentException("High score IslandId cannot be empty.", nameof(entry));
        }
    }

    private static string ResolvePendingQueuePath(string? overridePath, IHighScoreRepository localCache)
    {
        if (!string.IsNullOrWhiteSpace(overridePath))
        {
            return overridePath;
        }

        if (localCache is JsonHighScoreRepository jsonRepo)
        {
            string? dir = Path.GetDirectoryName(jsonRepo.FilePath);
            string resolvedDir = string.IsNullOrWhiteSpace(dir) ? AppContext.BaseDirectory : dir;
            return Path.Combine(resolvedDir, DEFAULT_PENDING_FILE_NAME);
        }

        return Path.Combine(AppContext.BaseDirectory, "Saves", DEFAULT_PENDING_FILE_NAME);
    }

    private static string DescribeFailure(Exception ex)
    {
        return ex switch
        {
            TaskCanceledException => "timeout",
            HttpRequestException httpEx => string.IsNullOrWhiteSpace(httpEx.Message) ? "network error" : httpEx.Message,
            JsonException => "invalid server JSON",
            _ => ex.Message
        };
    }

    private sealed class FirebaseScorePayload
    {
        public string EntryId { get; set; } = string.Empty;
        public string PlayerName { get; set; } = string.Empty;
        public int Score { get; set; }
        public string IslandId { get; set; } = string.Empty;
        public string Difficulty { get; set; } = "Normal";
        public string Mode { get; set; } = "Campaign";
        public double PlayTimeSeconds { get; set; }
        public string AchievedAtUtc { get; set; } = string.Empty;
    }

    private sealed class PendingScoreRecord
    {
        public string EntryId { get; set; } = string.Empty;
        public string BucketKey { get; set; } = string.Empty;
        public string PlayerName { get; set; } = string.Empty;
        public int Score { get; set; }
        public string IslandId { get; set; } = string.Empty;
        public string Difficulty { get; set; } = "Normal";
        public string Mode { get; set; } = "Campaign";
        public double PlayTimeSeconds { get; set; }
        public DateTime AchievedAtUtc { get; set; }

        public static PendingScoreRecord FromEntry(string entryId, string bucketKey, HighScoreEntry entry)
        {
            return new PendingScoreRecord
            {
                EntryId = entryId,
                BucketKey = bucketKey,
                PlayerName = entry.PlayerName,
                Score = entry.Score,
                IslandId = entry.IslandId,
                Difficulty = entry.Difficulty,
                Mode = entry.Mode,
                PlayTimeSeconds = entry.PlayTimeSeconds,
                AchievedAtUtc = entry.AchievedAtUtc.ToUniversalTime()
            };
        }

        public HighScoreEntry ToHighScoreEntry()
        {
            return new HighScoreEntry(
                PlayerName,
                Score,
                IslandId,
                Difficulty,
                AchievedAtUtc == default ? DateTime.UnixEpoch : AchievedAtUtc.ToUniversalTime(),
                Mode,
                PlayTimeSeconds);
        }
    }
}
