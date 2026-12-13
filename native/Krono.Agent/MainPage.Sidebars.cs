using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Composition;
using System.Numerics;
using Windows.UI.ViewManagement;

namespace Krono_Agent;

public sealed partial class MainPage
{
    FrameworkElement? chatHistory;
    string activeSection = "chats";
    bool sectionChangedThisDispatch;
    bool contextPinned = true, contextHovered;
    bool contextVisible;
    int contextTransition;
    bool clearContextWhenHidden;
    NavigationViewItem? previewButton;
    bool suppressPreviewUntilExit;
    int contextMenusOpen;
    readonly UISettings sidebarMotionSettings = new();

    static bool HasHoverSidebar(string? section) => section is "chats" or "schedule" or "projects";

    static bool IsMouse(PointerRoutedEventArgs args) => args.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse;

    void InitializeSidebarHover(NavigationViewItem button)
    {
        uint? togglePointer = null;
        button.AddHandler(PointerPressedEvent, new PointerEventHandler((_, args) => {
            if (args.GetCurrentPoint(button).Properties.IsLeftButtonPressed && CanToggle(button))
                togglePointer = args.Pointer.PointerId;
        }), true);
        button.AddHandler(PointerReleasedEvent, new PointerEventHandler((_, args) => {
            var point = args.GetCurrentPoint(button);
            var pressedHere = togglePointer == args.Pointer.PointerId;
            togglePointer = null;
            if (pressedHere && CanToggle(button) && point.Position.X >= 0 && point.Position.X < button.ActualWidth &&
                point.Position.Y >= 0 && point.Position.Y < button.ActualHeight)
                ToggleSidebar(IsMouse(args));
        }), true);
        button.PointerCanceled += (_, _) => togglePointer = null;
        button.AddHandler(KeyUpEvent, new KeyEventHandler((_, args) => {
            if (CanToggle(button) && args.Key is Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Space) {
                ToggleSidebar(false);
                args.Handled = true;
            }
        }), true);
        button.AddHandler(PointerEnteredEvent, new PointerEventHandler((_, args) => {
            if (!IsMouse(args) || contextPinned || suppressPreviewUntilExit || contextHovered ||
                activeSection != button.Tag as string || !ReferenceEquals(Nav.SelectedItem, button) ||
                workspace.AccountId.Length == 0 || clearContextWhenHidden || ContextBody.Content is null) return;
            previewButton = button;
            contextHovered = true;
            RefreshContextVisibility();
        }), true);
        button.AddHandler(PointerExitedEvent, new PointerEventHandler((_, args) => {
            if (IsMouse(args) && activeSection == button.Tag as string) suppressPreviewUntilExit = false;
        }), true);
    }

    bool CanToggle(NavigationViewItem button) => !sectionChangedThisDispatch &&
        ReferenceEquals(Nav.SelectedItem, button) && activeSection == button.Tag as string &&
        !clearContextWhenHidden && ContextBody.Content is not null;

    void ToggleSidebar(bool mouse)
    {
        contextPinned = !contextPinned;
        contextHovered = false;
        previewButton = null;
        suppressPreviewUntilExit = mouse && !contextPinned;
        RefreshContextVisibility();
    }

    void CheckSidebarHover(PointerRoutedEventArgs args)
    {
        if (!IsMouse(args) || !contextHovered || contextMenusOpen > 0 || previewButton is not { } button) return;
        var rail = args.GetCurrentPoint(ContextViewport).Position;
        if (rail.X >= 0 && rail.X < ContextViewport.Width && rail.Y >= 0 && rail.Y < ContextViewport.ActualHeight) return;
        var nav = args.GetCurrentPoint(button).Position;
        // The navigation item has a small margin before the rail. Treat that strip as part of the route between them.
        if (nav.X >= 0 && rail.X < 0 && nav.Y >= 0 && nav.Y < button.ActualHeight) return;
        CloseSidebarPreview();
    }

    void CloseSidebarPreview()
    {
        if (!contextHovered) return;
        contextHovered = false;
        previewButton = null;
        RefreshContextVisibility();
    }

    void TrackSidebarMenu(MenuFlyout menu)
    {
        menu.Opened += (_, _) => contextMenusOpen++;
        menu.Closed += (_, _) => {
            contextMenusOpen = Math.Max(0, contextMenusOpen - 1);
            if (contextMenusOpen == 0 && previewButton is { } button &&
                !KronoToolTips.IsPointerOver(ContextViewport) && !KronoToolTips.IsPointerOver(button))
                CloseSidebarPreview();
        };
    }

    void ShowContext(FrameworkElement? content)
    {
        if (content is not null && !ReferenceEquals(ContextBody.Content, content)) {
            ContextBody.Content = content;
            KronoDesign.RefreshTypography(content);
        }
        ContextScroll.VerticalScrollBarVisibility = ReferenceEquals(content, chatHistory) && content is not null
            ? ScrollBarVisibility.Disabled : ScrollBarVisibility.Auto;
        RefreshContextVisibility(content is not null);
    }

    void RefreshContextVisibility(bool? hasContent = null)
    {
        if (hasContent is not null) clearContextWhenHidden = hasContent == false;
        var hasSidebar = !clearContextWhenHidden && ContextBody.Content is not null;
        var pinned = contextPinned && hasSidebar;
        var width = new GridLength(pinned ? ContextViewport.Width : 0);
        if (ContextColumn.Width != width) ContextColumn.Width = width;
        WorkspaceSurface.CornerRadius = pinned ? new CornerRadius(0) : new CornerRadius(14, 0, 0, 0);
        var show = (contextPinned || contextHovered) && hasSidebar;
        if (show == contextVisible) {
            if (hasContent == false && ContextRail.Visibility == Visibility.Collapsed) ContextBody.Content = null;
            return;
        }
        contextVisible = show;
        AutomationProperties.SetItemStatus(ContextScroll, show ? "Open" : "Closed");
        var transition = ++contextTransition;
        var wasVisible = ContextRail.Visibility == Visibility.Visible;
        ContextViewport.IsHitTestVisible = show;
        if (show) {
            ContextRail.Visibility = Visibility.Visible;
        }

        var rail = TranslationVisual(ContextRail);
        var viewport = ElementCompositionPreview.GetElementVisual(ContextViewport);
        viewport.Clip ??= viewport.Compositor.CreateInsetClip();
        if (!sidebarMotionSettings.AnimationsEnabled || (!show && !wasVisible)) {
            Finish();
            return;
        }

        var compositor = rail.Compositor;
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        Animate(rail, show ? 0 : -ContextViewport.Width, !wasVisible ? -ContextViewport.Width : null);
        var opacity = compositor.CreateScalarKeyFrameAnimation();
        if (show && !wasVisible) opacity.InsertKeyFrame(0, 1);
        else opacity.InsertExpressionKeyFrame(0, "this.StartingValue");
        if (!show) opacity.InsertKeyFrame(.35f, .4f);
        opacity.InsertKeyFrame(1, show ? 1 : 0);
        opacity.Duration = TimeSpan.FromMilliseconds(show ? 105 : 95);
        rail.StartAnimation("Opacity", opacity);
        batch.Completed += (_, _) => { Finish(); batch.Dispose(); };
        batch.End();

        void Animate(Visual visual, double target, double? start)
        {
            var animation = compositor.CreateVector3KeyFrameAnimation();
            if (start is { } offset) animation.InsertKeyFrame(0, new((float)offset, 0, 0));
            else animation.InsertExpressionKeyFrame(0, "this.StartingValue");
            animation.InsertKeyFrame(1, new((float)target, 0, 0),
                compositor.CreateCubicBezierEasingFunction(new(.22f, .72f), new(.32f, 1)));
            animation.Duration = TimeSpan.FromMilliseconds(show ? 165 : 110);
            visual.StartAnimation("Translation", animation);
        }

        void Finish()
        {
            if (transition != contextTransition) return;
            rail.StopAnimation("Translation");
            rail.Properties.InsertVector3("Translation", Vector3.Zero);
            if (!show) {
                ContextRail.Visibility = Visibility.Collapsed;
                if (clearContextWhenHidden) ContextBody.Content = null;
            }
            rail.StopAnimation("Opacity");
            rail.Opacity = 1;
        }

        static Visual TranslationVisual(UIElement element)
        {
            ElementCompositionPreview.SetIsTranslationEnabled(element, true);
            return ElementCompositionPreview.GetElementVisual(element);
        }
    }

    void InitializeNavigationIconMotion()
    {
        KronoToolTips.TrackNavigationItems(Nav);
        AddHandler(PointerMovedEvent, new PointerEventHandler((_, args) => CheckSidebarHover(args)), true);
        AddHandler(PointerExitedEvent, new PointerEventHandler((_, args) => CheckSidebarHover(args)), true);
        foreach (var item in Nav.MenuItems.Concat(Nav.FooterMenuItems).OfType<NavigationViewItem>()) {
            if (HasHoverSidebar(item.Tag as string)) InitializeSidebarHover(item);
            if (item.Tag is "chats" or "settings" or "schedule")
                AutomationProperties.SetAutomationId(item, "Nav-" + item.Tag);
            if (item.Icon is PathIcon icon) {
                icon.Width = icon.Height = 20;
                icon.HorizontalAlignment = HorizontalAlignment.Center;
                icon.VerticalAlignment = VerticalAlignment.Center;
            }
            var pointerInside = false;
            var pressing = false;
            var pressTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            pressTimer.Tick += (_, _) => {
                pressTimer.Stop();
                AnimateIcon(item.Icon, pointerInside ? 1.13f : 1);
            };
            void UpdateScale()
            {
                if (pressing) {
                    pressTimer.Stop();
                    AnimateIcon(item.Icon, .86f);
                    pressTimer.Start();
                } else if (!pressTimer.IsEnabled) AnimateIcon(item.Icon, pointerInside ? 1.13f : 1);
            }
            void EndPress(object _, PointerRoutedEventArgs args)
            {
                pressing = false;
                UpdateScale();
            }
            item.AddHandler(UIElement.PointerEnteredEvent, new PointerEventHandler((_, _) => {
                pointerInside = true;
                UpdateScale();
            }), true);
            item.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler((_, _) => {
                pointerInside = false;
                pressing = false;
                UpdateScale();
            }), true);
            item.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, args) => {
                if (!args.GetCurrentPoint(item).Properties.IsLeftButtonPressed) return;
                pressing = true;
                UpdateScale();
            }), true);
            item.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(EndPress), true);
            item.PointerCaptureLost += EndPress;
            item.PointerCanceled += EndPress;
            item.Unloaded += (_, _) => {
                pressTimer.Stop();
                pointerInside = pressing = false;
                UpdateScale();
            };
        }

        static void AnimateIcon(IconElement? icon, float scale)
        {
            if (icon is null) return;
            var visual = ElementCompositionPreview.GetElementVisual(icon);
            if (!new UISettings().AnimationsEnabled) {
                visual.StopAnimation("Scale");
                visual.Scale = System.Numerics.Vector3.One;
                return;
            }
            visual.CenterPoint = new System.Numerics.Vector3(icon.ActualSize / 2, 0);
            var animation = visual.Compositor.CreateVector3KeyFrameAnimation();
            animation.InsertExpressionKeyFrame(0, "this.StartingValue");
            animation.InsertKeyFrame(1, new(scale, scale, 1));
            animation.Duration = TimeSpan.FromMilliseconds(120);
            visual.StartAnimation("Scale", animation);
        }
    }

}
