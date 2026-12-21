using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using HallE.Core;

namespace HallE.Windows.UI;

/// <summary>
/// Faithful WPF port of macOS AtlasCatalogView.swift: filter bar, sortable table header,
/// clean 38px rows with initials badge and tabular metrics.
/// </summary>
public sealed class AtlasCatalogControl : Grid
{
    private enum SortColumn { Name, Area, Meetings, Transcripts, Notes, Last }

    private readonly TextBox _filterBox;
    private readonly ComboBox _areaCombo;
    private readonly CheckBox _activeCheck;
    private readonly TextBlock _countLabel;
    private readonly Grid _headerGrid;
    private readonly StackPanel _rowsPanel;
    private readonly Border _emptyPanel;

    private AtlasBoardSnapshot? _board;
    private string? _selectedProjectId;
    private SortColumn _sortColumn = SortColumn.Last;
    private bool _sortAscending;
    private bool _suppressFilterEvents;

    public event Action<string?>? ProjectSelected;

    public AtlasCatalogControl()
    {
        SetResourceReference(BackgroundProperty, "BackgroundBrush");
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Filter bar
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1) }); // Hairline
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto }); // Column header
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1) }); // Hairline
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) }); // Rows

        // Filter bar
        var filterBar = new DockPanel { Margin = new Thickness(18, 12, 18, 12) };
        _countLabel = new TextBlock { FontSize = 12, VerticalAlignment = VerticalAlignment.Center };
        _countLabel.SetResourceReference(TextBlock.ForegroundProperty, "FaintTextBrush");
        DockPanel.SetDock(_countLabel, Dock.Right);
        filterBar.Children.Add(_countLabel);

        var leftFilters = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        var filterWrap = new Grid { Width = 220, Margin = new Thickness(0, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center };
        _filterBox = new TextBox { Padding = new Thickness(26, 4, 8, 4), ToolTip = "Filter projects by name or area" };
        AutomationProperties.SetName(_filterBox, "Search projects");
        var filterIcon = new TextBlock { Text = "⌕", FontSize = 12.5, Margin = new Thickness(9, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false };
        filterIcon.SetResourceReference(TextBlock.ForegroundProperty, "FaintTextBrush");
        var filterHint = new TextBlock { Text = "Search projects", FontSize = 12.5, Margin = new Thickness(26, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false };
        filterHint.SetResourceReference(TextBlock.ForegroundProperty, "FaintTextBrush");
        _filterBox.TextChanged += (_, _) =>
        {
            filterHint.Visibility = string.IsNullOrWhiteSpace(_filterBox.Text) ? Visibility.Visible : Visibility.Collapsed;
            if (!_suppressFilterEvents) RenderRows();
        };
        filterWrap.Children.Add(_filterBox);
        filterWrap.Children.Add(filterIcon);
        filterWrap.Children.Add(filterHint);

        _areaCombo = new ComboBox { MinWidth = 140, Margin = new Thickness(0, 0, 12, 0) };
        AutomationProperties.SetName(_areaCombo, "Filter by area");
        _areaCombo.SelectionChanged += (_, _) => { if (!_suppressFilterEvents) RenderRows(); };

        _activeCheck = new CheckBox { Content = "Active this month", VerticalAlignment = VerticalAlignment.Center };
        _activeCheck.Checked += (_, _) => { if (!_suppressFilterEvents) RenderRows(); };
        _activeCheck.Unchecked += (_, _) => { if (!_suppressFilterEvents) RenderRows(); };

        leftFilters.Children.Add(filterWrap);
        leftFilters.Children.Add(_areaCombo);
        leftFilters.Children.Add(_activeCheck);
        filterBar.Children.Add(leftFilters);
        Grid.SetRow(filterBar, 0);
        Children.Add(filterBar);

        Children.Add(MakeHairline(1));

        // Table Header (aligned with 18px filter bar margin)
        var headerHost = new Border { Padding = new Thickness(18, 0, 18, 0), Height = 32 };
        headerHost.SetResourceReference(Border.BackgroundProperty, "TopBarBrush");
        _headerGrid = BuildTableColumnsGrid(compact: false);
        headerHost.Child = _headerGrid;
        Grid.SetRow(headerHost, 2);
        Children.Add(headerHost);
        SizeChanged += (_, _) => { RenderHeader(); RenderRows(); };

        Children.Add(MakeHairline(3));

        // Rows + empty state
        _rowsPanel = new StackPanel();
        var scroll = new ScrollViewer
        {
            Content = _rowsPanel,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroll, 4);
        Children.Add(scroll);

        _emptyPanel = new Border { Visibility = Visibility.Collapsed };
        var emptyStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        emptyStack.Children.Add(new TextBlock { Text = "No projects match", FontSize = 14, FontWeight = FontWeights.Medium, HorizontalAlignment = HorizontalAlignment.Center });
        var clearBtn = new Button { Content = "Clear filters", Margin = new Thickness(0, 10, 0, 0), HorizontalAlignment = HorizontalAlignment.Center };
        if (TryFindResource("SecondaryButton") is Style sec) clearBtn.Style = sec;
        clearBtn.Click += (_, _) =>
        {
            _suppressFilterEvents = true;
            _filterBox.Text = "";
            _areaCombo.SelectedIndex = 0;
            _activeCheck.IsChecked = false;
            _suppressFilterEvents = false;
            RenderRows();
        };
        emptyStack.Children.Add(clearBtn);
        _emptyPanel.Child = emptyStack;
        Grid.SetRow(_emptyPanel, 4);
        Children.Add(_emptyPanel);

        RenderHeader();
    }

    public void Update(AtlasBoardSnapshot board, string? selectedProjectId)
    {
        _board = board;
        _selectedProjectId = selectedProjectId;

        _suppressFilterEvents = true;
        var prevArea = _areaCombo.SelectedItem as string;
        var areaOptions = new List<string> { "All areas" };
        areaOptions.AddRange(board.Areas);
        _areaCombo.ItemsSource = areaOptions;
        _areaCombo.SelectedItem = prevArea is not null && areaOptions.Contains(prevArea) ? prevArea : "All areas";
        _suppressFilterEvents = false;

        RenderHeader();
        RenderRows();
    }

    private bool IsCompactTable => ActualWidth > 0 && ActualWidth < 740;

    private void RenderHeader()
    {
        var compact = IsCompactTable;
        _headerGrid.ColumnDefinitions.Clear();
        foreach (var cd in BuildTableColumnsGrid(compact).ColumnDefinitions.ToArray())
            _headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = cd.Width });
        _headerGrid.Children.Clear();
        AddHeaderButton("PROJECT", SortColumn.Name, 0, numeric: false);
        if (!compact) AddHeaderButton("AREA", SortColumn.Area, 1, numeric: false);
        AddHeaderButton("MEETINGS", SortColumn.Meetings, compact ? 1 : 2, numeric: true);
        if (!compact) AddHeaderButton("TRANSCRIPTS", SortColumn.Transcripts, 3, numeric: true);
        if (!compact) AddHeaderButton("NOTES", SortColumn.Notes, 4, numeric: true);
        AddHeaderButton("LAST ACTIVITY", SortColumn.Last, compact ? 2 : 5, numeric: false);
    }

    private void AddHeaderButton(string label, SortColumn col, int columnIndex, bool numeric)
    {
        var active = _sortColumn == col;
        var arrow = active ? (_sortAscending ? " ▲" : " ▼") : "";
        var btn = new Button
        {
            Content = label + arrow,
            FontSize = 10,
            FontWeight = FontWeights.SemiBold,
            Padding = new Thickness(8, 0, 8, 0),
            MinHeight = 30,
            HorizontalAlignment = numeric ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            HorizontalContentAlignment = numeric ? HorizontalAlignment.Right : HorizontalAlignment.Left
        };
        if (TryFindResource("GhostButton") is Style ghost) btn.Style = ghost;
        btn.SetResourceReference(Control.ForegroundProperty, active ? "TextBrush" : "FaintTextBrush");
        btn.Click += (_, _) =>
        {
            if (_sortColumn == col) _sortAscending = !_sortAscending;
            else { _sortColumn = col; _sortAscending = col is SortColumn.Name or SortColumn.Area; }
            RenderHeader();
            RenderRows();
        };
        Grid.SetColumn(btn, columnIndex);
        _headerGrid.Children.Add(btn);
    }

    private void RenderRows()
    {
        _rowsPanel.Children.Clear();
        var all = _board?.Projects ?? [];
        var query = AtlasLogic.Normalize(_filterBox.Text);
        var selectedArea = _areaCombo.SelectedItem as string;
        if (selectedArea == "All areas") selectedArea = null;
        var activeOnly = _activeCheck.IsChecked == true;
        var now = DateTimeOffset.UtcNow;

        IEnumerable<AtlasProjectSummary> filtered = all.Where(p =>
        {
            if (!string.IsNullOrEmpty(query)
                && !AtlasLogic.Normalize(p.Name).Contains(query, StringComparison.Ordinal)
                && !AtlasLogic.Normalize(p.Area).Contains(query, StringComparison.Ordinal))
                return false;
            if (selectedArea is not null && !string.Equals(p.Area, selectedArea, StringComparison.Ordinal))
                return false;
            if (activeOnly && p.Ring != AtlasRing.Now)
                return false;
            return true;
        });

        filtered = (_sortColumn, _sortAscending) switch
        {
            (SortColumn.Name, true) => filtered.OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase),
            (SortColumn.Name, false) => filtered.OrderByDescending(p => p.Name, StringComparer.CurrentCultureIgnoreCase),
            (SortColumn.Area, true) => filtered.OrderBy(p => p.Area ?? "zzz", StringComparer.CurrentCultureIgnoreCase),
            (SortColumn.Area, false) => filtered.OrderByDescending(p => p.Area ?? "", StringComparer.CurrentCultureIgnoreCase),
            (SortColumn.Meetings, true) => filtered.OrderBy(p => p.MeetingsCount).ThenBy(p => p.Name),
            (SortColumn.Meetings, false) => filtered.OrderByDescending(p => p.MeetingsCount).ThenBy(p => p.Name),
            (SortColumn.Transcripts, true) => filtered.OrderBy(p => p.TranscriptsCount).ThenBy(p => p.Name),
            (SortColumn.Transcripts, false) => filtered.OrderByDescending(p => p.TranscriptsCount).ThenBy(p => p.Name),
            (SortColumn.Notes, true) => filtered.OrderBy(p => p.NotesCount).ThenBy(p => p.Name),
            (SortColumn.Notes, false) => filtered.OrderByDescending(p => p.NotesCount).ThenBy(p => p.Name),
            (SortColumn.Last, true) => filtered.OrderBy(p => p.LastActivityUtc ?? DateTimeOffset.MaxValue),
            _ => filtered.OrderByDescending(p => p.LastActivityUtc ?? DateTimeOffset.MinValue)
        };

        var rows = filtered.ToArray();
        _countLabel.Text = rows.Length == all.Count
            ? $"{all.Count} projects"
            : $"{rows.Length} of {all.Count} projects";

        _emptyPanel.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        foreach (var project in rows)
        {
            var selected = string.Equals(_selectedProjectId, project.Id, StringComparison.Ordinal);
            var compact = IsCompactTable;
            var rowBorder = new Border
            {
                Height = 40,
                Padding = new Thickness(18, 0, 18, 0),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Cursor = Cursors.Hand
            };
            rowBorder.SetResourceReference(Border.BackgroundProperty, selected ? "SelectedBrush" : "BackgroundBrush");
            rowBorder.SetResourceReference(Border.BorderBrushProperty, "HairlineBrush");
            rowBorder.MouseEnter += (_, _) =>
            {
                if (!selected) rowBorder.SetResourceReference(Border.BackgroundProperty, "PanelHoverBrush");
            };
            rowBorder.MouseLeave += (_, _) =>
            {
                if (!selected) rowBorder.SetResourceReference(Border.BackgroundProperty, "BackgroundBrush");
            };
            rowBorder.MouseLeftButtonUp += (_, _) => ProjectSelected?.Invoke(selected ? null : project.Id);

            var grid = BuildTableColumnsGrid(compact);

            // Col 0: Circular initials badge (consistent with Map) + Name
            var nameStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) };
            var badge = new Border
            {
                Width = 22,
                Height = 22,
                CornerRadius = new CornerRadius(11),
                BorderThickness = new Thickness(1),
                Margin = new Thickness(0, 0, 9, 0)
            };
            badge.SetResourceReference(Border.BackgroundProperty, "FieldBrush");
            badge.SetResourceReference(Border.BorderBrushProperty, "LineStrongBrush");
            badge.Child = new TextBlock
            {
                Text = project.Initials,
                FontSize = 9.5,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            nameStack.Children.Add(badge);
            nameStack.Children.Add(new TextBlock
            {
                Text = project.Name,
                FontSize = 13,
                FontWeight = FontWeights.Medium,
                VerticalAlignment = VerticalAlignment.Center,
                TextTrimming = TextTrimming.CharacterEllipsis,
                TextWrapping = TextWrapping.NoWrap
            });
            Grid.SetColumn(nameStack, 0);
            grid.Children.Add(nameStack);

            if (!compact) grid.Children.Add(MakeCell(project.Area ?? "—", 1, faint: string.IsNullOrWhiteSpace(project.Area), numeric: false));
            grid.Children.Add(MakeCell(project.MeetingsCount == 0 ? "—" : project.MeetingsCount.ToString(CultureInfo.InvariantCulture), compact ? 1 : 2, faint: project.MeetingsCount == 0, numeric: true));
            if (!compact) grid.Children.Add(MakeCell(project.TranscriptsCount == 0 ? "—" : project.TranscriptsCount.ToString(CultureInfo.InvariantCulture), 3, faint: project.TranscriptsCount == 0, numeric: true));
            if (!compact) grid.Children.Add(MakeCell(project.NotesCount == 0 ? "—" : project.NotesCount.ToString(CultureInfo.InvariantCulture), 4, faint: project.NotesCount == 0, numeric: true));
            grid.Children.Add(MakeCell(FormatRelative(project.LastActivityUtc, now), compact ? 2 : 5, faint: project.LastActivityUtc is null, numeric: false));

            rowBorder.Child = grid;
            _rowsPanel.Children.Add(rowBorder);
        }
    }

    private static Grid BuildTableColumnsGrid(bool compact)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); // Project
        if (!compact) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) }); // Area
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(92) });  // Meetings
        if (!compact) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(112) }); // Transcripts
        if (!compact) g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });  // Notes
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(142) }); // Last activity
        return g;
    }

    private static TextBlock MakeCell(string text, int col, bool faint, bool numeric)
    {
        var tb = new TextBlock
        {
            Text = text,
            FontSize = 12.5,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = numeric ? HorizontalAlignment.Right : HorizontalAlignment.Left,
            Margin = new Thickness(numeric ? 8 : 14, 0, 8, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
            TextWrapping = TextWrapping.NoWrap
        };
        tb.SetResourceReference(TextBlock.ForegroundProperty, faint ? "FaintTextBrush" : "MutedTextBrush");
        Grid.SetColumn(tb, col);
        return tb;
    }

    private static Border MakeHairline(int row)
    {
        var line = new Border { Height = 1 };
        line.SetResourceReference(Border.BackgroundProperty, "HairlineBrush");
        Grid.SetRow(line, row);
        return line;
    }

    internal static string FormatRelative(DateTimeOffset? dateUtc, DateTimeOffset nowUtc)
    {
        if (dateUtc is null) return "—";
        var delta = nowUtc - dateUtc.Value;
        if (delta.TotalMinutes < 60) return "Just now";
        if (delta.TotalHours < 24) return $"{Math.Max(1, (int)delta.TotalHours)}h ago";
        if (delta.TotalDays < 30) return $"{Math.Max(1, (int)delta.TotalDays)}d ago";
        return dateUtc.Value.ToLocalTime().ToString("d MMM yyyy", CultureInfo.CurrentCulture);
    }
}
