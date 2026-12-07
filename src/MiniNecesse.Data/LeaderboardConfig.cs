using System;
using System.IO;
using System.Reflection;
using System.Text.Json;

namespace MiniNecesse.Data;

/// <summary>
/// Configuration for the shared online leaderboard endpoint resolved from environment variables,
/// user settings override, and bundled <c>DataAssets/leaderboard.json</c>.
/// </summary>
public sealed class LeaderboardConfig
{
    public const string DEFAULT_PROVIDER = "FirebaseRealtimeDatabase";
    public const string DEFAULT_ROOT_PATH = "leaderboards/v1";
    public const int DEFAULT_TIMEOUT_SECONDS = 6;
    public const int MIN_TIMEOUT_SECONDS = 2;
    public const int MAX_TIMEOUT_SECONDS = 30;
    public const string ENVIRONMENT_URL_VARIABLE = "MININECESSE_LEADERBOARD_URL";

    private const string LEADERBOARD_FILE_NAME = "leaderboard.json";
    private const string EMBEDDED_RESOURCE_NAME = "MiniNecesse.Data.DataAssets.leaderboard.json";

    private static readonly JsonSerializerOptions JSON_OPTIONS = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    /// <summary>Gets the backend provider identifier.</summary>
    public string Provider { get; }

    /// <summary>Gets the active normalized Firebase Realtime Database URL, or empty when running locally only.</summary>
    public string FirebaseDatabaseUrl { get; }

    /// <summary>Gets the bundled default normalized Firebase URL from <c>DataAssets/leaderboard.json</c>, or empty if unset.</summary>
    public string BundledFirebaseDatabaseUrl { get; }

    /// <summary>Gets the normalized Firebase root node path (default <c>leaderboards/v1</c>).</summary>
    public string RootPath { get; }

    /// <summary>Gets the HTTP request timeout in seconds.</summary>
    public int TimeoutSeconds { get; }

    /// <summary>Gets whether an online endpoint URL is configured.</summary>
    public bool IsConfigured => !string.IsNullOrWhiteSpace(FirebaseDatabaseUrl);

    /// <summary>Initializes a new instance of the <see cref="LeaderboardConfig"/> class.</summary>
    public LeaderboardConfig(
        string provider = DEFAULT_PROVIDER,
        string firebaseDatabaseUrl = "",
        string bundledFirebaseDatabaseUrl = "",
        string rootPath = DEFAULT_ROOT_PATH,
        int timeoutSeconds = DEFAULT_TIMEOUT_SECONDS)
    {
        Provider = string.IsNullOrWhiteSpace(provider) ? DEFAULT_PROVIDER : provider.Trim();
        BundledFirebaseDatabaseUrl = TryNormalizeFirebaseUrl(bundledFirebaseDatabaseUrl, out string normalizedBundled, out _)
            ? normalizedBundled
            : string.Empty;
        FirebaseDatabaseUrl = TryNormalizeFirebaseUrl(firebaseDatabaseUrl, out string normalizedActive, out _)
            ? normalizedActive
            : BundledFirebaseDatabaseUrl;
        RootPath = NormalizeRootPath(rootPath);
        TimeoutSeconds = Math.Clamp(timeoutSeconds <= 0 ? DEFAULT_TIMEOUT_SECONDS : timeoutSeconds, MIN_TIMEOUT_SECONDS, MAX_TIMEOUT_SECONDS);
    }

    /// <summary>
    /// Loads leaderboard configuration from <paramref name="assetsDirectory"/>, embedded fallback JSON,
    /// <paramref name="userOverrideUrl"/>, and <c>MININECESSE_LEADERBOARD_URL</c>. Never throws on corrupt JSON.
    /// </summary>
    public static LeaderboardConfig Load(string? assetsDirectory = null, string? userOverrideUrl = null)
    {
        LeaderboardJson? embeddedDto = ReadEmbeddedDtoSafe();
        string resolvedAssetsDir = string.IsNullOrWhiteSpace(assetsDirectory)
            ? Path.Combine(AppContext.BaseDirectory, "DataAssets")
            : assetsDirectory;
        LeaderboardJson? diskDto = ReadDiskDtoSafe(Path.Combine(resolvedAssetsDir, LEADERBOARD_FILE_NAME));

        string bundledUrl = string.Empty;
        if (diskDto is not null && TryNormalizeFirebaseUrl(diskDto.FirebaseDatabaseUrl, out string diskUrl, out _))
        {
            bundledUrl = diskUrl;
        }
        else if (embeddedDto is not null && TryNormalizeFirebaseUrl(embeddedDto.FirebaseDatabaseUrl, out string embeddedUrl, out _))
        {
            bundledUrl = embeddedUrl;
        }

        string activeUrl = bundledUrl;
        if (TryNormalizeFirebaseUrl(userOverrideUrl, out string overrideUrl, out _))
        {
            activeUrl = overrideUrl;
        }

        string? envUrlRaw = Environment.GetEnvironmentVariable(ENVIRONMENT_URL_VARIABLE);
        if (TryNormalizeFirebaseUrl(envUrlRaw, out string envUrl, out _))
        {
            activeUrl = envUrl;
        }

        string provider = !string.IsNullOrWhiteSpace(diskDto?.Provider)
            ? diskDto!.Provider!.Trim()
            : (!string.IsNullOrWhiteSpace(embeddedDto?.Provider) ? embeddedDto!.Provider!.Trim() : DEFAULT_PROVIDER);

        string rootPath = !string.IsNullOrWhiteSpace(diskDto?.RootPath)
            ? diskDto!.RootPath!
            : (embeddedDto?.RootPath ?? DEFAULT_ROOT_PATH);

        int timeout = diskDto is not null && diskDto.TimeoutSeconds > 0
            ? diskDto.TimeoutSeconds
            : (embeddedDto is not null && embeddedDto.TimeoutSeconds > 0 ? embeddedDto.TimeoutSeconds : DEFAULT_TIMEOUT_SECONDS);

        return new LeaderboardConfig(
            provider: provider,
            firebaseDatabaseUrl: activeUrl,
            bundledFirebaseDatabaseUrl: bundledUrl,
            rootPath: rootPath,
            timeoutSeconds: timeout);
    }

    /// <summary>
    /// Validates and normalizes a Firebase Realtime Database root URL.
    /// Accepts <c>https://</c> URLs (and <c>http://</c> strictly for <c>localhost</c> / <c>127.0.0.1</c>).
    /// </summary>
    public static bool TryNormalizeFirebaseUrl(string? rawUrl, out string normalizedUrl, out string? errorMessage)
    {
        normalizedUrl = string.Empty;
        errorMessage = null;

        if (string.IsNullOrWhiteSpace(rawUrl))
        {
            errorMessage = "Firebase Database URL is empty.";
            return false;
        }

        string candidate = rawUrl.Trim().TrimEnd('/');
        if (candidate.EndsWith("/.json", StringComparison.OrdinalIgnoreCase))
        {
            candidate = candidate[..^6].TrimEnd('/');
        }

        if (!Uri.TryCreate(candidate, UriKind.Absolute, out Uri? uri) || string.IsNullOrWhiteSpace(uri.Host))
        {
            errorMessage = "Invalid URL format. Example: https://your-project-default-rtdb.firebasedatabase.app";
            return false;
        }

        bool isHttps = string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase);
        bool isLocalHttp = string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase) &&
                           (uri.IsLoopback ||
                            string.Equals(uri.Host, "localhost", StringComparison.OrdinalIgnoreCase) ||
                            string.Equals(uri.Host, "127.0.0.1", StringComparison.Ordinal));

        if (!isHttps && !isLocalHttp)
        {
            errorMessage = "URL must start with https:// (http:// is allowed only for localhost / 127.0.0.1).";
            return false;
        }

        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            errorMessage = "Firebase root URL must not include query parameters or fragments.";
            return false;
        }

        normalizedUrl = uri.GetLeftPart(UriPartial.Path).TrimEnd('/');
        return true;
    }

    /// <summary>Normalizes a Firebase RTDB relative path segment into a clean slash-delimited path.</summary>
    public static string NormalizeRootPath(string? rootPath)
    {
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            return DEFAULT_ROOT_PATH;
        }

        string cleaned = rootPath.Trim().Replace('\\', '/').Trim('/');
        if (cleaned.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            cleaned = cleaned[..^5].Trim('/');
        }

        while (cleaned.Contains("//", StringComparison.Ordinal))
        {
            cleaned = cleaned.Replace("//", "/", StringComparison.Ordinal);
        }

        return string.IsNullOrWhiteSpace(cleaned) ? DEFAULT_ROOT_PATH : cleaned;
    }

    private static LeaderboardJson? ReadEmbeddedDtoSafe()
    {
        try
        {
            Assembly assembly = typeof(LeaderboardConfig).Assembly;
            using Stream? stream = assembly.GetManifestResourceStream(EMBEDDED_RESOURCE_NAME);
            if (stream is null)
            {
                return null;
            }

            return JsonSerializer.Deserialize<LeaderboardJson>(stream, JSON_OPTIONS);
        }
        catch (Exception ex) when (ex is JsonException or IOException or NotSupportedException)
        {
            return null;
        }
    }

    private static LeaderboardJson? ReadDiskDtoSafe(string filePath)
    {
        if (!File.Exists(filePath))
        {
            return null;
        }

        try
        {
            string json = File.ReadAllText(filePath);
            if (string.IsNullOrWhiteSpace(json))
            {
                return null;
            }

            return JsonSerializer.Deserialize<LeaderboardJson>(json, JSON_OPTIONS);
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }

    private sealed class LeaderboardJson
    {
        public string? Provider { get; set; }
        public string? FirebaseDatabaseUrl { get; set; }
        public string? RootPath { get; set; }
        public int TimeoutSeconds { get; set; }
    }
}
