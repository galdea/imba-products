using HallE.Core;

namespace HallE.Core.Tests;

internal static class AtlasEngineChecks
{
    public static void Run(Action<bool, string> check, string root)
    {
        var atlasRoot = Path.Combine(root, "atlas-engine-checks");
        Directory.CreateDirectory(atlasRoot);
        var library = new LibraryStore(atlasRoot);
        var atlas = new AtlasStore(atlasRoot);

        var now = new DateTimeOffset(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);
        check(AtlasLogic.ComputeRing(now.AddDays(-5), now) == AtlasRing.Now, "Atlas places recent 30-day activity in Now ring");
        check(AtlasLogic.ComputeRing(now.AddDays(-60), now) == AtlasRing.Recent, "Atlas places 31-120 day activity in Recently ring");
        check(AtlasLogic.ComputeRing(now.AddDays(-180), now) == AtlasRing.Paused, "Atlas places older activity in On hold ring");
        check(AtlasLogic.ComputeRing(null, now) == AtlasRing.Paused, "Atlas places projects without activity in On hold ring");

        check(AtlasLogic.Initials("Atlas Launch") == "AL", "Atlas computes two-word initials");
        check(AtlasLogic.Initials("Producto") == "PR", "Atlas computes single-word initials");
        check(AtlasLogic.PairKey("b", "a") == "a|b", "Atlas connection pair keys are order-independent");

        var alpha = library.CreateProject("Atlas Design");
        var beta = library.CreateProject("Pilot Rollout");
        var gamma = library.CreateProject("Legacy Archive");

        var m1 = library.CreateMeeting("Weekly sync", alpha.Id, "en-US", CaptureMode.MicrophoneAndSystem);
        library.SaveMeeting(m1 with { CreatedUtc = now.AddDays(-2), DurationSeconds = 1800 });
        library.SaveNotes(m1.Id, "Decision: ship unified Atlas layout.\nNext step: align Pilot Rollout metrics.");
        library.SaveTranscript(m1.Id, "Speaker 1: Pilot Rollout feedback looks solid.");

        var m2 = library.CreateMeeting("Pilot kickoff", beta.Id, "es-CL", CaptureMode.Microphone);
        library.SaveMeeting(m2 with { CreatedUtc = now.AddDays(-45), DurationSeconds = 900 });
        library.SaveNotes(m2.Id, "Pendiente: revisar acceso por sesión.");

        var unfiled = library.CreateMeeting("Quick voice note", null, "en-US", CaptureMode.Microphone);
        library.SaveMeeting(unfiled with { CreatedUtc = now.AddDays(-1), Status = "transcription-error" });

        check(atlas.AddArea("Product") == "Product", "Atlas stores new area");
        atlas.SetArea(alpha.Id, "Product");
        atlas.SetPhrase(alpha.Id, "Unified cross-platform Atlas workspace.");
        atlas.SetGoal(alpha.Id, "Parity with macOS");
        atlas.SetAngle(alpha.Id, 0.75);

        var board = AtlasLogic.BuildBoard(library, atlas, now);
        check(board.Projects.Count == 3, "Atlas board lists all projects");
        check(board.UnfiledCount == 1, "Atlas counts recordings without a project");
        check(board.AttentionCount == 1, "Atlas counts meetings needing attention");

        var alphaSummary = board.Projects.Single(p => p.Id == alpha.Id);
        var betaSummary = board.Projects.Single(p => p.Id == beta.Id);
        var gammaSummary = board.Projects.Single(p => p.Id == gamma.Id);
        check(alphaSummary.Ring == AtlasRing.Now && betaSummary.Ring == AtlasRing.Recent && gammaSummary.Ring == AtlasRing.Paused,
            "Atlas classifies projects into Now, Recently, and On hold rings");
        check(alphaSummary.Area == "Product" && alphaSummary.Phrase == "Unified cross-platform Atlas workspace.",
            "Atlas preserves area and phrase metadata");
        check(board.Edges.Count == 1 && !board.Edges[0].Confirmed && board.Edges[0].Touches(alpha.Id) && board.Edges[0].Touches(beta.Id),
            "Atlas suggests connections from project mentions in notes and transcripts");

        atlas.ConfirmConnection(alpha.Id, beta.Id);
        var confirmedBoard = AtlasLogic.BuildBoard(library, atlas, now);
        check(confirmedBoard.Edges.Count == 1 && confirmedBoard.Edges[0].Confirmed,
            "Confirming an Atlas connection promotes it from suggested to connected");

        atlas.DismissConnection(alpha.Id, beta.Id);
        var dismissedBoard = AtlasLogic.BuildBoard(library, atlas, now);
        check(dismissedBoard.Edges.Count == 0, "Dismissing an Atlas connection hides it");

        var search = AtlasLogic.SearchAll(library, confirmedBoard, "pilot");
        check(search.Projects.Count == 1 && search.Meetings.Count == 1 && search.Transcripts.Count == 1 && search.Notes.Count == 1,
            "Atlas global search groups projects, meetings, transcripts, and notes");

        var brain = ImbaBrainSynthesizer.SynthesizeMeeting(
            m1, alpha.Name, library.GetNotes(m1.Id), library.GetTranscript(m1.Id), signedIn: false, accountEmail: null);
        check(brain.Decisions.Count == 1 && brain.NextSteps.Count == 1 && !brain.CloudCreditsReady,
            "Imba Brain synthesizes local decisions and next steps while reporting offline session state");

        // Regression tests for Astra audit findings:
        check(board.ReviewCount == 1, "Atlas ReviewCount deduplicates unfiled meetings that also need attention");
        check(Math.Abs(AtlasLogic.DefaultAngle(0, 2, 0) - AtlasLogic.DefaultAngle(0, 2, 1)) > 0.2,
            "Atlas staggers ring starting angles so 2-project rings do not align horizontally");

        var recoveryRoot = Path.Combine(root, "atlas-recovery-checks");
        var recoveryStore = new AtlasStore(recoveryRoot);
        recoveryStore.AddArea("KnownGood");
        recoveryStore.AddArea("SecondSave");
        File.WriteAllText(Path.Combine(recoveryRoot, "atlas.json"), "{corrupt");
        check(recoveryStore.Load().Areas.Contains("KnownGood"), "Atlas recovers from corrupt primary via .bak");
        recoveryStore.AddArea("RecoveredEdit");
        check(!File.ReadAllText(Path.Combine(recoveryRoot, "atlas.json.bak")).Contains("{corrupt"),
            "Saving after corrupt primary recovery does not overwrite valid .bak with corrupt primary");

        File.WriteAllText(Path.Combine(recoveryRoot, "atlas.json"), "{\"Areas\":null,\"Projects\":null,\"ConfirmedConnections\":null,\"DismissedConnections\":null}");
        var nullSafe = recoveryStore.Load();
        check(nullSafe.Areas is not null && nullSafe.Projects is not null,
            "Malformed null collections in atlas.json normalize safely without NullReferenceException");
    }
}
