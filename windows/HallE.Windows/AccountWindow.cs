using System.Diagnostics;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using HallE.Core;
using HallE.Windows.Services;
using HallE.Windows.UI;

namespace HallE.Windows;

/// <summary>The account library is separate from local files; all uploads require a deliberate action.</summary>
internal sealed class AccountWindow : Window
{
    private readonly LibraryStore library;
    private readonly AccountSessionStore store;
    private readonly AccountClient client;
    private readonly string origin;
    private AccountCredentials? session;
    private SignInMethods? methods;
    private string? pollToken, challengeId;
    private readonly StackPanel panel = new() { Margin = new Thickness(20) };
    private readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 8) };
    private readonly StackPanel calendarSyncSection = new() { Margin = new Thickness(0, 12, 0, 4), Visibility = Visibility.Collapsed };
    private readonly StackPanel sharedProjectsSection = new() { Visibility = Visibility.Collapsed };
    private readonly TextBlock calendarSyncStatus = new() { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
    private readonly CheckBox automaticSpeech = new() { Margin = new Thickness(0, 10, 0, 4) };
    private readonly TextBox email = new();
    private readonly TextBox code = new() { MaxLength = 8 };
    private readonly ComboBox projects = new() { MinWidth = 220 };
    private readonly ComboBox meetings = new() { MinWidth = 300 };
    private readonly ComboBox upcomingMeetings = new() { MinWidth = 480, DisplayMemberPath = "Display" };
    private readonly ComboBox recordings = new() { MinWidth = 300 };
    private readonly ComboBox invitations = new() { MinWidth = 300 };
    private readonly ComboBox sharedProjects = new() { MinWidth = 300 };
    private readonly ComboBox sharedMeetings = new() { MinWidth = 300 };
    private readonly ComboBox local = new() { MinWidth = 300, DisplayMemberPath = "Title" };
    private readonly TextBox transcript = new() { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, Height = 180, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
    private readonly TextBlock transcriptQuality = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBox transcriptSearch = new() { MinWidth = 300 };
    private AccountMeeting[] allAccountMeetings = [];
    private readonly TextBox projectName = new();
    private readonly Func<AccountMeeting, Task<bool>>? joinAndRecord;
    private bool directAvailable;
    private TextBlock? automaticSpeechNote;
    private void UpdateSpeechVisibility()
    {
        automaticSpeech.Visibility = directAvailable || automaticSpeech.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        if (automaticSpeechNote != null) automaticSpeechNote.Visibility = automaticSpeech.Visibility;
    }
    private bool calendarSyncAvailable;
    private bool sharedProjectsAvailable;
    private bool calendarSyncBrowserPendingReturn;

    private readonly bool offlinePreview;

    private sealed class OfflineBlockedHttpHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Network access is blocked in offline preview.");
    }

    public AccountWindow(LibraryStore library, Func<AccountMeeting, Task<bool>>? joinAndRecord = null, bool offlinePreview = false)
    {
        this.library = library;
        this.joinAndRecord = joinAndRecord;
        this.offlinePreview = offlinePreview;
        origin = typeof(AccountWindow).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "AccountOrigin")?.Value ?? "";
        client = offlinePreview ? new AccountClient(origin, new OfflineBlockedHttpHandler()) : new AccountClient(origin);
        store = new AccountSessionStore(library.RootPath);
        var saved = offlinePreview ? null : store.Load(origin);
        session = saved?.Credentials;
        automaticSpeech.IsChecked = saved?.AutomaticSpeech != null;
        automaticSpeech.IsEnabled = automaticSpeech.IsChecked == true;
        automaticSpeech.Content = T("Automatically transcribe new recordings with ElevenLabs", "Transcribir nuevas grabaciones automáticamente con ElevenLabs");
        automaticSpeech.Click += (_, _) =>
        {
            try
            {
                var current = store.Load(origin);
                if (current == null || current.Credentials.Token != session?.Token) throw new InvalidOperationException();
                store.Save(current with { AutomaticSpeech = automaticSpeech.IsChecked == true ? Guid.NewGuid() : null });
                UpdateSpeechVisibility();
                automaticSpeech.IsEnabled = directAvailable || automaticSpeech.IsChecked == true;
            }
            catch
            {
                automaticSpeech.IsChecked = automaticSpeech.IsChecked != true;
                status.Text = T("Could not save the change. Check your account.", "No se pudo guardar el cambio. Revisa tu cuenta.");
            }
        };
        // Code-built windows do not pick up the implicit Window style: set it so the
        // account view gets the current Grafito / High Contrast palette.
        if (TryFindResource(typeof(Window)) is Style windowStyle) Style = windowStyle;
        Title = T("Imba Context account", "Cuenta de Imba Context"); Width = 740; Height = 800; MinWidth = 540; MinHeight = 480;
        WindowSizing.FitToWorkArea(this);
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        AutomationProperties.SetName(transcriptSearch, T("Search meetings, projects and transcripts", "Buscar reuniones, proyectos y transcripciones"));
        AutomationProperties.SetName(email, T("Email address", "Correo electrónico"));
        AutomationProperties.SetName(code, T("8-digit sign-in code", "Código de acceso de 8 dígitos"));
        AutomationProperties.SetName(projectName, T("New project name", "Nombre del nuevo proyecto"));
        email.ToolTip = T("Email address", "Correo electrónico");
        code.ToolTip = T("8-digit sign-in code", "Código de acceso de 8 dígitos");
        projectName.ToolTip = T("New project name", "Nombre del nuevo proyecto");
        var card = new Border
        {
            MaxWidth = 540,
            Margin = new Thickness(24, 24, 24, 28),
            Padding = new Thickness(24),
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Child = panel
        };
        panel.Margin = new Thickness(0);
        card.SetResourceReference(Border.BackgroundProperty, "PanelBrush");
        card.SetResourceReference(Border.BorderBrushProperty, "HairlineBrush");
        var scroll = new ScrollViewer { Content = card, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        scroll.SetResourceReference(Control.BackgroundProperty, "BackgroundBrush");
        Content = scroll;
        Closed += (_, _) => client.Dispose();
        Activated += async (_, _) =>
        {
            if (!calendarSyncBrowserPendingReturn || session == null) return;
            calendarSyncBrowserPendingReturn = false;
            await Run(() => RefreshCalendarSyncStatus(session.Token));
        };
        foreach (var selector in new ComboBox[] { projects, meetings, upcomingMeetings, recordings, invitations, sharedProjects, sharedMeetings, local })
            selector.SelectionChanged += (_, _) => UpdateActionStates();
        recordings.SelectionChanged += (_, _) => { transcript.Clear(); transcriptQuality.Text = ""; };
        foreach (var field in new[] { email, code, projectName })
            field.TextChanged += (_, _) => UpdateActionStates();
        if (offlinePreview)
        {
            methods = new SignInMethods(Google: true, Email: true);
            status.Text = T("Pilot sign-in ready. Use your own Google account to enable cloud transcription and Imba Brain with app credits under your session.",
                            "Acceso piloto listo. Usa tu propia cuenta de Google para activar transcripción en la nube e Imba Brain con créditos de la app bajo tu sesión.");
            Render();
            panel.IsEnabled = false;
            return;
        }
        Render();
        Loaded += async (_, _) => await Run(async () => { if (session != null) await Refresh(); else { methods = await client.Methods(); Render(); } });
    }
    private void Label(string text) => Label(panel, text);
    private void Label(Panel parent, string text) => parent.Children.Add(new TextBlock { Text = text, Margin = new Thickness(0, 12, 0, 4), FontWeight = FontWeights.SemiBold });
    private TextBlock MutedNote(string text)
    {
        var note = new TextBlock { Text = text, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) };
        note.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
        panel.Children.Add(note);
        return note;
    }
    // Buttons are secondary by default; only the contextual main action of each
    // view is filled. canRun disables an action until its selection or input is valid
    // (the handlers still validate, as a second line of defence).
    private readonly List<(Button Button, Func<bool> CanRun)> actionStates = [];
    private void Button(string title, Func<Task> action, Func<bool>? canRun = null, bool primary = false) => Button(panel, title, action, canRun, primary);
    private void Button(Panel parent, string title, Func<Task> action, Func<bool>? canRun = null, bool primary = false)
    {
        var button = new Button { Content = title, Margin = new Thickness(0, 5, 0, 0), HorizontalAlignment = HorizontalAlignment.Left };
        if (!primary && TryFindResource("SecondaryButton") is Style secondaryStyle) button.Style = secondaryStyle;
        button.Click += async (_, _) => await Run(action);
        if (canRun != null) actionStates.Add((button, canRun));
        parent.Children.Add(button);
    }
    private void UpdateActionStates()
    {
        foreach (var (button, canRun) in actionStates) button.IsEnabled = canRun();
    }
    private void ClearMeetingResults()
    {
        allAccountMeetings = [];
        transcriptSearch.Clear();
        transcript.Clear();
        transcriptQuality.Text = "";
        meetings.ItemsSource = null;
        upcomingMeetings.ItemsSource = null;
        recordings.ItemsSource = null;
    }

    private async Task Run(Func<Task> action)
    {
        panel.IsEnabled = false;
        try { await action(); }
        catch (AccountHttpException ex) when (ex.Status == 401 && session != null)
        { store.Clear(); session = null; ClearMeetingResults(); projectName.Clear(); projects.ItemsSource = null; invitations.ItemsSource = null; sharedProjects.ItemsSource = null; sharedMeetings.ItemsSource = null; methods = null; Render(); status.Text = T("Your account session expired. Sign in again.", "Tu sesión expiró. Vuelve a iniciar sesión."); }
        catch (AccountHttpException ex) when (session == null && ex.Status is 403 or 409 or 410)
        { pollToken = challengeId = null; status.Text = ex.Message; }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or TimeoutException)
        { status.Text = T("Offline or account service unreachable. Local recordings stay safe on this PC.", "Sin conexión o el servicio de cuenta no responde. Las grabaciones locales siguen seguras en este PC."); }
        catch (Exception ex) { status.Text = ex.Message; }
        finally { panel.IsEnabled = true; }
    }
    private async Task ReviewChat()
    {
        if (session is not { } owner || !sharedProjectsAvailable ||
            projects.SelectedItem is not AccountProject target) return;
        var label = target.Name ?? target.Id;
        var window = new Window { Owner = this, Title = "WhatsApp · " + label,
            Width = 530, Height = 370, MinWidth = 400, MinHeight = 310, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var root = new DockPanel { Margin = new Thickness(20) };
        var info = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12),
            Text = T($"Paste only the excerpt you want to share. Members of {label} will see it as an unverified proposal.",
                     $"Pega solo el fragmento que quieras compartir. Los miembros de {label} lo verán como una propuesta sin verificar.") };
        DockPanel.SetDock(info, Dock.Top);
        root.Children.Add(info);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0) };
        DockPanel.SetDock(row, Dock.Bottom);
        root.Children.Add(row);
        var editor = new TextBox { AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        AutomationProperties.SetName(editor, T("Review WhatsApp excerpt", "Revisar texto de WhatsApp"));
        root.Children.Add(editor);
        var cancel = new Button { IsCancel = true, Content = T("Cancel", "Cancelar"), Margin = new Thickness(0, 0, 10, 0) };
        var share = new Button { Content = T("Share with project", "Compartir con el proyecto"), IsEnabled = false };
        editor.TextChanged += (_, _) => {
            share.IsEnabled = editor.Text.Trim().Length is > 0 and <= 16000;
            share.Content = editor.Text.Trim().Length > 16000 ? T("Shorten to 16,000 characters", "Reduce a 16.000 caracteres")
                : T("Share with project", "Compartir con el proyecto");
        };
        share.Click += (_, _) => window.DialogResult = true;
        row.Children.Add(cancel);
        row.Children.Add(share);
        window.Content = root;
        window.Loaded += (_, _) => editor.Focus();
        if (window.ShowDialog() != true || session != owner || !ReferenceEquals(projects.SelectedItem, target) || !sharedProjectsAvailable) return;
        await client.ShareWhatsAppExcerpt(owner.Token, target, editor.Text, Guid.NewGuid(), confirmed: true);
        status.Text = T("Excerpt shared with ", "Fragmento compartido con ") + label;
    }

    private void Render()
    {
        actionStates.Clear();
        RenderCore();
        UpdateActionStates();
    }
    private void RenderCore()
    {
        panel.Children.Clear();
        panel.Children.Add(new ImbaWordmark { Width = 62, Height = 26, HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 12) });
        panel.Children.Add(new TextBlock { Text = T("Imba Context account", "Cuenta de Imba Context"), FontSize = 19, FontWeight = FontWeights.SemiBold });
        panel.Children.Add(status);
        if (session == null)
        {
            directAvailable = false;
            automaticSpeech.IsChecked = false;
            automaticSpeech.IsEnabled = false;
            if (methods == null) { Label(T("Checking sign-in options…", "Revisando opciones de inicio de sesión…")); Button(T("Retry", "Reintentar"), async () => { methods = await client.Methods(); Render(); }); return; }
            if (methods.Google) { Label(T("Sign in with Google", "Iniciar sesión con Google"));
            Button(T("Open Google sign-in", "Abrir inicio de sesión de Google"), async () => { var result = await client.StartBrowser(); pollToken = result.PollToken; challengeId = null; Process.Start(new ProcessStartInfo(result.Url) { UseShellExecute = true }); status.Text = T("Finish signing in in your browser, then enter the 8-digit code shown there.", "Termina de iniciar sesión en el navegador y luego escribe el código de 8 dígitos que aparece allí."); }); }
            if (methods.Email) { Label(T("Or request an email code", "O pide un código por correo")); panel.Children.Add(email);
            Button(T("Send email code", "Enviar código por correo"), canRun: () => !string.IsNullOrWhiteSpace(email.Text), action: async () => {
                var address = email.Text.Trim();
                if (string.IsNullOrWhiteSpace(address)) { status.Text = T("Enter your email address first.", "Primero escribe tu correo electrónico."); return; }
                challengeId = (await client.Start(address)).ChallengeId; pollToken = null; status.Text = T("Enter the 8-digit code sent to your email.", "Escribe el código de 8 dígitos que llegó a tu correo.");
            }); }
            Label(T("Eight-digit code", "Código de 8 dígitos")); panel.Children.Add(code);
            MutedNote(T("Enter the 8-digit code shown in your browser or email.", "Escribe el código de 8 dígitos que aparece en el navegador o en tu correo."));
            Button(T("Finish sign-in", "Terminar inicio de sesión"), async () => {
                if (!AccountClient.TryValidateSignInCode(code.Text, out var value)) { status.Text = T("Enter the 8-digit numeric code.", "Escribe el código numérico de 8 dígitos."); return; }
                if (pollToken == null && challengeId == null) { status.Text = T("Start sign-in with Google or email first.", "Primero inicia sesión con Google o por correo."); return; }
                var credentials = pollToken != null ? await client.FinishBrowser(pollToken, value) : await client.Verify(challengeId!, value);
                if (string.IsNullOrWhiteSpace(credentials.Token) || string.IsNullOrWhiteSpace(credentials.UserId) || credentials.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) throw new InvalidDataException(T("Invalid account session.", "La sesión de la cuenta no es válida."));
                store.Save(new AccountSession(origin, credentials)); session = credentials; code.Clear(); pollToken = challengeId = null; Render(); await Refresh();
            }, canRun: () => AccountClient.TryValidateSignInCode(code.Text, out _), primary: true);
            return;
        }
        Label(session.Email == null ? T("Signed in", "Sesión iniciada") : T("Signed in as ", "Sesión iniciada como ") + session.Email);
        Button(T("Refresh account library", "Actualizar biblioteca de la cuenta"), Refresh);
        panel.Children.Add(automaticSpeech);
        automaticSpeechNote = MutedNote(T("After Stop, Imba sends the recorded audio, including any computer sound, to ElevenLabs over the internet. If declined, Imba may send it to Speechmatics (US). Each 12-minute part uses quota. Text stays on this PC until you copy it.",
            "Al detener, Imba envía el audio grabado, incluido el sonido del equipo, a ElevenLabs por internet. Si lo rechaza, Imba puede enviarlo a Speechmatics (EE. UU.). Cada tramo de 12 minutos consume cuota. El texto queda en este PC hasta que lo copies."));
        UpdateSpeechVisibility();
        calendarSyncSection.Children.Clear();
        calendarSyncSection.Children.Add(new TextBlock { Text = IsSpanish ? "Protección del calendario" : "Calendar protection", FontWeight = FontWeights.SemiBold });
        calendarSyncSection.Children.Add(calendarSyncStatus);
        Button(calendarSyncSection, IsSpanish ? "Revisar configuración" : "Review settings", async () =>
        {
            var url = await client.CalendarSyncManageUrl(session.Token);
            calendarSyncBrowserPendingReturn = true;
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
            catch { calendarSyncBrowserPendingReturn = false; throw; }
        });
        calendarSyncSection.Visibility = calendarSyncAvailable ? Visibility.Visible : Visibility.Collapsed;
        panel.Children.Add(calendarSyncSection);
        var outlookLink = new OutlookProtection(library.RootPath, origin + "|" + session.UserId);
        if (OutlookProtection.Available || outlookLink.Enabled)
            Button(outlookLink.Enabled ? (IsSpanish ? "Desactivar bloques de Outlook clásico" : "Stop classic Outlook blocks")
                : (IsSpanish ? "Compartir disponibilidad con Outlook clásico" : "Share availability in classic Outlook"),
                async () => {
                    await outlookLink.Configure(IsSpanish, origin, session.Token);
                    await RefreshCalendarSyncStatus(session.Token);
                    Render();
                    status.Text = outlookLink.Enabled
                        ? (IsSpanish ? "Protección de Outlook clásico activada." : "Classic Outlook availability sharing is on.")
                        : (IsSpanish ? "Se detuvieron los bloques de Outlook clásico." : "Classic Outlook blocks stopped.");
                });
        Button(T("Sign out", "Cerrar sesión"), async () => { var token = session.Token; store.Clear(); session = null; sharedProjectsAvailable = false; ClearMeetingResults(); projectName.Clear(); projects.ItemsSource = null; invitations.ItemsSource = null; sharedProjects.ItemsSource = null; sharedMeetings.ItemsSource = null; Render(); try { await client.Logout(token); status.Text = T("Signed out.", "Sesión cerrada."); } catch { status.Text = T("Signed out on this device. The service could not revoke the session; try again when online.", "Sesión cerrada en este equipo. El servicio no pudo revocar la sesión; inténtalo de nuevo cuando tengas conexión."); } });
        sharedProjectsSection.Children.Clear();
        Label(sharedProjectsSection, T("Invitations", "Invitaciones")); sharedProjectsSection.Children.Add(invitations);
        Button(sharedProjectsSection, T("Accept selected invitation…", "Aceptar la invitación seleccionada…"), async () => {
            if (invitations.SelectedItem is not Invitation invite) throw new InvalidOperationException(T("Choose an invitation.", "Elige una invitación."));
            var detail = T($"Join ‘{invite.ProjectName}’ as {AccountLabels.Role(invite.Role)}?", $"¿Unirte a ‘{invite.ProjectName}’ como {AccountLabels.Role(invite.Role)}?") + "\n\n" + T("Invited by: ", "Invitación de: ") + (invite.InviterName ?? invite.InviterEmail ?? T("Unknown", "Desconocido")) + "\n" + (invite.RequiresApproval ? T("The project owner must approve your request. ", "Quien administra el proyecto debe aprobar tu solicitud. ") : "") + (invite.SharesMeetings ? T("This project shares meetings according to your access.", "Este proyecto comparte reuniones según tu acceso.") : T("Meeting sharing is currently off.", "Compartir reuniones está desactivado por ahora."));
            if (MessageBox.Show(this, detail, T("Accept invitation", "Aceptar invitación"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            await client.AcceptInvitation(session.Token, invite.InvitationId); await Refresh(); status.Text = T("Invitation accepted; approval may be required.", "Invitación aceptada; puede requerir aprobación.");
        }, canRun: () => invitations.SelectedItem is Invitation);
        Label(sharedProjectsSection, T("Shared projects", "Proyectos compartidos")); sharedProjectsSection.Children.Add(sharedProjects);
        Button(sharedProjectsSection, T("Show selected shared project meetings", "Ver reuniones del proyecto compartido"), async () => { if (sharedProjects.SelectedItem is not Membership p || p.Status != "active") throw new InvalidOperationException(T("Choose an active shared project.", "Elige un proyecto compartido activo.")); sharedMeetings.ItemsSource = (await client.SharedMeetingsFor(session.Token, p)).Meetings; transcript.Clear(); UpdateActionStates(); },
            canRun: () => sharedProjects.SelectedItem is Membership { Status: "active" });
        Label(sharedProjectsSection, T("Shared meetings", "Reuniones compartidas")); sharedProjectsSection.Children.Add(sharedMeetings);
        Button(sharedProjectsSection, T("Open shared meeting transcript", "Abrir transcripción compartida"), async () => { if (sharedProjects.SelectedItem is not Membership p || sharedMeetings.SelectedItem is not SharedMeeting m) throw new InvalidOperationException(T("Choose a shared project and meeting.", "Elige un proyecto y una reunión compartidos.")); var detail = (await client.SharedMeetingFor(session.Token, p, m)).Meeting; transcript.Text = detail.TranscriptText ?? ""; },
            canRun: () => sharedProjects.SelectedItem is Membership && sharedMeetings.SelectedItem is SharedMeeting);
        sharedProjectsSection.Visibility = sharedProjectsAvailable ? Visibility.Visible : Visibility.Collapsed;
        panel.Children.Add(sharedProjectsSection);
        sharedProjects.SelectionChanged -= SharedProjectChanged; sharedProjects.SelectionChanged += SharedProjectChanged;
        Label(T("Projects", "Proyectos")); panel.Children.Add(projects); panel.Children.Add(projectName);
        Button(T("Create account project", "Crear proyecto en la cuenta"), async () => { var name = projectName.Text.Trim(); if (name.Length == 0) throw new InvalidOperationException(T("Enter a project name.", "Escribe un nombre de proyecto.")); await client.CreateProject(session.Token, name); projectName.Clear(); await Refresh(); },
            canRun: () => !string.IsNullOrWhiteSpace(projectName.Text));
        Button(T("Add from WhatsApp…", "Agregar desde WhatsApp…"), ReviewChat,
            canRun: () => sharedProjectsAvailable && projects.SelectedItem is AccountProject { Archived: false, Deleted: false });
        Label(T("Account meetings", "Reuniones de la cuenta")); panel.Children.Add(meetings);
        Label(T("Upcoming meetings with a link", "Próximas reuniones con enlace"));
        panel.Children.Add(upcomingMeetings);
        Button(T("Join & record", "Unirse y grabar"), async () => {
            if (joinAndRecord is null) throw new InvalidOperationException(T("Recording from a meeting link is unavailable here.", "Grabar desde un enlace de reunión no está disponible aquí."));
            if (upcomingMeetings.SelectedItem is not UpcomingMeetingOption selected) throw new InvalidOperationException(T("Choose an upcoming meeting with a link.", "Elige una próxima reunión con enlace."));
            if (await joinAndRecord(selected.Meeting)) Close();
        }, canRun: () => joinAndRecord != null && upcomingMeetings.SelectedItem is UpcomingMeetingOption, primary: true);
        meetings.SelectionChanged -= MeetingChanged; meetings.SelectionChanged += MeetingChanged;
        Button(T("Assign selected project to selected meeting", "Asignar el proyecto seleccionado a la reunión"), async () => { if (meetings.SelectedItem is not AccountMeeting m || projects.SelectedItem is not AccountProject p) throw new InvalidOperationException(T("Choose an account meeting and project.", "Elige una reunión y un proyecto de la cuenta.")); await client.AssociateProject(session.Token, m, p); await Refresh(); status.Text = T("Project assigned.", "Proyecto asignado."); },
            canRun: () => meetings.SelectedItem is AccountMeeting && projects.SelectedItem is AccountProject);
        Label(T("Account transcripts", "Transcripciones de la cuenta")); panel.Children.Add(recordings);
        var transcriptMenu = new Button { Content = "⋯", HorizontalAlignment = HorizontalAlignment.Left, ToolTip = T("Transcript options", "Opciones de transcripción") };
        var menu = new ContextMenu();
        var remove = new MenuItem { Header = T("Delete transcript…", "Eliminar transcripción…") };
        remove.Click += async (_, _) => await Run(DeleteSelectedTranscript);
        menu.Items.Add(remove);
        transcriptMenu.Click += (_, _) => { menu.PlacementTarget = transcriptMenu; menu.IsOpen = true; };
        panel.Children.Add(transcriptMenu);
        Label(T("Search meetings, projects and transcripts", "Buscar reuniones, proyectos y transcripciones"));
        panel.Children.Add(transcriptSearch);
        Button(T("Search account", "Buscar en la cuenta"), SearchAccountTranscripts);
        Button(T("Open selected transcript", "Abrir la transcripción seleccionada"), async () => { if (meetings.SelectedItem is not AccountMeeting m || recordings.SelectedItem is not AccountRecording r) throw new InvalidOperationException(T("Select a meeting and transcript.", "Elige una reunión y una transcripción.")); transcript.Text = await client.RecordingText(session.Token, m, r); var score = AccountTranscriptQuality.Estimate(transcript.Text, m.StartAt, m.EndAt); transcriptQuality.Text = score is null ? T("Quality not rated", "Calidad sin evaluar") : T($"Estimated quality {score}/10 · based on meeting time", $"Calidad estimada {score}/10 · basada en la duración de la reunión"); transcriptQuality.Foreground = score is null ? Brushes.Gray : score >= 9 ? Brushes.Green : score >= 5 ? Brushes.DarkOrange : Brushes.Red; },
            canRun: () => meetings.SelectedItem is AccountMeeting && recordings.SelectedItem is AccountRecording);
        panel.Children.Add(transcriptQuality);
        panel.Children.Add(transcript);
        Label(T("Local meeting to copy", "Reunión local para copiar")); local.ItemsSource = library.ListMeetings(); panel.Children.Add(local);
        MutedNote(T("Copying a meeting or transcript does not include audio or private notes.", "Copiar una reunión o transcripción no incluye el audio ni las notas privadas."));
        Button(T("Create account meeting (metadata only)…", "Crear reunión en la cuenta (solo datos básicos)…"), async () => {
            if (local.SelectedItem is not MeetingRecord m) throw new InvalidOperationException(T("Choose a local meeting.", "Elige una reunión local."));
            var targetProject = projects.SelectedItem as AccountProject;
            var projectLine = targetProject == null ? "" : "\n" + T("Project: ", "Proyecto: ") + targetProject.Name;
            if (MessageBox.Show(this, T($"Create an account meeting entry for ‘{m.Title}’?", $"¿Crear una reunión en la cuenta para ‘{m.Title}’?") + projectLine + "\n\n" + T("Only the meeting title, date, and duration are sent. Your local audio, notes, and transcript remain only on this PC.", "Solo se envían el título, la fecha y la duración. El audio, las notas y la transcripción locales se quedan solo en este PC."), T("Create account meeting", "Crear reunión en la cuenta"), MessageBoxButton.YesNo, MessageBoxImage.Question, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            await client.CreateMeeting(session.Token, m, targetProject); await Refresh(); meetings.SelectedItem = ((IEnumerable<AccountMeeting>)meetings.ItemsSource).FirstOrDefault(x => Guid.Parse(x.Id) == Guid.Parse(m.Id)); status.Text = T("Account meeting created. The local recording remains on this device.", "Reunión creada en la cuenta. La grabación local sigue en este equipo.");
        }, canRun: () => local.SelectedItem is MeetingRecord);
        Button(T("Copy local transcript to selected account meeting…", "Copiar la transcripción local a la reunión de la cuenta…"), async () => {
            if (local.SelectedItem is not MeetingRecord m || meetings.SelectedItem is not AccountMeeting target) throw new InvalidOperationException(T("Choose a local meeting and an account meeting.", "Elige una reunión local y una reunión de la cuenta."));
            var text = library.GetTranscript(m.Id);
            if (string.IsNullOrWhiteSpace(text)) throw new InvalidOperationException(T("This local meeting has no transcript.", "Esta reunión local no tiene transcripción."));
            if (MessageBox.Show(this, T($"Copy the transcript of ‘{m.Title}’ to ‘{target.Title}’ in your Imba Context account? People with access to that account meeting may be able to read it. Audio and notes are not copied.", $"¿Copiar la transcripción de ‘{m.Title}’ a ‘{target.Title}’ en tu cuenta de Imba Context? Quienes tengan acceso a esa reunión podrían leerla. El audio y las notas no se copian."), T("Copy transcript", "Copiar transcripción"), MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(origin + "\n" + session.UserId + "\n" + target.Id + "\n" + m.Id));
            var importId = new Guid(hash.AsSpan(0, 16)).ToString();
            await client.Publish(session.Token, target.Id, importId, text); await Refresh(); status.Text = T("Transcript copied to your account.", "Transcripción copiada a tu cuenta.");
        }, canRun: () => local.SelectedItem is MeetingRecord && meetings.SelectedItem is AccountMeeting);
    }
    private void SharedProjectChanged(object sender, SelectionChangedEventArgs e) { sharedMeetings.ItemsSource = null; transcript.Clear(); }
    private async Task DeleteSelectedTranscript()
    {
        if (session == null || meetings.SelectedItem is not AccountMeeting meeting || recordings.SelectedItem is not AccountRecording recording)
            throw new InvalidOperationException(T("Select a meeting and transcript.", "Elige una reunión y una transcripción."));
        var expectedSession = session;
        var copy = recording.Source is "local-import" or "mac-archive";
        var dialog = new Window { Owner = this, Title = T("Delete transcript", "Eliminar transcripción"), Width = 470, Height = 220, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var body = new StackPanel { Margin = new Thickness(20) };
        body.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text = copy
            ? T("The account copy will be deleted. Local files remain. Type delete to confirm.", "Se eliminará la copia de la cuenta. Los archivos locales se conservan. Escribe delete para confirmar.")
            : T("The account audio and transcript will be deleted. Local copies may remain. Type delete to confirm.", "Se eliminarán el audio y la transcripción de la cuenta. Pueden quedar copias locales. Escribe delete para confirmar.") });
        var input = new TextBox { Margin = new Thickness(0, 12, 0, 8) };
        var confirm = new Button { Content = T("Delete", "Eliminar"), IsEnabled = false, HorizontalAlignment = HorizontalAlignment.Right };
        input.TextChanged += (_, _) => confirm.IsEnabled = input.Text == "delete";
        confirm.Click += (_, _) => dialog.DialogResult = true;
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        buttons.Children.Add(new Button { Content = T("Cancel", "Cancelar"), IsCancel = true, Margin = new Thickness(0, 0, 8, 0) });
        buttons.Children.Add(confirm);
        body.Children.Add(input);
        body.Children.Add(buttons);
        dialog.Content = body;
        dialog.ContentRendered += (_, _) => input.Focus();
        if (dialog.ShowDialog() != true) return;
        if (session != expectedSession || !ReferenceEquals(meetings.SelectedItem, meeting) || !ReferenceEquals(recordings.SelectedItem, recording))
            throw new InvalidOperationException(T("The account or selection changed. Choose the transcript again.", "La cuenta o selección cambió. Elige nuevamente la transcripción."));
        await client.DeleteTranscript(expectedSession.Token, meeting.Id, recording, input.Text);
        ClearMeetingResults();
        await Refresh();
        status.Text = T("Account transcript deleted.", "Transcripción de la cuenta eliminada.");
    }

    private async Task SearchAccountTranscripts()
    {
        if (session == null) return;
        var owner = session;
        var snapshot = allAccountMeetings;
        var (matches, incomplete) = await client.SearchMeetings(owner.Token, snapshot, transcriptSearch.Text);
        if (owner != session || snapshot != allAccountMeetings) return;
        meetings.ItemsSource = matches;
        status.Text = incomplete ? T("Some transcripts could not be searched. Try again.", "No se pudieron buscar algunas transcripciones. Inténtalo de nuevo.") : T("Search complete.", "Búsqueda completada.");
    }
    private void MeetingChanged(object sender, SelectionChangedEventArgs e)
    { transcript.Clear(); transcriptQuality.Text = ""; recordings.ItemsSource = (meetings.SelectedItem as AccountMeeting)?.Recordings ?? []; }
    private async Task Refresh()
    {
        if (session == null) return;
        var fresh = await client.Session(session.Token);
        if (fresh.UserId != session.UserId || fresh.ExpiresAt <= DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()) throw new InvalidDataException(T("The account service returned an invalid session.", "El servicio de cuenta devolvió una sesión no válida."));
        var current = store.Load(origin);
        if (current == null || current.Credentials.Token != session.Token) throw new AccountHttpException(401);
        session = session with { ExpiresAt = fresh.ExpiresAt };
        store.Save(current with { Credentials = session });
        directAvailable = fresh.Features?.DirectCloudTranscription == true;
        UpdateSpeechVisibility();
        automaticSpeech.IsEnabled = directAvailable || current.AutomaticSpeech != null;
        automaticSpeech.Content = directAvailable
            ? T("Automatically transcribe new recordings with ElevenLabs", "Transcribir nuevas grabaciones automáticamente con ElevenLabs")
            : T("ElevenLabs unavailable for this account", "ElevenLabs no disponible para esta cuenta");
        var p = await client.Projects(session.Token); var m = await client.Meetings(session.Token);
        var sharedState = await client.SharedContext(session.Token, fresh.Features?.SharedProjects == true);
        sharedProjectsAvailable = sharedState.Enabled;
        invitations.ItemsSource = sharedState.Invitations;
        sharedProjects.ItemsSource = sharedState.Memberships;
        if (!sharedState.Enabled) sharedMeetings.ItemsSource = null;
        sharedProjectsSection.Visibility = sharedProjectsAvailable ? Visibility.Visible : Visibility.Collapsed;
        projects.ItemsSource = p.Projects.Where(x => !x.Deleted && !x.Archived).ToArray();
        var availableMeetings = m.Meetings.Where(x => !x.Deleted).ToArray();
        transcriptSearch.Clear();
        allAccountMeetings = availableMeetings;
        meetings.ItemsSource = availableMeetings;
        upcomingMeetings.ItemsSource = availableMeetings
            .Where(x => !string.IsNullOrWhiteSpace(x.MeetingUrl)
                && DateTimeOffset.TryParse(x.StartAt, out var start)
                && DateTimeOffset.TryParse(x.EndAt, out var end)
                && end > DateTimeOffset.UtcNow)
            .OrderBy(x => DateTimeOffset.Parse(x.StartAt))
            .Select(x => new UpcomingMeetingOption(x, DateTimeOffset.Parse(x.StartAt).ToLocalTime().ToString("ddd d MMM · t", System.Globalization.CultureInfo.CurrentCulture) + " · " + x.Title))
            .ToArray();
        await RefreshCalendarSyncStatus(session.Token);
        UpdateActionStates();
        status.Text = T("Account library refreshed.", "Biblioteca de la cuenta actualizada.");
    }

    private async Task RefreshCalendarSyncStatus(string token)
    {
        try
        {
            var details = await client.CalendarSyncStatus(token);
            calendarSyncAvailable = true;
            calendarSyncStatus.Text = CalendarSyncSummary(details);
        }
        catch (AccountHttpException ex) when (ex.Status == 404)
        {
            calendarSyncAvailable = false;
        }
        calendarSyncSection.Visibility = calendarSyncAvailable ? Visibility.Visible : Visibility.Collapsed;
    }

    private static bool IsSpanish => System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "es";

    // Each screen speaks one language: Spanish when Windows is in Spanish, English otherwise.
    private static string T(string english, string spanish) => IsSpanish ? spanish : english;

    private static string CalendarSyncSummary(System.Text.Json.JsonElement details)
    {
        var mode = details.ValueKind == System.Text.Json.JsonValueKind.Object
            && details.TryGetProperty("mode", out var modeElement)
            && modeElement.ValueKind == System.Text.Json.JsonValueKind.String
                ? modeElement.GetString()?.ToLowerInvariant() : null;
        var pending = details.ValueKind == System.Text.Json.JsonValueKind.Object
            && details.TryGetProperty("pending", out var pendingElement)
            && pendingElement.ValueKind == System.Text.Json.JsonValueKind.True;
        var failed = details.ValueKind == System.Text.Json.JsonValueKind.Object
            && details.TryGetProperty("failed", out var failedElement)
            && failedElement.ValueKind == System.Text.Json.JsonValueKind.True;
        var attention = details.ValueKind == System.Text.Json.JsonValueKind.Object
            && details.TryGetProperty("attention", out var attentionElement)
            && attentionElement.TryGetInt32(out var count) && count > 0;
        if (IsSpanish)
        {
            if (failed || attention) return "La sincronización necesita atención.";
            if (pending) return "La sincronización del calendario está en curso.";
            return mode switch
            {
                "off" => "La protección del calendario está desactivada.",
                "notify" => "Recibirás un aviso si una invitación se cruza con otra reunión.",
                "decline" => "El rechazo automático de invitaciones en conflicto está activado.",
                "remove" => "La protección está desactivada y se quitarán los bloques de Imba Context.",
                _ => "Revisa la configuración de protección del calendario."
            };
        }
        if (failed || attention) return "Calendar sync needs attention.";
        if (pending) return "Calendar sync is in progress.";
        return mode switch
        {
            "off" => "Calendar protection is off.",
            "notify" => "You’ll be warned when an invitation overlaps another meeting.",
            "decline" => "Automatic decline of conflicting invitations is on.",
            "remove" => "Protection is off and Imba Context busy blocks will be removed.",
            _ => "Review your calendar protection settings."
        };
    }

    private sealed record UpcomingMeetingOption(AccountMeeting Meeting, string Display);
}
