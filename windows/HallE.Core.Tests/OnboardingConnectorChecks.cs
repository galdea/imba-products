using System.IO.Compression;
using System.Text;
using HallE.Core;

namespace HallE.Core.Tests;

internal static class OnboardingConnectorChecks
{
    public static void Run(Action<bool, string> check)
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), "halle-win-onboarding-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            // 1. Cross-platform local LLM auto-detection (without touching real home directories)
            var fakeHome = Path.Combine(tempRoot, "userhome");
            var npmDir = Path.Combine(tempRoot, "AppData", "npm");
            var localPrograms = Path.Combine(tempRoot, "LocalAppData", "Programs");
            Directory.CreateDirectory(npmDir);
            Directory.CreateDirectory(Path.Combine(localPrograms, "AnthropicClaude"));
            Directory.CreateDirectory(Path.Combine(fakeHome, ".gemini", "antigravity"));
            Directory.CreateDirectory(Path.Combine(fakeHome, ".codex"));

            var codexExe = Path.Combine(npmDir, "codex.cmd");
            File.WriteAllText(codexExe, "@echo off\n");
            var codexCfg = Path.Combine(fakeHome, ".codex", "config.toml");
            File.WriteAllText(codexCfg, "[mcp_servers.Imba-Context]\nurl = \"https://imbacontext-account.imbacontext-production.workers.dev/mcp\"\n");
            var agyCfg = Path.Combine(fakeHome, ".gemini", "antigravity", "mcp_config.json");
            File.WriteAllText(agyCfg, "{}");

            var winDetector = new LocalLlmAutoDetector(
                homeDirectory: fakeHome,
                appData: Path.Combine(tempRoot, "AppData"),
                localAppData: Path.Combine(tempRoot, "LocalAppData"),
                pathEnv: "",
                isWindows: true);
            var detected = winDetector.DetectInstalled();
            check(detected.First(d => d.Kind == LocalLlmKind.Codex).ExecutablePath == codexExe,
                "Windows detector finds Codex CLI in AppData\\npm");
            check(detected.First(d => d.Kind == LocalLlmKind.Claude).Installed,
                "Windows detector discovers Claude desktop folder cleanly");
            check(detected.First(d => d.Kind == LocalLlmKind.Antigravity).Installed,
                "Windows detector discovers Antigravity configuration cleanly");
            check(!detected.First(d => d.Kind == LocalLlmKind.Cursor).Installed,
                "Windows detector marks absent LLM as not installed");

            // 2. Organic MCP registration check & auto-connect CLI wiring
            var connector = new WindowsMcpAutoConnector(
                homeDirectory: fakeHome,
                runCli: (_, args) =>
                {
                    if (args.Contains("add"))
                    {
                        File.WriteAllText(Path.Combine(fakeHome, ".claude.json"),
                            "{\"mcpServers\":{\"Imba-Context\":{\"url\":\"https://imbacontext-account.imbacontext-production.workers.dev/mcp\"}}}");
                        return Task.FromResult(0);
                    }
                    return Task.FromResult(1);
                },
                getEnv: _ => null);

            const string origin = "https://imbacontext-account.imbacontext-production.workers.dev";
            check(WindowsMcpAutoConnector.GrokSetupAddress(origin) == origin + "/mcp", "Grok uses the configured MCP address");
            check(new[] { "https://localhost", "https://10.0.0.1", "https://name@host.example", "https://host.example/?private" }
                .All(o => WindowsMcpAutoConnector.GrokSetupAddress(o) == null), "Grok hides local or credential-bearing addresses");
            var codexState = connector.CheckRegistration(detected.First(d => d.Kind == LocalLlmKind.Codex), origin);
            check(codexState == LocalLlmConnectionState.Connected, "Codex already registered to matching origin reports Connected organically");

            var claudeWithExe = detected.First(d => d.Kind == LocalLlmKind.Claude) with { ExecutablePath = "claude.exe" };
            var connectedClaude = connector.EnsureConnectedAsync(claudeWithExe, origin).GetAwaiter().GetResult();
            check(connectedClaude.ConnectionState == LocalLlmConnectionState.Connected,
                "WindowsMcpAutoConnector verifies explicit Claude CLI registration");

            var noWrite = new WindowsMcpAutoConnector(homeDirectory: fakeHome, readText: _ => null,
                runCli: (_, _) => Task.FromResult(0), getEnv: _ => null);
            check(noWrite.EnsureConnectedAsync(claudeWithExe, origin).GetAwaiter().GetResult().ConnectionState == LocalLlmConnectionState.NeedsApproval,
                "CLI success alone cannot verify registration");

            var unrelated = new WindowsMcpAutoConnector(homeDirectory: fakeHome, getEnv: _ => null,
                readText: _ => "# " + origin + "/mcp\n[mcp_servers.Imba-Context]\nurl = \"" + origin + "/mcp-other\"");
            check(unrelated.CheckRegistration(detected.First(d => d.Kind == LocalLlmKind.Codex), origin) == LocalLlmConnectionState.Conflict,
                "A commented endpoint and a different server URL do not establish MCP registration");
            var agy = detected.First(d => d.Kind == LocalLlmKind.Antigravity) with { ExecutablePath = "agy.exe" };
            var agyConnector = new WindowsMcpAutoConnector(homeDirectory: fakeHome, getEnv: _ => null,
                runCli: (_, args) =>
                {
                    check(args.SequenceEqual(new[] { "mcp", "add", "Imba-Context", origin + "/mcp" }), "Explicit agy registration uses its HTTP syntax");
                    File.WriteAllText(agyCfg, System.Text.Json.JsonSerializer.Serialize(new { mcpServers = new Dictionary<string, object>
                        { ["Imba-Context"] = new { serverUrl = origin + "/mcp" } } }));
                    return Task.FromResult(0);
                });
            check(agyConnector.EnsureConnectedAsync(agy, origin).GetAwaiter().GetResult().ConnectionState == LocalLlmConnectionState.Connected,
                "Antigravity reports registration only after reading the matching serverUrl");

            // Conflict check when alternate CODEX_HOME exists
            var conflictConnector = new WindowsMcpAutoConnector(
                homeDirectory: fakeHome,
                getEnv: name => name == "CODEX_HOME" ? "/alt/codex" : null);
            check(conflictConnector.CheckRegistration(detected.First(d => d.Kind == LocalLlmKind.Codex), origin) == LocalLlmConnectionState.Conflict,
                "Alternate profile env marks registration Conflict instead of overwriting");

            // 3. Zip extraction + zip-slip rejection + batch chunking (< 400 KiB, <= 15 items)
            var zipPath = Path.Combine(tempRoot, "meetings.zip");
            using (var z = ZipFile.Open(zipPath, ZipArchiveMode.Create))
            {
                var entry = z.CreateEntry("notes/sprint.vtt");
                using var w = new StreamWriter(entry.Open(), Encoding.UTF8);
                w.Write("WEBVTT\n\n00:00:01.000 --> 00:00:04.000\nAna: Listo.\n");
            }
            var parsed = OnboardingFileChunker.ReadLocalPaths([zipPath]);
            check(parsed.Count == 1 && parsed[0].RawFormat == "vtt" && parsed[0].TranscriptText.Contains("Ana: Listo"),
                "Windows zip reader extracts .vtt transcript cleanly");

            var badZip = Path.Combine(tempRoot, "evil.zip");
            using (var z = ZipFile.Open(badZip, ZipArchiveMode.Create))
            {
                var entry = z.CreateEntry("../../escape.txt");
                using var w = new StreamWriter(entry.Open(), Encoding.UTF8);
                w.Write("bad");
            }
            var caughtTraversal = false;
            try { OnboardingFileChunker.ReadLocalPaths([badZip]); }
            catch (InvalidOperationException) { caughtTraversal = true; }
            check(caughtTraversal, "Windows zip reader blocks path traversal entries");

            var many = Enumerable.Range(1, 18)
                .Select(i => new OnboardingImportItemPayload($"Meeting {i}", $"Transcript body {i}"))
                .ToArray();
            var chunks = OnboardingFileChunker.Chunk(many);
            check(chunks.Count == 2 && chunks[0].Count == 15 && chunks[1].Count == 3,
                "Windows OnboardingFileChunker enforces max 15 items per batch");

            // 4. Consolidation strict matched filter & HTTP client endpoints
            foreach (var invalid in new[] { "http://example.test", "https://user@example.test", "https://example.test/api", "https://example.test/?q=1", "https://example.test/#fragment" })
            {
                try { using var bad = new OnboardingHubClient(invalid); throw new Exception("Unexpected onboarding origin accepted"); }
                catch (ArgumentException) { check(true, "Reject unsafe onboarding origin"); }
            }
            var mock = new OnboardingHttpMock();
            using var hub = new OnboardingHubClient("https://example.workers.dev", mock);
            var status = hub.GetStatusAsync("tok-1").GetAwaiter().GetResult();
            check(status.PersonalCount == 2 && status.Providers?.Length == 1, "OnboardingHubClient parses status response");
            _ = hub.MigrateOneTimeKeyAsync("tok-1", "granola", "grn_secret").GetAwaiter().GetResult();
            check(mock.LastBody.Contains("\"discard_after_import\""), "One-time migration always sends discard_after_import");
            hub.DisconnectAsync("tok-1", "read_ai", "conn-88").GetAwaiter().GetResult();
            check(mock.LastBody.Contains("\"conn-88\""), "Disconnect passes explicit connectionId");

            _ = hub.StartOAuthAsync("tok-1", "google_meet", connectionId: "second", source: "gmail", disable: true).GetAwaiter().GetResult();
            check(mock.LastBody.Contains("\"second\"") && mock.LastBody.Contains("\"gmail\"") && mock.LastBody.Contains("\"disable\":true"),
                "Source changes are bound to the selected account");
            _ = hub.SyncProviderAsync("tok-1", "microsoft_teams", connectionId: "work", source: "calendar").GetAwaiter().GetResult();
            check(mock.LastBody.Contains("\"work\"") && mock.LastBody.Contains("\"calendar\""), "Preview targets the selected account and source");

            _ = hub.PrivateSyncAsync("tok-1", "google_meet", "account-a", "gmail", false).GetAwaiter().GetResult();
            check(mock.LastBody.Contains("\"account-a\"") && mock.LastBody.Contains("\"gmail\"") && mock.LastBody.Contains("\"persist\":true") && mock.LastBody.Contains("\"saved\":false"), "Private sync targets only the chosen account and source");
            _ = hub.PrivateSyncAsync("tok-1", "google_meet", "account-b", "drive", true).GetAwaiter().GetResult();
            check(mock.LastBody.Contains("\"account-b\"") && mock.LastBody.Contains("\"drive\"") && mock.LastBody.Contains("\"saved\":true") && mock.LastBody.Contains("\"persist\":false"), "Saved private view is scoped and does not trigger refresh");
            _ = hub.StartOAuthAsync("tok-1", "google_meet", connectionId: "account-a", source: "gmail", content: true).GetAwaiter().GetResult();
            check(mock.LastBody.Contains("\"content\":true") && mock.LastBody.Contains("\"account-a\""), "Content authorization targets the selected account");

            _ = hub.MorePrivateSyncAsync("tok-1", "zoom", "z", "recordings", "opaque-cursor").GetAwaiter().GetResult();
            check(mock.LastBody.Contains("\"more\":\"opaque-cursor\"") && mock.LastBody.Contains("\"z\"") && !mock.LastBody.Contains("\"persist\"") && !mock.LastBody.Contains("\"saved\""), "Load more uses only the scoped cursor without restarting sync");
            var active = new OnboardingProviderStatusDto("google_meet", Connections: [new HubAccount("a", "Account A", "active", [new HubSource("gmail", "Gmail", true, false)])]);
            check(PrivateSyncScope.IsCurrent("token", "token", "google_meet", "a", "gmail", active), "Private view accepts its active account and source");
            check(!PrivateSyncScope.IsCurrent("token", "other-token", "google_meet", "a", "gmail", active), "Private view rejects a changed signed-in session");
            check(!PrivateSyncScope.IsCurrent("token", "token", "google_meet", "b", "gmail", active), "Private view rejects a different account");
            check(!PrivateSyncScope.IsCurrent("token", "token", "google_meet", "a", "drive", active), "Private view rejects a different or disabled source");
            var zoom = new OnboardingProviderStatusDto("zoom", Status: "active", ConnectionId: "z");
            check(PrivateSyncScope.IsCurrent("token", "token", "zoom", "z", "recordings", zoom) && !PrivateSyncScope.IsCurrent("token", "token", "zoom", "other", "recordings", zoom), "Zoom private recordings stay tied to their connection");

            var triage = hub.GetTriageAsync("tok-1").GetAwaiter().GetResult();
            var confirmed = OnboardingHubClient.FilterConfirmedConsolidations(triage.CrossCheckMatches);
            check(confirmed.Count == 1 && confirmed[0].Id == "pit_1" && confirmed[0].CrosscheckReport?.EffectiveMatchedTitle == "Canonical Imba Title",
                "Windows confirmed consolidations filter ambiguous matches and read matchedMeetingTitle");
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    private sealed class OnboardingHttpMock : HttpMessageHandler
    {
        public string LastBody { get; private set; } = "";

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            LastBody = request.Content == null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
            var path = request.RequestUri!.AbsolutePath;
            var json = path.EndsWith("/onboarding/status")
                ? "{\"ok\":true,\"personalCount\":2,\"providers\":[{\"provider\":\"read_ai\",\"oauthConfigured\":true,\"status\":\"disconnected\"}]}"
                : path.EndsWith("/onboarding/triage")
                ? "{\"ok\":true,\"personalCount\":2,\"crossCheckMatches\":[{\"id\":\"pit_ambig\",\"provider\":\"read_ai\",\"title\":\"Ambiguous\",\"crosscheckStatus\":\"ambiguous\",\"crosscheckReport\":{\"matchedImbaMeetingId\":\"\"}},{\"id\":\"pit_1\",\"provider\":\"read_ai\",\"title\":\"Imported\",\"crosscheckStatus\":\"matched\",\"crosscheckReport\":{\"matchedImbaMeetingId\":\"imba_1\",\"matchedMeetingTitle\":\"Canonical Imba Title\"}}],\"clusters\":[]}"
                : "{\"ok\":true,\"importedCount\":3,\"crossCheckCount\":1}";
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            {
                Content = new StringContent(json, Encoding.UTF8, "application/json"),
            };
        }
    }
}
