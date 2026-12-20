using System.Runtime.InteropServices;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Input;
using Windows.System;

namespace Krono_Agent;

public sealed partial class MainWindow
{
    const uint AppCommandMessage = 0x0319;
    const nuint NavigationSubclass = 2;
    NavigationWindowProc? navigationWindowProc;

    void InitializeAppNavigation()
    {
        KronoInputMotion.AttachFlatHover(AppBack, hoverWhenDisabled: true);
        KronoInputMotion.AttachFlatHover(AppForward, hoverWhenDisabled: true);
        InitializeNavigationHitRegion();
        InitializeNavigationHints();
        AppBack.Click += (_, _) => NavigateHistory(-1);
        AppForward.Click += (_, _) => NavigateHistory(1);
        if (Content is UIElement root) {
            AddShortcut(root, VirtualKey.Left, -1);
            AddShortcut(root, VirtualKey.Right, 1);
            int captured = 0;
            root.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, args) => {
                var update = args.GetCurrentPoint(root).Properties.PointerUpdateKind;
                var button = update == PointerUpdateKind.XButton1Pressed && AppBack.IsEnabled ? 1
                    : update == PointerUpdateKind.XButton2Pressed && AppForward.IsEnabled ? 2 : 0;
                if (button == 0) return;
                captured |= button;
                args.Handled = true;
            }), true);
            root.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, args) => {
                var update = args.GetCurrentPoint(root).Properties.PointerUpdateKind;
                var button = update == PointerUpdateKind.XButton1Released ? 1
                    : update == PointerUpdateKind.XButton2Released ? 2 : 0;
                if ((captured & button) == 0) return;
                captured &= ~button;
                args.Handled = QueueNavigation(button == 1 ? -1 : 1);
            }), true);
            Activated += (_, args) => {
                if (args.WindowActivationState == WindowActivationState.Deactivated) captured = 0;
            };
        }
        var window = WinRT.Interop.WindowNative.GetWindowHandle(this);
        navigationWindowProc = HandleNavigationCommand;
        if (SetWindowSubclass(window, navigationWindowProc, NavigationSubclass, 0))
            Closed += (_, _) => RemoveWindowSubclass(window, navigationWindowProc, NavigationSubclass);
    }

    void InitializeNavigationHitRegion()
    {
        var source = InputNonClientPointerSource.GetForWindowId(AppWindow.Id);
        Windows.Graphics.RectInt32? last = null;
        NavigationButtons.Loaded += (_, _) => {
            if (NavigationButtons.XamlRoot is { } root) root.Changed += (_, _) => UpdateRegion();
            UpdateRegion();
        };
        NavigationButtons.SizeChanged += (_, _) => UpdateRegion();
        AppTitleBar.SizeChanged += (_, _) => UpdateRegion();

        void UpdateRegion()
        {
            if (NavigationButtons.XamlRoot is not { } root || NavigationButtons.ActualWidth <= 0) return;
            var bounds = NavigationButtons.TransformToVisual(WindowLayout).TransformBounds(
                new Windows.Foundation.Rect(0, 0, NavigationButtons.ActualWidth, NavigationButtons.ActualHeight));
            var scale = root.RasterizationScale;
            var rect = new Windows.Graphics.RectInt32((int)Math.Floor(bounds.Left * scale), (int)Math.Floor(bounds.Top * scale),
                (int)Math.Ceiling(bounds.Width * scale), (int)Math.Ceiling(bounds.Height * scale));
            if (rect.Equals(last)) return;
            source.SetRegionRects(NonClientRegionKind.Passthrough, [rect]);
            last = rect;
        }
    }

    void InitializeNavigationHints()
    {
        var window = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(75) };
        FrameworkElement? hovered = null, shownFor = null;
        long enteredAt = 0;

        timer.Tick += (_, _) => {
            if (GetForegroundWindow() != window || !GetCursorPos(out var cursor)) {
                HideHint();
                return;
            }

            // Use screen coordinates because Windows can deliver caption-area pointer
            // movement through the non-client path even beside interactive controls.
            var target = KronoToolTips.ContainsScreenPoint(AppBack, cursor.X, cursor.Y) ? AppBack :
                KronoToolTips.ContainsScreenPoint(AppForward, cursor.X, cursor.Y) ? AppForward : null;
            var now = Environment.TickCount64;
            if (target is null) { HideHint(); return; }
            KronoInputMotion.SetFlatButtonHover(AppBack, target == AppBack);
            KronoInputMotion.SetFlatButtonHover(AppForward, target == AppForward);
            if (!ReferenceEquals(hovered, target)) {
                hovered = target;
                enteredAt = KronoToolTips.CanSwitchTo(target) ? now - 400 : now;
            }
            if (now - enteredAt < 400) return;

            var label = target == AppBack ? "Go back (Alt+Left)" : "Go forward (Alt+Right)";
            if (NavigationHint.Visibility == Visibility.Visible && NavigationHintText.Text == label) return;
            var origin = target.TransformToVisual(WindowLayout).TransformPoint(new(0, target.ActualHeight));
            NavigationHint.Margin = new Thickness(origin.X, origin.Y + 4, 0, 0);
            NavigationHintText.Text = label;
            AutomationProperties.SetName(NavigationHintText, label);
            NavigationHint.Visibility = Visibility.Visible;
            shownFor = target;
            KronoToolTips.Opened(target);
        };
        Activated += (_, args) => {
            if (args.WindowActivationState == WindowActivationState.Deactivated) Stop();
            else timer.Start();
        };
        if (GetForegroundWindow() == window) timer.Start();
        Closed += (_, _) => Stop();

        void HideHint()
        {
            KronoInputMotion.SetFlatButtonHover(AppBack, false);
            KronoInputMotion.SetFlatButtonHover(AppForward, false);
            if (NavigationHint.Visibility == Visibility.Visible && shownFor is not null) KronoToolTips.Closed(shownFor);
            shownFor = hovered = null;
            NavigationHint.Visibility = Visibility.Collapsed;
        }

        void Stop()
        {
            timer.Stop();
            HideHint();
        }
    }

    void AddShortcut(UIElement root, VirtualKey key, int direction)
    {
        var accelerator = new KeyboardAccelerator { Key = key, Modifiers = VirtualKeyModifiers.Menu };
        accelerator.Invoked += (_, args) => args.Handled = NavigateHistory(direction);
        root.KeyboardAccelerators.Add(accelerator);
    }

    internal void UpdateNavigationButtons(bool back, bool forward)
    {
        AppBack.IsEnabled = back;
        AppForward.IsEnabled = forward;
    }

    bool NavigateHistory(int direction) =>
        RootFrame.Content is MainPage page && page.NavigateHistory(direction);

    bool QueueNavigation(int direction) =>
        (direction < 0 ? AppBack : AppForward).IsEnabled &&
        DispatcherQueue.TryEnqueue(() => NavigateHistory(direction));

    nint HandleNavigationCommand(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint reference)
    {
        const uint SystemCommand = 0x0112;
        const uint MinimizeCommand = 0xF020;
        if (message == SystemCommand && (wParam & 0xfff0) == MinimizeCommand) {
            ShowWindow(window, 6); // SW_MINIMIZE activates the next top-level window.
            return 0;
        }
        if (message == 0x0024 && lParam != 0) {
            var result = DefSubclassProc(window, message, wParam, lParam);
            if (Microsoft.UI.Windowing.DisplayArea.GetFromWindowId(AppWindow.Id, Microsoft.UI.Windowing.DisplayAreaFallback.Nearest) is { } display) {
                var bounds = display.OuterBounds;
                // MINMAXINFO.ptMinTrackSize is the fourth POINT.
                Marshal.WriteInt32(lParam, 24, Math.Max(Marshal.ReadInt32(lParam, 24), (int)Math.Ceiling(bounds.Width * .5)));
                Marshal.WriteInt32(lParam, 28, Math.Max(Marshal.ReadInt32(lParam, 28), (int)Math.Ceiling(bounds.Height * .5)));
            }
            return result;
        }
        var command = ((uint)lParam >> 16) & 0x0FFF;
        if (message == AppCommandMessage && command is 1 or 2) {
            var direction = command == 1 ? -1 : 1;
            if (QueueNavigation(direction)) return 1;
        }
        return DefSubclassProc(window, message, wParam, lParam);
    }

    delegate nint NavigationWindowProc(nint window, uint message, nuint wParam, nint lParam, nuint id, nuint reference);
    [DllImport("comctl32.dll")] static extern bool SetWindowSubclass(nint window, NavigationWindowProc callback, nuint id, nuint reference);
    [DllImport("comctl32.dll")] static extern bool RemoveWindowSubclass(nint window, NavigationWindowProc callback, nuint id);
    [DllImport("comctl32.dll")] static extern nint DefSubclassProc(nint window, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll")] static extern bool ShowWindow(nint window, int command);

    [StructLayout(LayoutKind.Sequential)]
    struct NativePoint { public int X, Y; }

    [DllImport("user32.dll")] static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetCursorPos(out NativePoint point);
}
