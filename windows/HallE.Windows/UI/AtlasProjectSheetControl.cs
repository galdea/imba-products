using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using HallE.Core;

namespace HallE.Windows.UI;

/// <summary>
/// Faithful WPF port of macOS AtlasProjectSheet.swift (360px right sidebar beside Map/Catalogue).
/// </summary>
public sealed class AtlasProjectSheetControl : Border
{
    private readonly StackPanel _headerArea = new();
    private readonly StackPanel _bodyStack = new();

    private AtlasProjectSummary? _project;
    private AtlasBoardSnapshot? _board;

    public event Action? Closed;
    public event Action<string>? MeetingOpened;
    public event Action<string>? ProjectSelected;
    public event Action<string, string?>? AreaChanged;
    public event Action<string, string>? PhraseChanged;
    public event Action<string, string>? ConnectionConfirmed;
    public event Action<string, string>? ConnectionDismissed;
    public event Action<string>? OpenImbaBrainRequested;
    public event Action<string>? RecordInProjectRequested;

    public AtlasProjectSheetControl()
    {
        Width = 360;
        BorderThickness = new Thickness(1, 0, 0, 0);
        SetResourceReference(BackgroundProperty, "TopBarBrush");
        SetResourceReference(BorderBrushProperty, "LineStrongBrush");

        var root = new Grid();
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1) });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _headerArea.Margin = new Thickness(18);
        root.Children.Add(_headerArea);

        var hairline = new Border { Height = 1 };
        hairline.SetResourceReference(Border.BackgroundProperty, "HairlineBrush");
        Grid.SetRow(hairline, 1);
        root.Children.Add(hairline);

        _bodyStack.Margin = new Thickness(18);
        var scroll = new ScrollViewer
        {
            Content = _bodyStack,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroll, 2);
        root.Children.Add(scroll);

        Child = root;
    }

    public void Update(AtlasProjectSummary project, AtlasBoardSnapshot board)
    {
        _project = project;
        _board = board;
        Render();
    }

    private void Render()
    {
        _headerArea.Children.Clear();
        _bodyStack.Children.Clear();
        if (_project is null || _board is null) return;

        var project = _project;
        var board = _board;
        var now = DateTimeOffset.UtcNow;

        // Header top row
        var topRow = new DockPanel();
        var closeBtn = new Button { Content = "✕", MinHeight = 26, Padding = new Thickness(7, 0, 7, 0), ToolTip = "Close project sheet" };
        if (TryFindResource("GhostButton") is Style ghost) closeBtn.Style = ghost;
        AutomationProperties.SetName(closeBtn, "Close project sheet");
        closeBtn.Click += (_, _) => Closed?.Invoke();
        DockPanel.SetDock(closeBtn, Dock.Right);
        topRow.Children.Add(closeBtn);

        var badge = new Border
        {
            Width = 42,
            Height = 42,
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Top
        };
        badge.SetResourceReference(Border.BackgroundProperty, "FieldBrush");
        badge.SetResourceReference(Border.BorderBrushProperty, "LineStrongBrush");
        badge.Child = new TextBlock
        {
            Text = project.Initials,
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        DockPanel.SetDock(badge, Dock.Left);
        topRow.Children.Add(badge);

        var titleStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock { Text = project.Name, FontSize = 17, FontWeight = FontWeights.SemiBold });
        var activity = new TextBlock
        {
            Text = project.LastActivityUtc is null ? "No activity yet" : "Last activity " + AtlasCatalogControl.FormatRelative(project.LastActivityUtc, now),
            FontSize = 12,
            Margin = new Thickness(0, 2, 0, 0)
        };
        activity.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
        titleStack.Children.Add(activity);
        topRow.Children.Add(titleStack);
        _headerArea.Children.Add(topRow);

        // Area selector + Ring pill
        var metaRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
        var areaLbl = new TextBlock { Text = "Area", FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
        areaLbl.SetResourceReference(TextBlock.ForegroundProperty, "FaintTextBrush");
        metaRow.Children.Add(areaLbl);

        var areaCombo = new ComboBox { MinWidth = 120, MinHeight = 26, Padding = new Thickness(8, 3, 8, 3), FontSize = 12 };
        var areaItems = new List<string> { "No area" };
        areaItems.AddRange(board.Areas);
        areaCombo.ItemsSource = areaItems;
        areaCombo.SelectedItem = string.IsNullOrWhiteSpace(project.Area) ? "No area" : project.Area;
        areaCombo.SelectionChanged += (_, _) =>
        {
            if (areaCombo.SelectedItem is string val)
                AreaChanged?.Invoke(project.Id, val == "No area" ? null : val);
        };
        metaRow.Children.Add(areaCombo);

        var ringBadge = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center
        };
        ringBadge.SetResourceReference(Border.BackgroundProperty, "FieldBrush");
        var ringText = new TextBlock
        {
            Text = AtlasLogic.RingTitle(project.Ring),
            FontSize = 11.5,
            FontWeight = FontWeights.Medium
        };
        ringText.SetResourceReference(TextBlock.ForegroundProperty, "AccentTextBrush");
        ringBadge.Child = ringText;
        metaRow.Children.Add(ringBadge);
        _headerArea.Children.Add(metaRow);

        // 1. Stat strip (4 numbers)
        var edges = board.Edges.Where(e => e.Touches(project.Id)).ToArray();
        var statsCard = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(6, 10, 6, 10),
            Margin = new Thickness(0, 0, 0, 18)
        };
        statsCard.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        statsCard.SetResourceReference(Border.BorderBrushProperty, "HairlineBrush");
        var statsGrid = new Grid();
        for (var i = 0; i < 4; i++) statsGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statsGrid.Children.Add(MakeStat(project.MeetingsCount, "Meetings", 0));
        statsGrid.Children.Add(MakeStat(project.TranscriptsCount, "Transcripts", 1));
        statsGrid.Children.Add(MakeStat(project.NotesCount, "Notes", 2));
        statsGrid.Children.Add(MakeStat(edges.Length, "Links", 3));
        statsCard.Child = statsGrid;
        _bodyStack.Children.Add(statsCard);

        // 2. Quick actions (Imba Brain + Record here)
        var actionRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 18) };
        var brainBtn = new Button { Content = "Imba Brain", Margin = new Thickness(0, 0, 8, 0) };
        if (TryFindResource("SecondaryButton") is Style secStyle) brainBtn.Style = secStyle;
        brainBtn.Click += (_, _) => OpenImbaBrainRequested?.Invoke(project.Id);

        var recBtn = new Button { Content = "● Record here" };
        if (TryFindResource("SecondaryButton") is Style secStyle2) recBtn.Style = secStyle2;
        recBtn.Click += (_, _) => RecordInProjectRequested?.Invoke(project.Id);

        actionRow.Children.Add(brainBtn);
        actionRow.Children.Add(recBtn);
        _bodyStack.Children.Add(actionRow);

        // 3. In a few words
        _bodyStack.Children.Add(MakeSectionLabel("IN A FEW WORDS"));
        var phraseBox = new TextBox
        {
            Text = project.Phrase ?? "",
            AcceptsReturn = false,
            TextWrapping = TextWrapping.Wrap,
            MinHeight = 54,
            Padding = new Thickness(9, 7, 9, 7),
            VerticalContentAlignment = VerticalAlignment.Top,
            ToolTip = "Describe this project in one sentence",
            Margin = new Thickness(0, 6, 0, 18)
        };
        AutomationProperties.SetName(phraseBox, "Project summary phrase");
        phraseBox.LostFocus += (_, _) => PhraseChanged?.Invoke(project.Id, phraseBox.Text);
        phraseBox.KeyDown += (_, e) => { if (e.Key == Key.Enter) PhraseChanged?.Invoke(project.Id, phraseBox.Text); };
        _bodyStack.Children.Add(phraseBox);

        // 4. Meetings in this project
        var projectMeetings = board.Meetings.Where(m => m.ProjectId == project.Id).ToArray();
        _bodyStack.Children.Add(MakeSectionLabel($"MEETINGS · {projectMeetings.Length}"));
        if (projectMeetings.Length == 0)
        {
            var empty = new TextBlock { Text = "No meetings in this project yet.", FontSize = 12, Margin = new Thickness(0, 6, 0, 18) };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "FaintTextBrush");
            _bodyStack.Children.Add(empty);
        }
        else
        {
            var list = new StackPanel { Margin = new Thickness(0, 6, 0, 18) };
            foreach (var m in projectMeetings.Take(6))
            {
                var row = new Border
                {
                    CornerRadius = new CornerRadius(7),
                    Padding = new Thickness(8, 7, 8, 7),
                    Margin = new Thickness(0, 0, 0, 4),
                    Cursor = Cursors.Hand
                };
                row.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
                row.MouseEnter += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "PanelHoverBrush");
                row.MouseLeave += (_, _) => row.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
                row.MouseLeftButtonUp += (_, _) => MeetingOpened?.Invoke(m.Id);

                var rowStack = new StackPanel();
                rowStack.Children.Add(new TextBlock { Text = m.Title, FontSize = 12.5, FontWeight = FontWeights.Medium, TextTrimming = TextTrimming.CharacterEllipsis, TextWrapping = TextWrapping.NoWrap });
                var sub = new TextBlock { Text = $"{m.DisplayDate} · {m.DisplayDuration}", FontSize = 11, Margin = new Thickness(0, 2, 0, 0) };
                sub.SetResourceReference(TextBlock.ForegroundProperty, "FaintTextBrush");
                rowStack.Children.Add(sub);
                row.Child = rowStack;
                list.Children.Add(row);
            }
            _bodyStack.Children.Add(list);
        }

        // 5. Connections
        _bodyStack.Children.Add(MakeSectionLabel($"CONNECTIONS · {edges.Length}"));
        if (edges.Length == 0)
        {
            var empty = new TextBlock { Text = "Connections appear when notes or transcripts reference another project.", FontSize = 12, Margin = new Thickness(0, 6, 0, 0) };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "FaintTextBrush");
            _bodyStack.Children.Add(empty);
        }
        else
        {
            var projectLookup = board.Projects.ToDictionary(p => p.Id, p => p, StringComparer.Ordinal);
            var connList = new StackPanel { Margin = new Thickness(0, 6, 0, 0) };
            foreach (var edge in edges)
            {
                var otherId = edge.Other(project.Id);
                if (!projectLookup.TryGetValue(otherId, out var other)) continue;

                var card = new Border
                {
                    CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 0, 0, 6)
                };
                card.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
                card.SetResourceReference(Border.BorderBrushProperty, "HairlineBrush");

                var stack = new StackPanel();
                var linkBtn = new Button
                {
                    Content = other.Name,
                    HorizontalAlignment = HorizontalAlignment.Left,
                    Padding = new Thickness(0),
                    MinHeight = 20,
                    FontWeight = FontWeights.SemiBold
                };
                if (TryFindResource("GhostButton") is Style g) linkBtn.Style = g;
                linkBtn.Click += (_, _) => ProjectSelected?.Invoke(other.Id);
                stack.Children.Add(linkBtn);

                var reasonText = new TextBlock
                {
                    Text = edge.Confirmed ? "Connected" : (edge.Reasons.FirstOrDefault() ?? "Suggested connection"),
                    FontSize = 11.5,
                    Margin = new Thickness(0, 2, 0, 0)
                };
                reasonText.SetResourceReference(TextBlock.ForegroundProperty, edge.Confirmed ? "AccentTextBrush" : "FaintTextBrush");
                stack.Children.Add(reasonText);

                if (!edge.Confirmed)
                {
                    var btns = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 6, 0, 0) };
                    var confirm = new Button { Content = "Connect", MinHeight = 24, Padding = new Thickness(10, 0, 10, 0), Margin = new Thickness(0, 0, 6, 0) };
                    var dismiss = new Button { Content = "Dismiss", MinHeight = 24, Padding = new Thickness(8, 0, 8, 0) };
                    if (TryFindResource("GhostButton") is Style g2) dismiss.Style = g2;
                    confirm.Click += (_, _) => ConnectionConfirmed?.Invoke(project.Id, other.Id);
                    dismiss.Click += (_, _) => ConnectionDismissed?.Invoke(project.Id, other.Id);
                    btns.Children.Add(confirm);
                    btns.Children.Add(dismiss);
                    stack.Children.Add(btns);
                }

                card.Child = stack;
                connList.Children.Add(card);
            }
            _bodyStack.Children.Add(connList);
        }
    }

    private static StackPanel MakeStat(int value, string label, int col)
    {
        var s = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
        s.Children.Add(new TextBlock
        {
            Text = value.ToString(CultureInfo.InvariantCulture),
            FontSize = 17,
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        var l = new TextBlock { Text = label, FontSize = 10.5, HorizontalAlignment = HorizontalAlignment.Center };
        l.SetResourceReference(TextBlock.ForegroundProperty, "FaintTextBrush");
        s.Children.Add(l);
        Grid.SetColumn(s, col);
        return s;
    }

    private TextBlock MakeSectionLabel(string text)
    {
        var tb = new TextBlock { Text = text, FontSize = 10.5, FontWeight = FontWeights.SemiBold };
        tb.SetResourceReference(TextBlock.ForegroundProperty, "FaintTextBrush");
        return tb;
    }
}
