using System.Globalization;
using System.Text;
using System.Text.Json;

namespace HallE.Core;

public enum AtlasRing
{
    Now = 0,
    Recent = 1,
    Paused = 2
}

public sealed record AtlasProjectMeta
{
    public string? Area { get; init; }
    public string? Phrase { get; init; }
    public string? Goal { get; init; }
    public double? Angle { get; init; }
    public List<string> Repositories { get; init; } = [];
}

public sealed record AtlasData
{
    public List<string> Areas { get; init; } = [];
    public Dictionary<string, AtlasProjectMeta> Projects { get; init; } = new(StringComparer.Ordinal);
    public List<string> ConfirmedConnections { get; init; } = [];
    public List<string> DismissedConnections { get; init; } = [];
}

public sealed record AtlasProjectSummary(
    string Id,
    string Name,
    int MeetingsCount,
    int TranscriptsCount,
    int NotesCount,
    DateTimeOffset? LastActivityUtc,
    AtlasRing Ring,
    string? Area,
    string? Phrase,
    string? Goal,
    double? SavedAngle,
    IReadOnlyList<string> Repositories)
{
    public double Weight => MeetingsCount + NotesCount / 3.0;
    public string Initials => AtlasLogic.Initials(Name);
}

public sealed record AtlasEdge(string A, string B, bool Confirmed, IReadOnlyList<string> Reasons)
{
    public string Id => AtlasLogic.PairKey(A, B);
    public bool Touches(string id) => string.Equals(A, id, StringComparison.Ordinal) || string.Equals(B, id, StringComparison.Ordinal);
    public string Other(string id) => string.Equals(A, id, StringComparison.Ordinal) ? B : A;
}

public sealed record AtlasBoardSnapshot(
    IReadOnlyList<AtlasProjectSummary> Projects,
    IReadOnlyList<AtlasEdge> Edges,
    IReadOnlyList<string> Areas,
    IReadOnlyList<MeetingRecord> Meetings,
    int UnfiledCount,
    int AttentionCount,
    int ReviewCount);

public sealed record AtlasSearchHit(string Kind, string Id, string Title, string Subtitle, DateTimeOffset? DateUtc);

public sealed record AtlasSearchResults(
    IReadOnlyList<AtlasSearchHit> Transcripts,
    IReadOnlyList<AtlasSearchHit> Meetings,
    IReadOnlyList<AtlasSearchHit> Projects,
    IReadOnlyList<AtlasSearchHit> Notes)
{
    public bool IsEmpty => Transcripts.Count == 0 && Meetings.Count == 0 && Projects.Count == 0 && Notes.Count == 0;
    public int TotalCount => Transcripts.Count + Meetings.Count + Projects.Count + Notes.Count;
}

public sealed record ImbaBrainBrief(
    string ScopeTitle,
    string SessionStatus,
    bool CloudCreditsReady,
    IReadOnlyList<string> KeyPoints,
    IReadOnlyList<string> Decisions,
    IReadOnlyList<string> NextSteps,
    string ContextFootnote);

public static class AtlasLogic
{
    public static readonly TimeSpan NowWindow = TimeSpan.FromDays(30);
    public static readonly TimeSpan RecentWindow = TimeSpan.FromDays(120);

    public static AtlasRing ComputeRing(DateTimeOffset? lastActivityUtc, DateTimeOffset nowUtc)
    {
        if (lastActivityUtc is null) return AtlasRing.Paused;
        var age = nowUtc - lastActivityUtc.Value;
        if (age <= NowWindow) return AtlasRing.Now;
        if (age <= RecentWindow) return AtlasRing.Recent;
        return AtlasRing.Paused;
    }

    public static string RingTitle(AtlasRing ring, bool spanish = false) => (ring, spanish) switch
    {
        (AtlasRing.Now, true) => "Ahora",
        (AtlasRing.Recent, true) => "Hace poco",
        (AtlasRing.Paused, true) => "En pausa",
        (AtlasRing.Now, false) => "Now",
        (AtlasRing.Recent, false) => "Recently",
        _ => "On hold"
    };

    public static string PairKey(string a, string b) =>
        string.CompareOrdinal(a, b) < 0 ? $"{a}|{b}" : $"{b}|{a}";

    public static (string A, string B)? ParsePair(string key)
    {
        var idx = key.IndexOf('|');
        if (idx <= 0 || idx >= key.Length - 1) return null;
        return (key[..idx], key[(idx + 1)..]);
    }

    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var decomposed = value.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var ch in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark)
                sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.ToString().Normalize(NormalizationForm.FormC);
    }

    public static bool ContainsWord(string normalizedWord, string normalizedText)
    {
        if (string.IsNullOrEmpty(normalizedWord) || string.IsNullOrEmpty(normalizedText))
            return false;
        var index = 0;
        while ((index = normalizedText.IndexOf(normalizedWord, index, StringComparison.Ordinal)) >= 0)
        {
            var beforeOk = index == 0 || !char.IsLetterOrDigit(normalizedText[index - 1]);
            var afterIndex = index + normalizedWord.Length;
            var afterOk = afterIndex >= normalizedText.Length || !char.IsLetterOrDigit(normalizedText[afterIndex]);
            if (beforeOk && afterOk) return true;
            index = afterIndex;
        }
        return false;
    }

    public static Dictionary<string, int> MentionCounts(
        IReadOnlyList<ProjectRecord> projects,
        IReadOnlyList<(string ProjectId, string Text)> texts,
        IReadOnlyList<string>? reserved = null)
    {
        var blocked = (reserved ?? ["Imba", "Imba Context", "Hall-e"]).Select(Normalize).ToArray();
        var normalizedProjects = projects.Select(p => (p.Id, Name: Normalize(p.Name))).ToArray();
        var searchable = new Dictionary<string, string>(StringComparer.Ordinal);

        foreach (var (id, name) in normalizedProjects)
        {
            if (name.Length < 4) continue;
            if (blocked.Any(b => b.Contains(name, StringComparison.Ordinal))) continue;
            var ambiguous = normalizedProjects.Any(other => other.Id != id && other.Name.Contains(name, StringComparison.Ordinal));
            if (!ambiguous) searchable[id] = name;
        }

        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var (projectId, rawText) in texts)
        {
            if (string.IsNullOrWhiteSpace(rawText)) continue;
            var text = Normalize(rawText);
            foreach (var (otherId, needle) in searchable)
            {
                if (otherId == projectId) continue;
                if (ContainsWord(needle, text))
                {
                    var key = PairKey(projectId, otherId);
                    counts[key] = counts.GetValueOrDefault(key) + 1;
                }
            }
        }
        return counts;
    }

    public static IReadOnlyList<AtlasEdge> BuildEdges(
        ISet<string> projectIds,
        IReadOnlyDictionary<string, int> mentions,
        IReadOnlyCollection<string> confirmed,
        IReadOnlyCollection<string> dismissed,
        bool spanish = false)
    {
        var confirmedSet = new HashSet<string>(confirmed, StringComparer.Ordinal);
        var dismissedSet = new HashSet<string>(dismissed, StringComparer.Ordinal);
        var keys = new SortedSet<string>(mentions.Keys, StringComparer.Ordinal);
        foreach (var key in confirmedSet) keys.Add(key);

        var edges = new List<AtlasEdge>();
        foreach (var key in keys)
        {
            if (ParsePair(key) is not { } pair) continue;
            if (pair.A == pair.B || !projectIds.Contains(pair.A) || !projectIds.Contains(pair.B)) continue;
            var isConfirmed = confirmedSet.Contains(key);
            if (!isConfirmed && dismissedSet.Contains(key)) continue;

            var reasons = new List<string>();
            if (mentions.TryGetValue(key, out var count) && count > 0)
            {
                reasons.Add(spanish
                    ? (count == 1 ? "Mencionados juntos en 1 nota" : $"Mencionados juntos en {count} notas")
                    : (count == 1 ? "Mentioned together in 1 note" : $"Mentioned together in {count} notes"));
            }
            edges.Add(new AtlasEdge(pair.A, pair.B, isConfirmed, reasons));
        }
        return edges;
    }

    public static double DefaultAngle(int index, int count, int ringIndex = 0)
    {
        var stagger = ringIndex switch
        {
            0 => -0.35,
            1 => 0.42,
            _ => -0.82
        };
        return -Math.PI / 2.0 + stagger + (index + 0.5) * 2.0 * Math.PI / Math.Max(count, 1);
    }

    public static double NodeRadius(double weight) =>
        15.0 + Math.Min(11.0, Math.Sqrt(Math.Max(0.0, weight)) * 2.4);

    public static string Initials(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "?";
        var words = new List<string>();
        var current = new StringBuilder();
        foreach (var ch in name)
        {
            if (char.IsLetterOrDigit(ch)) current.Append(ch);
            else if (current.Length > 0) { words.Add(current.ToString()); current.Clear(); }
        }
        if (current.Length > 0) words.Add(current.ToString());
        if (words.Count == 0) return "?";
        if (words.Count == 1)
            return words[0].Length >= 2 ? words[0][..2].ToUpperInvariant() : words[0].ToUpperInvariant();
        return string.Concat(char.ToUpperInvariant(words[0][0]), char.ToUpperInvariant(words[1][0]));
    }

    public static AtlasBoardSnapshot BuildBoard(LibraryStore library, AtlasStore atlas, DateTimeOffset? nowUtc = null, bool spanish = false)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var data = atlas.Load();
        var projects = library.ListProjects();
        var meetings = library.ListMeetings();

        var textsForMentions = new List<(string ProjectId, string Text)>();
        var meetingsByProject = new Dictionary<string, List<MeetingRecord>>(StringComparer.Ordinal);
        var unfiledCount = 0;
        var attentionCount = 0;
        var reviewIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var m in meetings)
        {
            if (m.Status is "recording-error" or "transcription-error")
            {
                attentionCount++;
                reviewIds.Add(m.Id);
            }

            if (string.IsNullOrWhiteSpace(m.ProjectId))
            {
                unfiledCount++;
                reviewIds.Add(m.Id);
                continue;
            }
            if (!meetingsByProject.TryGetValue(m.ProjectId, out var list))
            {
                list = [];
                meetingsByProject[m.ProjectId] = list;
            }
            list.Add(m);
        }

        var summaries = new List<AtlasProjectSummary>(projects.Count);
        foreach (var project in projects)
        {
            meetingsByProject.TryGetValue(project.Id, out var projectMeetings);
            projectMeetings ??= [];

            var transcriptsCount = 0;
            var notesCount = 0;
            DateTimeOffset? lastActivity = null;

            foreach (var m in projectMeetings)
            {
                if (lastActivity is null || m.CreatedUtc > lastActivity.Value)
                    lastActivity = m.CreatedUtc;

                var notes = library.GetNotes(m.Id);
                if (!string.IsNullOrWhiteSpace(notes))
                {
                    notesCount++;
                    textsForMentions.Add((project.Id, notes));
                }

                var transcript = library.GetTranscript(m.Id);
                if (!string.IsNullOrWhiteSpace(transcript))
                {
                    transcriptsCount++;
                    textsForMentions.Add((project.Id, transcript));
                }
            }

            data.Projects.TryGetValue(project.Id, out var meta);
            var area = meta?.Area;
            if (!string.IsNullOrWhiteSpace(area) && !data.Areas.Contains(area, StringComparer.Ordinal))
                area = null;

            summaries.Add(new AtlasProjectSummary(
                project.Id,
                project.Name,
                projectMeetings.Count,
                transcriptsCount,
                notesCount,
                lastActivity,
                ComputeRing(lastActivity, now),
                area,
                meta?.Phrase,
                meta?.Goal,
                meta?.Angle,
                meta?.Repositories ?? []));
        }

        var mentions = MentionCounts(projects, textsForMentions);
        var projectIdSet = new HashSet<string>(projects.Select(p => p.Id), StringComparer.Ordinal);
        var edges = BuildEdges(projectIdSet, mentions, data.ConfirmedConnections, data.DismissedConnections, spanish);

        return new AtlasBoardSnapshot(summaries, edges, data.Areas.ToArray(), meetings, unfiledCount, attentionCount, reviewIds.Count);
    }

    public static AtlasSearchResults SearchAll(LibraryStore library, AtlasBoardSnapshot board, string query)
    {
        var needle = Normalize(query);
        if (string.IsNullOrEmpty(needle))
            return new AtlasSearchResults([], [], [], []);

        var projectNames = board.Projects.ToDictionary(p => p.Id, p => p.Name, StringComparer.Ordinal);
        var projectHits = new List<AtlasSearchHit>();
        var meetingHits = new List<AtlasSearchHit>();
        var transcriptHits = new List<AtlasSearchHit>();
        var noteHits = new List<AtlasSearchHit>();

        foreach (var p in board.Projects)
        {
            if (Normalize(p.Name).Contains(needle, StringComparison.Ordinal)
                || Normalize(p.Area).Contains(needle, StringComparison.Ordinal)
                || Normalize(p.Phrase).Contains(needle, StringComparison.Ordinal))
            {
                var meetingWord = p.MeetingsCount == 1 ? "1 meeting" : $"{p.MeetingsCount} meetings";
                var sub = string.IsNullOrWhiteSpace(p.Area)
                    ? meetingWord
                    : $"{p.Area} · {meetingWord}";
                projectHits.Add(new AtlasSearchHit("project", p.Id, p.Name, sub, p.LastActivityUtc));
            }
        }

        foreach (var m in board.Meetings)
        {
            var projectName = m.ProjectId is not null && projectNames.TryGetValue(m.ProjectId, out var name) ? name : "No project";
            if (Normalize(m.Title).Contains(needle, StringComparison.Ordinal))
            {
                meetingHits.Add(new AtlasSearchHit("meeting", m.Id, m.Title, $"{projectName} · {m.DisplayDuration}", m.CreatedUtc));
            }

            var transcript = library.GetTranscript(m.Id);
            if (!string.IsNullOrWhiteSpace(transcript) && Normalize(transcript).Contains(needle, StringComparison.Ordinal))
            {
                transcriptHits.Add(new AtlasSearchHit("transcript", m.Id, m.Title, ExtractSnippet(transcript, query), m.CreatedUtc));
            }

            var notes = library.GetNotes(m.Id);
            if (!string.IsNullOrWhiteSpace(notes) && Normalize(notes).Contains(needle, StringComparison.Ordinal))
            {
                noteHits.Add(new AtlasSearchHit("note", m.Id, m.Title, ExtractSnippet(notes, query), m.CreatedUtc));
            }
        }

        return new AtlasSearchResults(transcriptHits, meetingHits, projectHits, noteHits);
    }

    private static string ExtractSnippet(string text, string query)
    {
        var compact = text.Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (compact.Length <= 110) return compact;
        var normText = Normalize(compact);
        var normQuery = Normalize(query);
        var idx = normText.IndexOf(normQuery, StringComparison.Ordinal);
        if (idx < 0) return compact[..107] + "…";
        var start = Math.Max(0, idx - 32);
        var length = Math.Min(105, compact.Length - start);
        var prefix = start > 0 ? "…" : "";
        var suffix = start + length < compact.Length ? "…" : "";
        return prefix + compact.Substring(start, length).Trim() + suffix;
    }
}

public sealed class AtlasStore
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNameCaseInsensitive = true };
    private readonly object _gate = new();
    private readonly string _filePath;

    public AtlasStore(string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        Directory.CreateDirectory(rootPath);
        _filePath = Path.Combine(Path.GetFullPath(rootPath), "atlas.json");
    }

    public AtlasData Load()
    {
        lock (_gate)
        {
            foreach (var candidate in new[] { _filePath, _filePath + ".bak" })
            {
                if (!File.Exists(candidate)) continue;
                try
                {
                    var parsed = JsonSerializer.Deserialize<AtlasData>(File.ReadAllText(candidate, Encoding.UTF8), Json);
                    if (parsed is not null) return NormalizeData(parsed);
                }
                catch (JsonException) { }
            }
            return new AtlasData();
        }
    }

    private static AtlasData NormalizeData(AtlasData raw)
    {
        var projects = new Dictionary<string, AtlasProjectMeta>(StringComparer.Ordinal);
        if (raw.Projects is not null)
        {
            foreach (var (key, meta) in raw.Projects)
            {
                if (string.IsNullOrWhiteSpace(key) || meta is null) continue;
                projects[key] = meta with { Repositories = meta.Repositories?.Where(r => !string.IsNullOrWhiteSpace(r)).ToList() ?? [] };
            }
        }
        return new AtlasData
        {
            Areas = raw.Areas?.Where(a => !string.IsNullOrWhiteSpace(a)).Distinct(StringComparer.Ordinal).ToList() ?? [],
            Projects = projects,
            ConfirmedConnections = raw.ConfirmedConnections?.Where(c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.Ordinal).ToList() ?? [],
            DismissedConnections = raw.DismissedConnections?.Where(d => !string.IsNullOrWhiteSpace(d)).Distinct(StringComparer.Ordinal).ToList() ?? []
        };
    }

    private bool IsValidJsonFile(string path)
    {
        if (!File.Exists(path)) return false;
        try { return JsonSerializer.Deserialize<AtlasData>(File.ReadAllText(path, Encoding.UTF8), Json) is not null; }
        catch (JsonException) { return false; }
    }

    public void Save(AtlasData data)
    {
        lock (_gate)
        {
            var normalized = NormalizeData(data);
            var json = JsonSerializer.Serialize(normalized, Json);
            var temp = _filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temp, json, Encoding.UTF8);
                // Preserve last known-good backup: never rotate a corrupt primary over a valid .bak.
                if (IsValidJsonFile(_filePath))
                    File.Copy(_filePath, _filePath + ".bak", overwrite: true);
                File.Move(temp, _filePath, overwrite: true);
            }
            finally
            {
                if (File.Exists(temp)) File.Delete(temp);
            }
        }
    }

    public string? AddArea(string name)
    {
        var clean = (name ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (clean.Length == 0) return null;
        if (clean.Length > 48) clean = clean[..48];
        lock (_gate)
        {
            var data = Load();
            if (data.Areas.Any(a => a.Equals(clean, StringComparison.OrdinalIgnoreCase)))
                return data.Areas.First(a => a.Equals(clean, StringComparison.OrdinalIgnoreCase));
            data.Areas.Add(clean);
            Save(data);
            return clean;
        }
    }

    public void RemoveArea(string name)
    {
        lock (_gate)
        {
            var data = Load();
            data.Areas.RemoveAll(a => a.Equals(name, StringComparison.Ordinal));
            foreach (var (id, meta) in data.Projects.ToArray())
            {
                if (string.Equals(meta.Area, name, StringComparison.Ordinal))
                    data.Projects[id] = meta with { Area = null };
            }
            Save(data);
        }
    }

    public void SetArea(string projectId, string? area)
    {
        lock (_gate)
        {
            var data = Load();
            if (!string.IsNullOrWhiteSpace(area) && !data.Areas.Contains(area, StringComparer.Ordinal))
                data.Areas.Add(area);
            var meta = data.Projects.GetValueOrDefault(projectId) ?? new AtlasProjectMeta();
            data.Projects[projectId] = meta with { Area = string.IsNullOrWhiteSpace(area) ? null : area };
            Save(data);
        }
    }

    public void SetPhrase(string projectId, string? phrase)
    {
        var clean = (phrase ?? "").Trim();
        if (clean.Length > 240) clean = clean[..240];
        lock (_gate)
        {
            var data = Load();
            var meta = data.Projects.GetValueOrDefault(projectId) ?? new AtlasProjectMeta();
            data.Projects[projectId] = meta with { Phrase = clean.Length == 0 ? null : clean };
            Save(data);
        }
    }

    public void SetGoal(string projectId, string? goal)
    {
        var clean = (goal ?? "").Trim();
        if (clean.Length > 200) clean = clean[..200];
        lock (_gate)
        {
            var data = Load();
            var meta = data.Projects.GetValueOrDefault(projectId) ?? new AtlasProjectMeta();
            data.Projects[projectId] = meta with { Goal = clean.Length == 0 ? null : clean };
            Save(data);
        }
    }

    public void SetAngle(string projectId, double angle)
    {
        if (!double.IsFinite(angle)) return;
        lock (_gate)
        {
            var data = Load();
            var meta = data.Projects.GetValueOrDefault(projectId) ?? new AtlasProjectMeta();
            data.Projects[projectId] = meta with { Angle = angle };
            Save(data);
        }
    }

    public void ConfirmConnection(string projectA, string projectB)
    {
        if (projectA == projectB) return;
        var key = AtlasLogic.PairKey(projectA, projectB);
        lock (_gate)
        {
            var data = Load();
            if (!data.ConfirmedConnections.Contains(key, StringComparer.Ordinal))
                data.ConfirmedConnections.Add(key);
            data.DismissedConnections.RemoveAll(k => k == key);
            Save(data);
        }
    }

    public void DismissConnection(string projectA, string projectB)
    {
        if (projectA == projectB) return;
        var key = AtlasLogic.PairKey(projectA, projectB);
        lock (_gate)
        {
            var data = Load();
            data.ConfirmedConnections.RemoveAll(k => k == key);
            if (!data.DismissedConnections.Contains(key, StringComparer.Ordinal))
                data.DismissedConnections.Add(key);
            Save(data);
        }
    }
}

public static class ImbaBrainSynthesizer
{
    public static ImbaBrainBrief SynthesizeMeeting(
        MeetingRecord meeting,
        string? projectName,
        string notes,
        string transcript,
        bool signedIn,
        string? accountEmail)
    {
        var lines = ExtractLines(notes).Concat(ExtractLines(transcript)).ToArray();
        var decisions = lines.Where(IsDecisionLine).Take(5).ToArray();
        var nextSteps = lines.Where(IsActionLine).Take(6).ToArray();
        var keyPoints = lines
            .Where(l => !decisions.Contains(l) && !nextSteps.Contains(l))
            .Take(5)
            .ToArray();

        if (keyPoints.Length == 0 && lines.Length > 0)
            keyPoints = lines.Take(3).ToArray();

        var scope = string.IsNullOrWhiteSpace(projectName) ? meeting.Title : $"{meeting.Title} · {projectName}";
        var status = signedIn
            ? $"Local synthesis · Signed in as {accountEmail ?? "Imba account"}. Cloud Imba Brain uses pilot credits when requested."
            : "Local offline synthesis · Sign in under Account to enable cloud Imba Brain with pilot session credits.";
        var footnote = "This summary is generated locally from your meeting notes and transcript. No API keys are stored in the Windows client, and nothing is uploaded automatically.";

        return new ImbaBrainBrief(scope, status, false, keyPoints, decisions, nextSteps, footnote);
    }

    public static ImbaBrainBrief SynthesizeProject(
        AtlasProjectSummary project,
        IReadOnlyList<MeetingRecord> projectMeetings,
        Func<string, string> getNotes,
        Func<string, string> getTranscript,
        bool signedIn,
        string? accountEmail)
    {
        var allLines = new List<string>();
        foreach (var m in projectMeetings.Take(8))
        {
            allLines.AddRange(ExtractLines(getNotes(m.Id)));
            allLines.AddRange(ExtractLines(getTranscript(m.Id)).Take(6));
        }

        var decisions = allLines.Where(IsDecisionLine).Distinct(StringComparer.OrdinalIgnoreCase).Take(5).ToArray();
        var nextSteps = allLines.Where(IsActionLine).Distinct(StringComparer.OrdinalIgnoreCase).Take(6).ToArray();
        var keyPoints = allLines
            .Where(l => !decisions.Contains(l) && !nextSteps.Contains(l))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(5)
            .ToArray();

        var status = signedIn
            ? $"Local project synthesis ({project.MeetingsCount} {(project.MeetingsCount == 1 ? "meeting" : "meetings")}) · Signed in as {accountEmail ?? "Imba account"}."
            : $"Local project synthesis ({project.MeetingsCount} {(project.MeetingsCount == 1 ? "meeting" : "meetings")}) · Sign in under Account for cloud Imba Brain.";
        var footnote = "Generated locally from files in this Windows profile. Private notes stay local unless you explicitly share a context excerpt.";

        return new ImbaBrainBrief(project.Name, status, false, keyPoints, decisions, nextSteps, footnote);
    }

    private static IEnumerable<string> ExtractLines(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) yield break;
        foreach (var raw in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = raw.Trim().TrimStart('-', '*', '•').Trim();
            if (trimmed.StartsWith("[ ] ", StringComparison.Ordinal)) trimmed = trimmed[4..].Trim();
            else if (trimmed.StartsWith("[x] ", StringComparison.OrdinalIgnoreCase)) trimmed = trimmed[4..].Trim();
            if (trimmed.Length >= 8) yield return trimmed;
        }
    }

    private static bool IsDecisionLine(string line) =>
        line.Contains("decision", StringComparison.OrdinalIgnoreCase)
        || line.Contains("decid", StringComparison.OrdinalIgnoreCase)
        || line.Contains("approved", StringComparison.OrdinalIgnoreCase)
        || line.Contains("acord", StringComparison.OrdinalIgnoreCase);

    private static bool IsActionLine(string line) =>
        line.Contains("next step", StringComparison.OrdinalIgnoreCase)
        || line.Contains("todo", StringComparison.OrdinalIgnoreCase)
        || line.Contains("action", StringComparison.OrdinalIgnoreCase)
        || line.Contains("follow up", StringComparison.OrdinalIgnoreCase)
        || line.Contains("pendiente", StringComparison.OrdinalIgnoreCase)
        || line.Contains("entregar", StringComparison.OrdinalIgnoreCase)
        || line.Contains("enviar", StringComparison.OrdinalIgnoreCase);
}
