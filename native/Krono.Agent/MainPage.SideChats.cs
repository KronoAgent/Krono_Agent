using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Input;
using System.Text.Json.Nodes;

namespace Krono_Agent;

public sealed class SideResizeHandle : Grid
{
    public SideResizeHandle() => ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
    protected override Microsoft.UI.Xaml.Automation.Peers.AutomationPeer OnCreateAutomationPeer() =>
        new Microsoft.UI.Xaml.Automation.Peers.FrameworkElementAutomationPeer(this);
}

public sealed partial class MainPage
{
    SideChatPanel? sideChat;
    bool sideOpen;
    int sideTransition;
    readonly TranslateTransform sideSlide = new();
    readonly TranslateTransform gripSlide = new();
    readonly TranslateTransform transcriptBarSlide = new();
    Storyboard? sideMotion;
    RectangleGeometry? splitClip;
    double? resizePreview;
    uint? resizePointer;
    double resizeStartX, resizeStartWidth;
    bool resizeQueued;
    double? preferredSideWidth;

    void OpenSideChat(bool animate = true, string? target = null)
    {
        try {
            if (chatId is null) throw new InvalidOperationException("Start a conversation before opening a side chat.");
            if (sideChat?.ParentChatId == chatId && (target is null || target == sideChat.ConversationId)) {
                RememberSideWorkspaceView();
                splitWorkspace = null;
                if (!ReferenceEquals(SideBody.Content, sideChat)) SideBody.Content = sideChat;
                RememberSideWorkspace(SideConversation, open: true);
                SetSideChatVisible(true, animate);
                sideChat.FocusComposer();
                return;
            }
            if (sideChat?.IsRunning == true) { ShowNotice("Wait for the side chat to finish.", success: false); return; }
            var savedView = target is null ? CurrentSideWorkspace?.Conversation : CurrentSideWorkspace?.Views.GetValueOrDefault(target);
            var existing = workspace.Query("SELECT chat_id FROM side_chats WHERE parent_chat_id=$p0 AND expires_at>$p1 ORDER BY chat_id=$p2 DESC, expires_at DESC LIMIT 1",
                chatId, Workspace.Now, target ?? savedView?.Id).FirstOrDefault()?["chat_id"]?.ToString();
            var project = workspace.Query("SELECT project_id FROM chats WHERE id=$p0", chatId).FirstOrDefault()?["project_id"]?.ToString();
            var id = existing ?? workspace.CreateSideChat(chatId);
            RememberSideWorkspaceView();
            CloseSideChat();
            splitWorkspace = null;
            sideChat = new SideChatPanel(workspace, id, () => {
                return new JsonObject { ["providerId"] = provider, ["apiKey"] = ConnectionKey(), ["modelId"] = model, ["endpoint"] = ProviderEndpoint, ["toolsEnabled"] = false, ["instructions"] = workspace.Instructions(project) };
            }, HideSideConversation, OpenNormalChat, () => { if (runId is null) { workspace.FlushSideTransfers(); ReloadChats(); LoadChat(); } },
                () => PlayAgentSound(AgentSound.Completion));
            SideBody.Content = sideChat;
            if (savedView is { } view && view.Id == id) sideChat.RestoreView(view);
            RememberSideWorkspace(SideConversation, open: true);
            SetSideChatVisible(true, animate);
        } catch (Exception error) { Error(error); }
    }
    void HideSideConversation()
    {
        if (sideChat is null || splitWorkspace is not null) return;
        RememberSideWorkspace(SideConversation, open: false);
        SetSideChatVisible(false, animate: true);
    }

    void CloseSideChat()
    {
        var closingChat = sideChat;
        if (closingChat is not null && CurrentSideWorkspace is { } state)
            state.Views[closingChat.ConversationId] = state.Conversation = closingChat.CaptureView();
        sideChat = null;
        if (splitWorkspace is null) SetSideChatVisible(false, clearContent: true);
        closingChat?.Dispose();
    }
    async void SetSideChatVisible(bool visible, bool animate = false, bool clearContent = false)
    {
        if (visible) SyncSideTabs();
        var changed = sideOpen != visible;
        sideOpen = visible;
        UpdateSplitControls();
        if (changed) UpdateToolsLauncher(chatId is not null && renderedEntries.Count > 0);
        if (!changed && visible) return;
        var transition = ++sideTransition;
        sideMotion?.Stop();
        sideMotion = null;
        SideSurface.RenderTransform = sideSlide;
        SideGrip.RenderTransform = gripSlide;
        if (visible) {
            preferredSideWidth ??= double.TryParse(workspace.Setting("native.sideWidth"), out var saved) && double.IsFinite(saved) ? saved : SplitHost.ActualWidth * .5;
            SideGrip.Visibility = SideSurface.Visibility = Visibility.Visible;
            SideGrip.IsHitTestVisible = false;
            SideSurface.IsHitTestVisible = true;
            FitSideWorkspace();
        } else {
            SideSurface.IsHitTestVisible = false;
            SideGrip.IsHitTestVisible = false;
            ClearSideResize();
        }
        SideSurface.Opacity = 1;
        sideSlide.X = 0;
        gripSlide.X = 0;
        if (changed && animate && new Windows.UI.ViewManagement.UISettings().AnimationsEnabled) {
            var distance = SideColumn.Width.Value + SideGrip.Width;
            var duration = TimeSpan.FromMilliseconds(210);
            sideMotion = new Storyboard();
            void Slide(TranslateTransform transform, double offset)
            {
                var slide = new DoubleAnimation {
                    From = visible ? offset : 0, To = visible ? 0 : offset, Duration = duration,
                    EasingFunction = new CubicEase { EasingMode = visible ? EasingMode.EaseOut : EasingMode.EaseIn }
                };
                Storyboard.SetTarget(slide, transform);
                Storyboard.SetTargetProperty(slide, nameof(TranslateTransform.X));
                sideMotion.Children.Add(slide);
            }
            Slide(sideSlide, distance);
            Slide(gripSlide, distance);
            Slide(transcriptBarSlide, distance);
            var finished = new TaskCompletionSource();
            sideMotion.Completed += (_, _) => finished.TrySetResult();
            sideMotion.Begin();
            await Task.WhenAny(finished.Task, Task.Delay(duration + TimeSpan.FromMilliseconds(70)));
            if (transition != sideTransition) return;
            sideMotion?.Stop();
            sideMotion = null;
        }
        if (transition != sideTransition) return;
        if (visible) { SideGrip.IsHitTestVisible = true; return; }
        SideSurface.Visibility = Visibility.Collapsed;
        SideGrip.Visibility = Visibility.Collapsed;
        SideColumn.Width = new GridLength(0);
        if (clearContent) SideBody.Content = null;
    }

    void UpdateSplitControls()
    {
        if (toolsLauncher?.Content is not SymbolIcon icon) return;
        icon.Symbol = sideOpen ? Symbol.ClosePane : Symbol.OpenPane;
        var label = sideOpen ? "Close side pane" : WorkspaceHome;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toolsLauncher, label);
    }

    double FitSideWidth(double width)
    {
        var available = Math.Max(0, SplitHost.ActualWidth - SideGrip.Width);
        var max = Math.Max(available * .5, available - 340);
        return Math.Clamp(width, Math.Min(260, available * .32), max);
    }

    void FitSideWorkspace(object? sender = null, SizeChangedEventArgs? args = null)
    {
        if (splitClip is null) SplitHost.Clip = splitClip = new RectangleGeometry();
        splitClip.Rect = new Windows.Foundation.Rect(0, 0, SplitHost.ActualWidth, SplitHost.ActualHeight);
        if (sideOpen && resizePreview is null)
            SideColumn.Width = new GridLength(FitSideWidth(preferredSideWidth ?? SplitHost.ActualWidth * .5));
    }
    void OpenNormalChat(string id)
    {
        if (workspace.Query("SELECT id FROM chats WHERE id=$p0 AND deleted_at IS NULL", id).Count == 0) throw new InvalidOperationException("The parent conversation is no longer available.");
        ReloadChats();
        chatId = id; ShowChats();
    }
    void ResizeSideChat(object sender, PointerRoutedEventArgs args)
    {
        if (resizePointer != args.Pointer.PointerId) return;
        resizePreview = FitSideWidth(resizeStartWidth + resizeStartX - args.GetCurrentPoint(SplitHost).Position.X);
        if (!resizeQueued) resizeQueued = DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => {
            resizeQueued = false;
            if (resizePreview is double width) SideColumn.Width = new GridLength(width);
        });
        args.Handled = true;
    }

    void StartSideResize(object sender, PointerRoutedEventArgs args)
    {
        var point = args.GetCurrentPoint(SplitHost);
        var pressed = args.Pointer.PointerDeviceType == PointerDeviceType.Mouse ? point.Properties.IsLeftButtonPressed : args.Pointer.IsInContact;
        if (!sideOpen || resizePointer.HasValue || !pressed || !SideGrip.CapturePointer(args.Pointer)) return;
        resizePointer = args.Pointer.PointerId;
        resizeStartX = point.Position.X;
        resizePreview = resizeStartWidth = SideColumn.Width.Value;
        args.Handled = true;
    }

    void FinishSideResize(object sender, PointerRoutedEventArgs args)
    {
        if (resizePointer != args.Pointer.PointerId) return;
        var width = FitSideWidth(resizeStartWidth + resizeStartX - args.GetCurrentPoint(SplitHost).Position.X);
        ClearSideResize();
        SideGrip.ReleasePointerCapture(args.Pointer);
        if (sideOpen) {
            preferredSideWidth = width;
            workspace.SetSetting("native.sideWidth", width.ToString());
        }
        FitSideWorkspace();
        args.Handled = true;
    }

    void CancelSideResize(object sender, PointerRoutedEventArgs args)
    {
        if (resizePointer != args.Pointer.PointerId) return;
        ClearSideResize();
        FitSideWorkspace();
    }

    void ClearSideResize()
    {
        resizePointer = null;
        resizePreview = null;
    }
}
