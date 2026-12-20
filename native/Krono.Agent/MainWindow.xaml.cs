using Microsoft.UI.Xaml;
using Windows.UI.ViewManagement;

namespace Krono_Agent;

public sealed partial class MainWindow : Window
{
    public static MainWindow? Instance { get; private set; }
    readonly TrayIcon tray;
    readonly UISettings systemColors = new();
    bool confirmingClose;
    bool closeApproved;
    bool maximizeOnRestore;
    public MainWindow(bool startInTray)
    {
        Instance = this;
        InitializeComponent();

        ExtendsContentIntoTitleBar = true;
        SetTitleBar(AppTitleBar);
        AppWindow.TitleBar.PreferredHeightOption = Microsoft.UI.Windowing.TitleBarHeightOption.Standard;
        if (Content is FrameworkElement root) {
            root.ActualThemeChanged += (_, _) => { KronoDesign.ApplyControlAccents(root); UpdateCaptionColors(); };
            KronoDesign.ApplyControlAccents(root);
            UpdateCaptionColors();
        }

        var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "AppIcon.ico");
        AppWindow.SetIcon(iconPath);
        tray = new TrayIcon(WinRT.Interop.WindowNative.GetWindowHandle(this), iconPath, RestoreFromTray, ToggleTrayWindow, CheckUpdatesFromTray, ExitFromTray);
        maximizeOnRestore = startInTray && tray.IsAvailable;
        if (!maximizeOnRestore && AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter)
            presenter.Maximize();

        RootFrame.Navigate(typeof(MainPage));
        InitializeAppNavigation();
        AppWindow.Closing += (_, args) => {
            if (closeApproved || !tray.IsAvailable || Environment.GetEnvironmentVariable("KRONO_SMOKE_CLOSE_WINDOW") == "1") {
                if (RootFrame.Content is MainPage page) page.PrepareWindowClose();
                return;
            }
            args.Cancel = true;
            HideToTray();
        };
        systemColors.ColorValuesChanged += OnSystemColorsChanged;
        Activated += (_, args) => {
            if (RootFrame.Content is not MainPage page) return;
            if (args.WindowActivationState == WindowActivationState.Deactivated) page.PauseGames("Krono lost window focus");
            else page.RefreshSystemAppearance();
        };
        Closed += (_, _) => {
            systemColors.ColorValuesChanged -= OnSystemColorsChanged;
            tray.Dispose();
        };
    }
    internal void RestoreFromTray()
    {
        if (RootFrame.Content is MainPage page) page.RefreshSystemAppearance();
        if (!AppWindow.IsVisible) AppWindow.Show();
        if (RootFrame.Content is MainPage visiblePage) visiblePage.SetTrayMode(false);
        if (AppWindow.Presenter is Microsoft.UI.Windowing.OverlappedPresenter presenter) {
            if (maximizeOnRestore) presenter.Maximize();
            else if (presenter.State == Microsoft.UI.Windowing.OverlappedPresenterState.Minimized) presenter.Restore();
        }
        maximizeOnRestore = false;
        Activate();
    }

    void ToggleTrayWindow()
    {
        if (AppWindow.IsVisible && AppWindow.Presenter is not Microsoft.UI.Windowing.OverlappedPresenter
            { State: Microsoft.UI.Windowing.OverlappedPresenterState.Minimized }) HideToTray();
        else RestoreFromTray();
    }

    internal bool TryStartInTray()
    {
        if (!tray.IsAvailable) return false;
        HideToTray();
        if (RootFrame.Content is MainPage page) _ = page.StartSession();
        return true;
    }

    internal void HideToTray()
    {
        if (!tray.IsAvailable) return;
        AppWindow.Hide();
        if (RootFrame.Content is MainPage page) page.SetTrayMode(true);
    }

    Task<(string Message, bool Success)> CheckUpdatesFromTray() =>
        RootFrame.Content is MainPage page ? page.CheckUpdates() :
        Task.FromResult(("Krono Agent is still starting.", false));

    internal ElementTheme SystemAppearance
    {
        get {
            var ink = systemColors.GetColorValue(UIColorType.Foreground);
            return 5 * ink.G + 2 * ink.R + ink.B > 8 * 128 ? ElementTheme.Dark : ElementTheme.Light;
        }
    }

    void OnSystemColorsChanged(UISettings sender, object args) =>
        DispatcherQueue.TryEnqueue(() => {
            if (RootFrame.Content is MainPage page) page.RefreshSystemAppearance();
        });

    async void ExitFromTray()
    {
        if (closeApproved || confirmingClose) return;
        if (RootFrame.Content is not MainPage { HasBackgroundWork: true } page) {
            CloseApproved();
            return;
        }
        RestoreFromTray();
        confirmingClose = true;
        try {
            if (await page.Confirm("Quit Krono Agent?", "A task or update download is still running. Quitting will interrupt it.", "Quit"))
                CloseApproved();
        } catch (Exception error) { page.Error(error); }
        finally { confirmingClose = false; }
    }

    internal void CloseApproved()
    {
        if (closeApproved) return;
        closeApproved = true;
        if (RootFrame.Content is MainPage page) page.PrepareWindowClose();
        if (AppWindow.IsVisible) AppWindow.Hide();
        if (!DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, Close)) Close();
    }
    public void ShowHalloween(bool enabled)
    {
        HalloweenTrim.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        ApplyThemeIcon(enabled);
        UpdateCaptionColors();
    }

    void UpdateCaptionColors()
    {
        var light = Content is FrameworkElement root && root.ActualTheme == ElementTheme.Light;
        var foreground = HalloweenTrim.Visibility == Visibility.Visible ? Windows.UI.Color.FromArgb(255, 235, 210, 253)
            : light ? Windows.UI.Color.FromArgb(255, 16, 35, 31) : Windows.UI.Color.FromArgb(255, 241, 245, 249);
        AppWindow.TitleBar.ButtonForegroundColor = foreground;
        AppWindow.TitleBar.ButtonInactiveForegroundColor = foreground;
        AppWindow.TitleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
        AppWindow.TitleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
        var theme = light ? ElementTheme.Light : ElementTheme.Dark;
        Windows.UI.Color Tint(string role) => ((Microsoft.UI.Xaml.Media.SolidColorBrush)KronoDesign.ThemeBrush(role, theme)).Color;
        AppWindow.TitleBar.ButtonHoverForegroundColor = foreground;
        AppWindow.TitleBar.ButtonPressedForegroundColor = foreground;
        AppWindow.TitleBar.ButtonHoverBackgroundColor = Tint("ButtonBackgroundPointerOver");
        AppWindow.TitleBar.ButtonPressedBackgroundColor = Tint("ButtonBackgroundPressed");
    }
}
