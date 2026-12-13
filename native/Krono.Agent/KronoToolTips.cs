using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Automation;

namespace Krono_Agent;

public static class KronoToolTips
{
    const int SwitchGraceMilliseconds = 500;
    static readonly ConditionalWeakTable<XamlRoot, HoverState> States = new();
    static readonly ConditionalWeakTable<FrameworkElement, HintRegistration> Hints = new();

    sealed class HoverState
    {
        internal FrameworkElement? Owner;
        internal long SwitchUntil;
    }

    public static readonly DependencyProperty LabelProperty = DependencyProperty.RegisterAttached(
        "Label", typeof(string), typeof(KronoToolTips), new PropertyMetadata(null, (target, args) => {
            if (target is FrameworkElement owner) Set(owner, args.NewValue);
        }));

    public static string? GetLabel(DependencyObject target) => (string?)target.GetValue(LabelProperty);
    public static void SetLabel(DependencyObject target, string? label) => target.SetValue(LabelProperty, label);

    internal static bool CanSwitchTo(FrameworkElement owner) =>
        owner.XamlRoot is { } root && States.TryGetValue(root, out var state) &&
        (state.Owner is { } previous ? previous != owner : Environment.TickCount64 < state.SwitchUntil);

    internal static void Opened(FrameworkElement owner)
    {
        if (owner.XamlRoot is { } root) States.GetValue(root, _ => new HoverState()).Owner = owner;
    }

    internal static void Closed(FrameworkElement owner, XamlRoot? openedRoot = null)
    {
        if ((openedRoot ?? owner.XamlRoot) is { } root && States.TryGetValue(root, out var state) && state.Owner == owner) {
            state.Owner = null;
            state.SwitchUntil = Environment.TickCount64 + SwitchGraceMilliseconds;
        }
    }

    internal static string? Get(FrameworkElement owner) =>
        Hints.TryGetValue(owner, out var registration) ? registration.Label : null;

    internal static void Set(FrameworkElement owner, object? content) =>
        Hints.GetValue(owner, static element => new HintRegistration(element)).Set(content?.ToString());

    internal static void TrackNavigationItems(NavigationView nav)
    {
        var items = nav.MenuItems.Concat(nav.FooterMenuItems).OfType<NavigationViewItem>().ToArray();
        var registrations = items.Select(item => {
            ToolTipService.SetToolTip(item, new ToolTip { IsEnabled = false });
            var registration = Hints.GetValue(item, static element => new HintRegistration(element));
            registration.PlaceBeside = true;
            if (item.Content is string label) registration.Set(label);
            return registration;
        }).ToArray();
        TrackScreenHover(nav, registrations);
    }

    internal static void TrackToolbar(Panel toolbar) =>
        TrackScreenHover(toolbar, toolbar.Children.OfType<Button>()
            .Select(button => Hints.GetValue(button, static element => new HintRegistration(element))).ToArray());

    static void TrackScreenHover(FrameworkElement host, HintRegistration[] registrations)
    {
        foreach (var hint in registrations) hint.TrackScreenPointer = true;
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(40) };
        HintRegistration? current = null;
        timer.Tick += (_, _) => {
            HintRegistration? next = null;
            if (host.Visibility == Visibility.Visible && MainWindow.Instance is { } window &&
                GetForegroundWindow() == WinRT.Interop.WindowNative.GetWindowHandle(window) && GetCursorPos(out var cursor)) {
                foreach (var hint in registrations) {
                    if (!hint.Contains(cursor)) continue;
                    next = hint;
                    break;
                }
            }
            if (ReferenceEquals(next, current)) return;
            current?.EndHover();
            current = next;
            current?.BeginHover();
        };
        host.Loaded += (_, _) => timer.Start();
        host.Unloaded += (_, _) => { timer.Stop(); current?.EndHover(); current = null; };
        if (host.IsLoaded) timer.Start();
    }

    // Own the mouse delay and the popup together so native tooltip timers cannot
    // cancel an immediate handoff between two Krono controls.
    [StructLayout(LayoutKind.Sequential)]
    struct ScreenPoint { public int X, Y; }

    [DllImport("user32.dll")]
    static extern bool GetCursorPos(out ScreenPoint point);

    [DllImport("user32.dll")]
    static extern nint GetForegroundWindow();

    [DllImport("user32.dll")]
    static extern bool ScreenToClient(nint hwnd, ref ScreenPoint point);

    internal static bool IsPointerOver(FrameworkElement owner) =>
        GetCursorPos(out var cursor) && ContainsScreenPoint(owner, cursor.X, cursor.Y);

    internal static bool ContainsScreenPoint(FrameworkElement owner, int x, int y)
    {
        if (!owner.IsLoaded || owner.Visibility != Visibility.Visible ||
            owner.XamlRoot is not { Content: UIElement rootElement } root || MainWindow.Instance is not { } window) return false;
        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(window);
        var cursor = new ScreenPoint { X = x, Y = y };
        if (GetForegroundWindow() != hwnd || !ScreenToClient(hwnd, ref cursor)) return false;
        var scale = root.RasterizationScale;
        var bounds = owner.TransformToVisual(rootElement).TransformBounds(
            new Windows.Foundation.Rect(0, 0, owner.ActualWidth, owner.ActualHeight));
        return bounds.Contains(new Windows.Foundation.Point(cursor.X / scale, cursor.Y / scale));
    }

    sealed class HintRegistration
    {
        readonly FrameworkElement owner;
        readonly DispatcherTimer delay = new() { Interval = TimeSpan.FromMilliseconds(400) };
        readonly DispatcherTimer hoverMonitor = new() { Interval = TimeSpan.FromMilliseconds(60) };
        Popup? popup;
        TextBlock? text;
        XamlRoot? openRoot;
        bool hovering;

        internal string? Label { get; private set; }
        internal bool PlaceBeside { get; set; }
        internal bool TrackScreenPointer { get; set; }

        internal HintRegistration(FrameworkElement owner)
        {
            this.owner = owner;
            delay.Tick += (_, _) => {
                delay.Stop();
                Open();
            };
            hoverMonitor.Tick += (_, _) => {
                if (!PointerInsideOwner()) Reset();
            };
            var hover = new Microsoft.UI.Xaml.Input.PointerEventHandler((_, args) => {
                if (!TrackScreenPointer && args.Pointer.PointerDeviceType == PointerDeviceType.Mouse) BeginHover();
            });
            owner.AddHandler(UIElement.PointerEnteredEvent, hover, true);
            owner.AddHandler(UIElement.PointerMovedEvent, hover, true);
            owner.AddHandler(UIElement.PointerExitedEvent,
                new Microsoft.UI.Xaml.Input.PointerEventHandler((_, _) => {
                    // Showing a popup can synthesize an exit without moving the cursor.
                    if (!TrackScreenPointer && !PointerInsideOwner()) Reset();
                }), true);
            owner.PointerPressed += (_, _) => { delay.Stop(); Close(); };
            owner.PointerCanceled += (_, _) => Reset();
            owner.Unloaded += (_, _) => Reset();
            owner.ActualThemeChanged += (_, _) => {
                if (popup?.Child is Border surface) ApplyPalette(surface);
            };
            owner.GotFocus += (_, _) => {
                if (!hovering && owner is Control { FocusState: FocusState.Keyboard } && !string.IsNullOrEmpty(Label)) delay.Start();
            };
            owner.LostFocus += (_, _) => { if (!hovering) Reset(); };
        }

        bool PointerInsideOwner()
            => GetCursorPos(out var cursor) && Contains(cursor);

        internal bool Contains(ScreenPoint cursor) => ContainsScreenPoint(owner, cursor.X, cursor.Y);

        internal void BeginHover()
        {
            if (hovering || string.IsNullOrEmpty(Label)) return;
            hovering = true;
            if (CanSwitchTo(owner)) Open();
            else delay.Start();
        }

        internal void EndHover() => Reset();

        internal void Set(string? label)
        {
            if (string.IsNullOrEmpty(label)) Reset();
            Label = label;
            if (text is not null) text.Text = label ?? "";
        }

        void Open()
        {
            if (string.IsNullOrEmpty(Label) || popup is not null || owner.XamlRoot is not { Content: UIElement rootElement } root ||
                !owner.IsLoaded || owner.Visibility != Visibility.Visible) return;
            var origin = owner.TransformToVisual(rootElement).TransformPoint(new(0, 0));
            text = new TextBlock { Text = Label, FontFamily = KronoDesign.TextFont,
                FontSize = 12, TextWrapping = TextWrapping.Wrap };
            AutomationProperties.SetAutomationId(text, "KronoHoverHint");
            var surface = new Border {
                Child = text, MaxWidth = Math.Max(1, Math.Min(420, root.Size.Width)),
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                Padding = new Thickness(9, 5, 9, 5), IsHitTestVisible = false
            };
            ApplyPalette(surface);
            surface.Measure(root.Size);
            var preferredLeft = PlaceBeside ? origin.X + owner.ActualWidth + 4 : origin.X;
            var preferredTop = PlaceBeside ? origin.Y + (owner.ActualHeight - surface.DesiredSize.Height) / 2 :
                origin.Y + owner.ActualHeight + 4;
            popup = new Popup {
                XamlRoot = root, Child = surface, IsHitTestVisible = false,
                HorizontalOffset = Math.Clamp(preferredLeft, 0, Math.Max(0, root.Size.Width - surface.DesiredSize.Width)),
                VerticalOffset = PlaceBeside ? Math.Clamp(preferredTop, 0, Math.Max(0, root.Size.Height - surface.DesiredSize.Height)) :
                    preferredTop + surface.DesiredSize.Height <= root.Size.Height ? preferredTop :
                    Math.Max(0, origin.Y - surface.DesiredSize.Height - 4)
            };
            popup.IsOpen = true;
            openRoot = root;
            if (hovering) {
                Opened(owner);
                if (!TrackScreenPointer) hoverMonitor.Start();
            }
        }

        void ApplyPalette(Border surface)
        {
            var theme = owner.ActualTheme;
            surface.Background = KronoDesign.ThemeBrush("KronoSurface", theme);
            surface.BorderBrush = KronoDesign.ThemeBrush("KronoBorder", theme);
            if (surface.Child is TextBlock label) label.Foreground = KronoDesign.ThemeBrush("KronoHintText", theme);
        }

        void Close()
        {
            if (popup is null) return;
            hoverMonitor.Stop();
            popup.IsOpen = false;
            popup.Child = null;
            popup = null;
            text = null;
            Closed(owner, openRoot);
            openRoot = null;
        }

        void Reset()
        {
            hovering = false;
            delay.Stop();
            Close();
        }
    }
}
