using System.Runtime.CompilerServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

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

    internal static ToolTip? Get(FrameworkElement owner) =>
        Hints.TryGetValue(owner, out var registration) ? registration.Hint : null;

    internal static void Set(FrameworkElement owner, object? content) =>
        Hints.GetValue(owner, static element => new HintRegistration(element)).Set(content);

    // Own the mouse delay and the popup together so native tooltip timers cannot
    // cancel an immediate handoff between two Krono controls.
    sealed class HintRegistration
    {
        readonly FrameworkElement owner;
        readonly DispatcherTimer delay = new() { Interval = TimeSpan.FromMilliseconds(400) };
        XamlRoot? openRoot;
        bool hovering;

        internal ToolTip? Hint { get; private set; }

        internal HintRegistration(FrameworkElement owner)
        {
            this.owner = owner;
            delay.Tick += (_, _) => {
                delay.Stop();
                Open();
            };
            var hover = new Microsoft.UI.Xaml.Input.PointerEventHandler((_, args) => {
                if (hovering || args.Pointer.PointerDeviceType != PointerDeviceType.Mouse || Hint is not { IsEnabled: true }) return;
                hovering = true;
                if (CanSwitchTo(owner)) Open();
                else delay.Start();
            });
            owner.AddHandler(UIElement.PointerEnteredEvent, hover, true);
            owner.AddHandler(UIElement.PointerMovedEvent, hover, true);
            owner.PointerExited += (_, _) => Reset();
            owner.PointerPressed += (_, _) => { delay.Stop(); Close(); };
            owner.PointerCanceled += (_, _) => Reset();
            owner.Unloaded += (_, _) => Reset();
            owner.GotFocus += (_, _) => {
                if (!hovering && owner is Control { FocusState: FocusState.Keyboard } && Hint is { IsEnabled: true }) delay.Start();
            };
            owner.LostFocus += (_, _) => { if (!hovering) Reset(); };
        }

        internal void Set(object? content)
        {
            if (content is null or "") {
                Reset();
                Hint = null;
            } else if (content is ToolTip hint) {
                if (ReferenceEquals(Hint, hint)) return;
                Reset();
                Hint = hint;
            } else {
                Hint ??= new ToolTip();
                Hint.Content = content;
            }
        }

        void Open()
        {
            if (Hint is not { IsEnabled: true, IsOpen: false } hint || owner.XamlRoot is not { } root ||
                !owner.IsLoaded || owner.Visibility != Visibility.Visible) return;
            hint.XamlRoot = root;
            hint.PlacementTarget = owner;
            hint.IsHitTestVisible = false;
            hint.IsOpen = true;
            openRoot = root;
            Opened(owner);
        }

        void Close()
        {
            if (openRoot is null) return;
            if (Hint is { } hint) hint.IsOpen = false;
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
