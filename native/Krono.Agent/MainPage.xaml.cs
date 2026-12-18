using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using System.Text.Json.Nodes;
using System.Text.Json;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;

namespace Krono_Agent;

public sealed partial class MainPage : Page
{
    readonly Workspace workspace = new();
    readonly TextBox revealedAuthPassword;
    CancellationTokenSource? confirmationWait;
    bool authenticating;
    AgentWorker? worker;
    string? chatId, runId, approvalId;
    string? draftProject;
    Button? chatProjectButton;
    JsonNode? approvalDetails;
    ContentDialog? approvalDialog;
    string? activityChatId;
    string provider = "openai", model = "", mode = "agent", permissions = "ask";
    readonly ListView chatList = new() { Width = 220, SelectionMode = ListViewSelectionMode.Single };
    readonly StackPanel messages = new() { Spacing = 16, MaxWidth = 1250, HorizontalAlignment = HorizontalAlignment.Left, FlowDirection = FlowDirection.LeftToRight };
    readonly Grid welcomeChat = new() { ColumnSpacing = 12, MaxWidth = 520, Margin = new Thickness(20, 0, 20, 132),
        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
    readonly Image welcomeLogo = new() { Width = 40, Height = 40, VerticalAlignment = VerticalAlignment.Center };
    readonly KronoTextBox composer = new() { PlaceholderText = "Message Krono…", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 80, MaxHeight = 180, PressMotionEnabled = false };
    readonly ScrollViewer transcript;
    readonly TextBlock offlineStatus = new() { Visibility = Visibility.Collapsed, TextWrapping = TextWrapping.Wrap, Opacity = .7 };
    Button? toolsLauncher;
    readonly Button modelChoice = new() { Content = "Choose model" };
    readonly Button send = new() { Content = "Send" };
    Grid? chatView;
    ComboBox? permissionSelector, modeSelector;
    int sessionGeneration;
    string? loadedContext;
    StreamingMarkdown? streaming;
    BrowserWorkspace? browser;
    TerminalWorkspace? terminal;
    GamesWorkspace? games;
    readonly DispatcherTimer sessionTimer = new() { Interval = TimeSpan.FromMinutes(5) };
    bool refreshingSession;
    public MainPage()
    {
        InitializeComponent();
        KronoInputMotion.Attach(PasswordInput, "KronoPasswordInput");
        revealedAuthPassword = KronoInputMotion.StylePasswordReveal(AuthPasswordField, PasswordInput, PasswordVisibility, PasswordEye);
        AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(ReleaseInputFocusOnOutsidePress), true);
        AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(ReleaseInputFocusOnOutsideRelease), true);
        GettingFocus += SuppressFocusOnOutsideClick;
        PointerCanceled += (_, _) => outsideInputPointer = null;
        DismissedInputFocus.LostFocus += (_, _) => DismissedInputFocus.IsTabStop = false;
        BrowserNavigation.Icon = BrowserWorkspace.BrowserTabIcon();
        HandSurface.AttachSidebar(Nav);
        HandSurface.AttachSidebar(ContextScroll);
        UpdateButton.Icon = KronoDesign.NavigationIcon(Symbol.Download);
        UpdateButton.Icon.Foreground = KronoDesign.ThemeBrush("KronoAccentForeground", ActualTheme);
        ActualThemeChanged += (_, _) => UpdateButton.Icon.Foreground = KronoDesign.ThemeBrush("KronoAccentForeground", ActualTheme); transcript = new ScrollViewer { Content = messages, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalContentAlignment = HorizontalAlignment.Left, FlowDirection = FlowDirection.LeftToRight };
        AutomationProperties.SetAutomationId(transcript, "ChatTranscript");
        transcript.SizeChanged += (_, args) => messages.Width = Math.Min(messages.MaxWidth, Math.Max(0, args.NewSize.Width - 16));
        WorkspacePattern.Children.Add(new GameBackdrop());
        LoginPattern.Children.Add(new GameBackdrop());
        if (!new Windows.UI.ViewManagement.AccessibilitySettings().HighContrast) {
            var indicator = new SolidColorBrush();
            void PaintIndicator() => indicator.Color =
                ((SolidColorBrush)KronoDesign.ThemeBrush("NavigationViewSelectionIndicatorForeground", Nav.ActualTheme)).Color;
            PaintIndicator();
            Nav.Resources["NavigationViewSelectionIndicatorForeground"] = indicator;
            Nav.ActualThemeChanged += (_, _) => PaintIndicator();
            KronoInputMotion.RegisterPaletteRefresh(Nav, PaintIndicator);
        }
        void NamePaneToggle() => KronoDesign.NameTemplateButton(Nav, "TogglePaneButton", Nav.IsPaneOpen ? "Close navigation" : "Open navigation");
        Nav.Loaded += (_, _) => NamePaneToggle();
        Nav.RegisterPropertyChangedCallback(NavigationView.IsPaneOpenProperty, (_, _) => DispatcherQueue.TryEnqueue(NamePaneToggle));
        InitializeUpdates();
        InitializeNavigationIconMotion();
        InitializeSync(); InitializeSchedule();
        InitializeChatWorkspace();
        AutomationProperties.SetAutomationId(composer, "Composer");
        composer.Paste += PasteComposerImage;
        composer.PreviewKeyDown += (_, args) => {
            if (args.Key != Windows.System.VirtualKey.V ||
                !Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
            if (TryPasteComposerImage()) args.Handled = true;
        };
        modelChoice.Click += (_, _) => { try { ChooseChatModel(); } catch (Exception error) { Error(error); } };
        sessionTimer.Tick += async (_, _) => {
            if (refreshingSession || workspace.AccountId.Length == 0) return;
            refreshingSession = true; var generation = sessionGeneration;
            try { var restored = await workspace.Restore(); if (generation == sessionGeneration && !restored) await Leave(false); }
            catch (Exception error) { Error(error); }
            finally { refreshingSession = false; }
        };
        Loaded += async (_, _) => await StartSession();
        archiveTimer.Tick += (_, _) => { try { PurgeArchivedChats(); } catch (Exception error) { App.RecordFault("Archive retention", error); } };
        Unloaded += (_, _) => {
            PrepareWindowClose();
            HideError(); StopAgentSound(); confirmationWait?.Cancel(); sessionGeneration++;
            sessionTimer.Stop(); modelDiscoveryTimer.Stop(); archiveTimer.Stop(); StopSync(); StopSchedules();
            sideChat?.Dispose(); worker?.Dispose(); browser?.Dispose(); terminal?.Dispose(); games?.Dispose();
            if (openingWorkspace is { } opening) _ = DisposeStartingWorkspace(opening);
            else workspace.Dispose();
        };
    }
    bool sessionStarted, pageClosing;
    Task<AgentWorker?>? openingWorkspace;

    internal void PrepareWindowClose()
    {
        if (pageClosing) return;
        try { SaveComposerDraft(); } catch (Exception error) { App.RecordFault("Save draft", error); }
        pageClosing = true;
        streamTimer.Stop();
        updateTimer.Stop();
        trayUpdateTimer.Stop();
        _ = updateLifetime.CancelAsync();
        foreach (var backdrop in WorkspacePattern.Children.OfType<GameBackdrop>().Concat(LoginPattern.Children.OfType<GameBackdrop>()))
            backdrop.Stop();
    }

    async Task DisposeStartingWorkspace(Task<AgentWorker?> opening)
    {
        try { (await opening.ConfigureAwait(false))?.Dispose(); }
        catch (OperationCanceledException) { }
        catch (Exception error) { App.RecordFault("Startup cleanup", error); }
        finally { workspace.Dispose(); }
    }

    internal async Task StartSession()
    {
        if (sessionStarted) return;
        sessionStarted = true;
        ApplyTheme("system");
        var dispatcher = DispatcherQueue;
        var lifetime = updateLifetime.Token;
        openingWorkspace = Task.Run(async () => {
            if (!await workspace.Restore().ConfigureAwait(false)) return null;
            lifetime.ThrowIfCancellationRequested();
            workspace.NameUntitledChats();
            return new AgentWorker(dispatcher);
        });
        try {
            var restored = await openingWorkspace;
            if (!pageClosing && restored is not null) {
                openingWorkspace = null;
                Enter(restored);
            }
        } catch (Exception error) { if (!pageClosing) Error(error); }
        finally {
            if (!pageClosing) {
                openingWorkspace = null;
                StartupProgress.IsActive = false;
                StartupProgress.Visibility = Visibility.Collapsed;
                if (Nav.Visibility != Visibility.Visible) SignIn.Visibility = Visibility.Visible;
                if (!updateLifetime.IsCancellationRequested) StartUpdateChecks();
            }
        }
    }
    async void Login(object sender, RoutedEventArgs e) => await Authenticate(false);
    async void SignInWithGoogle(object sender, RoutedEventArgs e)
    {
        if (authenticating) return;
        authenticating = true;
        try {
            if (!await AuthorizeGoogle(false)) return;
            PasswordInput.Password = "";
            PasswordVisibility.IsChecked = false;
            Enter();
        }
        catch (Exception error) { Error(error); }
        finally { authenticating = false; }
    }

    internal async Task<bool> AuthorizeGoogle(bool link)
    {
        using var cancellation = new CancellationTokenSource();
        var dialog = new KronoDialog {
            XamlRoot = XamlRoot,
            Title = link ? "Link your Google account" : "Sign in with Google",
            Content = new TextBlock {
                Text = "Complete Google authorization in your default browser, then return to Krono.",
                TextWrapping = TextWrapping.Wrap
            },
            CloseButtonText = "Cancel"
        };
        var dismissal = dialog.ShowAsync().AsTask();
        var authorization = workspace.GoogleAuthenticate(link, cancellation.Token);
        if (await Task.WhenAny(dismissal, authorization) == dismissal) cancellation.Cancel();
        else if (!dismissal.IsCompleted) dialog.Hide();
        await dismissal;
        try { await authorization; return true; }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { return false; }
    }
    void Register(object sender, RoutedEventArgs e) => SetRegistrationMode(true);
    async void CreateAccount(object sender, RoutedEventArgs e) => await Authenticate(true);
    async void SubmitPassword(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key != Windows.System.VirtualKey.Enter || e.KeyStatus.WasKeyDown ||
            PasswordInput.FocusState == FocusState.Unfocused && revealedAuthPassword.FocusState == FocusState.Unfocused) return;
        e.Handled = true;
        await Authenticate(CreateAccountButton.Visibility == Visibility.Visible);
    }
    void SetRegistrationMode(bool register)
    {
        AuthTitle.Text = register ? "Create your account" : "Welcome to Krono";
        AuthSubtitle.Text = register ? "Sign up to start your Krono workspace." : "Sign in to your workspace.";
        LoginButton.Visibility = NewAccountPrompt.Visibility = register ? Visibility.Collapsed : Visibility.Visible;
        CreateAccountButton.Visibility = ExistingAccountPrompt.Visibility = register ? Visibility.Visible : Visibility.Collapsed;
        EmailInput.Focus(FocusState.Programmatic);
    }
    uint? outsideInputPointer;
    int focusPressVersion;

    void ReleaseInputFocusOnOutsidePress(object sender, PointerRoutedEventArgs args)
    {
        if (!args.GetCurrentPoint(this).Properties.IsLeftButtonPressed) return;
        ++focusPressVersion;
        outsideInputPointer = IsInteractiveTarget(args) ? null : args.Pointer.PointerId;
        if (outsideInputPointer is null) return;
        ClearPageFocus();
    }

    void ReleaseInputFocusOnOutsideRelease(object sender, PointerRoutedEventArgs args)
    {
        if (outsideInputPointer != args.Pointer.PointerId) return;
        if (IsInteractiveTarget(args)) { outsideInputPointer = null; return; }
        var version = focusPressVersion;
        DispatcherQueue.TryEnqueue(() => {
            if (version != focusPressVersion || outsideInputPointer is null) return;
            ClearPageFocus();
            outsideInputPointer = null;
        });
    }

    void SuppressFocusOnOutsideClick(UIElement sender, GettingFocusEventArgs args)
    {
        if (outsideInputPointer is null || args.InputDevice == FocusInputDeviceKind.Keyboard ||
            args.NewFocusedElement is null || ReferenceEquals(args.NewFocusedElement, DismissedInputFocus)) return;
        DismissedInputFocus.IsTabStop = true;
        if (!args.TrySetNewFocusedElement(DismissedInputFocus)) DismissedInputFocus.IsTabStop = false;
    }

    static bool IsInteractiveTarget(PointerRoutedEventArgs args)
    {
        for (var source = args.OriginalSource as DependencyObject; source is not null; source = VisualTreeHelper.GetParent(source))
            if (source is TextBox or PasswordBox or RichEditBox or ComboBox or NumberBox or ButtonBase or
                SelectorItem or NavigationViewItem or ScrollBar or Thumb or Slider or ToggleSwitch or FilePaneSplitter or
                TextBlock { IsTextSelectionEnabled: true } or RichTextBlock { IsTextSelectionEnabled: true }) return true;
        return false;
    }

    void ClearPageFocus()
    {
        // WinUI retains a focused element. Park it on an invisible, non-interactive target.
        if (XamlRoot is { } root && FocusManager.GetFocusedElement(root) is UIElement current &&
            !ReferenceEquals(current, DismissedInputFocus)) {
            DismissedInputFocus.IsTabStop = true;
            if (!DismissedInputFocus.Focus(FocusState.Programmatic))
                DismissedInputFocus.IsTabStop = false;
        }
    }
    async Task Authenticate(bool register)
    {
        var submit = register ? CreateAccountButton : LoginButton;
        if (authenticating) return;
        authenticating = true;
        var label = submit.Content;
        submit.Content = new ProgressRing { Width = 18, Height = 18, IsActive = true, Foreground = submit.Foreground };
        submit.IsHitTestVisible = false;
        RegisterButton.IsEnabled = BackToSignInButton.IsEnabled = false;
        var email = EmailInput.Text.Trim();
        var password = PasswordInput.Password;
        try {
            if (!await workspace.Login(email, password, register)) { ShowConfirmation(email, true); _ = WaitForConfirmation(email, password); return; }
            PasswordInput.Password = ""; PasswordVisibility.IsChecked = false; Enter();
        }
        catch (Workspace.EmailConfirmationRequiredException) { ShowConfirmation(email, false); }
        catch (Exception error) { Error(error); }
        finally {
            submit.Content = label;
            submit.IsHitTestVisible = true;
            RegisterButton.IsEnabled = BackToSignInButton.IsEnabled = true;
            authenticating = false;
        }
    }
    async Task WaitForConfirmation(string email, string password)
    {
        using var wait = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        confirmationWait = wait;
        try {
            while (true) {
                await Task.Delay(TimeSpan.FromSeconds(15), wait.Token);
                try {
                    await workspace.Login(email, password, cancellation: wait.Token);
                    Enter();
                    return;
                }
                catch (Workspace.EmailConfirmationRequiredException) { }
                catch (HttpRequestException) { }
                catch (TaskCanceledException) when (!wait.IsCancellationRequested) { }
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception) {
            ConfirmationStatus.Text = "After confirming your email, return to sign in.";
            ConfirmationStatus.Visibility = Visibility.Visible;
        }
        finally { if (confirmationWait == wait) confirmationWait = null; }
    }
    void ShowConfirmation(string email, bool sent)
    {
        PasswordInput.Password = "";
        PasswordVisibility.IsChecked = false;
        ConfirmationAddress.Text = email;
        ConfirmationInstructions.Text = sent ? "We sent a confirmation link to:" : "Confirm the email address for this account:";
        ConfirmationHelp.Text = (sent
            ? "Open the confirmation link and keep Krono Agent open to sign in automatically."
            : "Open the confirmation link, then return to Krono Agent to sign in.")
            + " If you do not see the email, check your spam or junk folder.";
        ConfirmationStatus.Text = "";
        ConfirmationStatus.Visibility = Visibility.Collapsed;
        AuthCard.Padding = new Thickness(24);
        LoginForm.Visibility = Visibility.Collapsed;
        ConfirmationForm.Visibility = Visibility.Visible;
        BackToLoginButton.Focus(FocusState.Programmatic);
    }
    void BackToLogin(object sender, RoutedEventArgs args)
    {
        confirmationWait?.Cancel();
        ConfirmationForm.Visibility = Visibility.Collapsed;
        LoginForm.Visibility = Visibility.Visible;
        AuthCard.Padding = new Thickness(32);
        SetRegistrationMode(false);
        PasswordInput.Focus(FocusState.Programmatic);
    }
    async void ResendConfirmation(object sender, RoutedEventArgs args)
    {
        ResendConfirmationButton.IsEnabled = BackToLoginButton.IsEnabled = false;
        ConfirmationStatus.Visibility = Visibility.Visible;
        ConfirmationStatus.Text = "Sending…";
        try { await workspace.ResendConfirmation(ConfirmationAddress.Text); ShowNotice("A new confirmation email was requested."); }
        catch (Exception error) { Error(error); }
        finally {
            ConfirmationStatus.Visibility = Visibility.Collapsed;
            ResendConfirmationButton.IsEnabled = BackToLoginButton.IsEnabled = true;
        }
    }
    void Enter(AgentWorker? restoredWorker = null)
    {
        if (Nav.Visibility != Visibility.Visible) HideError();
        worker = restoredWorker ?? new AgentWorker(); worker.Event += WorkerEvent;
        ConfigureWorkspaceWorker(worker);
        SignIn.Visibility = Visibility.Collapsed; Nav.Visibility = Visibility.Visible;
        provider = workspace.Setting("native.provider"); if (provider.Length == 0) provider = "openai";
        model = workspace.Setting("native.model." + provider); if (model.Length == 0 && !CompatibleEndpoint) { model = workspace.Setting("native.model"); workspace.SetSetting("native.model." + provider, model); workspace.SetSetting("native.model", ""); }
        if (IsLocalModelProvider(provider)) model = "";
        ApplyBackgroundSymbols();
        KronoDesign.ApplyTypography(workspace, this); ApplyTheme(workspace.Setting("native.theme"));
        foreach (var id in ProviderCatalog.Ids.Where(ProviderCatalog.Compatible)) {
            if (workspace.Setting("native.tools." + id) != "true") continue;
            var previousModel = workspace.Setting("native.model." + id); var key = "native.tools." + id + "." + previousModel;
            if (previousModel.Length > 0 && workspace.Setting(key).Length == 0) workspace.SetSetting(key, "true");
            workspace.SetSetting("native.tools." + id, "");
        }
        RestoreModelCatalogs();
        _ = RefreshModelCatalogs();
        PluginCatalog.RestoreInstallations(workspace);
        workspace.FlushSideTransfers();
        if (restoredWorker is null) workspace.NameUntitledChats();
        PurgeArchivedChats(); archiveTimer.Start();
        draftProject = ResolveNewChatProject(); ShowChats();
        if (workspace.IsOfflineSession) offlineStatus.Text = "Offline · local workspace restored; account validation will retry.";
        offlineStatus.Visibility = workspace.IsOfflineSession ? Visibility.Visible : Visibility.Collapsed;
        sessionTimer.Start();
        modelDiscoveryTimer.Tick -= RetryChatModel;
        modelDiscoveryTimer.Tick += RetryChatModel;
        modelDiscoveryTimer.Start();
        accountSyncTimer.Start();
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => { if (!pageClosing) _ = SyncAccount(false); });
        scheduleTimer.Start();
    }
    void InvokeNavigationAction(NavigationView sender, NavigationViewItemInvokedEventArgs args)
    {
        if (ReferenceEquals(args.InvokedItemContainer, SignOutButton)) SignOut();
        else if (ReferenceEquals(args.InvokedItemContainer, UpdateButton)) UpdateAction();
        else if (activeSection == "settings" && archivedChatsPage is not null && ReferenceEquals(Body.Content, archivedChatsPage) &&
            args.InvokedItemContainer?.Tag as string == "settings") ShowSettings("Conversations");
    }

    async void SignOut()
    {
        if (workspace.AccountId.Length == 0 || !SignOutButton.IsEnabled) return;
        SignOutButton.IsEnabled = false;
        var account = workspace.AccountId;
        try {
            if (await Confirm("Sign out of Krono Agent?", "You’ll need to sign in again to open your workspace on this device.", "Sign out now") &&
                workspace.AccountId == account)
                await Leave(false);
        } catch (Exception error) { Error(error); }
        finally { SignOutButton.IsEnabled = true; }
    }
    void Navigate(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (workspace.AccountId.Length == 0 || args.SelectedItem is not NavigationViewItem item) return;
        try {
            var section = item.Tag as string;
            if (section != activeSection) {
                contextHovered = suppressPreviewUntilExit = false;
                previewButton = null;
                activeSection = section ?? "";
                contextPinned = true;
                sectionChangedThisDispatch = true;
                DispatcherQueue.TryEnqueue(() => sectionChangedThisDispatch = false);
                if (section is not ("chats" or "settings" or "schedule")) ShowContext(null);
            }
            if (item.Tag?.ToString() != "chats") SetSideChatVisible(false);
            switch (item.Tag?.ToString()) {
                case "chats": ShowChats(); break;
                case "projects": ShowProjects(); break;
                case "settings":
                    var category = nextSettingsCategory;
                    nextSettingsCategory = null;
                    ShowSettings(category, reuse: true);
                    break;
                case "browser": browser ??= new BrowserWorkspace(workspace, this); DetachWorkspace(browser); browser.SetBrowserHost(split: false); KronoDesign.Present(Body, browser); break;
                case "terminal": terminal ??= new TerminalWorkspace(worker!); DetachWorkspace(terminal); KronoDesign.Present(Body, terminal); break;
                case "games": games ??= new GamesWorkspace(workspace); KronoDesign.Present(Body, games); break;
                case "schedule": ShowSchedules(); break;
            }
            if (section is "browser" or "terminal" or "games" or "schedule") RememberNavigation(new(section));
            UpdateActivityVisibility();
        } catch (Exception error) { Error(error); }
    }
    public void PauseGames(string reason) => games?.PauseAndSave(reason);
    async Task Leave(bool allDevices)
    {
        sessionGeneration++;
        modelDiscoveryTimer.Stop();
        archiveTimer.Stop();
        settingsView = null;
        archivedChatsPage = null;
        archivedChatGroups = null;
        StopSync();
        StopSchedules();
        ClearApprovalDetails();
        CloseSideChat();
        sessionTimer.Stop(); worker?.Dispose(); worker = null; browser?.Dispose(); browser = null; terminal?.Dispose(); terminal = null; games?.Dispose(); games = null;
        SaveComposerDraft(); draftKey = null; draftFiles.Clear();
        try { await workspace.Logout(allDevices); }
        finally {
            ResetNavigationHistory();
            chatId = runId = loadedContext = approvalId = draftProject = null; Body.Content = null;
            loadingChatHistory = true;
            try { chatRailEntries.Clear(); }
            finally { loadingChatHistory = false; }
            foreach (var row in projectRowById.Values) orderRows.Remove(row.Row);
            projectRows?.Children.Clear();
            projectsOverview = null; projectRows = null; projectRowById.Clear();
            chatList.IsEnabled = true; RefreshComposerAction();
            collapsedChatProjects.Clear();
            expandedChatProjects.Clear();
            if (chatSearchInput is not null) chatSearchInput.Text = "";
            ResetRenderedChat(); composer.Text = ""; offlineStatus.Visibility = Visibility.Collapsed;
            UpdateToolsLauncher(false);
            streamTimer.Stop(); EndLiveWork(); responseBuffer.Clear(); streaming = null; model = ""; RefreshChatModelLabel();
            splitWorkspace = null; SideBody.Content = null; SetSideChatVisible(false);
            sideWorkspaceChat = null; sideWorkspaceStates.Clear(); watchedTabs.Clear();
            browserSideHost = terminalSideHost = null;
            fileBrowser = null; fileChangesChat = null; reviewedChanges = null;
            runCalls.Clear(); runChanges.Clear(); lineChanges.Clear();
            ClearAttachments();
            mode = "agent"; permissions = "ask"; if (modeSelector is not null) modeSelector.SelectedItem = mode; if (permissionSelector is not null) permissionSelector.SelectedItem = permissions;
            activityChatId = null; RunActivity.IsOpen = false; Approval.Visibility = Visibility.Collapsed;
            StopAgentSound();
            HideError();
            discoveredModels.Clear();
            modelCatalogRequests.Clear();
            pendingModelCatalogs.Clear();
            absentLocalModel = null;
            Nav.Visibility = Visibility.Collapsed; SignIn.Visibility = Visibility.Visible;
        }
    }
    public async Task<bool> Confirm(string title, string message, string action = "Allow", bool destructive = false)
    {
        var dialog = new KronoDialog { XamlRoot = XamlRoot, Title = title, Content = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap }, PrimaryButtonText = action, CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close, DestructivePrimary = destructive };
        if (destructive) dialog.PrimaryButtonStyle = (Style)Application.Current.Resources["KronoButton"];
        KronoDesign.ApplyControlAccents(dialog);
        return await dialog.ShowAsync() == ContentDialogResult.Primary;
    }
    static TextBlock Heading(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap, FontFamily = (FontFamily)Application.Current.Resources["KronoDisplayFont"], FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 12) };
    Button Button(string label, Action action) { var button = new Button { Content = label }; button.Click += (_, _) => { try { action(); } catch (Exception error) { Error(error); } }; return button; }
    Button Button(string label, Func<Task> action) {
        var button = new Button { Content = label };
        var running = false;
        button.Click += async (_, _) => {
            if (running) return;
            running = true;
            try { await action(); } catch (Exception error) { Error(error); }
            finally { running = false; }
        };
        return button;
    }
    static ComboBox Choices(string label, string[] choices, string selected, Action<string> change)
    {
        var box = new KronoComboBox { Header = label, ItemTemplate = (DataTemplate)Application.Current.Resources["ChoiceLabel"], ItemsSource = choices, SelectedItem = selected };
        AutomationProperties.SetAutomationId(box, label.Replace(" ", ""));
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is string value) change(value); }; return box;
    }
    static void MarkFullAccess(ComboBox control, string permissions)
    {
        if (permissions == "full") control.Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 221, 120, 38));
        else control.ClearValue(Control.ForegroundProperty);
    }

    Button? backToChats;
    void ShowChats()
    {
        var reopening = !ReferenceEquals(Body.Content, chatView);
        if (chatView is null) {
            chatView = new Grid();
            var history = new Grid { RowSpacing = 14, Width = 220 };
            history.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            history.RowDefinitions.Add(new RowDefinition());
            var header = new StackPanel { Spacing = 10 };
            chatSearchInput = new KronoTextBox { PlaceholderText = "Search chats", Visibility = Visibility.Collapsed };
            chatSearchInput.TextChanged += (_, _) => { if (workspace.AccountId.Length > 0) ReloadChats(); };
            var titleRow = new Grid { ColumnSpacing = 8 };
            titleRow.ColumnDefinitions.Add(new ColumnDefinition());
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            titleRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var title = Heading("Chats");
            title.Margin = new Thickness(0);
            title.VerticalAlignment = VerticalAlignment.Center;
            titleRow.Children.Add(title);
            var searchButton = HistoryAction("Search chats", KronoDesign.OutlineIcon(KronoDesign.OutlineGlyph.Search), () => {
                var show = chatSearchInput.Visibility != Visibility.Visible;
                chatSearchInput.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                if (show) chatSearchInput.Focus(FocusState.Programmatic);
                else chatSearchInput.Text = "";
            });
            titleRow.Children.Add(searchButton);
            Grid.SetColumn(searchButton, 1);
            var projectsButton = HistoryAction("Projects", KronoDesign.OutlineIcon(KronoDesign.OutlineGlyph.Folder), () => ShowProjects());
            titleRow.Children.Add(projectsButton);
            Grid.SetColumn(projectsButton, 2);
            header.Children.Add(titleRow);
            header.Children.Add(chatSearchInput);
            history.Children.Add(header);
            header.Children.Add(Button("+ New chat", () => {
                OpenDraft(ResolveNewChatProject());
            }));
            InitializeChatRail();
            Grid.SetRow(chatList, 1);
            history.Children.Add(chatList);
            backToChats = Button("Back to chat", ShowChats);
            header.Children.Add(backToChats);
            chatHistory = history;
            var conversation = new Grid { RowSpacing = 12 }; chatView.Children.Add(conversation);
            EnableAttachmentDrop(conversation);
            foreach (var height in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto }) conversation.RowDefinitions.Add(new RowDefinition { Height = height });
            var chatHeader = new Grid { ColumnSpacing = 8 };
            chatHeader.ColumnDefinitions.Add(new ColumnDefinition());
            chatHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            chatHeader.Children.Add(offlineStatus);
            toolsLauncher = HistoryAction(WorkspaceHome, new SymbolIcon(Symbol.OpenPane), ToggleWorkspace);
            KronoToolTips.Set(toolsLauncher, "Side panel");
            toolsLauncher.Margin = new Thickness(4, 4, 5, 3);
            AutomationProperties.SetAutomationId(toolsLauncher, "ToolsWorkspaceLauncher");
            toolsLauncher.Visibility = Visibility.Collapsed;
            toolsLauncher.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(toolsLauncher, 1);
            chatHeader.Children.Add(toolsLauncher);
            conversation.Children.Add(chatHeader);
            var toolbar = new ComposerOptionsPanel();
            void AddComposerOption(Control control, double maxWidth = double.PositiveInfinity) {
                control.MaxWidth = maxWidth;
                control.MinWidth = 0;
                control.HorizontalAlignment = HorizontalAlignment.Stretch;
                if (control is Button) control.HorizontalContentAlignment = HorizontalAlignment.Stretch;
                if (control is KronoComboBox picker) {
                    picker.KeepOptionsWide = true;
                    if (picker.Header is string label) picker.Header = ComposerLabel(label);
                }
                toolbar.Children.Add(control);
            }
            modeSelector = Choices("Mode", ["chat", "plan", "agent", "goal"], mode, value => {
                if (mode == value) return;
                mode = value;
                if (ComposerProject is not null) RememberChatChoices();
            }); AddComposerOption(modeSelector, 105);
            permissionSelector = Choices("Permissions", ["ask", "project", "full"], permissions, _ => { });
            AddComposerOption(permissionSelector, 125);
            var permissionBox = permissionSelector;
            permissionBox.SelectionChanged += async (_, _) => {
                if (permissionBox.SelectedItem is not string value) return;
                if (value == "full" && permissions != "full") {
                    permissionBox.SelectedItem = permissions;
                    permissionBox.IsEnabled = false;
                    var generation = sessionGeneration;
                    var selectedChat = chatId;
                    var selectedContext = loadedContext;
                    try {
                        if (!await Confirm("Enable full access?", "Tools can run commands and change files with your Windows permissions without asking.", "Enable full access") ||
                            generation != sessionGeneration || selectedChat != chatId || selectedContext != loadedContext) return;
                        permissions = "full";
                        permissionBox.SelectedItem = permissions;
                        MarkFullAccess(permissionBox, permissions);
                        RememberChatChoices();
                    } finally { permissionBox.IsEnabled = true; }
                    return;
                }
                if (permissions == value) return;
                permissions = value;
                MarkFullAccess(permissionBox, value);
                RememberChatChoices();
            };
            KronoToolTips.Set(permissionSelector, "Ask: approve changes/commands. Project: bounded file tools; no shell or desktop execution. Full: supplied tools run with your Windows account.");
            chatProjectButton = Button("Project…", () => {
                if (chatProjectButton is { } anchor) ShowChatProjectPicker(anchor, chatId);
            });
            AutomationProperties.SetAutomationId(chatProjectButton, "ChatProjectButton");
            AddComposerOption(chatProjectButton);
            var transcriptArea = new Grid();
            transcriptArea.Children.Add(KronoDesign.ScrollPage(transcript, barMotion: transcriptBarSlide));
            var map = new ScrollViewer { Content = conversationMap, HorizontalScrollMode = ScrollMode.Disabled,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 0, 20, 0) };
            AutomationProperties.SetAutomationId(map, "ConversationMapViewport");
            transcriptArea.Children.Add(map);
            var end = HistoryAction("Scroll to bottom", new FontIcon { Glyph = "\uE74B", FontSize = 18 },
                () => transcript.ChangeView(null, transcript.ScrollableHeight, null, disableAnimation: false));
            AutomationProperties.SetAutomationId(end, "ScrollToChatBottom");
            end.Style = (Style)Application.Current.Resources["KronoPrimaryButton"];
            end.Width = end.Height = 36;
            end.Padding = new Thickness(0);
            end.HorizontalAlignment = HorizontalAlignment.Right;
            end.VerticalAlignment = VerticalAlignment.Bottom;
            end.Margin = new Thickness(0, 0, 20, 8);
            end.Visibility = Visibility.Collapsed;
            transcriptArea.Children.Add(end);
            void UpdateEndButton() => end.Visibility = transcript.ScrollableHeight - transcript.VerticalOffset > 1
                ? Visibility.Visible : Visibility.Collapsed;
            transcript.ViewChanged += (_, _) => UpdateEndButton();
            transcript.SizeChanged += (_, _) => UpdateEndButton();
            messages.SizeChanged += (_, _) => DispatcherQueue.TryEnqueue(
                Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, UpdateEndButton);
            transcriptArea.SizeChanged += (_, args) => {
                var visible = args.NewSize.Width >= 430;
                map.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                transcript.Margin = new Thickness(0, 0, 60, 0);
                map.MaxHeight = Math.Max(0, args.NewSize.Height - 88);
            };
            Grid.SetRow(transcriptArea, 1); conversation.Children.Add(transcriptArea);
            var input = new StackPanel { Spacing = 4 };
            input.Children.Add(CreateAttachmentStrip());
            input.Children.Add(NativeMarkdown.Editor(composer, workspace, TryPasteComposerImage, SendMessage));
            send.Click += async (_, _) => {
                if (!ComposerCanStop) await SendMessage();
                else if (scheduledRun is not null) await StopScheduledRun();
                else if (runId is { } activeRun) await worker!.Send(Guid.NewGuid().ToString(), "cancel", new { id = activeRun });
            };
            draftSaveTimer.Tick += (_, _) => {
                try { SaveComposerDraft(); } catch (Exception error) { App.RecordFault("Save draft", error); }
            };
            composer.TextChanged += (_, _) => {
                RefreshComposerAction();
                draftSaveTimer.Stop();
                if (draftKey is not null && !pageClosing) draftSaveTimer.Start();
            };
            var attach = Button("", PickAttachments);
            attach.Content = new SymbolIcon(Symbol.Add);
            AutomationProperties.SetName(attach, "Attach files…");
            KronoToolTips.Set(attach, "Attach files…");
            send.Style = (Style)Application.Current.Resources["KronoPrimaryButton"];
            foreach (var action in new[] { attach, send }) {
                action.Width = 40;
                action.Padding = new Thickness(0);
                action.CornerRadius = new CornerRadius(10);
            }
            RefreshComposerAction();
            AutomationProperties.SetAutomationId(modelChoice, "ComposerModelButton");
            AddComposerOption(modelChoice);
            foreach (var control in toolbar.Children.OfType<Control>()) control.VerticalAlignment = VerticalAlignment.Bottom;
            var actions = new Grid { ColumnSpacing = 8, Margin = new Thickness(2, 0, 2, 2) };
            actions.ColumnDefinitions.Add(new ColumnDefinition());
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            actions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            actions.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            actions.Children.Add(toolbar);
            var compactPermissions = new Grid { Visibility = Visibility.Collapsed };
            Grid.SetRow(compactPermissions, 1);
            actions.Children.Add(compactPermissions);
            var primaryActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Bottom };
            void KeepClearOfPumpkin() =>
                primaryActions.Margin = new Thickness(0, 0, HalloweenPumpkin.Visibility == Visibility.Visible ? 16 : 0, 0);
            HalloweenPumpkin.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => KeepClearOfPumpkin());
            KeepClearOfPumpkin();
            primaryActions.Children.Add(attach);
            primaryActions.Children.Add(send);
            Grid.SetColumn(primaryActions, 1);
            actions.Children.Add(primaryActions);
            bool compactToolbar = false;
            actions.SizeChanged += (_, args) => {
                if (args.PreviousSize.Width == args.NewSize.Width) return;
                var compact = args.NewSize.Width < 365;
                if (compactToolbar == compact) return;
                compactToolbar = compact;
                if (compact) {
                    toolbar.Children.Remove(permissionBox);
                    compactPermissions.Children.Add(permissionBox);
                    permissionBox.HorizontalAlignment = HorizontalAlignment.Left;
                    permissionBox.Width = 125;
                    compactPermissions.Visibility = Visibility.Visible;
                } else {
                    compactPermissions.Children.Remove(permissionBox);
                    compactPermissions.Visibility = Visibility.Collapsed;
                    permissionBox.ClearValue(FrameworkElement.WidthProperty);
                    permissionBox.HorizontalAlignment = HorizontalAlignment.Stretch;
                    toolbar.Children.Insert(1, permissionBox);
                }
                Grid.SetColumnSpan(toolbar, compact ? 2 : 1);
                Grid.SetRow(primaryActions, compact ? 1 : 0);
                actions.RowSpacing = compact ? 4 : 0;
                foreach (var button in new[] { chatProjectButton, modelChoice }) {
                    if (compact) button.Padding = new Thickness(8, 8, 8, 8);
                    else button.ClearValue(Control.PaddingProperty);
                }
            };
            input.Children.Add(actions);
            Grid.SetRow(input, 2);
            conversation.Children.Add(input);
            Grid.SetRow(welcomeChat, 1);
            Grid.SetRowSpan(welcomeChat, 2);
            conversation.Children.Add(welcomeChat);
        }
        reasoningFlyout?.Hide();
        if (backToChats is not null) backToChats.Visibility = Visibility.Collapsed;
        ShowContext(chatHistory);
        RefreshChatModelLabel();
        KronoDesign.Present(Body, chatView); ReloadChats(); LoadChat(opening: reopening);
        Nav.SelectedItem = Nav.MenuItems.OfType<NavigationViewItem>().First(item => item.Tag?.ToString() == "chats");
        UpdateActivityVisibility();
    }
    bool ComposerCanStop => activityChatId == chatId && chatId is not null && (runId is not null || scheduledRun is not null) && string.IsNullOrWhiteSpace(composer.Text);
    void RefreshComposerAction()
    {
        var canStop = ComposerCanStop;
        var label = canStop ? "Stop" : "Send";
        send.Content = new SymbolIcon(canStop ? Symbol.Stop : Symbol.Send);
        AutomationProperties.SetName(send, label);
        KronoToolTips.Set(send, label);
        send.IsEnabled = canStop || (runId is null && scheduledRun is null);
    }
    async Task DeleteChat(string id)
    {
        var account = workspace.AccountId;
        bool Running() => (runId is not null || scheduledRun is not null) && activityChatId == id;
        if (Running()) { ShowNotice("Stop the active run before deleting this chat.", success: false); return; }
        if (!await Confirm("Delete this chat?", "This conversation will be removed from your history.", "Delete chat", destructive: true)) return;
        if (workspace.AccountId != account) return;
        if (Running()) { ShowNotice("Stop the active run before deleting this chat.", success: false); return; }
        workspace.Execute("UPDATE chats SET deleted_at=$p0,updated_at=$p0 WHERE id=$p1 AND account_id=$p2 AND deleted_at IS NULL", Workspace.Now, id, account);
        if (chatId == id) OpenDraft(draftProject);
        else ReloadChats();
        var key = $"native.draft.{account}.chat.{id}";
        draftFiles.Remove(key);
        workspace.Execute("DELETE FROM settings WHERE key=$p0", key);
    }

    static Button HistoryAction(string name, FrameworkElement icon, Action action)
    {
        var button = new Button { Content = icon, Width = 28, Height = 28 };
        AutomationProperties.SetName(button, name);
        KronoToolTips.Set(button, name);
        KronoInputMotion.StyleButton(button);
        button.Click += (_, _) => action();
        return button;
    }

    void UpdateToolsLauncher(bool show, bool animate = false)
    {
        if (toolsLauncher is not { } launcher) return;
        show |= sideOpen;
        var changed = launcher.Visibility != Visibility.Visible;
        launcher.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (show && changed && animate && new Windows.UI.ViewManagement.UISettings().AnimationsEnabled)
            KronoDesign.SlideItemIn(launcher);
    }

    void LoadChat(bool animateTools = false, bool opening = false)
    {
        RefreshComposerAction();
        UpdateActivityVisibility();
        var project = ComposerProject;
        if (ReferenceEquals(Body.Content, chatView)) RememberNavigation(new("chats", chatId, Project: chatId is null ? project : null));
        if (chatId is not null && project is not null) RememberActiveProject(project);
        if (chatProjectButton is not null) {
            var label = (project is null ? null : workspace.Query(
                "SELECT name FROM projects WHERE id=$p0 AND deleted_at IS NULL", project).FirstOrDefault()?["name"]?.ToString()) ?? "Project…";
            chatProjectButton.Content = ComposerLabel(label);
            KronoToolTips.Set(chatProjectButton, label);
        }
        UpdateSplitControls();
        if (ReferenceEquals(Body.Content, chatView)) RestoreSideWorkspaceForChat();
        if (sideOpen && splitWorkspace == "Files" && fileBrowser?.Project != project) OpenWorkspace("Files");
        SwitchComposerDraft(project);
        welcomeChat.Visibility = chatId is null ? Visibility.Visible : Visibility.Collapsed;
        var contextKey = (chatId ?? "draft") + ":" + project;
        if (loadedContext != contextKey) {
            loadedContext = contextKey;
            absentLocalModel = null;
            var saved = chatId is null ? ComposerDefaults(project) : workspace.GetChatOptions(chatId) ?? ComposerDefaults(project);
            provider = saved?.Provider ?? workspace.Setting("native.provider");
            if (provider.Length == 0) provider = "openai";
            model = saved?.Model ?? workspace.Setting("native.model." + provider);
            reasoningEffort = saved?.Reasoning ?? workspace.Setting(ChatReasoningKey);
            mode = chatId is null && project is null ? "agent" :
                saved?.Mode ?? (project is null ? null : workspace.ProjectPreferences(project)["mode"]?.ToString()) ?? "agent";
            var legacyPermission = project is null ? "" : workspace.Setting("native.lastProjectPermission." + project);
            permissions = saved?.Permissions ?? (legacyPermission.Length > 0 ? legacyPermission :
                project is null ? "ask" : workspace.ProjectPreferences(project)["permissions"]?.ToString() ?? "ask");
            if (modeSelector is not null) modeSelector.SelectedItem = mode;
            if (permissionSelector is not null) {
                permissionSelector.SelectedItem = permissions;
                MarkFullAccess(permissionSelector, permissions);
            }
            RefreshChatModelLabel();
            _ = SelectInitialModel();
        }
        if (chatId is null) {
            UpdateToolsLauncher(false);
            ResetRenderedChat();
            if (welcomeChat.Children.Count > 0) return;
            var welcome = welcomeChat;
            welcome.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            welcome.ColumnDefinitions.Add(new ColumnDefinition());
            welcomeLogo.Source = KronoDesign.LogoSource(themePreference == "halloween");
            welcome.Children.Add(welcomeLogo);
            var welcomeTitle = new TextBlock { Text = "What would you like to work on?", FontFamily = (FontFamily)Application.Current.Resources["KronoDisplayFont"], FontSize = 28, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(welcomeTitle, 1);
            welcome.Children.Add(welcomeTitle);
            return;
        }
        opening |= renderedChatId != chatId;
        RenderChatTranscript(chatId);
        if (activityChatId == chatId && liveTranscript is { } live) {
            messages.Children.Add(live);
            streamDirty = true;
        }
        UpdateToolsLauncher(renderedEntries.Count > 0, animateTools);
        if (opening) ScrollToSentMessage(chatId);
    }
    static TextBlock ComposerLabel(string text) => new() { Text = text, TextTrimming = TextTrimming.CharacterEllipsis };

    void AddBubble(string role, string text, string messageId, long createdAt, string? responseModel, string? attachmentDisplay, StackPanel? preview = null)
    {
        var box = new StackPanel { Spacing = 8 };
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        header.Children.Add(new TextBlock { Text = role == "user" ? "You" : "Krono", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Opacity = .6, VerticalAlignment = VerticalAlignment.Center });
        box.Children.Add(header);
        if (role == "user" && ReadSentAttachments(text, attachmentDisplay) is { } sent) {
            box.Children.Add(CreateSentAttachmentStrip(sent.Files));
            text = sent.Prompt;
        }
        var summary = role == "user" ? null : ReadRunSummary(messageId);
        var visibleText = summary is { ResponseStart: > 0 } ? text[Math.Min(text.Length, summary.ResponseStart)..].TrimStart() : text;
        if (summary is not null) {
            var result = SplitFinalReply(visibleText);
            visibleText = result.Answer;
            if (result.Narration is { } narration) {
                var calls = summary.Calls ?? summary.Actions.Select((name, index) => new RunCall(index.ToString(), name, null, null)).ToArray();
                summary = summary with { Calls = [.. calls, new RunCall("final-narration", "", null, null, Narration: narration)] };
            }
            AddCompletedWork(box, messageId, summary);
        }
        var body = Markdown(visibleText, preview ?? messages, role == "user" ? 38 : 0);
        if (role != "user") {
            AutomationProperties.SetAutomationId(body, "CompletedResponseBody");
            KronoDesign.ColorAssistantMessage(body);
        }
        if (text.Length > 0 || role != "user") box.Children.Add(body);
        if (summary is not null && preview is null) AddChangeSummary(box, summary);
        if (role != "user") {
            box.Children.Add(MessageActions(visibleText, createdAt, responseModel));
            box.Children.Add(new TextBlock { Text = "Krono can make mistakes. Verify important details.", FontSize = 11, Opacity = .58, TextWrapping = TextWrapping.Wrap });
        }
        else box.Children.Add(MessageActions(text, createdAt, user: true));
        FrameworkElement bubble = box;
        if (role == "user") {
            var card = new Border { Child = box, Padding = new Thickness(18, 14, 18, 14), CornerRadius = new CornerRadius(16), BorderThickness = new Thickness(1) };
            void PaintCard() {
                card.Background = KronoDesign.ThemeBrush("KronoUserBubble", card.ActualTheme);
                card.BorderBrush = KronoDesign.ThemeBrush("KronoUserBubbleBorder", card.ActualTheme);
            }
            PaintCard();
            card.ActualThemeChanged += (_, _) => PaintCard();
            bubble = card;
        }
        if (preview is not null) { preview.Children.Add(bubble); return; }
        messages.Children.Add(bubble);
        if (role == "user") AddMapMark(bubble, text.Length == 0 ? "Attached files" : text);
    }
    RichTextBlock Markdown(string text, FrameworkElement widthSource, double inset = 0) =>
        NativeMarkdown.Render(text, KronoDesign.TextFont.Source, KronoDesign.TextSize,
            KronoDesign.CodeFont.Source, KronoDesign.CodeSize, workspace.Setting("native.codePalette"), widthSource, inset);

    async Task SendMessage()
    {
        if (runId is not null || scheduledRun is not null || (string.IsNullOrWhiteSpace(composer.Text) && attachments.Count == 0)) return;
        var generation = sessionGeneration;
        string? runChat = null;
        var assistantSaved = false;
        var responseModel = model;
        try {
            var apiKey = ConnectionKey();
            var files = attachments.ToArray();
            if (files.Any(file => file.Text is null && (provider != "openai" || file.MediaType is null)) &&
                (mode is "chat" or "plan" || !ProviderToolsEnabled))
                throw new InvalidOperationException("Use Agent mode with tools to work with unsupported files, or choose an OpenAI model for supported documents and images.");
            var title = string.IsNullOrWhiteSpace(composer.Text) ? string.Join(", ", files.Select(file => file.Name)) : composer.Text;
            var text = TextAttachment.Compose(composer.Text, files.Select(file => file.Text).OfType<TextAttachment>().ToArray());
            foreach (var file in files.Where(file => file.Text is null))
                text += (text.Length == 0 ? "" : "\n\n") + "[Attached file: " + file.Name + "]";
            var newChat = chatId is null;
            chatId ??= workspace.CreateChat(draftProject, Workspace.ConversationTitle(title));
            runChat = chatId;
            var reasoning = reasoningEffort;
            var context = workspace.Setting("native.chatContext");
            var fastMode = workspace.Setting(ChatFastModeKey) == "true";
            workspace.SaveChatOptions(chatId, new(provider, model, mode, permissions, reasoning, context, fastMode));
            var project = workspace.Query("SELECT project_id FROM chats WHERE id=$p0", chatId).First()["project_id"]?.ToString();
            workspace.SetSetting(ComposerDefaultsKey(project), JsonSerializer.Serialize(CurrentChatOptions()));
            var display = files.Length == 0 ? null : JsonSerializer.Serialize(new SentAttachments(composer.Text,
                files.Select(file => new SentAttachment(file.Name, file.Thumbnail)).ToArray()));
            var messageId = workspace.AddMessage(chatId, "user", text, attachmentDisplay: display);
            NativeMarkdown.Clear(composer); ClearAttachments(); SaveComposerDraft();
            var firstMessage = workspace.Query("SELECT id FROM messages WHERE chat_id=$p0 LIMIT 2", chatId).Count == 1;
            var unnamed = workspace.Query("SELECT name FROM chats WHERE id=$p0", chatId).First()["name"]?.ToString()?.Trim() is null or "" or "New chat";
            var autoTitle = (firstMessage || unnamed) && workspace.Setting("native.manualChatTitle." + chatId).Length == 0;
            if (autoTitle && !newChat) workspace.Execute("UPDATE chats SET name=$p0 WHERE id=$p1", Workspace.ConversationTitle(title), chatId);
            if (firstMessage && autoTitle && !string.IsNullOrWhiteSpace(title))
                _ = GenerateFirstChatTitle(chatId, title, generation);
            LoadChat(animateTools: firstMessage);
            responseBuffer.Clear(); streamDirty = false; BeginRunSummary();
            AddLiveWork();
            messages.Children.Add(liveTranscript!);
            ScrollToSentMessage(chatId);
            streamTimer.Start();
            var dirs = workspace.ProjectDirectories(project);
            var memories = workspace.Query("SELECT content FROM memories WHERE deleted_at IS NULL AND (project_id IS NULL OR project_id=$p0)", project).Select(p => p["content"]!.ToString()).ToArray();
            runId = Guid.NewGuid().ToString();
            activityChatId = runChat; RefreshComposerAction(); RunActivity.Title = "Agent running"; RunActivity.Message = workspace.Query("SELECT name FROM chats WHERE id=$p0", chatId).First()["name"]?.ToString(); RunActivity.IsClosable = false; UpdateActivityVisibility();
            ReloadChats();
            var history = workspace.Query("SELECT role,content FROM messages WHERE chat_id=$p0 AND deleted_at IS NULL ORDER BY id=$p1,created_at,rowid", chatId, messageId).Select(p => new { role = p["role"]!.ToString(), content = p["content"]!.ToString() }).ToArray();
            if (workspace.Setting("native.chatContext") == "Recent messages") history = history.TakeLast(20).ToArray();
            var request = JsonSerializer.SerializeToNode(new { providerId = provider, apiKey, endpoint = ProviderEndpoint, toolsEnabled = ProviderToolsEnabled, modelId = responseModel, mode, permissions, messages = history, projectDirs = dirs, instructions = workspace.Instructions(project), memories, fastMode,
                plugins = PluginCatalog.Enabled(workspace, (mode is "agent" or "goal") && ProviderToolsEnabled) })!.AsObject();
            if (files.Length > 0) request["attachments"] = JsonSerializer.SerializeToNode(files.Select(file => new {
                name = file.Name, mediaType = file.MediaType, base64 = Convert.ToBase64String(file.Data)
            }));
            if (IsReasoningEffort(reasoning)) request["reasoningEffort"] = reasoning;
            var activeWorker = worker!;
            await activeWorker.Request(runId, "run", request);
            if (generation != sessionGeneration) return;
            var answer = FinalizeRunResponse();
            var answerId = workspace.AddMessage(runChat, "assistant", answer, responseModel);
            assistantSaved = true;
            SaveRunSummary(answerId);
            RunActivity.Title = "Response ready"; RunActivity.IsClosable = true; if (ReferenceEquals(Body.Content, chatView) && chatId == runChat) activityChatId = null; UpdateActivityVisibility();
            PlayAgentSound(AgentSound.Completion);
        } catch (Exception error) {
            if (generation == sessionGeneration) {
                var cancelled = error is AgentRunCancelledException;
                var failure = cancelled ? error.Message : FriendlyError(error, truncate: false);
                if (!cancelled && runId is not null)
                    ShowNotice(failure, success: false, details: ErrorDetail(error));
                else if (!cancelled) {
                    App.RecordFault("Agent run setup", error);
                    Error(error);
                }
                if (!assistantSaved && runId is not null && runChat is not null) SaveStoppedRun(runChat, responseModel, failure);
                RunActivity.Title = "Agent stopped";
                RunActivity.IsClosable = true;
                if (ReferenceEquals(Body.Content, chatView) && chatId == runChat) activityChatId = null;
                UpdateActivityVisibility();
            }
        }
        finally { if (generation == sessionGeneration) { streamTimer.Stop(); if (filesDirty) RefreshRunFiles(); EndLiveWork(); streaming = null; runId = null; RefreshComposerAction(); chatList.IsEnabled = true; Approval.Visibility = Visibility.Collapsed; approvalId = null; ClearApprovalDetails(); if (workspace.AccountId.Length > 0) { workspace.FlushSideTransfers(); LoadChat(); ReloadChats(); } } }
    }
    void WorkerEvent(string id, string type, JsonNode? data) {
        ReceiveAgentWorkspace(id, type, data);
        if (id != runId) return;
        if (type == "approval" && data is not null) DisplayApproval(data);
        if (type == "chunk" && data?["type"]?.ToString() == "text") { responseBuffer.Append(data["content"]?.ToString()); streamDirty = true; }
        if (type == "chunk" && data?["type"]?.ToString() == "tool_call") RunActivity.Title = "Using " + data["toolCall"]?["name"];
    }
    void DisplayApproval(JsonNode data)
    {
        var id = data["id"]!.ToString();
        var newApproval = approvalId != id;
        approvalId = id;
        approvalDetails = data["details"]?.DeepClone();
        var target = data["target"]?.ToString() ?? "";
        ApprovalMessage.Text = data["action"] + " · " + (target.Length > 240 ? target[..240] + "…" : target);
        UpdateActivityVisibility();
        if (newApproval) PlayAgentSound(AgentSound.Attention);
    }
    void UpdateActivityVisibility()
    {
        var inActivityChat = activityChatId is not null && activityChatId == chatId && ReferenceEquals(Body.Content, chatView);
        RunActivity.IsOpen = activityChatId is not null && !inActivityChat;
        var showApproval = approvalId is not null && inActivityChat;
        if (!showApproval) approvalDialog?.Hide();
        Approval.Visibility = showApproval ? Visibility.Visible : Visibility.Collapsed;
    }
    void ActivityClosed(InfoBar sender, InfoBarClosedEventArgs args) { if (runId is null && scheduledRun is null) activityChatId = null; }
    void OpenActivityChat(object sender, RoutedEventArgs args) {
        try { if (activityChatId is null) return; var id = activityChatId; games?.PauseForAgent(); OpenNormalChat(id); if (runId is null && scheduledRun is null) activityChatId = null; UpdateActivityVisibility(); }
        catch (Exception error) { Error(error); }
    }
    async void Approve(object sender, RoutedEventArgs args) { try { await AnswerApproval(true); } catch (Exception error) { Error(error); } }
    async void Deny(object sender, RoutedEventArgs args) { try { await AnswerApproval(false); } catch (Exception error) { Error(error); } }
    async Task AnswerApproval(bool approved) { if (Approval.Visibility != Visibility.Visible || approvalId is not { } id) return; await (scheduledWorker ?? worker)!.Send(Guid.NewGuid().ToString(), "approve", new { id, approved }); if (approvalId != id) return; approvalId = null; ClearApprovalDetails(); UpdateActivityVisibility(); }
    void ClearApprovalDetails() { if (approvalDialog?.Content is TextBox content) content.Text = ""; approvalDialog?.Hide(); approvalDialog = null; approvalDetails = null; }
    async void ReviewApproval(object sender, RoutedEventArgs args) {
        if (Approval.Visibility != Visibility.Visible || approvalDetails is null || approvalDialog is not null) return;
        var details = new KronoTextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinWidth = 350, MaxHeight = 480, FontFamily = KronoDesign.CodeFont, FontSize = KronoDesign.CodeSize, Text = approvalDetails.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }) };
        AutomationProperties.SetAutomationId(details, "ToolApprovalDetails");
        var dialog = new KronoDialog { XamlRoot = XamlRoot, Title = "Action details", Content = details, CloseButtonText = "Close details" }; approvalDialog = dialog;
        try { await dialog.ShowAsync(); } catch (Exception error) { Error(error); } finally { if (ReferenceEquals(approvalDialog, dialog)) approvalDialog = null; }
    }
    string themePreference = "system";
    (ElementTheme Theme, bool Halloween)? appearanceTarget;
    int themeTransition;

    internal void RefreshSystemAppearance()
    {
        if (themePreference == "system") ApplyTheme(themePreference, animate: true);
    }

    async void ApplyTheme(string value, bool animate = false)
    {
        if (pageClosing) return;
        themePreference = value is "light" or "dark" or "halloween" ? value : "system";
        var window = MainWindow.Instance;
        var root = window?.Content as FrameworkElement ?? this;
        var halloween = themePreference == "halloween";
        var theme = themePreference switch {
            "light" => ElementTheme.Light, "dark" or "halloween" => ElementTheme.Dark,
            _ => window?.SystemAppearance ?? ActualTheme
        };
        if (appearanceTarget == (theme, halloween)) return;
        appearanceTarget = (theme, halloween);
        var transition = ++themeTransition;
        var session = sessionGeneration;
        if (animate && window?.AppWindow.IsVisible == true) await KronoDesign.BeginThemeChange(root);
        if (pageClosing || transition != themeTransition) return;
        if (session != sessionGeneration) { appearanceTarget = null; KronoDesign.FinishThemeChange(root); return; }
        KronoDesign.ApplyPalette(halloween);
        root.RequestedTheme = theme;
        if (welcomeLogo.Source is not null) welcomeLogo.Source = KronoDesign.LogoSource(halloween);
        HalloweenPumpkin.Visibility = HalloweenCorner.Visibility = halloween ? Visibility.Visible : Visibility.Collapsed;
        foreach (var backdrop in WorkspacePattern.Children.OfType<GameBackdrop>().Concat(LoginPattern.Children.OfType<GameBackdrop>()))
            backdrop.SetHalloween(halloween);
        void Finish()
        {
            if (pageClosing || transition != themeTransition) return;
            KronoDesign.ApplyControlAccents(root);
            window?.ShowHalloween(halloween);
            KronoInputMotion.RefreshPalette(root);
            KronoDesign.FinishThemeChange(root);
        }
        if (!DispatcherQueue.TryEnqueue(Finish)) Finish();
    }
    bool CompatibleEndpoint => ProviderCatalog.Compatible(provider);
    string ProviderEndpoint => workspace.Setting("native.endpoint." + provider) is { Length: > 0 } endpoint ? endpoint : ProviderCatalog.Endpoint(provider);
    string ModelToolsSetting => "native.tools." + provider + "." + model;
    bool ProviderToolsEnabled => !CompatibleEndpoint || workspace.Setting(ModelToolsSetting) != "false";
    string ConnectionKey() {
        if (model.Length == 0) throw new InvalidOperationException("Choose a provider and model in Settings first.");
        if (ProviderCatalog.AutomaticLocal(provider)) return "";
        var endpoint = CompatibleEndpoint ? ProviderCatalog.ParseEndpoint(ProviderEndpoint) : null;
        var key = workspace.Key(provider);
        if (key.Length == 0 && ProviderCatalog.RequiresKey(provider, endpoint?.AbsoluteUri ?? "")) {
            App.RecordAgentDiagnostic("connection preflight failed reason=missing-api-key");
            throw new InvalidOperationException("Save this provider's API key in Settings first.");
        }
        return key;
    }
    string? nextSettingsCategory;

    void OpenModelSettings()
    {
        var item = Nav.FooterMenuItems.OfType<NavigationViewItem>().First(entry => entry.Tag is "settings");
        if (ReferenceEquals(Nav.SelectedItem, item)) ShowSettings("Models");
        else {
            nextSettingsCategory = "Models";
            Nav.SelectedItem = item;
        }
    }

    (StackPanel Sidebar, ContentControl Page, ListView Categories)? settingsView;

    void ShowSettings(string? category = null, bool reuse = false)
    {
        if (category == "Archived chats") { ShowArchivedChats(); return; }
        string[] names = ["Account", "Models", "Appearance", "Conversations", "Notifications", "Instructions", "Plugins", "Updates", "Diagnostics"];
        var selectedCategory = names.Contains(category) ? category! : names[0];
        if (reuse && settingsView is { } cached) {
            ShowContext(cached.Sidebar);
            cached.Categories.SelectedItem = selectedCategory;
            KronoDesign.Present(Body, cached.Page);
            RememberNavigation(new("settings", selectedCategory));
            return;
        }
        var categories = new ListView {
            // The sidebar already animates its entrance horizontally.
            ItemContainerTransitions = new Microsoft.UI.Xaml.Media.Animation.TransitionCollection(),
            ItemsSource = names,
            SelectionMode = ListViewSelectionMode.Single
        };
        AutomationProperties.SetAutomationId(categories, "SettingsCategories");
        KronoDesign.StyleSidebarSelection(categories);
        var sidebar = new StackPanel { Spacing = 4 };
        sidebar.Children.Add(Heading("Settings"));
        sidebar.Children.Add(categories);
        ShowContext(sidebar);
        var page = new ContentControl { HorizontalContentAlignment = HorizontalAlignment.Stretch, VerticalContentAlignment = VerticalAlignment.Stretch };
        var views = new Dictionary<string, FrameworkElement>();
        categories.SelectionChanged += (_, _) => {
            if (categories.SelectedItem is not string selected) return;
            if (!views.TryGetValue(selected, out var view)) {
                view = BuildSettingsCategory(selected, page);
                views.Add(selected, view);
            }
            KronoDesign.Present(page, view);
            RememberNavigation(new("settings", selected));
        };
        settingsView = (sidebar, page, categories);
        categories.SelectedItem = selectedCategory;
        KronoDesign.Present(Body, page);
    }

    FrameworkElement BuildSettingsCategory(string category, ContentControl host)
    {
        if (category == "Instructions") return BuildInstructionsSettings(host);
        var panel = category is "Plugins" or "Diagnostics" ? new StackPanel { Spacing = 16 } : FormPanel();
        panel.Children.Add(Heading(category));
        switch (category) {
            case "Account": BuildAccountSettings(panel); break;
            case "Appearance": BuildAppearanceSettings(panel); break;
            case "Conversations": BuildConversationSettings(panel); break;
            case "Notifications": AddAgentSoundSettings(panel); break;
            case "Plugins": AddPluginSettings(panel); break;
            case "Updates": AddUpdateSettings(panel); break;
            case "Models":
                BuildModelSettings(panel);
                var modelScroll = new ScrollViewer { Content = panel, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
                modelScroll.SizeChanged += (_, args) => panel.Width = Math.Min(panel.MaxWidth, args.NewSize.Width);
                return KronoDesign.ScrollPage(modelScroll);
            case "Diagnostics":
                AddDiagnosticsSettings(panel);
                var diagnostics = new ScrollViewer { Content = panel, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    HorizontalScrollMode = ScrollMode.Disabled, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
                AutomationProperties.SetAutomationId(diagnostics, "DiagnosticsPageScroll");
                return KronoDesign.ScrollPage(diagnostics);
        }
        return KronoDesign.ScrollPage(panel);
    }

    void BuildAccountSettings(StackPanel panel)
    {
        panel.Children.Add(new TextBlock { Text = workspace.Email, Opacity = .65 });
        var googleStatus = new TextBlock { Opacity = .65, TextWrapping = TextWrapping.Wrap };
        var googleLink = Button("Link Google account", async () => {
            try { if (await AuthorizeGoogle(true)) ShowSettings(); }
            catch (Exception error) { Error(error); }
        });
        if (workspace.GoogleEmail is { } google) {
            googleStatus.Text = "Google account: " + google;
            panel.Children.Add(googleStatus);
        } else panel.Children.Add(googleLink);
        panel.Children.Add(Button("Sign out on all devices", async () => { if (await Confirm("Sign out on all devices?", "You’ll need to sign in again on each device.", "Sign out everywhere")) await Leave(true); }));
        AddSyncSettings(panel);
    }

    void BuildModelSettings(StackPanel panel)
    {
        AutomationProperties.SetAutomationId(panel.Children[0], "ModelsHeading");
        var secret = new PasswordBox { HorizontalAlignment = HorizontalAlignment.Stretch, PasswordRevealMode = PasswordRevealMode.Hidden,
            Padding = new Thickness(12, 8, 46, 8) };
        var eyeIcon = new FontIcon { Glyph = "\uE890", FontFamily = new FontFamily("Segoe Fluent Icons"), FontSize = 14 };
        var eye = new ToggleButton { Content = eyeIcon, HorizontalAlignment = HorizontalAlignment.Right };
        var secretRow = new Grid { FlowDirection = FlowDirection.LeftToRight };
        secretRow.Children.Add(secret);
        secretRow.Children.Add(eye);
        var keyField = new StackPanel { Spacing = 6 };
        keyField.Children.Add(new TextBlock { Text = "API key" });
        keyField.Children.Add(secretRow);
        KronoInputMotion.Attach(secret, "KronoPasswordInput");
        AutomationProperties.SetAutomationId(secret, "ProviderKey");
        AutomationProperties.SetName(secret, "API key");
        var revealedKey = KronoInputMotion.StylePasswordReveal(secretRow, secret, eye, eyeIcon);
        var models = new StackPanel { Spacing = 4, Visibility = Visibility.Collapsed };
        AutomationProperties.SetAutomationId(models, "ModelCatalog");
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetAutomationId(status, "ModelCatalogStatus");
        string? catalogProvider = null;
        var modelRequest = 0;
        var saveKey = Button("Save key", SaveKey);
        var testConnection = new Button { Content = "Test connection" };
        testConnection.Click += async (_, _) => await TestConnection();
        var keyActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        keyActions.Children.Add(saveKey);
        keyActions.Children.Add(testConnection);
        var optionalKey = Button("Configure optional server token", () => {
            keyField.Visibility = saveKey.Visibility = Visibility.Visible;
            if (eye.IsChecked == true) revealedKey.Focus(FocusState.Programmatic);
            else secret.Focus(FocusState.Programmatic);
        });
        var refreshModels = Button("Refresh models", () => LoadProviderModels(refresh: true));
        void ShowKeyField()
        {
            var endpoint = catalogProvider is null ? "" : ModelEndpoint(catalogProvider);
            var required = catalogProvider is not null && ProviderCatalog.RequiresKey(catalogProvider, endpoint);
            keyField.Visibility = saveKey.Visibility = required ? Visibility.Visible : Visibility.Collapsed;
            keyActions.Visibility = catalogProvider is not null ? Visibility.Visible : Visibility.Collapsed;
            optionalKey.Visibility = catalogProvider is not null && !ProviderCatalog.AutomaticLocal(catalogProvider) && !required
                ? Visibility.Visible : Visibility.Collapsed;
        }
        var providerIds = ProviderCatalog.Ids.Where(id => !ProviderCatalog.Compatible(id) ||
            ModelEndpoint(id).Length > 0 || ProviderCatalog.AutomaticLocal(id) || id == provider).ToArray();
        var providerNames = providerIds.Select(ProviderCatalog.Name).ToArray();
        var catalogPicker = Choices("Provider", providerNames, "", value => {
            catalogProvider = providerIds[Array.IndexOf(providerNames, value)];
            workspace.SetSetting("native.catalogProvider", catalogProvider);
            workspace.SetSetting("native.catalogEnabled." + catalogProvider, "true");
            eye.IsChecked = false;
            secret.Password = "";
            models.Visibility = refreshModels.Visibility = Visibility.Visible;
            ShowKeyField();
            _ = LoadProviderModels();
        });
        catalogPicker.PlaceholderText = "Choose a provider";
        panel.Children.Add(catalogPicker);
        panel.Children.Add(optionalKey);
        panel.Children.Add(keyField);
        panel.Children.Add(keyActions);
        panel.Children.Add(models);
        panel.Children.Add(refreshModels);
        refreshModels.Visibility = Visibility.Collapsed;
        ShowKeyField();
        async Task TestConnection()
        {
            if (catalogProvider is not { } id || worker is not { } activeWorker) return;
            var endpoint = ModelEndpoint(id);
            var apiKey = secret.Password.Trim();
            if (apiKey.Length == 0) apiKey = workspace.Key(id);
            if (apiKey.Length == 0 && ProviderCatalog.RequiresKey(id, endpoint)) {
                App.RecordAgentDiagnostic($"test provider={id} failed reason=missing-api-key");
                ShowNotice("Enter an API key to test the connection.", success: false);
                return;
            }
            var generation = sessionGeneration;
            var requestId = Guid.NewGuid().ToString();
            testConnection.IsEnabled = false;
            try {
                var result = await activeWorker.Request(requestId, "test", new { providerId = id, endpoint, apiKey, toolsEnabled = false });
                if (generation != sessionGeneration || catalogProvider != id || !testConnection.IsLoaded) return;
                var success = result?["success"]?.GetValue<bool>() == true;
                if (success) ShowNotice(ProviderCatalog.Name(id) + " connection successful.");
                else ShowNotice(result?["diagnostic"]?["message"]?.ToString() ?? "Could not connect to " + ProviderCatalog.Name(id) + ".",
                    success: false, details: result?["diagnostic"]?["detail"]?.ToString());
            } catch (Exception error) {
                if (generation == sessionGeneration && catalogProvider == id && testConnection.IsLoaded)
                    Error(error);
            } finally { testConnection.IsEnabled = true; }
        }
        void SaveKey()
        {
            if (catalogProvider is not { } id) return;
            if (string.IsNullOrWhiteSpace(secret.Password)) {
                ShowNotice("Enter an API key before saving.", success: false);
                return;
            }
            try {
                workspace.SaveKey(id, secret.Password.Trim());
                discoveredModels.Remove(id);
                modelCatalogRequests.Remove(id);
                pendingModelCatalogs.Remove(id);
                workspace.SetSetting(ModelCatalogCacheKey(id), "");
                secret.Password = "";
                ShowNotice(ProviderCatalog.Name(id) + " API key saved.");
                _ = LoadProviderModels(refresh: true);
            } catch (Exception error) { Error(error); }
        }
        secretRow.PreviewKeyDown += (_, args) => {
            if (args.Key != Windows.System.VirtualKey.Enter || args.KeyStatus.WasKeyDown) return;
            args.Handled = true;
            SaveKey();
        };
        async Task LoadProviderModels(bool refresh = false)
        {
            if (catalogProvider is not { } id) return;
            var request = ++modelRequest;
            var generation = sessionGeneration;
            models.Children.Clear();
            models.Children.Add(status);
            if (workspace.Key(id).Length == 0 && ProviderCatalog.RequiresKey(id, ModelEndpoint(id))) {
                status.Text = "Save an API key to load models";
                return;
            }
            status.Text = "Loading models…";
            bool Current() => request == modelRequest && generation == sessionGeneration && catalogProvider == id;
            try {
                var result = await DiscoverModels(id, refresh);
                if (!Current()) return;
                var ids = ModelChoices(id, result, "", false);
                status.Text = ids.Length == 0 ? "No models available" : "Show in the chat model picker";
                var hidden = HiddenModels(id);
                foreach (var name in ids) {
                    var check = new CheckBox {
                        Content = new TextBlock { Text = name, VerticalAlignment = VerticalAlignment.Center },
                        VerticalContentAlignment = VerticalAlignment.Center, IsChecked = !hidden.Contains(name)
                    };
                    AutomationProperties.SetName(check, name);
                    void SaveVisibility()
                    {
                        if (!Current()) return;
                        if (check.IsChecked == true) hidden.Remove(name);
                        else hidden.Add(name);
                        workspace.SetSetting("native.hiddenModels." + id, JsonSerializer.Serialize(hidden));
                    }
                    check.Checked += (_, _) => SaveVisibility();
                    check.Unchecked += (_, _) => SaveVisibility();
                    models.Children.Add(check);
                }
                KronoDesign.RefreshTypography(models);
            } catch (Exception) {
                if (Current()) status.Text = "Could not load models";
            }
        }
        var preferred = ProviderCatalog.Name(workspace.Setting("native.catalogProvider") is { Length: > 0 } saved ? saved : "openai");
        catalogPicker.SelectedItem = providerNames.Contains(preferred) ? preferred : "OpenAI";
    }

    void ApplyBackgroundSymbols()
    {
        WorkspacePattern.Visibility = LoginPattern.Visibility = workspace.Setting("native.backgroundSymbols") == "false"
            ? Visibility.Collapsed : Visibility.Visible;
    }

    void BuildAppearanceSettings(StackPanel panel)
    {
        panel.Children.Add(Choices("Appearance", ["system", "dark", "light", "halloween"], workspace.Setting("native.theme") is { Length: > 0 } t ? t : "system", value => { workspace.SetSetting("native.theme", value); ApplyTheme(value, animate: true); }));
        var symbols = KronoDesign.Toggle("Show background symbols", workspace.Setting("native.backgroundSymbols") != "false");
        AutomationProperties.SetAutomationId(symbols, "BackgroundSymbols");
        symbols.Toggled += (_, _) => {
            workspace.SetSetting("native.backgroundSymbols", symbols.IsOn ? "true" : "false");
            ApplyBackgroundSymbols();
        };
        panel.Children.Add(symbols);
        KronoComboBox FontChoice(string header, string key, string[] choices) {
            var value = workspace.Setting(key) is { Length: > 0 } saved ? saved : choices[0];
            return new KronoComboBox { Header = header, ItemsSource = choices.Append(value).Distinct().ToArray(),
                SelectedItem = value };
        }
        var textFont = FontChoice("Text font", "native.textFont", ["Rubik", "Space Grotesk", "Segoe UI", "Segoe UI Variable", "Arial", "Verdana", "Georgia", "Tahoma", "Trebuchet MS"]);
        var codeFont = FontChoice("Code font", "native.codeFont", ["JetBrains Mono", "Cascadia Code", "Cascadia Mono", "Consolas", "Courier New", "Lucida Console"]);
        AutomationProperties.SetAutomationId(textFont, "TextFontFamily"); AutomationProperties.SetAutomationId(codeFont, "CodeFontFamily");
        var textSize = FontSizeField("Text size", KronoDesign.TextSize);
        var codeSize = FontSizeField("Code size", KronoDesign.CodeSize);
        AutomationProperties.SetAutomationId(textSize, "TextFontSize"); AutomationProperties.SetAutomationId(codeSize, "CodeFontSize");
        AddFontRow(textFont, textSize);
        AddFontRow(codeFont, codeSize);
        var culture = System.Globalization.CultureInfo.InvariantCulture;
        KronoTextBox FontSizeField(string title, double value) => new() {
            Header = title, Text = value.ToString(System.Globalization.CultureInfo.InvariantCulture),
            MinHeight = 32, Padding = new Thickness(12, 4, 12, 4),
            Style = (Style)Application.Current.Resources["KronoCompactTextInput"]
        };
        void AddFontRow(KronoComboBox family, KronoTextBox size)
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition());
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            size.Width = 110;
            var familyField = LabeledField(family, family.Header?.ToString());
            var sizeField = LabeledField(size, size.Header?.ToString());
            family.Header = size.Header = null;
            Grid.SetColumn(sizeField, 1);
            row.Children.Add(familyField);
            row.Children.Add(sizeField);
            panel.Children.Add(row);

            static StackPanel LabeledField(Control field, string? label)
            {
                var title = new TextBlock { Text = label };
                AutomationProperties.SetLabeledBy(field, title);
                field.Height = field.MinHeight = 32;
                field.VerticalContentAlignment = VerticalAlignment.Center;
                return new StackPanel { Spacing = 8, Children = { title, field } };
            }
        }
        panel.Children.Add(Choices("Code palette", ["classic", "mint", "halloween"], workspace.Setting("native.codePalette") is { Length: > 0 } palette ? palette : "classic", value => workspace.SetSetting("native.codePalette", value)));
        void SaveTypography() {
            workspace.SetSetting("native.textFont", textFont.SelectedItem?.ToString() ?? "Rubik");
            workspace.SetSetting("native.codeFont", codeFont.SelectedItem?.ToString() ?? "JetBrains Mono");
            SaveSize(textSize, "native.textSize", 11, 28);
            SaveSize(codeSize, "native.codeSize", 10, 26);
            KronoDesign.ApplyTypography(workspace, this);
        }
        textFont.SelectionChanged += (_, _) => SaveTypography();
        codeFont.SelectionChanged += (_, _) => SaveTypography();
        void SaveSize(KronoTextBox field, string key, double minimum, double maximum)
        {
            if (double.TryParse(field.Text, System.Globalization.NumberStyles.AllowDecimalPoint, culture, out var value) &&
                double.IsFinite(value) && value >= minimum && value <= maximum)
                workspace.SetSetting(key, value.ToString(culture));
        }
        void AttachSize(KronoTextBox field, string key, double minimum, double maximum)
        {
            void Commit()
            {
                if (double.TryParse(field.Text, System.Globalization.NumberStyles.AllowDecimalPoint, culture, out var value) &&
                    double.IsFinite(value)) workspace.SetSetting(key, Math.Clamp(value, minimum, maximum).ToString(culture));
                field.Text = workspace.Setting(key) is { Length: > 0 } saved ? saved : "14";
                SaveTypography();
            }
            field.LostFocus += (_, _) => Commit();
            field.PreviewKeyDown += (_, args) => {
                if (args.Key == Windows.System.VirtualKey.Enter) { args.Handled = true; Commit(); }
            };
        }
        AttachSize(textSize, "native.textSize", 11, 28);
        AttachSize(codeSize, "native.codeSize", 10, 26);
        var liveMarkdown = KronoDesign.Toggle("Live Markdown while editing", workspace.Setting(NativeMarkdown.LiveEditorSetting) == "true");
        AutomationProperties.SetAutomationId(liveMarkdown, "LiveMarkdownEditing");
        liveMarkdown.Toggled += (_, _) => {
            workspace.SetSetting(NativeMarkdown.LiveEditorSetting, liveMarkdown.IsOn ? "true" : "false");
            NativeMarkdown.RefreshEditors(workspace);
        };
        panel.Children.Add(liveMarkdown);
    }

    void BuildConversationSettings(StackPanel panel)
    {
        panel.Children.Add(Choices("Send message shortcut", ["Enter", "Ctrl+Enter", "None"],
            NativeMarkdown.SendShortcut(workspace), value => workspace.SetSetting(NativeMarkdown.SendShortcutSetting, value)));
        var projectOrder = Choices("Project conversation order", ["Recent activity", "Manual"],
            ManualProjectChats ? "Manual" : "Recent activity",
            choice => SetProjectChatOrder(choice == "Manual" ? "manual" : "activity"));
        panel.Children.Add(projectOrder);
        AddNewChatProjectSettings(panel);
        AddNewProjectDefaults(panel);
        AddArchivedChatSettings(panel);
    }
}
