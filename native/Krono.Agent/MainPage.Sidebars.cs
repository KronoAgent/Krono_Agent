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
    bool contextOpen = true;
    bool contextVisible;
    int contextTransition;
    bool clearContextWhenHidden;
    bool chatButtonHovered, chatRailHovered, chatHoverSession;
    int chatMenusOpen;
    readonly DispatcherTimer chatHoverClose = new() { Interval = TimeSpan.FromMilliseconds(160) };
    readonly UISettings sidebarMotionSettings = new();

    void QueueChatHoverClose()
    {
        if (chatHoverSession && !chatButtonHovered && !chatRailHovered && chatMenusOpen == 0 && !chatHoverClose.IsEnabled)
            chatHoverClose.Start();
    }

    void InitializeChatHover(NavigationViewItem button)
    {
        chatHoverClose.Tick += (_, _) => {
            chatHoverClose.Stop();
            if (activeSection != "chats" || chatButtonHovered || chatRailHovered || chatMenusOpen != 0) return;
            chatHoverSession = false;
            contextOpen = false;
            RefreshContextVisibility();
        };
        bool IsChatMouse(PointerRoutedEventArgs args) => args.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse
            && activeSection == "chats" && workspace.AccountId.Length != 0;
        void EnterButton(object sender, PointerRoutedEventArgs args)
        {
            if (!IsChatMouse(args)) return;
            chatButtonHovered = true;
            chatHoverClose.Stop();
            if (!chatHoverSession || !contextOpen) {
                chatHoverSession = contextOpen = true;
                RefreshContextVisibility();
            }
        }
        button.AddHandler(UIElement.PointerEnteredEvent, new PointerEventHandler(EnterButton), true);
        button.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(EnterButton), true);
        button.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler((_, args) => {
            if (!IsChatMouse(args)) return;
            chatButtonHovered = false;
            QueueChatHoverClose();
        }), true);
        ContextViewport.AddHandler(UIElement.PointerEnteredEvent, new PointerEventHandler((_, args) => {
            if (!IsChatMouse(args)) return;
            chatRailHovered = true;
            chatHoverClose.Stop();
        }), true);
        ContextViewport.AddHandler(UIElement.PointerExitedEvent, new PointerEventHandler((_, args) => {
            if (!IsChatMouse(args)) return;
            var point = args.GetCurrentPoint(ContextViewport).Position;
            if (point.X >= 0 && point.Y >= 0 && point.X < ContextViewport.ActualWidth && point.Y < ContextViewport.ActualHeight) return;
            chatRailHovered = false;
            QueueChatHoverClose();
        }), true);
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
        var show = contextOpen && (hasContent ?? ContextBody.Content is not null);
        if (show == contextVisible) {
            if (hasContent == false && ContextRail.Visibility == Visibility.Collapsed) ContextBody.Content = null;
            return;
        }
        contextVisible = show;
        var transition = ++contextTransition;
        var wasVisible = ContextRail.Visibility == Visibility.Visible;
        ContextColumn.Width = new GridLength(show ? ContextViewport.Width : 0);
        ContextViewport.IsHitTestVisible = show;
        WorkspaceSurface.CornerRadius = show ? new CornerRadius(0) : new CornerRadius(14, 0, 0, 0);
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
        foreach (var item in Nav.MenuItems.Concat(Nav.FooterMenuItems).OfType<NavigationViewItem>()) {
            if (item.Tag is "chats") InitializeChatHover(item);
            if (item.Tag is "chats" or "settings")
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
