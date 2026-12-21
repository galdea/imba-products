using System.Diagnostics;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using HallE.Core;
using HallE.Windows.Services;
using HallE.Windows.UI;
using Microsoft.Win32;
using ShapePath = System.Windows.Shapes.Path;

namespace HallE.Windows;

/// <summary>
/// Onboarding Hub for Windows. Discovers local clients and registers MCP only on request.
/// - Reuses Google account sign-in organically and supports Read AI, Teams, Zoom, Granola,
///   Fireflies.ai, and local files (.vtt/.srt/.md/.txt/.json/.zip).
/// - Conditional Step 2 skipped when selected sources are already connected; hover '?' help ONLY on manual cards.
/// </summary>
internal sealed class OnboardingHubWindow : Window
{
    private sealed record ProviderSpec(
        string Id,
        string Name,
        string DescriptionEn,
        string DescriptionEs,
        bool IsOngoing,
        bool SupportsOneTimeKey);

    private static readonly ProviderSpec[] Providers =
    [
        new("read_ai", "Read AI", "Sync reports and consolidate context with Imba.", "Sincroniza reportes y consolida contexto con Imba.", true, false),
        new("google_meet", "Google", "Calendar, Gmail, Drive, Meet", "Calendar, Gmail, Drive, Meet", true, false),
        new("microsoft_teams", "Microsoft", "Outlook, OneDrive, SharePoint, Teams", "Outlook, OneDrive, SharePoint, Teams", true, false),
        new("zoom", "Zoom", "Cloud recordings or local .vtt transcripts.", "Grabaciones en nube o transcripciones .vtt locales.", true, false),
        new("granola", "Granola", "One-time migration via personal key or exports.", "Migración única con clave personal o exportaciones.", false, true),
        new("fireflies", "Fireflies.ai", "One-time migration via API key or .srt/.json exports.", "Migración única por clave API o .srt/.json.", false, true),
        new("local_files", "Files or folder", "Import .vtt, .srt, .md, .txt, .json, or .zip from this PC.", "Sube .vtt, .srt, .md, .txt, .json o .zip desde este PC.", false, false),
    ];

    private readonly LibraryStore _library;
    private readonly OnboardingHubClient _client;
    private readonly AccountSessionStore _sessionStore;
    private readonly LocalLlmAutoDetector _detector = new();
    private readonly WindowsMcpAutoConnector _mcpConnector = new();
    private readonly string _origin;

    private readonly StackPanel _rootPanel = new() { Margin = new Thickness(22) };
    private readonly TextBlock _headerTitle = new() { FontSize = 16, FontWeight = FontWeights.SemiBold };
    private readonly TextBlock _headerSub = new() { FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) };
    private readonly StackPanel _stepBar = new() { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 12) };
    private readonly StackPanel _bodyPanel = new();
    private readonly StackPanel _footerRight = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };

    private int _step = 1;
    private readonly HashSet<string> _selected = ["read_ai", "google_meet"];
    private List<string> _step2SessionIds = [];
    private IReadOnlyList<InstalledLlmClient> _llms = [];
    private readonly HashSet<LocalLlmKind> _pausedLlms = [];
    private string? _signedInEmail;
    private readonly Dictionary<string, OnboardingProviderStatusDto> _serverStatuses = new();
    private readonly HashSet<string> _awaitingBrowser = [];
    private readonly Dictionary<string, string> _loadingStages = new();
    private readonly Dictionary<string, string> _providerMessages = new();
    private readonly Dictionary<string, string> _providerErrors = new();
    private OnboardingTriageDto? _triage;
    private OnboardingPersonalLibraryDto? _personalLibrary;
    private readonly HashSet<string> _excludedTranscriptIds = [];
    private bool _hasLoadedStatus;
    private bool _showExampleDrawer;

    private readonly bool _offlinePreview;

    private sealed class OfflineBlockedHttpHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Network access is blocked in offline preview.");
    }

    public OnboardingHubWindow(LibraryStore library, bool offlinePreview = false)
    {
        _library = library;
        _offlinePreview = offlinePreview;
        _origin = typeof(OnboardingHubWindow).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "AccountOrigin")?.Value ?? "";
        _client = offlinePreview ? new OnboardingHubClient(_origin, new OfflineBlockedHttpHandler()) : new OnboardingHubClient(_origin);
        _sessionStore = new AccountSessionStore(library.RootPath);

        if (TryFindResource(typeof(Window)) is Style windowStyle) Style = windowStyle;
        Title = "Imba Context";
        Width = 760;
        Height = 680;
        MinWidth = 600;
        MinHeight = 520;
        WindowSizing.FitToWorkArea(this);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;

        var scroll = new ScrollViewer { Content = _rootPanel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        scroll.SetResourceReference(Control.BackgroundProperty, "BackgroundBrush");
        Content = scroll;
        Closed += (_, _) => _client.Dispose();
        if (offlinePreview)
        {
            _hasLoadedStatus = true;
            Render();
            _rootPanel.IsEnabled = false;
            return;
        }
        Loaded += async (_, _) => await RefreshAllAsync();
        Activated += async (_, _) =>
        {
            if (_awaitingBrowser.Count > 0)
                await RefreshAllAsync();
        };

        Render();
    }

    private string? AccessToken => _offlinePreview ? null : _sessionStore.Load(_origin)?.Credentials.Token;

    private static string T(string en, string es) => AccountLabels.T(en, es);

    private bool IsConnected(string id)
    {
        if (!_serverStatuses.TryGetValue(id, out var st)) return false;
        return st.Status is "active" or "connected" or "migrated_once";
    }

    private List<ProviderSpec> ProvidersNeedingStep2()
        => Providers.Where(p => _selected.Contains(p.Id) && !IsConnected(p.Id)).ToList();

    private async Task RefreshAllAsync()
    {
        var detected = await Task.Run(() => _detector.DetectInstalled());
        var session = _sessionStore.Load(_origin);
        _signedInEmail = session?.Credentials.Email;
        var token = session?.Credentials.Token;
        if (!string.IsNullOrWhiteSpace(token) && !string.IsNullOrWhiteSpace(_origin))
        {
            var connectedLlms = new List<InstalledLlmClient>();
            foreach (var llm in detected)
            {
                if (!llm.Installed)
                {
                    connectedLlms.Add(llm);
                }
                else if (_pausedLlms.Contains(llm.Kind))
                {
                    connectedLlms.Add(llm with { ConnectionState = LocalLlmConnectionState.Paused });
                }
                else
                {
                    connectedLlms.Add(llm with { ConnectionState = _mcpConnector.CheckRegistration(llm, _origin) });
                }
            }
            _llms = connectedLlms;

            try
            {
                var status = await _client.GetStatusAsync(token);
                _serverStatuses.Clear();
                if (status.Providers != null)
                {
                    foreach (var p in status.Providers)
                    {
                        _serverStatuses[p.Provider] = p;
                        if (p.Status is "pending_confirmation" or "active" or "connected" or "error" or "revoked")
                        {
                            if (_awaitingBrowser.Remove(p.Provider)) _loadingStages.Remove(p.Provider);
                        }
                    }
                }
                _hasLoadedStatus = true;
            }
            catch
            {
                _hasLoadedStatus = true;
            }
        }
        else
        {
            _llms = detected;
            _hasLoadedStatus = true;
        }
        Render();
    }

    private void Render()
    {
        _rootPanel.Children.Clear();

        (_headerTitle.Text, _headerSub.Text) = _step switch
        {
            1 => (T("Your AIs & meeting history", "Tus IAs y reuniones"), T("Everything starts private to you. Nothing is shared without your approval.", "Todo entra primero a tu biblioteca privada. Nada se comparte sin tu aprobación.")),
            2 => (T("Connect selected sources", "Conecta lo elegido"), T("Authorize in your browser or upload exported files safely into Imba Context.", "Autoriza en tu navegador o sube archivos de forma segura a Imba Context.")),
            _ => (T("Your private library & projects", "Tu biblioteca privada y proyectos"), T("Only you see these meetings until you explicitly propose a group.", "Solo tú ves estas reuniones hasta que propongas un grupo.")),
        };
        if (TryFindResource("MutedTextBrush") is Brush muted) _headerSub.Foreground = muted;

        _rootPanel.Children.Add(_headerTitle);
        _rootPanel.Children.Add(_headerSub);

        RenderStepBar();
        _rootPanel.Children.Add(_stepBar);

        _bodyPanel.Children.Clear();
        if (_step == 1) RenderStep1();
        else if (_step == 2) RenderStep2();
        else RenderStep3();
        _rootPanel.Children.Add(_bodyPanel);

        RenderFooter();
        _rootPanel.Children.Add(_footerRight);
    }

    private void RenderStepBar()
    {
        _stepBar.Children.Clear();
        var showStep2 = (_hasLoadedStatus && ProvidersNeedingStep2().Count > 0) || _step == 2;
        AddStepPill(1, "1. " + T("Sources", "Fuentes"));
        if (showStep2) AddStepPill(2, "2. " + T("Connect", "Conectar"));
        AddStepPill(3, (showStep2 ? "3. " : "2. ") + T("Private library", "Biblioteca privada"));
    }

    private void AddStepPill(int target, string label)
    {
        var btn = new Button
        {
            Content = label,
            Margin = new Thickness(0, 0, 8, 0),
            Style = TryFindResource(_step == target ? typeof(Button) : "SecondaryButton") as Style,
        };
        btn.Click += (_, _) =>
        {
            if (target == 2)
            {
                var pending = ProvidersNeedingStep2();
                if (pending.Count == 0) { _step = 3; Render(); return; }
                _step2SessionIds = pending.Select(p => p.Id).ToList();
            }
            _step = target;
            if (_step == 3) _ = RefreshTriageAsync();
            Render();
        };
        _stepBar.Children.Add(btn);
    }

    private void RenderStep1()
    {
        var heading = new DockPanel();
        if (WindowsMcpAutoConnector.GrokSetupAddress(_origin) is { } address)
        {
            var setup = new Button { Content = T("Set up Grok…", "Configurar Grok…"), Padding = new Thickness(10, 0, 10, 0) };
            if (TryFindResource("SecondaryButton") is Style secStyle) setup.Style = secStyle;
            setup.Click += (_, _) =>
            {
                var message = T("In Grok, choose New Connector → Custom and paste this address. Review permissions before approving.",
                                "En Grok, elige Nuevo conector → Personalizado y pega esta dirección. Revisa los permisos antes de aprobar.");
                if (MessageBox.Show(this, message + "\n\n" + address + "\n\n" +
                    T("Copy address and open Grok?", "¿Copiar la dirección y abrir Grok?"), "Grok", MessageBoxButton.YesNo) != MessageBoxResult.Yes) return;
                try
                {
                    Clipboard.SetText(address);
                    Process.Start(new ProcessStartInfo("https://grok.com/connectors") { UseShellExecute = true });
                }
                catch (Exception) { MessageBox.Show(this, T("Open grok.com/connectors manually.", "Abre grok.com/connectors manualmente.")); }
            };
            DockPanel.SetDock(setup, Dock.Right);
            heading.Children.Add(setup);
        }
        heading.Children.Add(new TextBlock
        {
            Text = T("Your assistants", "Tus asistentes"),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 4, 0, 6),
        });

        _bodyPanel.Children.Add(heading);
        var installedLlms = _llms.Where(l => l.Installed).ToList();
        if (installedLlms.Count == 0)
        {
            _bodyPanel.Children.Add(new TextBlock
            {
                Text = T("No local AI CLI detected yet (Codex, Claude, Antigravity, Gemini, Cursor).", "Aún no se detectaron apps de IA instaladas (Codex, Claude, Antigravity, Gemini, Cursor)."),
                Foreground = TryFindResource("MutedTextBrush") as Brush ?? Brushes.Gray,
                Margin = new Thickness(0, 0, 0, 12),
            });
        }
        else
        {
            var llmWrap = new WrapPanel { Margin = new Thickness(0, 0, 0, 14) };
            foreach (var llm in installedLlms)
            {
                var stateLabel = llm.ConnectionState switch
                {
                    LocalLlmConnectionState.Connected => T("Registered", "Registrado"),
                    LocalLlmConnectionState.Conflict => T("Check profile", "Revisar perfil"),
                    LocalLlmConnectionState.NeedsApproval => T("Finish in app", "Completar en app"),
                    LocalLlmConnectionState.Paused => T("Paused", "En pausa"),
                    _ => T("Detected", "Detectado"),
                };
                var border = new Border
                {
                    BorderBrush = TryFindResource("BorderBrush") as Brush ?? Brushes.Gray,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(10, 8, 10, 8),
                    Margin = new Thickness(0, 0, 8, 8),
                };
                var stack = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
                var logo = CreateLlmBadge(llm.Kind);
                logo.Margin = new Thickness(0, 0, 8, 0);
                stack.Children.Add(logo);
                stack.Children.Add(new TextBlock
                {
                    Text = llm.DisplayName,
                    FontWeight = FontWeights.SemiBold,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(0, 0, 8, 0),
                });
                stack.Children.Add(new TextBlock
                {
                    Text = stateLabel,
                    VerticalAlignment = VerticalAlignment.Center,
                    Foreground = llm.ConnectionState == LocalLlmConnectionState.Connected
                        ? Brushes.ForestGreen
                        : (TryFindResource("MutedTextBrush") as Brush ?? Brushes.SlateGray),
                    Margin = new Thickness(0, 0, 8, 0),
                });
                if ((llm.Kind is LocalLlmKind.Codex or LocalLlmKind.Claude ||
                     (llm.Kind == LocalLlmKind.Antigravity && string.Equals(System.IO.Path.GetFileNameWithoutExtension(llm.ExecutablePath), "agy", StringComparison.OrdinalIgnoreCase)))
                    && llm.ConnectionState == LocalLlmConnectionState.DetectedConnecting && !string.IsNullOrEmpty(llm.ExecutablePath))
                {
                    var connect = new Button { Content = T("Register", "Registrar"), Padding = new Thickness(6, 2, 6, 2), FontSize = 11 };
                    connect.Click += async (_, _) =>
                    {
                        connect.IsEnabled = false;
                        try
                        {
                            var result = await _mcpConnector.EnsureConnectedAsync(llm, _origin);
                            await RefreshAllAsync();
                            if (result.ConnectionState != LocalLlmConnectionState.Connected)
                                MessageBox.Show(this, T("Registration could not be verified. Check the assistant’s settings.", "No se pudo verificar el registro. Revisa la configuración del asistente."));
                        }
                        catch (Exception ex) { MessageBox.Show(this, ex.Message); connect.IsEnabled = true; }
                    };
                    stack.Children.Add(connect);
                }
                border.Child = stack;
                llmWrap.Children.Add(border);
            }
            _bodyPanel.Children.Add(llmWrap);
        }

        // Section B: Mail & Meetings
        _bodyPanel.Children.Add(new TextBlock
        {
            Text = T("Your emails & meetings", "Tus correos y reuniones"),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 4, 0, 6),
        });

        foreach (var p in Providers)
        {
            var subtitle = T(p.DescriptionEn, p.DescriptionEs);
            var rowPanel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            var providerIcon = CreateProviderBadge(p.Id);
            providerIcon.Margin = new Thickness(0, 0, 8, 0);
            rowPanel.Children.Add(providerIcon);
            rowPanel.Children.Add(new TextBlock
            {
                Text = $"{p.Name} — {subtitle}" + (IsConnected(p.Id) ? $" ({T("Connected", "Conectado")})" : ""),
                VerticalAlignment = VerticalAlignment.Center,
            });
            var cb = new CheckBox
            {
                IsChecked = _selected.Contains(p.Id),
                Content = rowPanel,
                Margin = new Thickness(0, 4, 0, 4),
            };
            AutomationProperties.SetName(cb, p.Name);
            cb.Checked += (_, _) => { _selected.Add(p.Id); Render(); };
            cb.Unchecked += (_, _) => { _selected.Remove(p.Id); Render(); };
            _bodyPanel.Children.Add(cb);
            if (IsConnected(p.Id) && (_serverStatuses[p.Id].AccountSources || p.Id == "zoom"))
            {
                var manage = new Button { Content = T("Manage accounts", "Administrar cuentas"), HorizontalAlignment = HorizontalAlignment.Left };
                manage.Click += (_, _) =>
                {
                    _selected.Add(p.Id);
                    _step2SessionIds = ProvidersNeedingStep2().Select(x => x.Id).Append(p.Id).ToList();
                    _step = 2;
                    Render();
                };
                _bodyPanel.Children.Add(manage);
            }
        }
    }

    private static FrameworkElement CreateLlmBadge(LocalLlmKind kind)
    {
        var (bgHex, fgHex, pathData, width) = kind switch
        {
            LocalLlmKind.Claude => (
                "#201D1C",
                "#D97757",
                "M21 10.5h3v3h-3v3h-1.5v3H18v-3h-1.5v3H15v-3H9v3H7.5v-3H6v3H4.5v-3H3v-3H0v-3h3v-6h18Zm-15 0h1.5v-3H6Zm10.5 0H18v-3h-1.5z",
                24.0),
            LocalLlmKind.Antigravity => (
                "#050505",
                "#3186FF",
                "M101.6992 103.695C106.3659 107.195 113.366 104.8617 106.9492 98.445C87.6992 79.7783 91.7825 28.445 67.8659 28.445C43.9492 28.445 48.0325 79.7783 28.7825 98.445C21.7825 105.445 29.3658 107.195 34.0325 103.695C52.1159 91.445 50.9492 69.8617 67.8659 69.8617C84.7825 69.8617 83.6159 91.445 101.6992 103.695Z",
                136.0),
            LocalLlmKind.Gemini => (
                "#1E1D27",
                "#8E75B2",
                "M12 2.5 Q13.4 10.6 21.5 12 Q13.4 13.4 12 21.5 Q10.6 13.4 2.5 12 Q10.6 10.6 12 2.5 Z",
                24.0),
            LocalLlmKind.Cursor => (
                "#1B1E24",
                "#F2F2F2",
                "M11.503.131 1.891 5.678a.84.84 0 0 0-.42.726v11.188c0 .3.162.575.42.724l9.609 5.55a1 1 0 0 0 .998 0l9.61-5.55a.84.84 0 0 0 .42-.724V6.404a.84.84 0 0 0-.42-.726L12.497.131a1.01 1.01 0 0 0-.996 0M2.657 6.338h18.55c.263 0 .43.287.297.515L12.23 22.918c-.062.107-.229.064-.229-.06V12.335a.59.59 0 0 0-.295-.51l-9.11-5.257c-.109-.063-.064-.23.061-.23",
                24.0),
            _ => (
                "#1B1E24",
                "#FFFFFF",
                "M12 3 L19.8 7.5 L19.8 16.5 L12 21 L4.2 16.5 L4.2 7.5 Z M12 7.5 L15.9 9.75 L15.9 14.25 L12 16.5 L8.1 14.25 L8.1 9.75 Z",
                24.0),
        };
        var canvas = new Canvas { Width = width, Height = width };
        canvas.Children.Add(new ShapePath
        {
            Fill = (Brush)new BrushConverter().ConvertFromString(fgHex)!,
            Data = Geometry.Parse(pathData),
        });
        return new Border
        {
            Width = 22,
            Height = 22,
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(3),
            Background = (Brush)new BrushConverter().ConvertFromString(bgHex)!,
            Child = new Viewbox { Child = canvas },
        };
    }

    private static FrameworkElement CreateProviderBadge(string providerId)
    {
        var (bgHex, text) = providerId switch
        {
            "read_ai" => ("#5A2DFF", "R"),
            "google_meet" => ("#1A73E8", "G"),
            "microsoft_teams" => ("#505AC9", "T"),
            "zoom" => ("#0B5CFF", "Z"),
            "granola" => ("#1C6B43", "Gr"),
            "fireflies" => ("#6C4DF6", "Fi"),
            _ => ("#475569", "Fl"),
        };
        return new Border
        {
            Width = 18,
            Height = 18,
            CornerRadius = new CornerRadius(4),
            Background = (Brush)new BrushConverter().ConvertFromString(bgHex)!,
            Child = new TextBlock
            {
                Text = text,
                Foreground = Brushes.White,
                FontSize = 10,
                FontWeight = FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
    }

    private void RenderAccounts(StackPanel card, string provider, OnboardingProviderStatusDto server)
    {
        Button ActionButton(string title, Func<Task> action)
        {
            var button = new Button { Content = title, Margin = new Thickness(4), HorizontalAlignment = HorizontalAlignment.Left };
            button.Click += async (_, _) =>
            {
                button.IsEnabled = false;
                _providerMessages.Remove(provider);
                _providerErrors.Remove(provider);
                try { await action(); }
                catch (Exception ex) { _providerErrors[provider] = ex.Message; Render(); }
                finally { button.IsEnabled = true; }
            };
            return button;
        }

        foreach (var account in server.Connections ?? [])
        {
            var header = new WrapPanel();
            header.Children.Add(new TextBlock { Text = account.AccountLabel, VerticalAlignment = VerticalAlignment.Center });
            if (account.Status == "pending_confirmation")
                header.Children.Add(ActionButton(T("Confirm account", "Confirmar cuenta"), () => RunConfirmAsync(provider, account.Id, false)));
            header.Children.Add(ActionButton(T("Disconnect", "Desconectar"), () => RunDisconnectAsync(provider, account.Id)));
            card.Children.Add(header);
            if (account.Status != "active") continue;
            foreach (var source in account.Sources ?? [])
            {
                var row = new WrapPanel();
                var toggle = new CheckBox { Content = source.Label, IsChecked = source.Enabled, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(4) };
                toggle.Click += async (_, _) =>
                {
                    toggle.IsChecked = source.Enabled;
                    await RunStartOAuthAsync(provider, account.Id, source.Id, source.Enabled);
                };
                row.Children.Add(toggle);
                if (source.Enabled)
                {
                    var title = source.Imports ? T("Import notes", "Importar notas") : T("Preview", "Vista previa");
                    row.Children.Add(ActionButton(title, async () =>
                    {
                        var token = AccessToken;
                        if (string.IsNullOrWhiteSpace(token)) return;
                        var result = await _client.SyncProviderAsync(token, provider, connectionId: account.Id, source: source.Id);
                        if (result.Preview is { } items)
                            MessageBox.Show(this, items.Length == 0 ? T("No results", "Sin resultados") : string.Join(Environment.NewLine, items), account.AccountLabel + " · " + source.Label);
                        else
                        {
                            _providerMessages[provider] = T($"{result.ImportedCount} meetings imported.", $"{result.ImportedCount} reuniones importadas.");
                            await RefreshAllAsync();
                        }
                    }));
                }
                if (source.Enabled && !source.Imports && provider is "google_meet" or "microsoft_teams")
                {
                    row.Children.Add(ActionButton(T("Sync privately", "Sincronizar en privado"), () => ShowPrivateSyncAsync(provider, account, source, false)));
                    row.Children.Add(ActionButton(T("View saved", "Ver guardado"), () => ShowPrivateSyncAsync(provider, account, source, true)));
                }
                card.Children.Add(row);
            }
        }
        var actions = new WrapPanel();
        if (server.OauthConfigured)
            actions.Children.Add(ActionButton(provider == "google_meet" ? T("Connect Google", "Conectar Google") : T("Connect Microsoft", "Conectar Microsoft"),
                () => RunStartOAuthAsync(provider, source: "identity")));
        if (_awaitingBrowser.Contains(provider))
            actions.Children.Add(ActionButton(T("Check again", "Revisar de nuevo"), RefreshAllAsync));
        actions.Children.Add(ActionButton(T("Import files…", "Importar archivos…"), () => PickAndImportFilesAsync(provider)));
        card.Children.Add(actions);
    }

    private void RenderStep2()
    {
        var ids = _step2SessionIds.Count > 0 ? _step2SessionIds : ProvidersNeedingStep2().Select(p => p.Id).ToList();
        foreach (var p in Providers.Where(x => ids.Contains(x.Id)))
        {
            _serverStatuses.TryGetValue(p.Id, out var server);
            var isConnected = IsConnected(p.Id);
            var isPending = server?.Status == "pending_confirmation";
            var oauthConfigured = server?.OauthConfigured == true;
            var isLoading = _loadingStages.TryGetValue(p.Id, out var stageText);
            var showsOAuth = _hasLoadedStatus && p.IsOngoing && oauthConfigured;
            var showHoverHelp = _hasLoadedStatus && !isLoading && !isPending && !isConnected && !showsOAuth;

            var card = new Border
            {
                BorderBrush = TryFindResource("BorderBrush") as Brush ?? Brushes.Gray,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(14),
                Margin = new Thickness(0, 0, 0, 10),
            };
            var cardStack = new StackPanel();

            var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
            head.Children.Add(new TextBlock { Text = p.Name, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });

            if (showHoverHelp)
            {
                var helpBtn = BuildHoverHelpButton(p);
                DockPanel.SetDock(helpBtn, Dock.Right);
                head.Children.Add(helpBtn);
            }
            cardStack.Children.Add(head);

            if (server is { AccountSources: true } && (oauthConfigured || server.Connections?.Length > 0))
            {
                RenderAccounts(cardStack, p.Id, server);
            }
            else if (isPending)
            {
                cardStack.Children.Add(new TextBlock
                {
                    Text = T($"Confirm connected account: {server?.AccountLabel ?? p.Name}", $"Confirma la cuenta conectada: {server?.AccountLabel ?? p.Name}"),
                    Margin = new Thickness(0, 0, 0, 6),
                });
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                var confirmBtn = new Button { Content = T("Confirm & import", "Confirmar e importar"), Margin = new Thickness(0, 0, 8, 0) };
                confirmBtn.Click += async (_, _) => await RunConfirmAsync(p.Id, server?.ConnectionId);
                var cancelBtn = new Button { Content = T("Cancel connection", "Cancelar conexión"), Style = TryFindResource("SecondaryButton") as Style };
                cancelBtn.Click += async (_, _) => await RunDisconnectAsync(p.Id, server?.ConnectionId);
                row.Children.Add(confirmBtn);
                row.Children.Add(cancelBtn);
                cardStack.Children.Add(row);
            }
            else if (showsOAuth)
            {
                var row = new StackPanel { Orientation = Orientation.Horizontal };
                var authBtn = new Button { Content = T("Authorize in browser", "Autorizar en navegador"), Margin = new Thickness(0, 0, 8, 0) };
                authBtn.Click += async (_, _) => await RunStartOAuthAsync(p.Id);
                row.Children.Add(authBtn);
                if (_awaitingBrowser.Contains(p.Id))
                {
                    var checkBtn = new Button { Content = T("Check again", "Revisar de nuevo"), Margin = new Thickness(0, 0, 8, 0), Style = TryFindResource("SecondaryButton") as Style };
                    checkBtn.Click += async (_, _) => await RefreshAllAsync();
                    row.Children.Add(checkBtn);
                }
                var fileLink = new Button { Content = T("Import files instead…", "O importar archivos…"), Style = TryFindResource("SecondaryButton") as Style };
                fileLink.Click += async (_, _) => await PickAndImportFilesAsync(p.Id);
                row.Children.Add(fileLink);
                cardStack.Children.Add(row);
            }
            else if (p.SupportsOneTimeKey)
            {
                var keyRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
                var keyBox = new PasswordBox { Width = 280, Margin = new Thickness(0, 0, 8, 0) };
                AutomationProperties.SetName(keyBox, T($"Personal key for {p.Name}", $"Clave personal para {p.Name}"));
                var goBtn = new Button { Content = T("Import one-time history", "Importar historial único") };
                goBtn.Click += async (_, _) => await RunOneTimeKeyAsync(p.Id, keyBox);
                keyRow.Children.Add(keyBox);
                keyRow.Children.Add(goBtn);
                cardStack.Children.Add(keyRow);

                var fileBtn = new Button { Content = T("Import exported files…", "Importar archivos…"), HorizontalAlignment = HorizontalAlignment.Left, Style = TryFindResource("SecondaryButton") as Style };
                fileBtn.Click += async (_, _) => await PickAndImportFilesAsync(p.Id);
                cardStack.Children.Add(fileBtn);
            }
            else
            {
                var fileBtn = new Button { Content = T("Choose files (.vtt, .srt, .md, .zip)…", "Elegir archivos (.vtt, .srt, .md, .zip)…"), HorizontalAlignment = HorizontalAlignment.Left };
                fileBtn.Click += async (_, _) => await PickAndImportFilesAsync(p.Id);
                cardStack.Children.Add(fileBtn);
            }

            if (p.Id == "zoom" && isConnected && !string.IsNullOrWhiteSpace(server?.ConnectionId))
            {
                var account = new HubAccount(server.ConnectionId!, server.AccountLabel ?? "Zoom", "active", null);
                var source = new HubSource("recordings", T("Recordings", "Grabaciones"), true, false);
                var actions = new WrapPanel();
                foreach (var saved in new[] { false, true })
                {
                    var button = new Button { Content = saved ? T("View saved recordings", "Ver grabaciones guardadas") : T("Sync recordings privately", "Sincronizar grabaciones en privado"), Margin = new Thickness(4) };
                    button.Click += async (_, _) =>
                    {
                        button.IsEnabled = false;
                        try { await ShowPrivateSyncAsync("zoom", account, source, saved); }
                        catch (Exception ex) { _providerErrors[p.Id] = ex.Message; Render(); }
                        finally { button.IsEnabled = true; }
                    };
                    actions.Children.Add(button);
                }
                cardStack.Children.Add(actions);
            }

            if (isLoading)
            {
                var loaderPanel = new StackPanel { Margin = new Thickness(0, 8, 0, 0) };
                loaderPanel.Children.Add(new TextBlock { Text = stageText, FontSize = 12, Margin = new Thickness(0, 0, 0, 4) });
                loaderPanel.Children.Add(new ProgressBar { IsIndeterminate = true, Height = 5 });
                cardStack.Children.Add(loaderPanel);
            }
            else if (_providerMessages.TryGetValue(p.Id, out var okMsg))
            {
                cardStack.Children.Add(new TextBlock { Text = okMsg, Foreground = Brushes.ForestGreen, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
            }
            else if (_providerErrors.TryGetValue(p.Id, out var errMsg))
            {
                cardStack.Children.Add(new TextBlock { Text = errMsg, Foreground = Brushes.IndianRed, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
            }

            card.Child = cardStack;
            _bodyPanel.Children.Add(card);
        }
    }

    private Button BuildHoverHelpButton(ProviderSpec p)
    {
        var guideText = p.SupportsOneTimeKey
            ? T("Create a personal key in settings and paste it here (erased after import), or pick exported .md/.json/.zip files.",
                "Crea una clave personal en ajustes y pégala aquí (se descarta tras importar), o elige archivos .md/.json/.zip.")
            : T("Export .vtt, .srt, .md, .txt, .json, or .zip and pick the files below.",
                "Exporta como .vtt, .srt, .md, .txt, .json o .zip y selecciona los archivos abajo.");

        var popup = new Popup
        {
            Placement = PlacementMode.Bottom,
            StaysOpen = false,
            Child = new Border
            {
                Background = TryFindResource("SurfaceBrush") as Brush ?? Brushes.White,
                BorderBrush = TryFindResource("BorderBrush") as Brush ?? Brushes.Gray,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12),
                MaxWidth = 320,
                Child = new TextBlock { Text = $"{p.Name}\n{guideText}", TextWrapping = TextWrapping.Wrap, FontSize = 12 },
            },
        };
        var helpBtn = new Button
        {
            Content = "?",
            Width = 24,
            Height = 24,
            HorizontalAlignment = HorizontalAlignment.Right,
            Style = TryFindResource("SecondaryButton") as Style,
        };
        popup.PlacementTarget = helpBtn;
        AutomationProperties.SetName(helpBtn, T($"Help for {p.Name}", $"Ayuda para {p.Name}"));
        helpBtn.MouseEnter += (_, _) => popup.IsOpen = true;
        helpBtn.MouseLeave += async (_, _) =>
        {
            await Task.Delay(160);
            if (!helpBtn.IsMouseOver && !popup.IsMouseOver) popup.IsOpen = false;
        };
        popup.MouseLeave += async (_, _) =>
        {
            await Task.Delay(160);
            if (!helpBtn.IsMouseOver && !popup.IsMouseOver) popup.IsOpen = false;
        };
        helpBtn.Click += (_, _) => popup.IsOpen = !popup.IsOpen;
        return helpBtn;
    }

    private void RenderStep3()
    {
        var total = Math.Max(_triage?.PersonalCount ?? 0, _personalLibrary?.Items?.Length ?? 0);
        _bodyPanel.Children.Add(new TextBlock
        {
            Text = T($"{total} meetings in your private personal library", $"{total} reuniones en tu biblioteca personal privada"),
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 10),
        });

        var confirmed = OnboardingHubClient.FilterConfirmedConsolidations(_triage?.CrossCheckMatches);
        if (confirmed.Count > 0)
        {
            var first = confirmed[0];
            var strip = new Border
            {
                BorderBrush = TryFindResource("BorderBrush") as Brush ?? Brushes.Gray,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(8),
                Padding = new Thickness(12),
                Margin = new Thickness(0, 0, 0, 12),
            };
            var stripStack = new StackPanel();
            stripStack.Children.Add(new TextBlock
            {
                Text = T("Meetings present in both Imba Context and another source are consolidated automatically for better context.",
                         "Consolidamos automáticamente las reuniones presentes en Imba Context y en otras fuentes para darte mejor contexto."),
                TextWrapping = TextWrapping.Wrap,
            });
            var chip = new Button
            {
                Content = T($"Example: {first.CrosscheckReport?.EffectiveMatchedTitle ?? first.Title}", $"Ejemplo: {first.CrosscheckReport?.EffectiveMatchedTitle ?? first.Title}"),
                Margin = new Thickness(0, 6, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Left,
                Style = TryFindResource("SecondaryButton") as Style,
            };
            chip.Click += (_, _) => { _showExampleDrawer = !_showExampleDrawer; Render(); };
            stripStack.Children.Add(chip);
            if (_showExampleDrawer)
            {
                var extra = first.CrosscheckReport?.MissingSpeakersInPrimary is { Length: > 0 } sp
                    ? $" (+{sp.Length}: {string.Join(", ", sp)})"
                    : "";
                stripStack.Children.Add(new TextBlock
                {
                    Text = T("Primary Imba transcript kept intact", "Transcripción principal de Imba intacta") + extra,
                    Foreground = TryFindResource("MutedTextBrush") as Brush ?? Brushes.Gray,
                    Margin = new Thickness(0, 6, 0, 0),
                    FontSize = 12,
                });
            }
            strip.Child = stripStack;
            _bodyPanel.Children.Add(strip);
        }

        if (_triage?.Clusters != null)
        {
            foreach (var c in _triage.Clusters)
            {
                var card = new Border
                {
                    BorderBrush = TryFindResource("BorderBrush") as Brush ?? Brushes.Gray,
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(8),
                    Padding = new Thickness(12),
                    Margin = new Thickness(0, 0, 0, 10),
                };
                var cs = new StackPanel();
                cs.Children.Add(new TextBlock { Text = c.EffectiveLabel, FontWeight = FontWeights.SemiBold });
                var audienceText = c.IsAudienceKnown
                    ? T($"{c.EffectiveMemberCount} members, {c.EffectiveGuestCount} guests", $"{c.EffectiveMemberCount} miembros, {c.EffectiveGuestCount} invitados")
                    : T("Audience verified before approval", "Audiencia verificada antes de aprobar");
                cs.Children.Add(new TextBlock
                {
                    Text = T($"Owner: {c.EffectiveOwnerEmail ?? "Project owner"} · {audienceText}", $"Propietario: {c.EffectiveOwnerEmail ?? "Propietario"} · {audienceText}"),
                    Foreground = TryFindResource("MutedTextBrush") as Brush ?? Brushes.Gray,
                    FontSize = 12,
                    Margin = new Thickness(0, 2, 0, 6),
                });
                if (c.Transcripts != null)
                {
                    foreach (var m in c.Transcripts)
                    {
                        var row = new CheckBox
                        {
                            IsChecked = !_excludedTranscriptIds.Contains(m.Id),
                            Content = m.Title,
                            Margin = new Thickness(0, 2, 0, 2),
                        };
                        row.Checked += (_, _) => { _excludedTranscriptIds.Remove(m.Id); Render(); };
                        row.Unchecked += (_, _) => { _excludedTranscriptIds.Add(m.Id); Render(); };
                        cs.Children.Add(row);
                    }
                }
                if (!string.IsNullOrWhiteSpace(c.EffectiveProjectId))
                {
                    var ids = (c.Transcripts ?? []).Where(t => !_excludedTranscriptIds.Contains(t.Id)).Select(t => t.Id).ToArray();
                    var sendBtn = new Button
                    {
                        Content = T($"Propose to project ({ids.Length})", $"Proponer al proyecto ({ids.Length})"),
                        IsEnabled = ids.Length > 0 && c.IsAudienceKnown,
                        HorizontalAlignment = HorizontalAlignment.Right,
                        Margin = new Thickness(0, 8, 0, 0),
                    };
                    sendBtn.Click += async (_, _) =>
                    {
                        var tok = AccessToken;
                        if (string.IsNullOrWhiteSpace(tok)) return;
                        await _client.PromoteTriageAsync(tok, ids, "propose_to_project", c.EffectiveProjectId, c.TargetOwnerUserId);
                        await RefreshTriageAsync();
                    };
                    cs.Children.Add(sendBtn);
                }
                card.Child = cs;
                _bodyPanel.Children.Add(card);
            }
        }
    }

    private void RenderFooter()
    {
        _footerRight.Children.Clear();
        if (_step == 1)
        {
            var needs2 = _hasLoadedStatus && ProvidersNeedingStep2().Count > 0;
            var next = new Button { Content = needs2 ? T("Continue", "Continuar") : T("Go to library", "Ir a mi biblioteca"), IsEnabled = _selected.Count > 0 };
            next.Click += async (_, _) =>
            {
                var pending = ProvidersNeedingStep2();
                if (_hasLoadedStatus && pending.Count == 0)
                {
                    _step = 3;
                    Render();
                    await RefreshTriageAsync();
                }
                else
                {
                    _step2SessionIds = pending.Select(p => p.Id).ToList();
                    _step = 2;
                    Render();
                }
            };
            _footerRight.Children.Add(next);
        }
        else if (_step == 2)
        {
            var back = new Button { Content = T("Back", "Atrás"), Style = TryFindResource("SecondaryButton") as Style, Margin = new Thickness(0, 0, 8, 0) };
            back.Click += (_, _) => { _step = 1; Render(); };
            var review = new Button { Content = T("Review private library", "Revisar biblioteca privada") };
            review.Click += async (_, _) => { _step = 3; Render(); await RefreshTriageAsync(); };
            _footerRight.Children.Add(back);
            _footerRight.Children.Add(review);
        }
        else
        {
            var done = new Button { Content = T("Done", "Listo") };
            done.Click += (_, _) => Close();
            _footerRight.Children.Add(done);
        }
    }

    private async Task ShowPrivateSyncAsync(string provider, HubAccount account, HubSource source, bool saved)
    {
        var token = AccessToken;
        if (string.IsNullOrWhiteSpace(token)) return;
        bool ScopeIsCurrent() => PrivateSyncScope.IsCurrent(token, AccessToken, provider, account.Id, source.Id,
            _serverStatuses.GetValueOrDefault(provider));
        if (!ScopeIsCurrent()) throw new InvalidOperationException(T("The account or source changed. Reopen it and try again.", "Cambió la cuenta o la fuente. Ábrela nuevamente e inténtalo otra vez."));
        PrivateSyncResponse response;
        try { response = await _client.PrivateSyncAsync(token, provider, account.Id, source.Id, saved); }
        catch (OnboardingRequestException ex) when (saved && ex.Status == 404 && ex.Code == "no_saved_sync")
        {
            if (ScopeIsCurrent()) MessageBox.Show(this, T("No saved results yet. Choose Sync privately to create them.", "Aún no hay resultados guardados. Elige Sincronizar en privado para crearlos."), account.AccountLabel + " · " + source.Label);
            return;
        }
        catch (OnboardingRequestException ex) when (ex.Status == 403 && ex.Code == "source_content_consent_required")
        {
            if (!ScopeIsCurrent()) return;
            if (MessageBox.Show(this, T("This needs permission to read content for this source. Continue to the provider?", "Esta fuente necesita permiso para leer contenido. ¿Continuar al proveedor?"), source.Label, MessageBoxButton.YesNo) == MessageBoxResult.Yes && ScopeIsCurrent())
                await RunStartOAuthAsync(provider, account.Id, source.Id, content: true);
            return;
        }
        if (!ScopeIsCurrent()) return;
        var window = new Window { Owner = this, Title = account.AccountLabel + " · " + source.Label,
            Width = 680, Height = 540, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var panel = new StackPanel { Margin = new Thickness(16) };
        window.Activated += (_, _) => { if (!ScopeIsCurrent()) window.Close(); };
        void RenderPrivate(PrivateSyncResponse page)
        {
            panel.Children.Clear();
            if (page.Unavailable > 0)
                panel.Children.Add(new TextBlock { Text = T("Some channels were unavailable.", "Algunos canales no estaban disponibles.") });
            panel.Children.Add(new TextBlock { Text = T("Private saved results", "Resultados privados guardados") + " · " + page.SyncedAt, Margin = new Thickness(0, 0, 0, 12) });
            if (page.Records is not { Length: > 0 })
                panel.Children.Add(new TextBlock { Text = T("No results in this saved window.", "No hay resultados en esta ventana guardada."), TextWrapping = TextWrapping.Wrap });
            foreach (var item in page.Records ?? [])
            {
                panel.Children.Add(new TextBlock { Text = item.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
                panel.Children.Add(new TextBlock { Text = string.Join(" · ", new[] { item.Date, item.Sender }.Where(x => !string.IsNullOrWhiteSpace(x))), TextWrapping = TextWrapping.Wrap });
                panel.Children.Add(new TextBlock { Text = item.Detail, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 8) });
                if (Guid.TryParse(item.Recording, out _))
                {
                    var download = new Button { Content = T("Save recording…", "Guardar grabación…"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12) };
                    download.Click += async (_, _) =>
                    {
                        if (!ScopeIsCurrent()) { window.Close(); return; }
                        var dialog = new SaveFileDialog { Filter = "MP4 video|*.mp4", FileName = "recording.mp4" };
                        if (dialog.ShowDialog(window) != true || !ScopeIsCurrent()) return;
                        var temp = dialog.FileName + "." + Guid.NewGuid().ToString("N") + ".tmp";
                        download.IsEnabled = false;
                        try
                        {
                            await using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                                await _client.DownloadRecordingAsync(token, provider, account.Id, source.Id, item.Recording!, output);
                            if (!window.IsVisible || !ScopeIsCurrent()) return;
                            File.Move(temp, dialog.FileName, true);
                        }
                        catch (Exception ex) { MessageBox.Show(window, ex.Message); }
                        finally { if (File.Exists(temp)) File.Delete(temp); download.IsEnabled = true; }
                    };
                    panel.Children.Add(download);
                }
            }
            if (!string.IsNullOrWhiteSpace(page.More))
            {
                var more = new Button { Content = T("Load more", "Cargar más"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 8, 0, 0) };
                more.Click += async (_, _) =>
                {
                    if (!ScopeIsCurrent()) { window.Close(); return; }
                    more.IsEnabled = false;
                    try
                    {
                        var next = await _client.MorePrivateSyncAsync(token, provider, account.Id, source.Id, page.More);
                        if (window.IsVisible && ScopeIsCurrent()) RenderPrivate(next);
                    }
                    catch (Exception ex) { if (window.IsVisible && ScopeIsCurrent()) MessageBox.Show(window, ex.Message); }
                    finally { more.IsEnabled = true; }
                };
                panel.Children.Add(more);
            }
        }
        RenderPrivate(response);
        window.Content = new ScrollViewer { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        window.ShowDialog();
    }

    private async Task RunStartOAuthAsync(string provider, string? connectionId = null, string? source = null, bool disable = false, bool content = false)
    {
        var tok = AccessToken;
        if (string.IsNullOrWhiteSpace(tok)) { _providerErrors[provider] = T("Sign in first.", "Inicia sesión primero."); Render(); return; }
        _providerMessages.Remove(provider);
        _loadingStages[provider] = disable ? T("Disconnecting source…", "Desconectando fuente…") : T("Opening browser…", "Abriendo navegador…");
        _providerErrors.Remove(provider);
        Render();
        try
        {
            var start = await _client.StartOAuthAsync(tok, provider, connectionId: connectionId, source: source, disable: disable, content: content);
            if (connectionId != null && start.AuthorizeUrl == "")
            {
                _loadingStages.Remove(provider);
                await RefreshAllAsync();
                return;
            }
            if (!string.IsNullOrWhiteSpace(start.AuthorizeUrl) && Uri.TryCreate(start.AuthorizeUrl, UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
            {
                Process.Start(new ProcessStartInfo(u.ToString()) { UseShellExecute = true });
                _awaitingBrowser.Add(provider);
                _loadingStages[provider] = T("Waiting for browser confirmation…", "Esperando confirmación en tu navegador…");
            }
            else
            {
                _loadingStages.Remove(provider);
                _providerErrors[provider] = T("Browser sign-in unavailable; upload files below.", "Usa archivos exportados abajo.");
            }
        }
        catch (Exception ex)
        {
            _loadingStages.Remove(provider);
            _providerErrors[provider] = ex.Message;
        }
        Render();
    }

    private async Task RunConfirmAsync(string provider, string? connectionId, bool import = true)
    {
        var tok = AccessToken;
        if (string.IsNullOrWhiteSpace(tok)) return;
        _awaitingBrowser.Remove(provider);
        _loadingStages[provider] = T("Confirming account…", "Confirmando cuenta…");
        Render();
        try
        {
            await _client.ConfirmAsync(tok, provider, connectionId);
            if (!import)
            {
                _loadingStages.Remove(provider);
                await RefreshAllAsync();
                return;
            }
            var res = await _client.SyncProviderAsync(tok, provider, connectionId: connectionId);
            _loadingStages.Remove(provider);
            _providerMessages[provider] = T($"{res.ImportedCount} meetings loaded into your private library.", $"{res.ImportedCount} reuniones cargadas en tu biblioteca privada.");
            await RefreshAllAsync();
        }
        catch (Exception ex)
        {
            _loadingStages.Remove(provider);
            _providerErrors[provider] = ex.Message;
            Render();
        }
    }

    private async Task RunDisconnectAsync(string provider, string? connectionId)
    {
        var tok = AccessToken;
        if (string.IsNullOrWhiteSpace(tok)) return;
        await _client.DisconnectAsync(tok, provider, connectionId);
        _awaitingBrowser.Remove(provider);
        _loadingStages.Remove(provider);
        await RefreshAllAsync();
    }

    private async Task RunOneTimeKeyAsync(string provider, PasswordBox keyBox)
    {
        var tok = AccessToken;
        var apiKey = keyBox.Password.Trim();
        keyBox.Clear();
        if (string.IsNullOrWhiteSpace(tok) || string.IsNullOrWhiteSpace(apiKey)) return;
        _loadingStages[provider] = T("Downloading notes & wiping key…", "Descargando notas y descartando clave…");
        _providerErrors.Remove(provider);
        Render();
        try
        {
            var res = await _client.MigrateOneTimeKeyAsync(tok, provider, apiKey);
            _loadingStages.Remove(provider);
            _providerMessages[provider] = T($"{res.ImportedCount} notes imported; key discarded.", $"{res.ImportedCount} notas importadas; clave descartada.");
            await RefreshAllAsync();
        }
        catch (Exception ex)
        {
            _loadingStages.Remove(provider);
            _providerErrors[provider] = ex.Message;
            Render();
        }
    }

    private async Task PickAndImportFilesAsync(string provider)
    {
        var tok = AccessToken;
        if (string.IsNullOrWhiteSpace(tok)) { _providerErrors[provider] = T("Sign in first.", "Inicia sesión primero."); Render(); return; }
        var dialog = new OpenFileDialog
        {
            Multiselect = true,
            Filter = "Transcripts (*.vtt;*.srt;*.md;*.txt;*.json;*.zip)|*.vtt;*.srt;*.md;*.txt;*.json;*.zip",
        };
        if (dialog.ShowDialog(this) != true) return;

        _loadingStages[provider] = T("Reading selected files…", "Leyendo archivos seleccionados…");
        _providerErrors.Remove(provider);
        Render();
        try
        {
            var items = await Task.Run(() => OnboardingFileChunker.ReadLocalPaths(dialog.FileNames));
            var chunks = OnboardingFileChunker.Chunk(items);
            var total = 0;
            for (var i = 0; i < chunks.Count; i++)
            {
                _loadingStages[provider] = T($"Loading batch {i + 1} of {chunks.Count} into Imba Context…", $"Cargando lote {i + 1} de {chunks.Count} en Imba Context…");
                Render();
                var res = await _client.ImportFilesAsync(tok, provider, chunks[i]);
                total += res.ImportedCount;
            }
            _loadingStages.Remove(provider);
            _providerMessages[provider] = T($"{total} file(s) loaded into your private library.", $"{total} archivo(s) cargados en tu biblioteca privada.");
            await RefreshAllAsync();
        }
        catch (Exception ex)
        {
            _loadingStages.Remove(provider);
            _providerErrors[provider] = ex.Message;
            Render();
        }
    }

    private async Task RefreshTriageAsync()
    {
        var tok = AccessToken;
        if (string.IsNullOrWhiteSpace(tok)) return;
        try
        {
            _triage = await _client.GetTriageAsync(tok);
            _personalLibrary = await _client.GetPersonalLibraryAsync(tok);
            Render();
        }
        catch (Exception ex)
        {
            _providerErrors["triage"] = ex.Message;
            Render();
        }
    }
}
