using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;
using HallE.Core;

namespace HallE.Windows.UI;

public enum AtlasMapKind { Orbit, Areas }

/// <summary>
/// Faithful WPF port of macOS AtlasMapView.swift (Orbit concentric rings + By area columns).
/// </summary>
public sealed class AtlasMapControl : Grid
{
    private readonly Button _orbitBtn;
    private readonly Button _areasBtn;
    private readonly StackPanel _legendPanel;
    private readonly Canvas _orbitCanvas;
    private readonly Grid _emptyOverlay;
    private readonly ScrollViewer _areasScroll;
    private readonly StackPanel _areasHost;

    private AtlasBoardSnapshot? _board;
    private string? _selectedProjectId;
    private AtlasMapKind _kind = AtlasMapKind.Orbit;
    private bool _addingArea;

    public event Action<string?>? ProjectSelected;
    public event Action<string>? AreaAdded;
    public event Action<string>? AreaRemoved;
    public event Action<AtlasMapKind>? MapKindChanged;

    public AtlasMapKind Kind
    {
        get => _kind;
        set
        {
            if (_kind == value) return;
            _kind = value;
            UpdateModeButtons();
            Render();
            MapKindChanged?.Invoke(_kind);
        }
    }

    public AtlasMapControl()
    {
        SetResourceReference(BackgroundProperty, "BackgroundBrush");
        ClipToBounds = true;

        _orbitCanvas = new Canvas { Background = Brushes.Transparent, ClipToBounds = true };
        _orbitCanvas.MouseLeftButtonDown += (_, e) =>
        {
            if (e.OriginalSource == _orbitCanvas)
                ProjectSelected?.Invoke(null);
        };
        _orbitCanvas.SizeChanged += (_, _) => RenderOrbit();

        _emptyOverlay = new Grid { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
        var emptyStack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 152, 0, 0)
        };
        emptyStack.Children.Add(new TextBlock
        {
            Text = "No projects yet",
            FontSize = 15,
            FontWeight = FontWeights.Medium,
            HorizontalAlignment = HorizontalAlignment.Center
        });
        var emptySub = new TextBlock
        {
            Text = "Create your first project to see it here.",
            FontSize = 13,
            Margin = new Thickness(0, 5, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        emptySub.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
        emptyStack.Children.Add(emptySub);
        _emptyOverlay.Children.Add(emptyStack);

        _areasHost = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(18, 58, 18, 18),
            VerticalAlignment = VerticalAlignment.Stretch
        };
        _areasScroll = new ScrollViewer
        {
            Content = _areasHost,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Visibility = Visibility.Collapsed
        };

        Children.Add(_orbitCanvas);
        Children.Add(_emptyOverlay);
        Children.Add(_areasScroll);

        // Top-left floating segmented control + legend (matches AtlasMapView.swift)
        var topOverlay = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(18, 14, 0, 0)
        };

        var segContainer = new Border
        {
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(3)
        };
        segContainer.SetResourceReference(Border.BackgroundProperty, "FieldBrush");
        var segRow = new StackPanel { Orientation = Orientation.Horizontal };
        _orbitBtn = new Button { Content = "You at the centre" };
        _areasBtn = new Button { Content = "By area", Margin = new Thickness(2, 0, 0, 0) };
        AutomationProperties.SetName(_orbitBtn, "Map view: You at the centre");
        AutomationProperties.SetName(_areasBtn, "Map view: By area");
        _orbitBtn.Click += (_, _) => Kind = AtlasMapKind.Orbit;
        _areasBtn.Click += (_, _) => Kind = AtlasMapKind.Areas;
        segRow.Children.Add(_orbitBtn);
        segRow.Children.Add(_areasBtn);
        segContainer.Child = segRow;
        topOverlay.Children.Add(segContainer);

        _legendPanel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 0, 0)
        };
        var connLine = new Rectangle { Width = 18, Height = 1.6, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) };
        connLine.SetResourceReference(Shape.FillProperty, "MintBrush");
        var connLabel = new TextBlock { Text = "Connected", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        connLabel.SetResourceReference(TextBlock.ForegroundProperty, "FaintTextBrush");

        var suggLine = new Line
        {
            X1 = 0, Y1 = 1, X2 = 18, Y2 = 1,
            StrokeThickness = 1.3,
            StrokeDashArray = new DoubleCollection([3, 3]),
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(14, 0, 6, 0)
        };
        suggLine.SetResourceReference(Shape.StrokeProperty, "FaintTextBrush");
        var suggLabel = new TextBlock { Text = "Suggested", FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center };
        suggLabel.SetResourceReference(TextBlock.ForegroundProperty, "FaintTextBrush");

        _legendPanel.Children.Add(connLine);
        _legendPanel.Children.Add(connLabel);
        _legendPanel.Children.Add(suggLine);
        _legendPanel.Children.Add(suggLabel);
        topOverlay.Children.Add(_legendPanel);

        Children.Add(topOverlay);
        UpdateModeButtons();
    }

    public void Update(AtlasBoardSnapshot board, string? selectedProjectId)
    {
        _board = board;
        _selectedProjectId = selectedProjectId;
        Render();
    }

    private void UpdateModeButtons()
    {
        if (TryFindResource("SegmentedButtonActive") is Style active && TryFindResource("SegmentedButton") is Style inactive)
        {
            _orbitBtn.Style = _kind == AtlasMapKind.Orbit ? active : inactive;
            _areasBtn.Style = _kind == AtlasMapKind.Areas ? active : inactive;
        }
        _legendPanel.Visibility = _kind == AtlasMapKind.Orbit && _selectedProjectId is null
            ? Visibility.Visible
            : Visibility.Collapsed;
    }

    public void Render()
    {
        UpdateModeButtons();
        if (_kind == AtlasMapKind.Orbit)
        {
            _orbitCanvas.Visibility = Visibility.Visible;
            _areasScroll.Visibility = Visibility.Collapsed;
            RenderOrbit();
        }
        else
        {
            _orbitCanvas.Visibility = Visibility.Collapsed;
            _emptyOverlay.Visibility = Visibility.Collapsed;
            _areasScroll.Visibility = Visibility.Visible;
            RenderAreas();
        }
    }

    private void RenderOrbit()
    {
        _orbitCanvas.Children.Clear();
        var w = _orbitCanvas.ActualWidth;
        var h = _orbitCanvas.ActualHeight;
        if (w < 60 || h < 60) return;

        var k = Math.Min(w / 1000.0, h / 640.0);
        var center = new Point(w / 2.0, h / 2.0 + 10 * k);
        double[] rx = [150 * k, 275 * k, 395 * k];
        double[] ry = [92 * k, 168 * k, 240 * k];
        string[] ringLabels = ["NOW", "RECENTLY", "ON HOLD"];

        // 1. Concentric ellipses + top labels (matches AtlasOrbitView.rings)
        for (var i = 2; i >= 0; i--)
        {
            var ellipse = new Ellipse
            {
                Width = rx[i] * 2,
                Height = ry[i] * 2,
                StrokeThickness = 1,
                IsHitTestVisible = false
            };
            ellipse.SetResourceReference(Shape.StrokeProperty, "LineStrongBrush");
            Canvas.SetLeft(ellipse, center.X - rx[i]);
            Canvas.SetTop(ellipse, center.Y - ry[i]);
            _orbitCanvas.Children.Add(ellipse);

            var labelPill = new Border
            {
                Padding = new Thickness(8, 1, 8, 1),
                IsHitTestVisible = false
            };
            labelPill.SetResourceReference(Border.BackgroundProperty, "BackgroundBrush");
            var labelText = new TextBlock
            {
                Text = ringLabels[i],
                FontSize = 10,
                FontWeight = FontWeights.SemiBold
            };
            labelText.SetResourceReference(TextBlock.ForegroundProperty, "FaintTextBrush");
            labelPill.Child = labelText;
            labelPill.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            Canvas.SetLeft(labelPill, center.X - labelPill.DesiredSize.Width / 2.0);
            Canvas.SetTop(labelPill, center.Y - ry[i] - labelPill.DesiredSize.Height / 2.0);
            _orbitCanvas.Children.Add(labelPill);
        }

        var projects = _board?.Projects ?? [];
        var edges = _board?.Edges ?? [];
        _emptyOverlay.Visibility = projects.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Compute positions per ring
        var positions = new Dictionary<string, Point>(StringComparer.Ordinal);
        foreach (AtlasRing ring in Enum.GetValues<AtlasRing>())
        {
            var members = projects
                .Where(p => p.Ring == ring)
                .OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
            var ri = (int)ring;
            for (var idx = 0; idx < members.Length; idx++)
            {
                var p = members[idx];
                var angle = p.SavedAngle ?? AtlasLogic.DefaultAngle(idx, members.Length, ri);
                positions[p.Id] = new Point(center.X + rx[ri] * Math.Cos(angle), center.Y + ry[ri] * Math.Sin(angle));
            }
        }

        var neighbours = _selectedProjectId is null
            ? new HashSet<string>(StringComparer.Ordinal)
            : edges.Where(e => e.Touches(_selectedProjectId)).Select(e => e.Other(_selectedProjectId)).ToHashSet(StringComparer.Ordinal);

        // 2. Curved edges (quadratic Bezier bowed gently toward centre)
        foreach (var edge in edges)
        {
            if (!positions.TryGetValue(edge.A, out var a) || !positions.TryGetValue(edge.B, out var b))
                continue;

            var mid = new Point((a.X + b.X) / 2.0, (a.Y + b.Y) / 2.0);
            var distToCenter = Math.Sqrt(Math.Pow(mid.X - center.X, 2) + Math.Pow(mid.Y - center.Y, 2));
            Point ctrl;
            if (distToCenter < 70 * k)
            {
                // Route around the centre "You" node instead of striking through it.
                var dx = b.X - a.X;
                var dy = b.Y - a.Y;
                var len = Math.Max(1.0, Math.Sqrt(dx * dx + dy * dy));
                var nx = -dy / len;
                var ny = dx / len;
                if (ny > 0) { nx = -nx; ny = -ny; } // Bow gently upward around "You"
                var bow = Math.Max(48 * k, len * 0.24);
                ctrl = new Point(mid.X + nx * bow, mid.Y + ny * bow);
            }
            else
            {
                ctrl = new Point(mid.X + (center.X - mid.X) * 0.22, mid.Y + (center.Y - mid.Y) * 0.22);
            }

            var fig = new PathFigure { StartPoint = a, IsClosed = false };
            fig.Segments.Add(new QuadraticBezierSegment(ctrl, b, true));
            var geom = new PathGeometry([fig]);

            var focused = _selectedProjectId is not null && edge.Touches(_selectedProjectId);
            var hidden = _selectedProjectId is not null && !focused;

            var path = new System.Windows.Shapes.Path
            {
                Data = geom,
                StrokeThickness = focused ? 1.8 : 1.2,
                Opacity = hidden ? 0.12 : (focused ? 0.95 : (edge.Confirmed ? 0.65 : 0.42)),
                IsHitTestVisible = false
            };
            path.SetResourceReference(Shape.StrokeProperty, edge.Confirmed ? "MintBrush" : "FaintTextBrush");
            if (!edge.Confirmed)
                path.StrokeDashArray = new DoubleCollection([4, 4]);
            _orbitCanvas.Children.Add(path);
        }

        // 3. Centre "You" node (solid muted surface when dimmed so edges never bleed through text)
        var youSize = Math.Max(38, Math.Round(46 * Math.Clamp(k, 0.82, 1.0)));
        var youNode = new Border
        {
            Width = youSize,
            Height = youSize,
            CornerRadius = new CornerRadius(youSize / 2.0),
            IsHitTestVisible = false
        };
        youNode.SetResourceReference(Border.BackgroundProperty, _selectedProjectId is null ? "PaperBrush" : "FieldBrush");
        var youLabel = new TextBlock
        {
            Text = "You",
            FontSize = Math.Max(11.5, 13 * Math.Clamp(k, 0.85, 1.0)),
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        youLabel.SetResourceReference(TextBlock.ForegroundProperty, _selectedProjectId is null ? "InkBrush" : "FaintTextBrush");
        youNode.Child = youLabel;
        Canvas.SetLeft(youNode, center.X - youSize / 2.0);
        Canvas.SetTop(youNode, center.Y - youSize / 2.0);
        Panel.SetZIndex(youNode, 3);
        _orbitCanvas.Children.Add(youNode);

        // 4. Project nodes (scaled gently with k so compact widths stay collision-free)
        var nodeScale = Math.Clamp(k, 0.78, 1.0);
        foreach (var project in projects)
        {
            if (!positions.TryGetValue(project.Id, out var pt)) continue;
            var selected = string.Equals(_selectedProjectId, project.Id, StringComparison.Ordinal);
            var dimmed = _selectedProjectId is not null && !selected && !neighbours.Contains(project.Id);
            var node = CreateProjectNode(project, selected, dimmed, nodeScale, transparentLabelBg: false);
            node.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var radius = AtlasLogic.NodeRadius(project.Weight) * nodeScale;
            Canvas.SetLeft(node, pt.X - node.DesiredSize.Width / 2.0);
            Canvas.SetTop(node, pt.Y - radius);
            Panel.SetZIndex(node, selected ? 6 : 4);
            _orbitCanvas.Children.Add(node);
        }
    }

    private Button CreateProjectNode(AtlasProjectSummary project, bool selected, bool dimmed, double scale = 1.0, bool transparentLabelBg = false)
    {
        var radius = AtlasLogic.NodeRadius(project.Weight) * scale;
        var diameter = radius * 2.0;

        var stack = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Opacity = dimmed ? 0.32 : 1.0
        };

        var circle = new Border
        {
            Width = diameter,
            Height = diameter,
            CornerRadius = new CornerRadius(radius),
            BorderThickness = new Thickness(selected ? 2 : 1),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        circle.SetResourceReference(Border.BackgroundProperty, selected ? "SelectedBrush" : "FieldBrush");
        circle.SetResourceReference(Border.BorderBrushProperty, selected ? "MintBrush" : "LineStrongBrush");

        var initials = new TextBlock
        {
            Text = project.Initials,
            FontSize = Math.Max(10, diameter * 0.34),
            FontWeight = FontWeights.SemiBold,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center
        };
        initials.SetResourceReference(TextBlock.ForegroundProperty, "TextBrush");
        circle.Child = initials;
        stack.Children.Add(circle);

        var namePill = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(5, 1, 5, 1),
            Margin = new Thickness(0, 4, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            Background = Brushes.Transparent
        };
        if (!transparentLabelBg)
            namePill.SetResourceReference(Border.BackgroundProperty, "BackgroundBrush");
        var nameText = new TextBlock
        {
            Text = project.Name,
            FontSize = Math.Max(10.5, 11.5 * scale),
            FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal,
            TextTrimming = TextTrimming.CharacterEllipsis,
            MaxWidth = Math.Round(124 * scale),
            TextWrapping = TextWrapping.NoWrap
        };
        nameText.SetResourceReference(TextBlock.ForegroundProperty, selected ? "TextBrush" : "MutedTextBrush");
        namePill.Child = nameText;
        stack.Children.Add(namePill);

        var button = new Button
        {
            Content = stack,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Padding = new Thickness(4),
            MinHeight = 0,
            Cursor = Cursors.Hand,
            ToolTip = $"{project.Name} · {project.MeetingsCount} meetings"
        };
        button.Template = CreatePlainNodeTemplate();
        AutomationProperties.SetName(button, $"{project.Name}, {AtlasLogic.RingTitle(project.Ring)}");
        button.Click += (_, _) => ProjectSelected?.Invoke(selected ? null : project.Id);
        return button;
    }

    private void RenderAreas()
    {
        _areasHost.Children.Clear();
        var projects = _board?.Projects ?? [];
        var areas = _board?.Areas ?? [];
        var unassigned = projects.Where(p => string.IsNullOrWhiteSpace(p.Area) || !areas.Contains(p.Area, StringComparer.Ordinal)).ToArray();

        foreach (var area in areas)
        {
            var members = projects.Where(p => string.Equals(p.Area, area, StringComparison.Ordinal)).ToArray();
            _areasHost.Children.Add(BuildAreaColumn(area, members, removable: true));
        }

        if (unassigned.Length > 0 || areas.Count == 0)
            _areasHost.Children.Add(BuildAreaColumn("No area", unassigned, removable: false));

        _areasHost.Children.Add(BuildNewAreaColumn());
    }

    private Border BuildAreaColumn(string title, AtlasProjectSummary[] members, bool removable)
    {
        var card = new Border
        {
            Width = 235,
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(12),
            Margin = new Thickness(0, 0, 12, 0),
            VerticalAlignment = VerticalAlignment.Stretch
        };
        card.SetResourceReference(Border.BackgroundProperty, "TopBarBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "HairlineBrush");

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var header = new DockPanel { Height = 26, Margin = new Thickness(0, 0, 0, 10) };
        if (removable)
        {
            var removeBtn = new Button
            {
                Content = "✕",
                Padding = new Thickness(6, 0, 6, 0),
                MinHeight = 22,
                ToolTip = $"Delete area {title}"
            };
            if (TryFindResource("GhostButton") is Style ghost) removeBtn.Style = ghost;
            removeBtn.Click += (_, _) => AreaRemoved?.Invoke(title);
            DockPanel.SetDock(removeBtn, Dock.Right);
            header.Children.Add(removeBtn);
        }

        var titleStack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        titleStack.Children.Add(new TextBlock { Text = title, FontSize = 12.5, FontWeight = FontWeights.SemiBold });
        var countText = new TextBlock { Text = $"  {members.Length}", FontSize = 11.5 };
        countText.SetResourceReference(TextBlock.ForegroundProperty, "FaintTextBrush");
        titleStack.Children.Add(countText);
        header.Children.Add(titleStack);
        grid.Children.Add(header);

        if (members.Length == 0)
        {
            var empty = new TextBlock
            {
                Text = "No projects in this area",
                FontSize = 12,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            empty.SetResourceReference(TextBlock.ForegroundProperty, "FaintTextBrush");
            Grid.SetRow(empty, 1);
            grid.Children.Add(empty);
        }
        else
        {
            var wrap = new WrapPanel { Orientation = Orientation.Horizontal };
            foreach (var m in members.OrderByDescending(x => x.Weight))
            {
                var node = CreateProjectNode(m, string.Equals(_selectedProjectId, m.Id, StringComparison.Ordinal), dimmed: false, scale: 0.95, transparentLabelBg: true);
                node.Margin = new Thickness(4, 4, 8, 12);
                wrap.Children.Add(node);
            }
            var scroll = new ScrollViewer { Content = wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            Grid.SetRow(scroll, 1);
            grid.Children.Add(scroll);
        }

        card.Child = grid;
        return card;
    }

    private FrameworkElement BuildNewAreaColumn()
    {
        var panel = new StackPanel { Width = _addingArea ? 200 : 120, VerticalAlignment = VerticalAlignment.Top };
        if (_addingArea)
        {
            var input = new TextBox { Margin = new Thickness(0, 0, 0, 8) };
            AutomationProperties.SetName(input, "Area name");
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            var addBtn = new Button { Content = "Add", Margin = new Thickness(0, 0, 6, 0) };
            var cancelBtn = new Button { Content = "Cancel" };
            if (TryFindResource("GhostButton") is Style ghost) cancelBtn.Style = ghost;

            void Commit()
            {
                var name = input.Text.Trim();
                if (name.Length > 0)
                {
                    _addingArea = false;
                    AreaAdded?.Invoke(name);
                }
            }
            addBtn.Click += (_, _) => Commit();
            cancelBtn.Click += (_, _) => { _addingArea = false; RenderAreas(); };
            input.KeyDown += (_, e) => { if (e.Key == Key.Enter) Commit(); };

            row.Children.Add(addBtn);
            row.Children.Add(cancelBtn);
            panel.Children.Add(input);
            panel.Children.Add(row);
        }
        else
        {
            var btn = new Button { Content = "+ New area", HorizontalAlignment = HorizontalAlignment.Left };
            if (TryFindResource("GhostButton") is Style ghost) btn.Style = ghost;
            btn.Click += (_, _) => { _addingArea = true; RenderAreas(); };
            panel.Children.Add(btn);
        }
        return panel;
    }

    private static ControlTemplate CreatePlainNodeTemplate()
    {
        var template = new ControlTemplate(typeof(Button));
        var grid = new FrameworkElementFactory(typeof(Grid));
        var presenter = new FrameworkElementFactory(typeof(ContentPresenter));
        grid.AppendChild(presenter);
        template.VisualTree = grid;
        return template;
    }
}
