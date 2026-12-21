using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HallE.Core;
using HallE.Windows.Services;
using HallE.Windows.UI;

namespace HallE.Windows;

public partial class MainWindow
{
    internal enum WorkspaceViewMode { Map, Catalog, Library, RecordingPrep, MeetingDetail, ImbaBrain }

    private AtlasStore _atlas = null!;
    private AtlasBoardSnapshot? _board;
    private WorkspaceViewMode _viewMode = WorkspaceViewMode.Map;
    private WorkspaceViewMode _returnMode = WorkspaceViewMode.Map;
    private string? _selectedProjectId;
    private int _atlasRefreshVersion;
    private bool _smokeSyntheticRecording;
    private bool _smokeSyntheticPaused;

    private void InitializeAtlas(string storageRoot)
    {
        _atlas = new AtlasStore(storageRoot);

        AtlasMap.ProjectSelected += OnAtlasProjectSelected;
        AtlasMap.AreaAdded += name =>
        {
            _atlas.AddArea(name);
            _ = RefreshAtlasBoardAsync();
        };
        AtlasMap.AreaRemoved += name =>
        {
            var confirm = MessageBox.Show(this, $"Delete area “{name}”? Projects in it will move to No area.",
                "Delete area", MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No);
            if (confirm != MessageBoxResult.Yes) return;
            _atlas.RemoveArea(name);
            _ = RefreshAtlasBoardAsync();
        };

        AtlasCatalog.ProjectSelected += OnAtlasProjectSelected;

        ProjectSheet.Closed += () => OnAtlasProjectSelected(null);
        ProjectSheet.ProjectSelected += id => OnAtlasProjectSelected(id);
        ProjectSheet.AreaChanged += (projectId, area) =>
        {
            _atlas.SetArea(projectId, area);
            _ = RefreshAtlasBoardAsync();
        };
        ProjectSheet.PhraseChanged += (projectId, phrase) =>
        {
            _atlas.SetPhrase(projectId, phrase);
            _ = RefreshAtlasBoardAsync();
        };
        ProjectSheet.ConnectionConfirmed += (a, b) =>
        {
            _atlas.ConfirmConnection(a, b);
            _ = RefreshAtlasBoardAsync();
        };
        ProjectSheet.ConnectionDismissed += (a, b) =>
        {
            _atlas.DismissConnection(a, b);
            _ = RefreshAtlasBoardAsync();
        };
        ProjectSheet.MeetingOpened += async meetingId =>
        {
            var m = _board?.Meetings.FirstOrDefault(x => x.Id == meetingId);
            if (m is not null)
                await OpenMeetingDetailAsync(m);
        };
        ProjectSheet.OpenImbaBrainRequested += projectId => OpenImbaBrainView(projectId);
        ProjectSheet.RecordInProjectRequested += projectId =>
        {
            SelectProjectOption(RecordProjectComboBox, projectId, preferAll: false);
            OpenRecordingPrepView();
        };
    }

    internal async Task RefreshAtlasBoardAsync()
    {
        var version = ++_atlasRefreshVersion;
        var snapshot = await Task.Run(() => AtlasLogic.BuildBoard(_library, _atlas));
        if (version != _atlasRefreshVersion)
            return;
        _board = snapshot;

        if (_selectedProjectId is not null && !snapshot.Projects.Any(p => p.Id == _selectedProjectId))
            _selectedProjectId = null;

        var trayCount = snapshot.ReviewCount;
        LibraryCountTextBlock.Text = (trayCount > 0 ? trayCount : snapshot.Meetings.Count).ToString(CultureInfo.InvariantCulture);

        AtlasMap.Update(snapshot, _selectedProjectId);
        AtlasCatalog.Update(snapshot, _selectedProjectId);
        UpdateProjectSheetVisibility();

        if (!string.IsNullOrWhiteSpace(SearchTextBox.Text) && _viewMode is WorkspaceViewMode.Map or WorkspaceViewMode.Catalog)
            RenderGlobalSearch();

        if (_viewMode == WorkspaceViewMode.MeetingDetail && _selectedMeeting is not null)
            RenderMeetingBrain(_selectedMeeting);
    }

    private void OnAtlasProjectSelected(string? projectId)
    {
        _selectedProjectId = projectId;
        if (_board is not null)
        {
            AtlasMap.Update(_board, _selectedProjectId);
            AtlasCatalog.Update(_board, _selectedProjectId);
        }
        UpdateProjectSheetVisibility();
    }

    private void UpdateProjectSheetVisibility()
    {
        if (_selectedProjectId is not null && _board is not null
            && _board.Projects.FirstOrDefault(p => p.Id == _selectedProjectId) is { } summary)
        {
            ProjectSheet.Update(summary, _board);
            ProjectSheet.Visibility = Visibility.Visible;
        }
        else
        {
            ProjectSheet.Visibility = Visibility.Collapsed;
        }
    }

    internal void SetWorkspaceView(WorkspaceViewMode mode)
    {
        if (mode is WorkspaceViewMode.Map or WorkspaceViewMode.Catalog or WorkspaceViewMode.Library)
            _returnMode = mode;

        _viewMode = mode;
        var hasSearch = !string.IsNullOrWhiteSpace(SearchTextBox.Text);

        SearchResultsView.Visibility = hasSearch && mode is WorkspaceViewMode.Map or WorkspaceViewMode.Catalog ? Visibility.Visible : Visibility.Collapsed;
        WorkspaceCanvasGrid.Visibility = !hasSearch && mode is WorkspaceViewMode.Map or WorkspaceViewMode.Catalog ? Visibility.Visible : Visibility.Collapsed;
        AtlasMap.Visibility = mode == WorkspaceViewMode.Map ? Visibility.Visible : Visibility.Collapsed;
        AtlasCatalog.Visibility = mode == WorkspaceViewMode.Catalog ? Visibility.Visible : Visibility.Collapsed;
        LibraryView.Visibility = mode == WorkspaceViewMode.Library ? Visibility.Visible : Visibility.Collapsed;
        RecordingPrepView.Visibility = mode == WorkspaceViewMode.RecordingPrep ? Visibility.Visible : Visibility.Collapsed;
        MeetingDetailView.Visibility = mode == WorkspaceViewMode.MeetingDetail ? Visibility.Visible : Visibility.Collapsed;
        ImbaBrainView.Visibility = mode == WorkspaceViewMode.ImbaBrain ? Visibility.Visible : Visibility.Collapsed;

        if (TryFindResource("SegmentedButtonActive") is Style active && TryFindResource("SegmentedButton") is Style inactive)
        {
            NavMapButton.Style = mode == WorkspaceViewMode.Map && !hasSearch ? active : inactive;
            NavCatalogButton.Style = mode == WorkspaceViewMode.Catalog && !hasSearch ? active : inactive;
        }

        if (mode == WorkspaceViewMode.Map)
            AtlasMap.Render();
    }

    private async Task OpenMeetingDetailAsync(MeetingRecord meeting)
    {
        var loaded = await SwitchMeetingAsync(meeting, reload: true);
        if (!loaded || _selectedMeeting?.Id != meeting.Id)
            return;

        if (_viewMode is WorkspaceViewMode.Map or WorkspaceViewMode.Catalog or WorkspaceViewMode.Library)
            _returnMode = _viewMode;
        DetailBackButton.Content = _returnMode switch
        {
            WorkspaceViewMode.Catalog => "← Catalogue",
            WorkspaceViewMode.Library => "← Library",
            _ => "← Map"
        };
        SetWorkspaceView(WorkspaceViewMode.MeetingDetail);
        RenderMeetingBrain(_selectedMeeting);
    }

    private void OpenRecordingPrepView()
    {
        if (_viewMode is WorkspaceViewMode.Map or WorkspaceViewMode.Catalog or WorkspaceViewMode.Library)
            _returnMode = _viewMode;
        SetWorkspaceView(WorkspaceViewMode.RecordingPrep);
    }

    internal void OpenImbaBrainView(string? projectId = null)
    {
        if (_viewMode is WorkspaceViewMode.Map or WorkspaceViewMode.Catalog or WorkspaceViewMode.Library)
            _returnMode = _viewMode;
        SetWorkspaceView(WorkspaceViewMode.ImbaBrain);

        var session = SafeSpeechSession();
        var signedIn = session is not null;
        var email = session?.Credentials.Email;

        ImbaBrainBrief brief;
        if (projectId is not null && _board is not null
            && _board.Projects.FirstOrDefault(p => p.Id == projectId) is { } proj)
        {
            var projMeetings = _board.Meetings.Where(m => m.ProjectId == proj.Id).ToArray();
            brief = ImbaBrainSynthesizer.SynthesizeProject(proj, projMeetings, _library.GetNotes, _library.GetTranscript, signedIn, email);
        }
        else if (_board is not null && _board.Projects.Count > 0)
        {
            var primary = _board.Projects.OrderByDescending(p => p.MeetingsCount).First();
            var projMeetings = _board.Meetings.Where(m => m.ProjectId == primary.Id).ToArray();
            brief = ImbaBrainSynthesizer.SynthesizeProject(primary, projMeetings, _library.GetNotes, _library.GetTranscript, signedIn, email);
        }
        else
        {
            brief = new ImbaBrainBrief(
                "Workspace context",
                signedIn
                    ? $"Pilot session active ({email ?? "Imba account"}) · Ready to synthesize meetings with app credits."
                    : "Local offline preview · Sign in under Account to use Imba Brain with your pilot session credits.",
                signedIn,
                ["Record or import a meeting to build project memory."],
                [],
                ["Create your first project or open Import history."],
                "No API keys are stored in the Windows client. Meetings stay isolated by account and project.");
        }

        RenderBrainInto(WorkspaceBrainHost, brief);
    }

    private void RenderMeetingBrain(MeetingRecord meeting)
    {
        var projectName = _projects.FirstOrDefault(p => p.Id == meeting.ProjectId)?.Name;
        var session = SafeSpeechSession();
        var brief = ImbaBrainSynthesizer.SynthesizeMeeting(
            meeting,
            projectName,
            NotesTextBox.Text,
            TranscriptTextBox.Text,
            signedIn: session is not null,
            accountEmail: session?.Credentials.Email);
        RenderBrainInto(MeetingBrainHost, brief);
    }

    private void RenderBrainInto(StackPanel host, ImbaBrainBrief brief)
    {
        host.Children.Clear();

        var headerLabel = new TextBlock { Text = "IMBA BRAIN · CONTEXT SYNTHESIS", FontSize = 10.5, FontWeight = FontWeights.SemiBold };
        headerLabel.SetResourceReference(TextBlock.ForegroundProperty, "FaintTextBrush");
        host.Children.Add(headerLabel);

        host.Children.Add(new TextBlock { Text = brief.ScopeTitle, FontSize = 18, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 10) });

        var sessionBanner = new Border
        {
            CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12, 9, 12, 9),
            Margin = new Thickness(0, 0, 0, 16)
        };
        sessionBanner.SetResourceReference(Border.BackgroundProperty, "TopBarBrush");
        sessionBanner.SetResourceReference(Border.BorderBrushProperty, brief.CloudCreditsReady ? "MintBrush" : "HairlineBrush");
        var sessionText = new TextBlock { Text = brief.SessionStatus, FontSize = 12.5 };
        sessionText.SetResourceReference(TextBlock.ForegroundProperty, brief.CloudCreditsReady ? "AccentTextBrush" : "MutedTextBrush");
        sessionBanner.Child = sessionText;
        host.Children.Add(sessionBanner);

        AddBrainSection(host, "KEY POINTS", brief.KeyPoints, "No key points extracted yet. Add notes or transcribe this meeting.");
        AddBrainSection(host, "DECISIONS", brief.Decisions, "No explicit decisions detected yet.");
        AddBrainSection(host, "NEXT STEPS", brief.NextSteps, "No pending action items detected yet.");

        var foot = new TextBlock { Text = brief.ContextFootnote, FontSize = 11.5, Margin = new Thickness(0, 8, 0, 0) };
        foot.SetResourceReference(TextBlock.ForegroundProperty, "FaintTextBrush");
        host.Children.Add(foot);
    }

    private static void AddBrainSection(StackPanel host, string title, IReadOnlyList<string> items, string emptyText)
    {
        var lbl = new TextBlock { Text = title, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 6) };
        lbl.SetResourceReference(TextBlock.ForegroundProperty, "FaintTextBrush");
        host.Children.Add(lbl);

        if (items.Count == 0)
        {
            var empty = new TextBlock { Text = emptyText, FontSize = 12.5, Margin = new Thickness(0, 0, 0, 14) };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
            host.Children.Add(empty);
            return;
        }

        foreach (var item in items)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            var bullet = new TextBlock { Text = "•  ", FontSize = 13 };
            bullet.SetResourceReference(TextBlock.ForegroundProperty, "MintBrush");
            var body = new TextBlock { Text = item, FontSize = 13 };
            row.Children.Add(bullet);
            row.Children.Add(body);
            host.Children.Add(row);
        }

        host.Children.Add(new Border { Height = 8 });
    }

    private void RenderGlobalSearch()
    {
        SearchResultsHost.Children.Clear();
        var query = SearchTextBox.Text.Trim();
        if (string.IsNullOrWhiteSpace(query) || _board is null)
        {
            if (_viewMode is WorkspaceViewMode.Map or WorkspaceViewMode.Catalog)
                SetWorkspaceView(_viewMode);
            return;
        }

        var results = AtlasLogic.SearchAll(_library, _board, query);
        SearchSummaryTextBlock.Text = results.IsEmpty
            ? $"No results for “{query}”"
            : $"{results.TotalCount} result{(results.TotalCount == 1 ? "" : "s")} for “{query}”";

        if (results.IsEmpty)
        {
            var empty = new TextBlock
            {
                Text = "Try a meeting title, a project name, or a phrase from your notes or transcript.",
                FontSize = 13,
                Margin = new Thickness(0, 8, 0, 0)
            };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
            SearchResultsHost.Children.Add(empty);
        }
        else
        {
            AddSearchGroup("TRANSCRIPTS", results.Transcripts);
            AddSearchGroup("MEETINGS", results.Meetings);
            AddSearchGroup("PROJECTS", results.Projects);
            AddSearchGroup("NOTES", results.Notes);
        }

        SetWorkspaceView(_viewMode is WorkspaceViewMode.Catalog ? WorkspaceViewMode.Catalog : WorkspaceViewMode.Map);
    }

    private void AddSearchGroup(string title, IReadOnlyList<AtlasSearchHit> hits)
    {
        if (hits.Count == 0) return;
        var label = new TextBlock { Text = title, FontSize = 10.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 10, 0, 6) };
        label.SetResourceReference(TextBlock.ForegroundProperty, "FaintTextBrush");
        SearchResultsHost.Children.Add(label);

        foreach (var hit in hits)
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(8),
                BorderThickness = new Thickness(1),
                Padding = new Thickness(12, 9, 12, 9),
                Margin = new Thickness(0, 0, 0, 6),
                Cursor = Cursors.Hand
            };
            card.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
            card.SetResourceReference(Border.BorderBrushProperty, "HairlineBrush");
            card.MouseLeftButtonUp += async (_, _) =>
            {
                SearchTextBox.Text = "";
                if (hit.Kind == "project")
                {
                    SetWorkspaceView(WorkspaceViewMode.Map);
                    OnAtlasProjectSelected(hit.Id);
                }
                else if (_board?.Meetings.FirstOrDefault(m => m.Id == hit.Id) is { } meeting)
                {
                    await OpenMeetingDetailAsync(meeting);
                    if (hit.Kind == "transcript")
                        MeetingDetailsTabControl.SelectedIndex = 1;
                }
            };

            var stack = new StackPanel();
            stack.Children.Add(new TextBlock { Text = hit.Title, FontSize = 13.5, FontWeight = FontWeights.Medium });
            var sub = new TextBlock { Text = hit.Subtitle, FontSize = 12, Margin = new Thickness(0, 2, 0, 0) };
            sub.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
            stack.Children.Add(sub);
            card.Child = stack;
            SearchResultsHost.Children.Add(card);
        }
    }

    private AccountSession? SafeSpeechSession()
    {
        try { return SpeechSession(); }
        catch { return null; }
    }

    private void NavMapButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(SearchTextBox.Text)) SearchTextBox.Text = "";
        SetWorkspaceView(WorkspaceViewMode.Map);
    }

    private void NavCatalogButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(SearchTextBox.Text)) SearchTextBox.Text = "";
        SetWorkspaceView(WorkspaceViewMode.Catalog);
    }

    private void NavLibraryButton_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(SearchTextBox.Text)) SearchTextBox.Text = "";
        SetWorkspaceView(WorkspaceViewMode.Library);
    }

    private void PrepareRecordButton_Click(object sender, RoutedEventArgs e) => OpenRecordingPrepView();

    private void CloseRecordingPrepButton_Click(object sender, RoutedEventArgs e) => SetWorkspaceView(_returnMode);

    private void DetailBackButton_Click(object sender, RoutedEventArgs e)
    {
        TrySaveCurrentNotes();
        SetWorkspaceView(_returnMode);
    }

    private void MoreMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (MoreMenuButton.ContextMenu is { } menu)
        {
            menu.PlacementTarget = MoreMenuButton;
            menu.IsOpen = true;
        }
    }

    private void OpenImbaBrainMenu_Click(object sender, RoutedEventArgs e) => OpenImbaBrainView(_selectedProjectId);

    private void ClearSearchButton_Click(object sender, RoutedEventArgs e)
    {
        SearchTextBox.Text = "";
        SearchTextBox.Focus();
    }

    private void MeetingDetailsTabControl_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MeetingDetailsTabControl.SelectedIndex == 2 && _selectedMeeting is not null)
            RenderMeetingBrain(_selectedMeeting);
    }

    private void MainWindow_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control)
        {
            SearchTextBox.Focus();
            SearchTextBox.SelectAll();
            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            if (OnboardingOverlay.IsVisible) return;
            if (!string.IsNullOrWhiteSpace(SearchTextBox.Text))
            {
                SearchTextBox.Text = "";
                e.Handled = true;
            }
            else if (_viewMode is WorkspaceViewMode.RecordingPrep or WorkspaceViewMode.MeetingDetail or WorkspaceViewMode.ImbaBrain)
            {
                SetWorkspaceView(_returnMode);
                e.Handled = true;
            }
            else if (_selectedProjectId is not null)
            {
                OnAtlasProjectSelected(null);
                e.Handled = true;
            }
        }
    }
}
