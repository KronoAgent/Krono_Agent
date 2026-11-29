using System.Runtime.CompilerServices;
using Microsoft.UI.Input;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace Krono_Agent;

public static class KronoToolTips
{
    const int SwitchGraceMilliseconds = 250;
    static readonly ConditionalWeakTable<XamlRoot, HoverState> States = new();
    static readonly ConditionalWeakTable<ToolTip, object> Registered = new();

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

    internal static void Set(FrameworkElement owner, object? content)
    {
        if (content is null or "") {
            if (ToolTipService.GetToolTip(owner) is ToolTip previous) previous.IsOpen = false;
            ToolTipService.SetToolTip(owner, null);
            return;
        }
        var previousHint = ToolTipService.GetToolTip(owner);
        var hint = content as ToolTip ?? previousHint as ToolTip ?? new ToolTip();
        if (content is not ToolTip) hint.Content = content;
        if (!ReferenceEquals(previousHint, hint)) ToolTipService.SetToolTip(owner, hint);
        if (!Registered.TryAdd(hint, new object())) return;

        XamlRoot? openedRoot = null;
        hint.Opened += (_, _) => {
            openedRoot = owner.XamlRoot;
            Opened(owner);
        };
        hint.Closed += (_, _) => {
            Closed(owner, openedRoot);
            openedRoot = null;
        };
        bool openedOnSwitch = false;
        owner.PointerEntered += (_, args) => {
            if (args.Pointer.PointerDeviceType != PointerDeviceType.Mouse ||
                !ReferenceEquals(ToolTipService.GetToolTip(owner), hint) ||
                !hint.IsEnabled || !CanSwitchTo(owner)) return;
            hint.XamlRoot = owner.XamlRoot;
            openedOnSwitch = true;
            hint.IsOpen = true;
        };
        owner.PointerExited += (_, _) => CloseAfterSwitch();
        owner.PointerPressed += (_, _) => CloseAfterSwitch();
        owner.Unloaded += (_, _) => CloseAfterSwitch();

        void CloseAfterSwitch()
        {
            if (!openedOnSwitch) return;
            openedOnSwitch = false;
            hint.IsOpen = false;
        }
    }
}
