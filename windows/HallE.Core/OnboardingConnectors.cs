using System.Diagnostics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace HallE.Core;

public enum LocalLlmKind
{
    Codex,
    Claude,
    Antigravity,
    Gemini,
    Cursor,
}

public enum LocalLlmConnectionState
{
    NotInstalled,
    DetectedConnecting,
    Connected,
    NeedsApproval,
    Paused,
    Conflict,
}

public sealed record InstalledLlmClient(
    LocalLlmKind Kind,
    string Id,
    string DisplayName,
    string? ExecutablePath,
    bool IsAppBundlePresent,
    bool Installed,
    LocalLlmConnectionState ConnectionState,
    string? StatusDetail = null);

/// <summary>
/// Discovers locally installed AI clients/CLIs organically on Windows and macOS
/// (mirroring Imba Console's detect_local_clis) and registers read-only Imba Context MCP
/// configuration without requiring user clicks unless an account/profile conflict exists.
/// </summary>
public sealed class LocalLlmAutoDetector
{
    private readonly string _homeDirectory;
    private readonly Func<string, bool> _fileExists;
    private readonly Func<string, bool> _directoryExists;
    private readonly string? _pathEnv;
    private readonly string? _localAppData;
    private readonly string? _appData;
    private readonly bool _isWindows;

    public LocalLlmAutoDetector(
        string? homeDirectory = null,
        Func<string, bool>? fileExists = null,
        Func<string, bool>? directoryExists = null,
        string? pathEnv = null,
        string? localAppData = null,
        string? appData = null,
        bool? isWindows = null)
    {
        _homeDirectory = homeDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _fileExists = fileExists ?? File.Exists;
        _directoryExists = directoryExists ?? Directory.Exists;
        _pathEnv = pathEnv ?? Environment.GetEnvironmentVariable("PATH");
        _localAppData = localAppData ?? Environment.GetEnvironmentVariable("LOCALAPPDATA");
        _appData = appData ?? Environment.GetEnvironmentVariable("APPDATA");
        _isWindows = isWindows ?? OperatingSystem.IsWindows();
    }

    public IReadOnlyList<InstalledLlmClient> DetectInstalled()
    {
        return
        [
            Detect(LocalLlmKind.Codex, "codex", "Codex", ["codex"]),
            Detect(LocalLlmKind.Claude, "claude", "Claude", ["claude"]),
            Detect(LocalLlmKind.Antigravity, "antigravity", "Antigravity", ["agy", "antigravity"]),
            Detect(LocalLlmKind.Gemini, "gemini", "Gemini", ["gemini"]),
            Detect(LocalLlmKind.Cursor, "cursor", "Cursor", ["cursor"]),
        ];
    }

    private InstalledLlmClient Detect(LocalLlmKind kind, string id, string displayName, string[] commandNames)
    {
        string? exe = null;
        foreach (var cmd in commandNames)
        {
            exe = FindExecutable(cmd);
            if (exe != null) break;
        }
        bool appPresent = CheckKnownAppBundle(kind);
        bool installed = exe != null || appPresent;
        return new InstalledLlmClient(
            Kind: kind,
            Id: id,
            DisplayName: displayName,
            ExecutablePath: exe,
            IsAppBundlePresent: appPresent,
            Installed: installed,
            ConnectionState: installed ? LocalLlmConnectionState.DetectedConnecting : LocalLlmConnectionState.NotInstalled);
    }

    public string? FindExecutable(string commandName)
    {
        var candidates = new List<string>();
        var suffixes = _isWindows ? new[] { ".exe", ".cmd", ".bat", "" } : new[] { "" };

        if (_isWindows)
        {
            if (!string.IsNullOrWhiteSpace(_appData))
                candidates.Add(Path.Combine(_appData, "npm"));
            if (!string.IsNullOrWhiteSpace(_localAppData))
            {
                candidates.Add(Path.Combine(_localAppData, "Programs", "OpenAI Codex"));
                candidates.Add(Path.Combine(_localAppData, "Programs", "claude-code"));
                candidates.Add(Path.Combine(_localAppData, "Programs", "cursor", "resources", "app", "bin"));
                candidates.Add(Path.Combine(_localAppData, "Programs", "Antigravity", "bin"));
            }
            candidates.Add(Path.Combine(_homeDirectory, ".local", "bin"));
            candidates.Add(Path.Combine(_homeDirectory, ".cargo", "bin"));
        }
        else
        {
            candidates.Add("/opt/homebrew/bin");
            candidates.Add("/usr/local/bin");
            candidates.Add("/usr/bin");
            candidates.Add(Path.Combine(_homeDirectory, ".local", "bin"));
            candidates.Add(Path.Combine(_homeDirectory, "bin"));
            candidates.Add(Path.Combine(_homeDirectory, ".npm-global", "bin"));
        }

        if (!string.IsNullOrWhiteSpace(_pathEnv))
        {
            var sep = _isWindows ? ';' : Path.PathSeparator;
            foreach (var dir in _pathEnv.Split(sep, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                candidates.Add(dir);
        }

        foreach (var dir in candidates)
        {
            foreach (var ext in suffixes)
            {
                var path = Path.Combine(dir, commandName + ext);
                if (_fileExists(path)) return path;
            }
        }
        return null;
    }

    private bool CheckKnownAppBundle(LocalLlmKind kind)
    {
        if (_isWindows)
        {
            if (string.IsNullOrWhiteSpace(_localAppData)) return false;
            return kind switch
            {
                LocalLlmKind.Claude => _directoryExists(Path.Combine(_localAppData, "AnthropicClaude"))
                    || _directoryExists(Path.Combine(_localAppData, "Programs", "AnthropicClaude"))
                    || _fileExists(Path.Combine(_homeDirectory, ".claude.json")),
                LocalLlmKind.Cursor => _directoryExists(Path.Combine(_localAppData, "Programs", "cursor")),
                LocalLlmKind.Antigravity => _directoryExists(Path.Combine(_localAppData, "Programs", "Antigravity"))
                    || _fileExists(Path.Combine(_homeDirectory, ".gemini", "antigravity", "mcp_config.json")),
                LocalLlmKind.Codex => _fileExists(Path.Combine(_homeDirectory, ".codex", "config.toml")),
                _ => false,
            };
        }

        return kind switch
        {
            LocalLlmKind.Codex => _directoryExists("/Applications/Codex.app") || _fileExists(Path.Combine(_homeDirectory, ".codex", "config.toml")),
            LocalLlmKind.Claude => _directoryExists("/Applications/Claude.app") || _fileExists(Path.Combine(_homeDirectory, ".claude.json")),
            LocalLlmKind.Antigravity => _directoryExists("/Applications/Antigravity.app")
                || _fileExists(Path.Combine(_homeDirectory, ".gemini", "antigravity", "mcp_config.json")),
            LocalLlmKind.Cursor => _directoryExists("/Applications/Cursor.app"),
            _ => false,
        };
    }

    public bool IsMeetingAppInstalled(string providerId)
    {
        if (_isWindows)
        {
            if (string.IsNullOrWhiteSpace(_localAppData)) return false;
            return providerId switch
            {
                "zoom" => _directoryExists(Path.Combine(_localAppData, "Zoom")) || _directoryExists(Path.Combine(_homeDirectory, "Documents", "Zoom")),
                "granola" => _directoryExists(Path.Combine(_localAppData, "Granola")),
                _ => false,
            };
        }
        return providerId switch
        {
            "zoom" => _directoryExists("/Applications/zoom.us.app"),
            "granola" => _directoryExists("/Applications/Granola.app"),
            _ => false,
        };
    }
}

/// <summary>
/// Checks whether Imba Context's MCP server is already registered for a local AI client and,
/// when possible and unambiguous, registers it organically via the client's own CLI.
/// </summary>
public sealed class WindowsMcpAutoConnector
{
    private readonly string _homeDirectory;
    private readonly Func<string, string?> _readText;
    private readonly Func<string, string[], Task<int>> _runCli;
    private readonly Func<string, string?> _getEnv;

    public WindowsMcpAutoConnector(
        string? homeDirectory = null,
        Func<string, string?>? readText = null,
        Func<string, string[], Task<int>>? runCli = null,
        Func<string, string?>? getEnv = null)
    {
        _homeDirectory = homeDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _readText = readText ?? (path => File.Exists(path) ? File.ReadAllText(path) : null);
        _runCli = runCli ?? DefaultRunCliAsync;
        _getEnv = getEnv ?? Environment.GetEnvironmentVariable;
    }

    public static string? McpEndpointForOrigin(string? origin)
    {
        if (string.IsNullOrWhiteSpace(origin)) return null;
        if (!Uri.TryCreate(origin.Trim(), UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttps
            || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0 || uri.Query.Length != 0
            || uri.AbsolutePath is not ("/" or "/account/v1" or "/account/v1/"))
            return null;
        return uri.GetLeftPart(UriPartial.Authority).TrimEnd('/') + "/mcp";
    }

    public static string? GrokSetupAddress(string origin)
    {
        var endpoint = McpEndpointForOrigin(origin);
        if (endpoint is null) return null;
        var uri = new Uri(endpoint);
        return uri.HostNameType == UriHostNameType.Dns && uri.Host.Contains('.') &&
            !uri.Host.EndsWith(".local") && !uri.Host.EndsWith(".localhost") ? endpoint : null;
    }

    public LocalLlmConnectionState CheckRegistration(InstalledLlmClient client, string origin)
    {
        if (!client.Installed) return LocalLlmConnectionState.NotInstalled;
        var endpoint = McpEndpointForOrigin(origin);
        if (endpoint == null) return LocalLlmConnectionState.NeedsApproval;

        var altEnv = client.Kind switch
        {
            LocalLlmKind.Codex => "CODEX_HOME",
            LocalLlmKind.Claude => "CLAUDE_CONFIG_DIR",
            LocalLlmKind.Antigravity or LocalLlmKind.Gemini => "GEMINI_CLI_HOME",
            _ => null,
        };
        if (altEnv != null && !string.IsNullOrWhiteSpace(_getEnv(altEnv)))
            return LocalLlmConnectionState.Conflict;

        var configPaths = client.Kind switch
        {
            LocalLlmKind.Codex => new[] { Path.Combine(_homeDirectory, ".codex", "config.toml") },
            LocalLlmKind.Claude => new[] { Path.Combine(_homeDirectory, ".claude.json") },
            LocalLlmKind.Antigravity or LocalLlmKind.Gemini => new[]
            {
                Path.Combine(_homeDirectory, ".gemini", "antigravity", "mcp_config.json"),
                Path.Combine(_homeDirectory, ".gemini", "config", "mcp_config.json"),
            },
            LocalLlmKind.Cursor => new[] { Path.Combine(_homeDirectory, ".cursor", "mcp.json") },
            _ => Array.Empty<string>(),
        };

        var foundSame = false;
        var foundOther = false;
        foreach (var path in configPaths)
        {
            var raw = _readText(path);
            if (string.IsNullOrEmpty(raw)) continue;
            if (client.Kind == LocalLlmKind.Codex)
            {
                var inServer = false;
                foreach (var line in raw.Split('\n').Select(x => x.Trim()))
                {
                    if (line.StartsWith('['))
                    {
                        inServer = line is "[mcp_servers.Imba-Context]" or "[mcp_servers.Hall-e]";
                        continue;
                    }
                    if (!inServer || line.StartsWith('#')) continue;
                    var kv = line.Split('=', 2);
                    if (kv.Length == 2 && kv[0].Trim() == "url")
                    {
                        var value = kv[1].Trim();
                        if (value == $"\"{endpoint}\"" || value == $"'{endpoint}'") foundSame = true;
                        else foundOther = true;
                    }
                }
                continue;
            }
            try
            {
                using var json = JsonDocument.Parse(raw);
                if (json.RootElement.ValueKind != JsonValueKind.Object) return LocalLlmConnectionState.Conflict;
                if (!json.RootElement.TryGetProperty("mcpServers", out var servers)) continue;
                if (servers.ValueKind != JsonValueKind.Object) return LocalLlmConnectionState.Conflict;
                foreach (var entry in servers.EnumerateObject())
                {
                    if (entry.Name is not ("Imba-Context" or "Hall-e")) continue;
                    if (entry.Value.ValueKind == JsonValueKind.Object &&
                        (entry.Value.TryGetProperty("url", out var address) || entry.Value.TryGetProperty("serverUrl", out address)) &&
                        address.ValueKind == JsonValueKind.String && address.GetString() == endpoint) foundSame = true;
                    else foundOther = true;
                }
            }
            catch (JsonException) { return LocalLlmConnectionState.Conflict; }
        }
        if (foundOther) return LocalLlmConnectionState.Conflict;
        if (foundSame) return LocalLlmConnectionState.Connected;
        return LocalLlmConnectionState.DetectedConnecting;
    }

    public async Task<InstalledLlmClient> EnsureConnectedAsync(InstalledLlmClient client, string origin)
    {
        var current = CheckRegistration(client, origin);
        if (current is LocalLlmConnectionState.NotInstalled
            or LocalLlmConnectionState.Connected
            or LocalLlmConnectionState.Conflict
            or LocalLlmConnectionState.NeedsApproval)
        {
            return client with { ConnectionState = current };
        }

        var endpoint = McpEndpointForOrigin(origin);
        if (endpoint == null || string.IsNullOrWhiteSpace(client.ExecutablePath))
            return client with { ConnectionState = LocalLlmConnectionState.NeedsApproval };

        string[]? args = client.Kind switch
        {
            LocalLlmKind.Codex => ["mcp", "add", "Imba-Context", "--url", endpoint],
            LocalLlmKind.Claude => ["mcp", "add", "--transport", "http", "--scope", "user", "Imba-Context", endpoint],
            LocalLlmKind.Antigravity when Path.GetFileNameWithoutExtension(client.ExecutablePath).Equals("agy", StringComparison.OrdinalIgnoreCase)
                => ["mcp", "add", "Imba-Context", endpoint],
            _ => null,
        };
        if (args == null)
            return client with { ConnectionState = LocalLlmConnectionState.NeedsApproval };

        var code = await _runCli(client.ExecutablePath, args).ConfigureAwait(false);
        if (code == 0 && CheckRegistration(client, origin) == LocalLlmConnectionState.Connected)
            return client with { ConnectionState = LocalLlmConnectionState.Connected };

        return client with { ConnectionState = LocalLlmConnectionState.NeedsApproval };
    }

    private static async Task<int> DefaultRunCliAsync(string executablePath, string[] arguments)
    {
        try
        {
            var psi = new ProcessStartInfo(executablePath)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            foreach (var a in arguments) psi.ArgumentList.Add(a);
            using var proc = Process.Start(psi);
            if (proc == null) return -1;
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            await proc.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            return proc.ExitCode;
        }
        catch
        {
            return -1;
        }
    }
}

public sealed record HubSource(string Id, string Label, bool Enabled, bool Imports);
public sealed record HubAccount(string Id, string AccountLabel, string Status, HubSource[]? Sources);

public sealed record OnboardingProviderStatusDto(
    string Provider,
    bool OauthConfigured = false,
    string[]? SupportedModes = null,
    string Status = "disconnected",
    string? ConnectionId = null,
    string? ProviderAccountId = null,
    string? AccountLabel = null,
    int ImportedCount = 0,
    bool AccountSources = false,
    HubAccount[]? Connections = null);

public static class PrivateSyncScope
{
    public static bool IsCurrent(string? originalToken, string? currentToken, string provider,
        string connectionId, string source, OnboardingProviderStatusDto? status)
    {
        if (string.IsNullOrEmpty(originalToken) || originalToken != currentToken || status?.Provider != provider) return false;
        if (provider == "zoom") return status.Status == "active" && status.ConnectionId == connectionId && source == "recordings";
        return status.Connections?.Any(account => account.Id == connectionId && account.Status == "active" &&
            account.Sources?.Any(item => item.Id == source && item.Enabled) == true) == true;
    }
}

public sealed record OnboardingStatusDto(
    bool Ok = true,
    OnboardingProviderStatusDto[]? Providers = null,
    int PersonalCount = 0,
    int CrossCheckCount = 0,
    int PendingProposalsCount = 0);

public sealed record OnboardingOAuthStartDto(string? Provider = null, string? AuthorizeUrl = null);

public sealed record OnboardingCrossCheckDto(
    string MatchedImbaMeetingId = "",
    string? MatchedImbaTitle = null,
    string? MatchedMeetingTitle = null,
    string[]? MissingSpeakersInPrimary = null,
    string[]? ExtraTermsDetected = null)
{
    public string? EffectiveMatchedTitle => MatchedImbaTitle ?? MatchedMeetingTitle;
}

public sealed record OnboardingPersonalTranscriptDto(
    string Id,
    string Provider = "local_files",
    string Title = "",
    string? ObservedAt = null,
    string ObservedAtConfidence = "unknown",
    string[]? Participants = null,
    string SummaryText = "",
    string PromotionStatus = "personal_only",
    string? AssignedProjectId = null,
    string? TargetOwnerUserId = null,
    string? CrosscheckStatus = null,
    OnboardingCrossCheckDto? CrosscheckReport = null);

public sealed record OnboardingSuggestedProjectDto(
    string? ProjectId = null,
    string? OwnerUserId = null,
    string? TargetOwnerEmail = null,
    int? MemberCount = null,
    int? GuestCount = null,
    bool? AudienceKnown = null,
    string? Name = null);

public sealed record OnboardingClusterDto(
    string ClusterKey,
    string? DisplayLabel = null,
    string? Label = null,
    OnboardingSuggestedProjectDto? SuggestedProject = null,
    string? SuggestedProjectId = null,
    string? SuggestedProjectName = null,
    string? TargetOwnerUserId = null,
    string? TargetOwnerEmail = null,
    string? AudienceSummary = null,
    bool? AudienceKnown = null,
    int? MemberCount = null,
    int? GuestCount = null,
    OnboardingPersonalTranscriptDto[]? Transcripts = null)
{
    public string EffectiveLabel => DisplayLabel ?? Label ?? ClusterKey;
    public string? EffectiveProjectId => SuggestedProjectId ?? SuggestedProject?.ProjectId;
    public string? EffectiveProjectName => SuggestedProjectName ?? SuggestedProject?.Name;
    public string? EffectiveOwnerEmail => TargetOwnerEmail ?? SuggestedProject?.TargetOwnerEmail;
    public bool IsAudienceKnown => (AudienceKnown ?? SuggestedProject?.AudienceKnown) == true || !string.IsNullOrEmpty(AudienceSummary);
    public int EffectiveMemberCount => MemberCount ?? SuggestedProject?.MemberCount ?? 0;
    public int EffectiveGuestCount => GuestCount ?? SuggestedProject?.GuestCount ?? 0;
}

public sealed record OnboardingTriageDto(
    bool Ok = true,
    int PersonalCount = 0,
    OnboardingPersonalTranscriptDto[]? CrossCheckMatches = null,
    OnboardingClusterDto[]? Clusters = null);

public sealed record OnboardingPersonalLibraryDto(bool Ok = true, OnboardingPersonalTranscriptDto[]? Items = null);

public sealed record OnboardingImportItemPayload(
    string Title,
    string TranscriptText,
    string RawFormat = "txt",
    string? SourceFileName = null,
    string? ObservedAt = null,
    string ObservedAtConfidence = "unknown",
    string[]? Participants = null,
    string? SummaryText = null);

public sealed record OnboardingImportResponseDto(bool Ok = true, int ImportedCount = 0, int CrossCheckCount = 0, string[]? Preview = null);
public sealed record PrivateSyncItem(string Title = "", string Detail = "", string Date = "", string? Sender = null, string? End = null, string? Recording = null);
public sealed record PrivateSyncResponse(string? SyncedAt = null, PrivateSyncItem[]? Records = null, string? More = null, int Unavailable = 0);
public sealed class OnboardingRequestException(int status, string? code) : Exception($"Onboarding request failed ({status}): {code}")
{
    public int Status { get; } = status;
    public string? Code { get; } = code;
}

public sealed record OnboardingPromoteResponseDto(bool Ok = true, int ProposedCount = 0, int PromotedCount = 0);

public static class OnboardingFileChunker
{
    public const int MaxItemsPerBatch = 15;
    public const int MaxBytesPerBatch = 380 * 1024;
    public const long MaxZipArchiveBytes = 10 * 1024 * 1024;
    public const int MaxZipEntries = 200;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static IReadOnlyList<IReadOnlyList<OnboardingImportItemPayload>> Chunk(IEnumerable<OnboardingImportItemPayload> items)
    {
        var batches = new List<IReadOnlyList<OnboardingImportItemPayload>>();
        var current = new List<OnboardingImportItemPayload>();
        foreach (var item in items)
        {
            var candidate = new List<OnboardingImportItemPayload>(current) { item };
            var bytes = JsonSerializer.SerializeToUtf8Bytes(new { items = candidate }, JsonOptions).Length;
            if (current.Count > 0 && (candidate.Count > MaxItemsPerBatch || bytes > MaxBytesPerBatch))
            {
                batches.Add(current);
                current = [item];
            }
            else
            {
                current = candidate;
            }
        }
        if (current.Count > 0) batches.Add(current);
        return batches;
    }

    public static IReadOnlyList<OnboardingImportItemPayload> ReadLocalPaths(IEnumerable<string> paths)
    {
        var supported = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".vtt", ".srt", ".md", ".txt", ".json" };
        var result = new List<OnboardingImportItemPayload>();

        foreach (var rawPath in paths)
        {
            if (Directory.Exists(rawPath))
            {
                foreach (var nested in Directory.EnumerateFiles(rawPath, "*", SearchOption.AllDirectories))
                {
                    if (Path.GetExtension(nested).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                        ReadZipInto(nested, supported, result);
                    else if (supported.Contains(Path.GetExtension(nested)))
                        AddTextFile(nested, Path.GetFileName(nested), result);
                }
            }
            else if (File.Exists(rawPath))
            {
                if (Path.GetExtension(rawPath).Equals(".zip", StringComparison.OrdinalIgnoreCase))
                    ReadZipInto(rawPath, supported, result);
                else if (supported.Contains(Path.GetExtension(rawPath)))
                    AddTextFile(rawPath, Path.GetFileName(rawPath), result);
            }
        }
        return result;
    }

    private static void ReadZipInto(string zipPath, HashSet<string> supported, List<OnboardingImportItemPayload> dest)
    {
        var info = new FileInfo(zipPath);
        if (info.Length > MaxZipArchiveBytes)
            throw new InvalidOperationException("Archive exceeds 10 MiB limit.");

        using var archive = ZipFile.OpenRead(zipPath);
        if (archive.Entries.Count > MaxZipEntries)
            throw new InvalidOperationException("Archive contains too many entries.");

        foreach (var entry in archive.Entries)
        {
            if (string.IsNullOrEmpty(entry.Name)) continue;
            var fullName = entry.FullName.Replace('\\', '/');
            if (fullName.StartsWith("/") || fullName.Split('/').Contains(".."))
                throw new InvalidOperationException("Unsafe zip path rejected.");
            var ext = Path.GetExtension(entry.Name);
            if (ext.Equals(".zip", StringComparison.OrdinalIgnoreCase)) continue;
            if (!supported.Contains(ext)) continue;
            if (entry.Length > MaxZipArchiveBytes) continue;

            using var stream = entry.Open();
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var text = reader.ReadToEnd();
            if (string.IsNullOrWhiteSpace(text)) continue;
            dest.Add(new OnboardingImportItemPayload(
                Title: Path.GetFileNameWithoutExtension(entry.Name),
                TranscriptText: text,
                RawFormat: ext.TrimStart('.').ToLowerInvariant(),
                SourceFileName: entry.Name));
        }
    }

    private static void AddTextFile(string filePath, string name, List<OnboardingImportItemPayload> dest)
    {
        var text = File.ReadAllText(filePath, Encoding.UTF8);
        if (string.IsNullOrWhiteSpace(text)) return;
        var ext = Path.GetExtension(name).TrimStart('.').ToLowerInvariant();
        dest.Add(new OnboardingImportItemPayload(
            Title: Path.GetFileNameWithoutExtension(name),
            TranscriptText: text,
            RawFormat: string.IsNullOrEmpty(ext) ? "txt" : ext,
            SourceFileName: name,
            ObservedAt: File.GetLastWriteTimeUtc(filePath).ToString("O"),
            ObservedAtConfidence: "inferred"));
    }
}

public sealed class OnboardingHubClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly string _origin;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = true,
    };

    public OnboardingHubClient(string origin, HttpMessageHandler? handler = null)
    {
        if (!Uri.TryCreate(origin, UriKind.Absolute, out var service) || service.Scheme != Uri.UriSchemeHttps
            || service.Port != 443 || service.UserInfo.Length != 0 || service.Query.Length != 0
            || service.Fragment.Length != 0 || service.AbsolutePath != "/")
            throw new ArgumentException("Expected an HTTPS account origin.", nameof(origin));
        _origin = service.GetLeftPart(UriPartial.Authority);
        _ownsHttp = handler == null;
        _http = handler == null ? new HttpClient(new HttpClientHandler { AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) } : new HttpClient(handler, disposeHandler: false);
    }

    public void Dispose()
    {
        if (_ownsHttp) _http.Dispose();
    }

    public async Task<OnboardingStatusDto> GetStatusAsync(string token, CancellationToken ct = default)
        => await SendAsync<OnboardingStatusDto>(HttpMethod.Get, "/account/v1/context/onboarding/status", token, null, ct);

    public async Task<OnboardingOAuthStartDto> StartOAuthAsync(string token, string provider, CancellationToken ct = default,
        string? connectionId = null, string? source = null, bool disable = false, bool content = false)
        => await SendAsync<OnboardingOAuthStartDto>(HttpMethod.Post, $"/account/v1/context/onboarding/{Uri.EscapeDataString(provider)}/oauth/start", token, new { connectionId, source, disable, content }, ct);

    public async Task ConfirmAsync(string token, string provider, string? connectionId, CancellationToken ct = default)
        => await SendAsync<JsonElement>(HttpMethod.Post, $"/account/v1/context/onboarding/{Uri.EscapeDataString(provider)}/confirm", token, new { connectionId }, ct);

    public async Task DisconnectAsync(string token, string provider, string? connectionId, CancellationToken ct = default)
        => await SendAsync<JsonElement>(HttpMethod.Post, $"/account/v1/context/onboarding/{Uri.EscapeDataString(provider)}/disconnect", token, new { connectionId }, ct);

    public async Task<OnboardingImportResponseDto> SyncProviderAsync(string token, string provider, CancellationToken ct = default,
        string? connectionId = null, string? source = null)
        => await SendAsync<OnboardingImportResponseDto>(HttpMethod.Post, $"/account/v1/context/onboarding/{Uri.EscapeDataString(provider)}/sync", token, new { connectionId, source }, ct);

    public async Task<PrivateSyncResponse> PrivateSyncAsync(string token, string provider, string connectionId, string source, bool saved, CancellationToken ct = default)
        => await SendAsync<PrivateSyncResponse>(HttpMethod.Post, $"/account/v1/context/onboarding/{Uri.EscapeDataString(provider)}/sync", token,
            new { connectionId, source, persist = !saved, saved }, ct);

    public async Task<PrivateSyncResponse> MorePrivateSyncAsync(string token, string provider, string connectionId, string source, string more, CancellationToken ct = default)
        => await SendAsync<PrivateSyncResponse>(HttpMethod.Post, $"/account/v1/context/onboarding/{Uri.EscapeDataString(provider)}/sync", token,
            new { connectionId, source, more }, ct);

    public async Task DownloadRecordingAsync(string token, string provider, string connectionId, string source, string recording, Stream destination, CancellationToken ct = default)
    {
        if (!Guid.TryParse(recording, out _)) throw new ArgumentException("Invalid recording identifier.");
        using var req = new HttpRequestMessage(HttpMethod.Post, _origin + $"/account/v1/context/onboarding/{Uri.EscapeDataString(provider)}/sync");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        req.Content = JsonContent.Create(new { connectionId, source, recording }, options: JsonOptions);
        using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        resp.EnsureSuccessStatusCode();
        if (resp.Content.Headers.ContentType?.MediaType != "video/mp4") throw new InvalidDataException("Unexpected recording type.");
        await resp.Content.CopyToAsync(destination, ct).ConfigureAwait(false);
    }

    /// <summary>One-time history import; always requests immediate key disposal after import.</summary>
    public async Task<OnboardingImportResponseDto> MigrateOneTimeKeyAsync(string token, string provider, string apiKey, CancellationToken ct = default)
        => await SendAsync<OnboardingImportResponseDto>(HttpMethod.Post, $"/account/v1/context/onboarding/{Uri.EscapeDataString(provider)}/migrate-token", token, new { apiKey, retentionPolicy = "discard_after_import" }, ct);

    public async Task<OnboardingImportResponseDto> ImportFilesAsync(string token, string provider, IEnumerable<OnboardingImportItemPayload> batch, CancellationToken ct = default)
    {
        var path = provider == "local_files"
            ? "/account/v1/context/onboarding/import-files"
            : $"/account/v1/context/onboarding/{Uri.EscapeDataString(provider)}/import-files";
        return await SendAsync<OnboardingImportResponseDto>(HttpMethod.Post, path, token, new { provider, items = batch }, ct);
    }

    public async Task<OnboardingTriageDto> GetTriageAsync(string token, CancellationToken ct = default)
        => await SendAsync<OnboardingTriageDto>(HttpMethod.Get, "/account/v1/context/onboarding/triage", token, null, ct);

    public async Task<OnboardingPersonalLibraryDto> GetPersonalLibraryAsync(string token, string? query = null, int limit = 100, int offset = 0, CancellationToken ct = default)
    {
        var q = string.IsNullOrWhiteSpace(query) ? "" : $"&q={Uri.EscapeDataString(query.Trim())}";
        return await SendAsync<OnboardingPersonalLibraryDto>(HttpMethod.Get, $"/account/v1/context/onboarding/personal?limit={Math.Clamp(limit, 1, 100)}&offset={Math.Max(0, offset)}{q}", token, null, ct);
    }

    public async Task DeletePersonalAsync(string token, string id, CancellationToken ct = default)
        => await SendAsync<JsonElement>(HttpMethod.Delete, $"/account/v1/context/onboarding/personal/{Uri.EscapeDataString(id)}", token, null, ct);

    public async Task<OnboardingPromoteResponseDto> PromoteTriageAsync(string token, IEnumerable<string> transcriptIds, string action, string? targetProjectId, string? targetOwnerUserId, CancellationToken ct = default)
        => await SendAsync<OnboardingPromoteResponseDto>(HttpMethod.Post, "/account/v1/context/onboarding/triage/promote", token, new { transcriptIds, action, targetProjectId, targetOwnerUserId }, ct);

    public static IReadOnlyList<OnboardingPersonalTranscriptDto> FilterConfirmedConsolidations(OnboardingPersonalTranscriptDto[]? matches)
    {
        if (matches == null || matches.Length == 0) return [];
        return matches
            .Where(m => m.CrosscheckReport != null
                && !string.IsNullOrWhiteSpace(m.CrosscheckReport.MatchedImbaMeetingId)
                && (m.CrosscheckStatus == null || m.CrosscheckStatus == "matched"))
            .ToArray();
    }

    private async Task<T> SendAsync<T>(HttpMethod method, string path, string token, object? body, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(_origin))
            throw new InvalidOperationException("Account service origin is not configured.");
        using var req = new HttpRequestMessage(method, _origin + path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (body != null) req.Content = JsonContent.Create(body, options: JsonOptions);
        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        if (!resp.IsSuccessStatusCode)
        {
            string? code = null;
            try { using var error = JsonDocument.Parse(raw); if (error.RootElement.TryGetProperty("error", out var value)) code = value.GetString(); }
            catch (JsonException) { }
            throw new OnboardingRequestException((int)resp.StatusCode, code);
        }
        return JsonSerializer.Deserialize<T>(raw, JsonOptions)
            ?? throw new InvalidDataException("Empty onboarding server response.");
    }
}
