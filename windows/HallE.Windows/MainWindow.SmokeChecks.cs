using HallE.Core;
using HallE.Windows.UI;
using NAudio.Wave;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace HallE.Windows;

public partial class MainWindow
{
    internal async Task VerifySmokeWelcomeAsync()
    {
        if (!_smokeMode || !OnboardingOverlay.IsVisible || _library.LoadSettings().OnboardingCompleted)
            throw new InvalidOperationException("Fresh isolated storage must show the welcome screen.");
        foreach (var button in new[] { OnboardingAccount, OnboardingContinue })
        {
            var center = button.TranslatePoint(new Point(button.ActualWidth / 2, button.ActualHeight / 2), this);
            if (!button.IsVisible || !button.IsEnabled || button.ActualWidth <= 0 || button.ActualHeight <= 0
                || InputHitTest(center) is not DependencyObject hit || (hit != button && !button.IsAncestorOf(hit)))
                throw new InvalidOperationException($"Welcome action is unreachable: {button.Content}");
        }
        OnboardingContinue.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        for (var i = 0; i < 200 && OnboardingOverlay.IsVisible; i++) await Task.Delay(25);
        if (OnboardingOverlay.IsVisible || !new LibraryStore(_library.RootPath).LoadSettings().OnboardingCompleted
            || StartRecordingButton.IsEnabled || _library.ListMeetings().Count != 0)
            throw new InvalidOperationException("Welcome did not persist a clean, idle local library.");
    }

    internal async Task VerifySmokeMeetingRefreshAsync()
    {
        if (!_smokeMode) throw new InvalidOperationException("This check requires isolated smoke-test storage.");
        var meeting = _library.CreateMeeting("Installation check", null, "en-US", CaptureMode.Microphone);
        _library.UpdateMeeting(meeting.Id, fresh => fresh with { Status = "recording" });
        await OpenMeetingDetailAsync(meeting);
        if (PlayPauseButton.IsEnabled || TranscribeButton.IsEnabled)
            throw new InvalidOperationException("An active recording must not be playable or transcribable.");

        using (var writer = new WaveFileWriter(_library.GetAudioPath(meeting.Id), new WaveFormat(48000, 16, 1)))
            writer.Write(new byte[9600], 0, 9600);
        _library.UpdateMeeting(meeting.Id, fresh => fresh with { Status = "ready", DurationSeconds = 0.1 });
        const string notes = "Synthetic installation check. No microphone or cloud provider was used.";
        if (CancelTranscriptionButton.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Idle transcription should not offer cancellation.");
        SetTranscriptionUi(running: true);
        if (CancelTranscriptionButton.Visibility != Visibility.Visible || TranscribeButton.Visibility != Visibility.Collapsed)
            throw new InvalidOperationException("Only cancellation should be visible while transcribing.");
        SetTranscriptionUi(running: false);
        if (CancelTranscriptionButton.Visibility != Visibility.Collapsed || TranscribeButton.Visibility != Visibility.Visible)
            throw new InvalidOperationException("Transcription action was not restored.");
        NotesTextBox.Text = notes;
        _library.SaveTranscript(meeting.Id, "Synthetic transcript for startup verification.");
        await RefreshMeetingsAsync(meeting.Id);

        if (_selectedMeeting?.Status != "ready" || !PlayPauseButton.IsEnabled || !TranscribeButton.IsEnabled
            || NotesTextBox.Text != notes || _library.GetNotes(meeting.Id) != notes
            || TranscriptTextBox.Text != _library.GetTranscript(meeting.Id))
            throw new InvalidOperationException("The completed recording did not refresh correctly or preserve notes.");

        NotesTextBox.Text = notes + " Notes were edited and saved again.";
        await RefreshMeetingsAsync(meeting.Id);
        if (NotesTextBox.Text != _library.GetNotes(meeting.Id))
            throw new InvalidOperationException("A repeated meeting refresh lost the current notes.");
    }

    /// <summary>
    /// Seeds synthetic Atlas data (zero personal info, zero devices, zero network),
    /// exercises every Atlas view and action, and captures real WPF PNG screenshots.
    /// </summary>
    internal async Task<string[]> CaptureAtlasSmokeGalleryAsync(string galleryDir)
    {
        if (!_smokeMode) throw new InvalidOperationException("Gallery capture requires isolated smoke-test storage.");
        Directory.CreateDirectory(galleryDir);
        var captured = new List<string>();
        var app = Application.Current;
        var originalTheme = ThemeManager.Current;

        async Task CaptureCurrentAsync(string fileName)
        {
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            UpdateLayout();
            var content = (FrameworkElement)Content;
            var w = Math.Max(1, (int)Math.Ceiling(content.ActualWidth));
            var h = Math.Max(1, (int)Math.Ceiling(content.ActualHeight));
            var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(content);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            var path = Path.Combine(galleryDir, fileName);
            using (var fs = File.Create(path)) enc.Save(fs);
            captured.Add(fileName);
        }

        async Task CaptureWindowAsync(Window wnd, string fileName, double width, double height)
        {
            wnd.Width = width;
            wnd.Height = height;
            wnd.WindowStartupLocation = WindowStartupLocation.Manual;
            wnd.Left = -32000;
            wnd.Top = -32000;
            wnd.ShowActivated = false;
            wnd.Show();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            wnd.UpdateLayout();
            var root = (FrameworkElement)wnd.Content;
            var w = Math.Max(1, (int)Math.Ceiling(root.ActualWidth > 0 ? root.ActualWidth : width));
            var h = Math.Max(1, (int)Math.Ceiling(root.ActualHeight > 0 ? root.ActualHeight : height));
            var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(root);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            var path = Path.Combine(galleryDir, fileName);
            using (var fs = File.Create(path)) enc.Save(fs);
            wnd.Close();
            captured.Add(fileName);
        }

        try
        {
            // Seed synthetic workspace projects, areas, meetings, notes, transcripts & links
            var now = DateTimeOffset.UtcNow;
            var pAtlas = _library.CreateProject("Atlas Windows");
            var pPilot = _library.CreateProject("Pilot Rollout");
            var pDesign = _library.CreateProject("Design System");
            var pResearch = _library.CreateProject("Field Research");
            var pArchive = _library.CreateProject("Legacy Notes");

            _atlas.AddArea("Product");
            _atlas.AddArea("Operations");
            _atlas.SetArea(pAtlas.Id, "Product");
            _atlas.SetArea(pDesign.Id, "Product");
            _atlas.SetArea(pPilot.Id, "Operations");
            _atlas.SetArea(pResearch.Id, "Operations");
            _atlas.SetPhrase(pAtlas.Id, "Unified desktop workspace with macOS Atlas parity and local-first privacy.");
            _atlas.SetPhrase(pPilot.Id, "Closed pilot onboarding and session-scoped cloud credits.");
            _atlas.ConfirmConnection(pAtlas.Id, pDesign.Id);

            var m1 = _library.CreateMeeting("Weekly Atlas sync", pAtlas.Id, "en-US", CaptureMode.MicrophoneAndSystem);
            using (var writer = new WaveFileWriter(_library.GetAudioPath(m1.Id), new WaveFormat(48000, 16, 1)))
                writer.Write(new byte[9600], 0, 9600);
            _library.UpdateMeeting(m1.Id, f => f with { CreatedUtc = now.AddHours(-3), DurationSeconds = 1920, Status = "ready", TranscriptProvider = "ElevenLabs · Imba account" });
            _library.SaveNotes(m1.Id,
                "Decision: align Windows top bar and orbit canvas with macOS Atlas.\n" +
                "Next step: verify Pilot Rollout accessibility in Dark, Light, and High Contrast.\n" +
                "Action: keep private notes local unless explicitly shared.");
            _library.SaveTranscript(m1.Id,
                "Speaker 1: Let us review the Atlas Windows layout against macOS.\n" +
                "Speaker 2: The orbit rings and compact top bar match Design System tokens cleanly.\n" +
                "Speaker 1: Pilot Rollout users can sign in with Google and use app credits under their own session.");

            var m2 = _library.CreateMeeting("Pilot feedback session", pPilot.Id, "es-CL", CaptureMode.MicrophoneAndSystem);
            _library.UpdateMeeting(m2.Id, f => f with { CreatedUtc = now.AddDays(-4), DurationSeconds = 1380, Status = "ready" });
            _library.SaveNotes(m2.Id, "Acordado: revisar permisos de micrófono y flujo de importación.");
            _library.SaveTranscript(m2.Id, "Hablante 1: Probamos la búsqueda global y funcionó sin retraso.");

            var m3 = _library.CreateMeeting("Typography & contrast audit", pDesign.Id, "en-US", CaptureMode.Microphone);
            _library.UpdateMeeting(m3.Id, f => f with { CreatedUtc = now.AddDays(-52), DurationSeconds = 960, Status = "ready" });
            _library.SaveNotes(m3.Id, "Decision: 7px control radius and 1px hairlines across all panes.");

            var m4 = _library.CreateMeeting("User interview notes", pResearch.Id, "en-US", CaptureMode.Microphone);
            _library.UpdateMeeting(m4.Id, f => f with { CreatedUtc = now.AddDays(-75), DurationSeconds = 2100, Status = "ready" });

            await RefreshProjectsAsync();
            await RefreshMeetingsAsync(m1.Id);
            await RefreshAtlasBoardAsync();

            // 1. Welcome Light & Dark (over clean Atlas Map)
            SetWorkspaceView(WorkspaceViewMode.Map);
            AtlasMap.Kind = AtlasMapKind.Orbit;
            ThemeManager.Apply(app, AppTheme.GrafitoDark);
            OnboardingOverlay.Visibility = Visibility.Visible;
            await CaptureCurrentAsync("01-welcome-dark.png");
            ThemeManager.Apply(app, AppTheme.GrafitoLight);
            AtlasMap.Render();
            await CaptureCurrentAsync("01-welcome-light.png");
            OnboardingOverlay.Visibility = Visibility.Collapsed;

            // 2. Map (Orbit Dark, Light + Areas Dark)
            ThemeManager.Apply(app, AppTheme.GrafitoDark);
            OnAtlasProjectSelected(null);
            SetWorkspaceView(WorkspaceViewMode.Map);
            AtlasMap.Kind = AtlasMapKind.Orbit;
            await CaptureCurrentAsync("02-map-dark.png");

            ThemeManager.Apply(app, AppTheme.GrafitoLight);
            AtlasMap.Render();
            await CaptureCurrentAsync("02-map-light.png");

            ThemeManager.Apply(app, AppTheme.GrafitoDark);
            AtlasMap.Kind = AtlasMapKind.Areas;
            await CaptureCurrentAsync("02-map-areas-dark.png");
            AtlasMap.Kind = AtlasMapKind.Orbit;

            // 3. Catalogue (Dark & Light) + Global Search (Dark)
            SetWorkspaceView(WorkspaceViewMode.Catalog);
            await CaptureCurrentAsync("03-catalog-dark.png");
            ThemeManager.Apply(app, AppTheme.GrafitoLight);
            await CaptureCurrentAsync("03-catalog-light.png");

            ThemeManager.Apply(app, AppTheme.GrafitoDark);
            SearchTextBox.Text = "Pilot";
            RenderGlobalSearch();
            if (SearchResultsView.Visibility != Visibility.Visible)
                throw new InvalidOperationException("Global search results view did not open.");
            await CaptureCurrentAsync("03-search-dark.png");
            SearchTextBox.Text = "";
            RenderGlobalSearch();

            // 4. Project Sheet (Dark & Light)
            SetWorkspaceView(WorkspaceViewMode.Map);
            OnAtlasProjectSelected(pAtlas.Id);
            if (ProjectSheet.Visibility != Visibility.Visible)
                throw new InvalidOperationException("Project sheet did not open on project selection.");
            await CaptureCurrentAsync("04-project-dark.png");
            ThemeManager.Apply(app, AppTheme.GrafitoLight);
            AtlasMap.Render();
            await CaptureCurrentAsync("04-project-light.png");
            OnAtlasProjectSelected(null);

            // 5. Library view (Dark)
            ThemeManager.Apply(app, AppTheme.GrafitoDark);
            SetWorkspaceView(WorkspaceViewMode.Library);
            await CaptureCurrentAsync("05-library-dark.png");

            // 6. Recording Prepared, Active, Paused (synthetic UI state, zero audio device)
            OpenRecordingPrepView();
            RecordTitleTextBox.Text = "Product review";
            SelectProjectOption(RecordProjectComboBox, pAtlas.Id, preferAll: false);
            await CaptureCurrentAsync("06-recording-prepared-dark.png");

            SetWorkspaceView(WorkspaceViewMode.Map);
            _smokeSyntheticRecording = true;
            _smokeSyntheticPaused = false;
            RecordingTimerTextBlock.Text = "01:20";
            RecordingStateTextBlock.Text = "Recording microphone + computer audio · Product review";
            RecordingLevelProgressBar.Value = 62;
            UpdateRecordingChrome();
            await CaptureCurrentAsync("06-recording-active-dark.png");

            _smokeSyntheticPaused = true;
            RecordingStateTextBlock.Text = "Recording paused · Product review";
            UpdateRecordingChrome();
            await CaptureCurrentAsync("06-recording-paused-dark.png");

            _smokeSyntheticRecording = false;
            _smokeSyntheticPaused = false;
            RecordingLevelProgressBar.Value = 0;
            UpdateRecordingChrome();

            // 7. Meeting Detail + Notes (Dark & Light)
            await OpenMeetingDetailAsync(m1);
            MeetingDetailsTabControl.SelectedIndex = 0;
            await CaptureCurrentAsync("07-meeting-detail-notes-dark.png");
            ThemeManager.Apply(app, AppTheme.GrafitoLight);
            await CaptureCurrentAsync("07-meeting-detail-notes-light.png");

            // 8. Meeting Transcript (Dark)
            ThemeManager.Apply(app, AppTheme.GrafitoDark);
            MeetingDetailsTabControl.SelectedIndex = 1;
            await CaptureCurrentAsync("08-meeting-transcript-dark.png");

            // 9. Imba Brain (Meeting tab + Workspace view)
            MeetingDetailsTabControl.SelectedIndex = 2;
            RenderMeetingBrain(m1);
            await CaptureCurrentAsync("09-imba-brain-dark.png");

            // 10. Account window (offline synthetic preview, zero network)
            var accountWin = new AccountWindow(_library, null, offlinePreview: true);
            await CaptureWindowAsync(accountWin, "10-account-dark.png", 720, 680);

            // 11. Import history / OnboardingHubWindow (offline synthetic preview, zero network)
            var importWin = new OnboardingHubWindow(_library, offlinePreview: true);
            await CaptureWindowAsync(importWin, "11-import-dark.png", 760, 680);

            // 12. Settings window (Dark & Light)
            var settingsDark = new SettingsWindow(_library, _credentials, _transcriptionService);
            await CaptureWindowAsync(settingsDark, "12-settings-dark.png", 740, 720);
            ThemeManager.Apply(app, AppTheme.GrafitoLight);
            var settingsLight = new SettingsWindow(_library, _credentials, _transcriptionService);
            await CaptureWindowAsync(settingsLight, "12-settings-light.png", 740, 720);

            // 13. Compact viewport (1000x620, Dark)
            ThemeManager.Apply(app, AppTheme.GrafitoDark);
            var origW = Width;
            var origH = Height;
            Width = 1000;
            Height = 620;
            SetWorkspaceView(WorkspaceViewMode.Map);
            AtlasMap.Kind = AtlasMapKind.Orbit;
            OnAtlasProjectSelected(pAtlas.Id);
            await CaptureCurrentAsync("13-compact-dark.png");
            OnAtlasProjectSelected(null);
            Width = origW;
            Height = origH;

            // Leave flagship Atlas Map (Dark) active for installed-startup.png
            SetWorkspaceView(WorkspaceViewMode.Map);
            AtlasMap.Kind = AtlasMapKind.Orbit;
            AtlasMap.Render();
            return captured.ToArray();
        }
        finally
        {
            _smokeSyntheticRecording = false;
            _smokeSyntheticPaused = false;
            UpdateRecordingChrome();
            ThemeManager.Apply(app, originalTheme);
            UpdateLayout();
        }
    }

    private static readonly (string Foreground, string Background)[] SmokeTextPairs =
    [
        ("TextBrush", "BackgroundBrush"), ("TextBrush", "TopBarBrush"), ("TextBrush", "PanelBrush"), ("TextBrush", "PanelRaisedBrush"),
        ("MutedTextBrush", "BackgroundBrush"), ("MutedTextBrush", "TopBarBrush"), ("MutedTextBrush", "PanelBrush"), ("MutedTextBrush", "PanelRaisedBrush"),
        ("InkBrush", "PaperBrush"), ("DangerBrush", "PanelBrush"), ("DangerBrush", "BackgroundBrush"),
        ("DangerBrush", "DangerBackgroundBrush"), ("WarningBrush", "WarningBackgroundBrush")
    ];

    private static readonly (string Foreground, string Background)[] SmokeInteractivePairs =
    [
        ("FieldBorderBrush", "PanelBrush"), ("FieldBorderBrush", "BackgroundBrush"), ("FieldBorderBrush", "PanelRaisedBrush"),
        ("FocusBrush", "PanelBrush"), ("FocusBrush", "BackgroundBrush"),
        ("MintBrush", "PanelBrush"), ("MintBrush", "BackgroundBrush")
    ];

    internal void VerifySmokeThemeContrast()
    {
        if (!_smokeMode) throw new InvalidOperationException("This check requires isolated smoke-test storage.");
        var app = Application.Current;
        var original = ThemeManager.Current;
        var originalView = _viewMode;
        try
        {
            foreach (var theme in new[] { AppTheme.GrafitoDark, AppTheme.GrafitoLight, AppTheme.HighContrast })
            {
                VerifySmokePalette(theme, ThemeManager.ColorsFor(theme));
                ThemeManager.Apply(app, theme);
                VerifySmokeRenderedContrast(theme);
            }
        }
        finally
        {
            ThemeManager.Apply(app, original);
            SetWorkspaceView(originalView);
            UpdateLayout();
        }
    }

    private static void VerifySmokePalette(AppTheme theme, IReadOnlyDictionary<string, Color> colors)
    {
        foreach (var key in ThemeManager.BrushKeys)
            if (!colors.ContainsKey(key))
                throw new InvalidOperationException($"{theme} is missing the {key} colour.");

        static void Require(AppTheme theme, IReadOnlyDictionary<string, Color> colors, (string Foreground, string Background) pair, double minimum)
        {
            var contrast = ThemeManager.Contrast(colors[pair.Foreground], colors[pair.Background]);
            if (contrast < minimum)
                throw new InvalidOperationException($"{theme}: {pair.Foreground} on {pair.Background} is {contrast:F2}:1 (needs {minimum}:1).");
        }
        foreach (var pair in SmokeTextPairs) Require(theme, colors, pair, 4.5);
        foreach (var pair in SmokeInteractivePairs) Require(theme, colors, pair, 3.0);

        if (theme == AppTheme.HighContrast && colors["WarningBrush"] == colors["TextBrush"])
            throw new InvalidOperationException("High Contrast warnings must use a system colour distinct from body text.");
    }

    private void VerifySmokeRenderedContrast(AppTheme theme)
    {
        SetWorkspaceView(WorkspaceViewMode.MeetingDetail);
        UpdateLayout();

        foreach (var button in new[] { NewProjectButton, TranscribeButton, DeleteAudioButton })
        {
            if (button.Template.FindName("Border", button) is not Border border)
                throw new InvalidOperationException("The button template did not render its background.");
            VerifySmokeLabelContrast(button, (string)button.Content, border.Background, theme);
            if (button.Template.FindName("FocusRing", button) is not Border ring || ring.BorderBrush is not SolidColorBrush)
                throw new InvalidOperationException("The button template did not render its focus ring.");
        }

        var originalSelection = MeetingDetailsTabControl.SelectedIndex;
        try
        {
            for (var selected = 0; selected < MeetingDetailsTabControl.Items.Count; selected++)
            {
                MeetingDetailsTabControl.SelectedIndex = selected;
                UpdateLayout();
                foreach (TabItem tab in MeetingDetailsTabControl.Items)
                {
                    if (tab.Template.FindName("TabBorder", tab) is not Border border)
                        throw new InvalidOperationException("The tab template did not render its background.");
                    VerifySmokeLabelContrast(tab, (string)tab.Header, border.Background, theme);
                }
            }
        }
        finally
        {
            MeetingDetailsTabControl.SelectedIndex = originalSelection;
            UpdateLayout();
        }
    }

    private static void VerifySmokeLabelContrast(DependencyObject root, string text, Brush background, AppTheme theme)
    {
        var label = SmokeVisualDescendants<TextBlock>(root).FirstOrDefault(block => block.Text == text)
            ?? throw new InvalidOperationException($"The rendered label '{text}' was not found.");
        if (label.Foreground is not SolidColorBrush foreground || background is not SolidColorBrush surface
            || foreground.Color.A != 255 || surface.Color.A != 255)
            throw new InvalidOperationException($"The label '{text}' requires opaque theme colors.");

        var contrast = ThemeManager.Contrast(foreground.Color, surface.Color);
        if (contrast < 4.5)
            throw new InvalidOperationException($"{theme}: the rendered label '{text}' has insufficient contrast ({contrast:F2}:1).");
    }

    private static IEnumerable<T> SmokeVisualDescendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            var child = VisualTreeHelper.GetChild(root, index);
            if (child is T match) yield return match;
            foreach (var descendant in SmokeVisualDescendants<T>(child)) yield return descendant;
        }
    }
}
