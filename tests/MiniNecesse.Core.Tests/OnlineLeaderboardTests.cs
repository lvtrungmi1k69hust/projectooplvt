using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MiniNecesse.Core.Enums;
using MiniNecesse.Core.Rules;
using MiniNecesse.Data;

namespace MiniNecesse.Core.Tests;

public sealed class OnlineLeaderboardTests
{
    [Fact]
    public async Task SharedOnlineLeaderboard_TwoSeparateMachines_SeeUnifiedSortedTop10()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            var fakeFirebase = new FakeFirebaseHttpMessageHandler("leaderboards/v1");
            var config = new LeaderboardConfig(firebaseDatabaseUrl: "https://demo-shared.firebasedatabase.app");

            string machineAPath = Path.Combine(tempRoot, "machineA", "highscore.json");
            string machineBPath = Path.Combine(tempRoot, "machineB", "highscore.json");

            using var repoA = new FirebaseHighScoreRepository(
                new JsonHighScoreRepository(machineAPath),
                config,
                httpMessageHandler: fakeFirebase);
            using var repoB = new FirebaseHighScoreRepository(
                new JsonHighScoreRepository(machineBPath),
                config,
                httpMessageHandler: fakeFirebase);

            var t0 = new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc);
            await repoA.RecordScoreAsync(new HighScoreEntry("Alice", 2500, "ISLAND_01", "Normal", t0.AddSeconds(10), "Campaign", 120));
            await repoA.RecordScoreAsync(new HighScoreEntry("Charlie", 1200, "ISLAND_01", "Normal", t0.AddSeconds(20), "Campaign", 95));

            await repoB.RecordScoreAsync(new HighScoreEntry("Bob", 3100, "ISLAND_01", "Normal", t0.AddSeconds(30), "Campaign", 140));
            await repoB.RecordScoreAsync(new HighScoreEntry("Dana", 2500, "ISLAND_01", "Normal", t0.AddSeconds(5), "Campaign", 110));

            LeaderboardFetchResult fetchA = await repoA.LoadTopScoresAsync(GameMode.Campaign, Difficulty.Normal, "ISLAND_01");
            LeaderboardFetchResult fetchB = await repoB.LoadTopScoresAsync(GameMode.Campaign, Difficulty.Normal, "ISLAND_01");

            Assert.Equal(LeaderboardSyncStatus.OnlineSynced, fetchA.Status);
            Assert.Equal(LeaderboardSyncStatus.OnlineSynced, fetchB.Status);
            Assert.Equal(4, fetchA.Entries.Count);
            Assert.Equal(4, fetchB.Entries.Count);

            // Ordered by Score descending, then AchievedAtUtc ascending (Dana before Alice on 2500 tie)
            string[] expectedOrder = { "Bob", "Dana", "Alice", "Charlie" };
            Assert.Equal(expectedOrder, fetchA.Entries.Select(e => e.PlayerName).ToArray());
            Assert.Equal(expectedOrder, fetchB.Entries.Select(e => e.PlayerName).ToArray());

            // Local cache on Machine B should now include Machine A's shared entries for offline viewing
            var localCacheB = new JsonHighScoreRepository(machineBPath);
            IReadOnlyList<HighScoreEntry> cachedOnB = localCacheB.LoadTopScores(GameMode.Campaign, Difficulty.Normal, "ISLAND_01");
            Assert.Equal(expectedOrder, cachedOnB.Select(e => e.PlayerName).ToArray());
        }
        finally
        {
            CleanupDirectory(tempRoot);
        }
    }

    [Fact]
    public async Task SharedOnlineLeaderboard_IsolatesAll40BucketsAndTrimsTop10PerBucket()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            var fakeFirebase = new FakeFirebaseHttpMessageHandler("leaderboards/v1");
            var config = new LeaderboardConfig(firebaseDatabaseUrl: "https://demo-shared.firebasedatabase.app");

            using var repoA = new FirebaseHighScoreRepository(
                new JsonHighScoreRepository(Path.Combine(tempRoot, "a", "hs.json")),
                config,
                httpMessageHandler: fakeFirebase);
            using var repoB = new FirebaseHighScoreRepository(
                new JsonHighScoreRepository(Path.Combine(tempRoot, "b", "hs.json")),
                config,
                httpMessageHandler: fakeFirebase);

            Difficulty[] difficulties = { Difficulty.Tutorial, Difficulty.Easy, Difficulty.Normal, Difficulty.Hard };
            string[] campaignMaps = { "ISLAND_01", "ISLAND_02", "ISLAND_03", "ISLAND_04", "ISLAND_05" };
            string[] endlessMaps = { "ENDLESS_FOREST", "ENDLESS_DESERT", "ENDLESS_SWAMP", "ENDLESS_TUNDRA", "ENDLESS_VOLCANO" };

            int seq = 0;
            foreach (Difficulty diff in difficulties)
            {
                foreach (string map in campaignMaps)
                {
                    seq++;
                    await repoA.RecordScoreAsync(new HighScoreEntry($"C_{diff}_{map}", 1000 + seq, map, diff.ToString(), DateTime.UtcNow, "Campaign", 60));
                }

                foreach (string map in endlessMaps)
                {
                    seq++;
                    await repoA.RecordScoreAsync(new HighScoreEntry($"E_{diff}_{map}", 2000 + seq, map, diff.ToString(), DateTime.UtcNow, "Endless", 90));
                }
            }

            Assert.Equal(40, seq);

            // Add 12 higher entries from Machine B into Endless / Hard / ENDLESS_VOLCANO
            for (int i = 1; i <= 12; i++)
            {
                await repoB.RecordScoreAsync(new HighScoreEntry(
                    $"Volcano_{i:D2}",
                    5000 + (i * 10),
                    "ENDLESS_VOLCANO",
                    "Hard",
                    DateTime.UtcNow.AddSeconds(i),
                    "Endless",
                    180));
            }

            foreach (Difficulty diff in difficulties)
            {
                foreach (string map in campaignMaps)
                {
                    LeaderboardFetchResult res = await repoB.LoadTopScoresAsync(GameMode.Campaign, diff, map);
                    HighScoreEntry single = Assert.Single(res.Entries);
                    Assert.Equal($"C_{diff}_{map}", single.PlayerName);
                }

                foreach (string map in endlessMaps)
                {
                    LeaderboardFetchResult res = await repoB.LoadTopScoresAsync(GameMode.Endless, diff, map);
                    if (diff == Difficulty.Hard && map == "ENDLESS_VOLCANO")
                    {
                        Assert.Equal(10, res.Entries.Count);
                        Assert.Equal("Volcano_12", res.Entries[0].PlayerName);
                        Assert.Equal("Volcano_03", res.Entries[9].PlayerName);
                    }
                    else
                    {
                        HighScoreEntry single = Assert.Single(res.Entries);
                        Assert.Equal($"E_{diff}_{map}", single.PlayerName);
                    }
                }
            }
        }
        finally
        {
            CleanupDirectory(tempRoot);
        }
    }

    [Fact]
    public async Task OfflineFallback_QueuesScoresLocallyAndAutoSyncsWithoutDuplicatesOnReconnect()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            var fakeFirebase = new FakeFirebaseHttpMessageHandler("leaderboards/v1") { IsOffline = true };
            var config = new LeaderboardConfig(firebaseDatabaseUrl: "https://demo-shared.firebasedatabase.app");

            string machineAJson = Path.Combine(tempRoot, "machineA", "highscore.json");
            string machineAPending = Path.Combine(tempRoot, "machineA", "highscore_pending.json");
            string machineBJson = Path.Combine(tempRoot, "machineB", "highscore.json");

            // 1. Offline on Machine A: score saves locally and enters persistent pending queue
            using (var repoA1 = new FirebaseHighScoreRepository(
                new JsonHighScoreRepository(machineAJson),
                config,
                machineAPending,
                fakeFirebase))
            {
                LeaderboardSubmitResult submit = await repoA1.RecordScoreAsync(
                    new HighScoreEntry("OfflineHero", 4400, "ISLAND_02", "Normal", DateTime.UtcNow, "Campaign", 155));

                Assert.False(submit.SyncedOnline);
                Assert.True(submit.SavedLocally);
                Assert.Equal(1, submit.PendingUploadCount);

                LeaderboardFetchResult offlineRead = await repoA1.LoadTopScoresAsync(GameMode.Campaign, Difficulty.Normal, "ISLAND_02");
                Assert.Equal(LeaderboardSyncStatus.OfflineFallback, offlineRead.Status);
                HighScoreEntry fallbackEntry = Assert.Single(offlineRead.Entries);
                Assert.Equal("OfflineHero", fallbackEntry.PlayerName);
            }

            // 2. Restart Machine A repo while server is back online -> auto-syncs pending queue
            fakeFirebase.IsOffline = false;
            using var repoA2 = new FirebaseHighScoreRepository(
                new JsonHighScoreRepository(machineAJson),
                config,
                machineAPending,
                fakeFirebase);
            Assert.Equal(1, repoA2.PendingUploadCount);

            LeaderboardFetchResult syncedA = await repoA2.LoadTopScoresAsync(GameMode.Campaign, Difficulty.Normal, "ISLAND_02");
            Assert.Equal(LeaderboardSyncStatus.OnlineSynced, syncedA.Status);
            Assert.Equal(0, syncedA.PendingUploadCount);
            Assert.Equal(0, repoA2.PendingUploadCount);
            Assert.Single(syncedA.Entries);

            // Machine B now sees OfflineHero too
            using var repoB = new FirebaseHighScoreRepository(
                new JsonHighScoreRepository(machineBJson),
                config,
                httpMessageHandler: fakeFirebase);
            LeaderboardFetchResult readB = await repoB.LoadTopScoresAsync(GameMode.Campaign, Difficulty.Normal, "ISLAND_02");
            Assert.Equal("OfflineHero", Assert.Single(readB.Entries).PlayerName);

            // 3. Simulate timeout after server actually wrote data, so retry hits 401 "!data.exists()":
            // repository verifies via GET and clears queue with zero duplicates.
            fakeFirebase.FailNextPutResponseAfterWrite = true;
            LeaderboardSubmitResult droppedAckSubmit = await repoA2.RecordScoreAsync(
                new HighScoreEntry("TimedOutWinner", 6100, "ISLAND_02", "Normal", DateTime.UtcNow.AddSeconds(5), "Campaign", 180));
            Assert.False(droppedAckSubmit.SyncedOnline);
            Assert.Equal(1, repoA2.PendingUploadCount);

            int syncedOnRetry = await repoA2.SyncPendingScoresAsync();
            Assert.Equal(1, syncedOnRetry);
            Assert.Equal(0, repoA2.PendingUploadCount);

            LeaderboardFetchResult finalRead = await repoB.LoadTopScoresAsync(GameMode.Campaign, Difficulty.Normal, "ISLAND_02");
            Assert.Equal(2, finalRead.Entries.Count);
            Assert.Equal(new[] { "TimedOutWinner", "OfflineHero" }, finalRead.Entries.Select(e => e.PlayerName).ToArray());
        }
        finally
        {
            CleanupDirectory(tempRoot);
        }
    }

    [Fact]
    public async Task LocalOnlyAndEmptyNullBucket_HandleGracefullyWithoutCrashing()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            var fakeFirebase = new FakeFirebaseHttpMessageHandler("leaderboards/v1");
            var localConfig = new LeaderboardConfig(firebaseDatabaseUrl: "");

            using var localOnlyRepo = new FirebaseHighScoreRepository(
                new JsonHighScoreRepository(Path.Combine(tempRoot, "local", "highscore.json")),
                localConfig,
                httpMessageHandler: fakeFirebase);

            Assert.False(localOnlyRepo.IsOnlineConfigured);
            LeaderboardSubmitResult localSubmit = await localOnlyRepo.RecordScoreAsync(
                new HighScoreEntry("SoloPlayer", 900, "ISLAND_01", "Normal", DateTime.UtcNow, "Campaign", 75));
            Assert.False(localSubmit.SyncedOnline);
            Assert.True(localSubmit.SavedLocally);
            Assert.Equal(0, localSubmit.PendingUploadCount);

            LeaderboardFetchResult localFetch = await localOnlyRepo.LoadTopScoresAsync(GameMode.Campaign, Difficulty.Normal, "ISLAND_01");
            Assert.Equal(LeaderboardSyncStatus.LocalOnly, localFetch.Status);
            Assert.Equal("SoloPlayer", Assert.Single(localFetch.Entries).PlayerName);
            Assert.Equal(0, fakeFirebase.RequestCount);

            // Configured online repo fetching an empty bucket ("null" from Firebase) returns empty OnlineSynced
            var onlineConfig = new LeaderboardConfig(firebaseDatabaseUrl: "https://demo-shared.firebasedatabase.app");
            using var repoA = new FirebaseHighScoreRepository(
                new JsonHighScoreRepository(Path.Combine(tempRoot, "onlineA", "highscore.json")),
                onlineConfig,
                httpMessageHandler: fakeFirebase);
            using var repoB = new FirebaseHighScoreRepository(
                new JsonHighScoreRepository(Path.Combine(tempRoot, "onlineB", "highscore.json")),
                onlineConfig,
                httpMessageHandler: fakeFirebase);

            LeaderboardFetchResult emptyRes = await repoA.LoadTopScoresAsync(GameMode.Endless, Difficulty.Easy, "ENDLESS_SWAMP");
            Assert.Equal(LeaderboardSyncStatus.OnlineSynced, emptyRes.Status);
            Assert.Empty(emptyRes.Entries);

            // Clear() wipes only local cache, NOT shared remote leaderboard entries
            await repoA.RecordScoreAsync(new HighScoreEntry("GlobalChamp", 7777, "ISLAND_04", "Hard", DateTime.UtcNow, "Campaign", 210));
            repoA.Clear();
            LeaderboardFetchResult afterClearB = await repoB.LoadTopScoresAsync(GameMode.Campaign, Difficulty.Hard, "ISLAND_04");
            Assert.Equal("GlobalChamp", Assert.Single(afterClearB.Entries).PlayerName);
        }
        finally
        {
            CleanupDirectory(tempRoot);
        }
    }

    [Fact]
    public async Task TestConnectionAndRuntimeEndpointUpdate_ReportDiagnosticsAndSwitchModes()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            var fakeFirebase = new FakeFirebaseHttpMessageHandler("leaderboards/v1");
            using var repo = new FirebaseHighScoreRepository(
                new JsonHighScoreRepository(Path.Combine(tempRoot, "hs.json")),
                new LeaderboardConfig(firebaseDatabaseUrl: ""),
                httpMessageHandler: fakeFirebase);

            // Invalid URLs & server error statuses
            Assert.False((await repo.TestConnectionAsync("not a valid url")).IsConnected);
            Assert.False((await repo.TestConnectionAsync("http://example.com")).IsConnected);

            fakeFirebase.ForcedProbeStatusCode = HttpStatusCode.Unauthorized;
            LeaderboardConnectionTestResult denied = await repo.TestConnectionAsync("https://demo-shared.firebasedatabase.app/");
            Assert.False(denied.IsConnected);
            Assert.Contains("401", denied.Message);

            fakeFirebase.ForcedProbeStatusCode = HttpStatusCode.NotFound;
            LeaderboardConnectionTestResult notFound = await repo.TestConnectionAsync("https://demo-shared.firebasedatabase.app");
            Assert.False(notFound.IsConnected);
            Assert.Contains("404", notFound.Message);

            fakeFirebase.ForcedProbeStatusCode = null;
            fakeFirebase.IsOffline = true;
            Assert.False((await repo.TestConnectionAsync("https://demo-shared.firebasedatabase.app")).IsConnected);

            fakeFirebase.IsOffline = false;
            LeaderboardConnectionTestResult ok = await repo.TestConnectionAsync("https://demo-shared.firebasedatabase.app/.json");
            Assert.True(ok.IsConnected);

            // Switch from LocalOnly -> Online at runtime
            Assert.False(repo.IsOnlineConfigured);
            repo.UpdateEndpointUrl("https://demo-shared.firebasedatabase.app/.json/");
            Assert.True(repo.IsOnlineConfigured);
            Assert.Equal("https://demo-shared.firebasedatabase.app", repo.ActiveEndpointUrl);

            await repo.RecordScoreAsync(new HighScoreEntry("RuntimeUser", 1500, "ISLAND_01", "Normal", DateTime.UtcNow, "Campaign", 65));
            LeaderboardFetchResult liveFetch = await repo.LoadTopScoresAsync(GameMode.Campaign, Difficulty.Normal, "ISLAND_01");
            Assert.Equal(LeaderboardSyncStatus.OnlineSynced, liveFetch.Status);
            Assert.Equal("RuntimeUser", Assert.Single(liveFetch.Entries).PlayerName);

            // Revert to empty bundled fallback -> LocalOnly
            repo.UpdateEndpointUrl("");
            Assert.False(repo.IsOnlineConfigured);
            Assert.Equal(LeaderboardSyncStatus.LocalOnly, repo.LastSyncStatus);
        }
        finally
        {
            CleanupDirectory(tempRoot);
        }
    }

    [Fact]
    public void LeaderboardConfig_ResolvesPriorityAndNormalizesUrls()
    {
        string tempRoot = CreateTempDirectory();
        string? originalEnv = Environment.GetEnvironmentVariable(LeaderboardConfig.ENVIRONMENT_URL_VARIABLE);
        try
        {
            // URL normalization checks
            Assert.True(LeaderboardConfig.TryNormalizeFirebaseUrl("  https://abc-rtdb.firebasedatabase.app/.json/ ", out string normHttps, out _));
            Assert.Equal("https://abc-rtdb.firebasedatabase.app", normHttps);

            Assert.True(LeaderboardConfig.TryNormalizeFirebaseUrl("http://localhost:9000/", out string normLocal, out _));
            Assert.Equal("http://localhost:9000", normLocal);

            Assert.False(LeaderboardConfig.TryNormalizeFirebaseUrl("http://public-site.com", out _, out _));
            Assert.False(LeaderboardConfig.TryNormalizeFirebaseUrl("https://abc-rtdb.firebaseio.com?auth=bad", out _, out _));
            Assert.False(LeaderboardConfig.TryNormalizeFirebaseUrl("invalid", out _, out _));

            // Disk leaderboard.json resolution
            string assetsDir = Path.Combine(tempRoot, "DataAssets");
            Directory.CreateDirectory(assetsDir);
            File.WriteAllText(Path.Combine(assetsDir, "leaderboard.json"), """
            {
              "provider": "FirebaseRealtimeDatabase",
              "firebaseDatabaseUrl": "https://disk-default.firebasedatabase.app/",
              "rootPath": "/custom/scores/",
              "timeoutSeconds": 10
            }
            """);

            Environment.SetEnvironmentVariable(LeaderboardConfig.ENVIRONMENT_URL_VARIABLE, null);

            LeaderboardConfig diskCfg = LeaderboardConfig.Load(assetsDir);
            Assert.Equal("https://disk-default.firebasedatabase.app", diskCfg.FirebaseDatabaseUrl);
            Assert.Equal("https://disk-default.firebasedatabase.app", diskCfg.BundledFirebaseDatabaseUrl);
            Assert.Equal("custom/scores", diskCfg.RootPath);
            Assert.Equal(10, diskCfg.TimeoutSeconds);

            // User override beats disk
            LeaderboardConfig overrideCfg = LeaderboardConfig.Load(assetsDir, "https://user-override.firebaseio.com/.json");
            Assert.Equal("https://user-override.firebaseio.com", overrideCfg.FirebaseDatabaseUrl);
            Assert.Equal("https://disk-default.firebasedatabase.app", overrideCfg.BundledFirebaseDatabaseUrl);

            // Env var beats user override & disk
            Environment.SetEnvironmentVariable(LeaderboardConfig.ENVIRONMENT_URL_VARIABLE, "https://env-override.firebasedatabase.app/");
            LeaderboardConfig envCfg = LeaderboardConfig.Load(assetsDir, "https://user-override.firebaseio.com");
            Assert.Equal("https://env-override.firebasedatabase.app", envCfg.FirebaseDatabaseUrl);

            // Corrupt disk JSON does not throw
            Environment.SetEnvironmentVariable(LeaderboardConfig.ENVIRONMENT_URL_VARIABLE, null);
            File.WriteAllText(Path.Combine(assetsDir, "leaderboard.json"), "{ CORRUPT JSON");
            LeaderboardConfig corruptCfg = LeaderboardConfig.Load(assetsDir);
            Assert.Equal(LeaderboardConfig.DEFAULT_ROOT_PATH, corruptCfg.RootPath);
        }
        finally
        {
            Environment.SetEnvironmentVariable(LeaderboardConfig.ENVIRONMENT_URL_VARIABLE, originalEnv);
            CleanupDirectory(tempRoot);
        }
    }

    [Fact]
    public void JsonHighScoreRepository_ReplaceBucketCache_OnlyUpdatesTargetBucket()
    {
        string tempRoot = CreateTempDirectory();
        try
        {
            var repo = new JsonHighScoreRepository(Path.Combine(tempRoot, "highscore.json"));
            repo.RecordScore(new HighScoreEntry("OldIsland1", 500, "ISLAND_01", "Normal", DateTime.UtcNow, "Campaign", 40));
            repo.RecordScore(new HighScoreEntry("TundraSurvivor", 3200, "ENDLESS_TUNDRA", "Hard", DateTime.UtcNow, "Endless", 190));

            repo.ReplaceBucketCache(
                GameMode.Campaign,
                Difficulty.Normal,
                "ISLAND_01",
                new[]
                {
                    new HighScoreEntry("GlobalP1", 9000, "ISLAND_01", "Normal", DateTime.UtcNow, "Campaign", 120),
                    new HighScoreEntry("GlobalP2", 7000, "ISLAND_01", "Normal", DateTime.UtcNow.AddSeconds(2), "Campaign", 130)
                });

            IReadOnlyList<HighScoreEntry> updatedTarget = repo.LoadTopScores(GameMode.Campaign, Difficulty.Normal, "ISLAND_01");
            IReadOnlyList<HighScoreEntry> untouchedOther = repo.LoadTopScores(GameMode.Endless, Difficulty.Hard, "ENDLESS_TUNDRA");

            Assert.Equal(new[] { "GlobalP1", "GlobalP2" }, updatedTarget.Select(e => e.PlayerName).ToArray());
            Assert.Equal("TundraSurvivor", Assert.Single(untouchedOther).PlayerName);
        }
        finally
        {
            CleanupDirectory(tempRoot);
        }
    }

    private static string CreateTempDirectory()
    {
        string dir = Path.Combine(Path.GetTempPath(), $"mininecesse_online_lb_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void CleanupDirectory(string dir)
    {
        if (Directory.Exists(dir))
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    /// <summary>
    /// Deterministic in-memory mock of Firebase Realtime Database REST API supporting
    /// append-only <c>!data.exists()</c> PUT rules, shallow probe, bucket GET, and offline simulation.
    /// </summary>
    private sealed class FakeFirebaseHttpMessageHandler : HttpMessageHandler
    {
        private readonly string _rootPath;
        private readonly object _sync = new();
        private readonly Dictionary<string, Dictionary<string, JsonElement>> _buckets = new(StringComparer.OrdinalIgnoreCase);

        public bool IsOffline { get; set; }
        public bool FailNextPutResponseAfterWrite { get; set; }
        public HttpStatusCode? ForcedProbeStatusCode { get; set; }
        public int RequestCount { get; private set; }

        public FakeFirebaseHttpMessageHandler(string rootPath)
        {
            _rootPath = LeaderboardConfig.NormalizeRootPath(rootPath);
        }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            lock (_sync)
            {
                RequestCount++;
            }

            if (IsOffline)
            {
                throw new HttpRequestException("Simulated network outage.");
            }

            Uri uri = request.RequestUri ?? throw new InvalidOperationException("Missing request URI.");
            string path = uri.AbsolutePath.Trim('/');
            bool isShallow = uri.Query.Contains("shallow=true", StringComparison.OrdinalIgnoreCase);

            // 1. Root GET (all buckets or shallow probe)
            if (string.Equals(path, $"{_rootPath}.json", StringComparison.OrdinalIgnoreCase))
            {
                if (ForcedProbeStatusCode.HasValue && isShallow)
                {
                    return new HttpResponseMessage(ForcedProbeStatusCode.Value)
                    {
                        Content = new StringContent("{\"error\":\"Forced status\"}", Encoding.UTF8, "application/json")
                    };
                }

                lock (_sync)
                {
                    if (_buckets.Count == 0)
                    {
                        return JsonResponse("null");
                    }

                    if (isShallow)
                    {
                        var shallowMap = _buckets.Keys.ToDictionary(k => k, _ => true);
                        return JsonResponse(JsonSerializer.Serialize(shallowMap));
                    }

                    return JsonResponse(JsonSerializer.Serialize(_buckets));
                }
            }

            string prefix = _rootPath + "/";
            if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || !path.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            string relative = path[prefix.Length..^5]; // strip root prefix and ".json"
            string[] segments = relative.Split('/', StringSplitOptions.RemoveEmptyEntries);

            // 2. Bucket GET: {rootPath}/{bucketKey}.json
            if (segments.Length == 1 && request.Method == HttpMethod.Get)
            {
                string bucketKey = segments[0];
                lock (_sync)
                {
                    if (!_buckets.TryGetValue(bucketKey, out Dictionary<string, JsonElement>? bucket) || bucket.Count == 0)
                    {
                        return JsonResponse("null");
                    }

                    return JsonResponse(JsonSerializer.Serialize(bucket));
                }
            }

            // 3. Entry GET/PUT: {rootPath}/{bucketKey}/{entryId}.json
            if (segments.Length == 2)
            {
                string bucketKey = segments[0];
                string entryId = segments[1];

                if (request.Method == HttpMethod.Get)
                {
                    lock (_sync)
                    {
                        if (_buckets.TryGetValue(bucketKey, out Dictionary<string, JsonElement>? bucket) &&
                            bucket.TryGetValue(entryId, out JsonElement existing))
                        {
                            return JsonResponse(existing.GetRawText());
                        }

                        return JsonResponse("null");
                    }
                }

                if (request.Method == HttpMethod.Put)
                {
                    string body = request.Content is null
                        ? string.Empty
                        : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    using JsonDocument parsed = JsonDocument.Parse(body);
                    JsonElement cloned = parsed.RootElement.Clone();

                    bool dropAck;
                    lock (_sync)
                    {
                        if (!_buckets.TryGetValue(bucketKey, out Dictionary<string, JsonElement>? bucket))
                        {
                            bucket = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                            _buckets[bucketKey] = bucket;
                        }

                        // Enforce Firebase append-only rule: ".write": "!data.exists()"
                        if (bucket.ContainsKey(entryId))
                        {
                            return new HttpResponseMessage(HttpStatusCode.Unauthorized)
                            {
                                Content = new StringContent("{\"error\":\"Permission denied\"}", Encoding.UTF8, "application/json")
                            };
                        }

                        bucket[entryId] = cloned;
                        dropAck = FailNextPutResponseAfterWrite;
                        if (dropAck)
                        {
                            FailNextPutResponseAfterWrite = false;
                        }
                    }

                    if (dropAck)
                    {
                        throw new HttpRequestException("Simulated connection drop after server commit.");
                    }

                    return JsonResponse(cloned.GetRawText());
                }
            }

            return new HttpResponseMessage(HttpStatusCode.BadRequest);
        }

        private static HttpResponseMessage JsonResponse(string json)
        {
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json")
            };
        }
    }
}
