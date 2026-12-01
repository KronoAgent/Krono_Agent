using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Input;
using System.Text.Json.Nodes;

namespace Krono_Agent;

public sealed class SideResizeHandle : Grid
{
    public SideResizeHandle() => ProtectedCursor = InputSystemCursor.Create(InputSystemCursorShape.SizeWestEast);
}

public sealed partial class MainPage
{
    SideChatPanel? sideChat;
    bool sideOpen;
    int sideTransition;
    readonly TranslateTransform sideSlide = new();
    Storyboard? sideMotion;
    RectangleGeometry? splitClip;
    double? resizePreview;
    double? preferredSideWidth;

    void OpenSideChat()
    {
        try {
            if (chatId is null) throw new InvalidOperationException("Start a conversation before opening a side chat.");
            if (sideChat?.ParentChatId == chatId) {
                splitWorkspace = null;
                KronoDesign.Present(SideBody, sideChat);
                SetSideChatVisible(true, animate: true);
                sideChat.FocusComposer();
                return;
            }
            var existing = workspace.Query("SELECT chat_id FROM side_chats WHERE parent_chat_id=$p0 AND expires_at>$p1 ORDER BY expires_at DESC LIMIT 1", chatId, Workspace.Now).FirstOrDefault()?["chat_id"]?.ToString();
            var project = workspace.Query("SELECT project_id FROM chats WHERE id=$p0", chatId).FirstOrDefault()?["project_id"]?.ToString();
            var id = existing ?? workspace.CreateSideChat(chatId);
            CloseSideChat();
            splitWorkspace = null;
            sideChat = new SideChatPanel(workspace, id, () => {
                return new JsonObject { ["providerId"] = provider, ["apiKey"] = ConnectionKey(), ["modelId"] = model, ["endpoint"] = ProviderEndpoint, ["toolsEnabled"] = false, ["instructions"] = workspace.Instructions(project) };
            }, () => CloseSideChat(animate: true), OpenNormalChat, () => { if (runId is null) { workspace.FlushSideTransfers(); ReloadChats(); LoadChat(); } });
            KronoDesign.Present(SideBody, sideChat);
            SetSideChatVisible(true, animate: true);
        } catch (Exception error) { Error(error); }
    }
    void CloseSideChat(bool animate = false)
    {
        sideChat?.Dispose(); sideChat = null;
        if (splitWorkspace is null) {
            SetSideChatVisible(false, animate, clearContent: true);
        }
    }
    async void SetSideChatVisible(bool visible, bool animate = false, bool clearContent = false)
    {
        var changed = sideOpen != visible;
        sideOpen = visible;
        UpdateSplitControls();
        if (changed) UpdateToolsLauncher(chatId is not null && renderedEntries.Count > 0);
        if (!changed && visible) return;
        var transition = ++sideTransition;
        sideMotion?.Stop();
        sideMotion = null;
        SideSurface.RenderTransform = sideSlide;
        if (visible) {
            preferredSideWidth ??= double.TryParse(workspace.Setting("native.sideWidth"), out var saved) && double.IsFinite(saved) ? saved : 380;
            SideGrip.Visibility = SideSurface.Visibility = Visibility.Visible;
            SideSurface.IsHitTestVisible = true;
            FitSideWorkspace();
        } else {
            SideSurface.IsHitTestVisible = false;
            SideGrip.Visibility = Visibility.Collapsed;
            ClearSideResize();
        }
        SideSurface.Opacity = 1;
        sideSlide.X = 0;
        if (changed && animate && new Windows.UI.ViewManagement.UISettings().AnimationsEnabled) {
            var distance = SideColumn.Width.Value;
            var duration = TimeSpan.FromMilliseconds(210);
            var slide = new DoubleAnimation {
                From = visible ? distance : 0, To = visible ? 0 : distance, Duration = duration,
                EasingFunction = new CubicEase { EasingMode = visible ? EasingMode.EaseOut : EasingMode.EaseIn }
            };
            Storyboard.SetTarget(slide, sideSlide);
            Storyboard.SetTargetProperty(slide, nameof(TranslateTransform.X));
            sideMotion = new Storyboard();
            sideMotion.Children.Add(slide);
            var finished = new TaskCompletionSource();
            sideMotion.Completed += (_, _) => finished.TrySetResult();
            sideMotion.Begin();
            await Task.WhenAny(finished.Task, Task.Delay(duration + TimeSpan.FromMilliseconds(70)));
            if (transition != sideTransition) return;
            sideMotion?.Stop();
            sideMotion = null;
        }
        if (transition != sideTransition || visible) return;
        SideSurface.Visibility = Visibility.Collapsed;
        SideColumn.Width = new GridLength(0);
        if (clearContent) SideBody.Content = null;
    }

    void UpdateSplitControls()
    {
        if (toolsLauncher?.Content is not SymbolIcon icon) return;
        icon.Symbol = sideOpen ? Symbol.ClosePane : Symbol.OpenPane;
        var label = sideOpen ? "Close side pane" : WorkspaceHome;
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(toolsLauncher, label);
        KronoToolTips.Set(toolsLauncher, label);
    }

    double FitSideWidth(double width)
    {
        var available = Math.Max(0, SplitHost.ActualWidth - SideGrip.Width);
        var max = Math.Min(620, Math.Max(available * .45, available - 340));
        return Math.Clamp(width, Math.Min(260, available * .32), max);
    }

    void FitSideWorkspace(object? sender = null, SizeChangedEventArgs? args = null)
    {
        if (splitClip is null) SplitHost.Clip = splitClip = new RectangleGeometry();
        splitClip.Rect = new Windows.Foundation.Rect(0, 0, SplitHost.ActualWidth, SplitHost.ActualHeight);
        if (sideOpen && resizePreview is null)
            SideColumn.Width = new GridLength(FitSideWidth(preferredSideWidth ?? 380));
    }
    void OpenNormalChat(string id)
    {
        if (workspace.Query("SELECT id FROM chats WHERE id=$p0 AND deleted_at IS NULL", id).Count == 0) throw new InvalidOperationException("The parent conversation is no longer available.");
        ReloadChats();
        if (runId is not null && id != chatId) return; // Never replace a running parent's context.
        chatId = id; if (sideChat?.ParentChatId != id) CloseSideChat(); ShowChats();
    }
    void ResizeSideChat(object sender, DragDeltaEventArgs args)
    {
        if (resizePreview is not double preview) return;
        resizePreview = FitSideWidth(preview - args.HorizontalChange);
        SideResizeGuide.Translation = new((float)(SideColumn.Width.Value - resizePreview.Value), 0, 0);
    }

    void StartSideResize(object sender, DragStartedEventArgs args)
    {
        resizePreview = SideColumn.Width.Value;
        SideResizeGuide.Visibility = Visibility.Visible;
    }

    void FinishSideResize(object sender, DragCompletedEventArgs args)
    {
        var width = resizePreview;
        ClearSideResize();
        if (!args.Canceled && sideOpen && width is double finalWidth) {
            preferredSideWidth = finalWidth;
            workspace.SetSetting("native.sideWidth", finalWidth.ToString());
        }
        FitSideWorkspace();
    }

    void ClearSideResize()
    {
        resizePreview = null;
        SideResizeGuide.Visibility = Visibility.Collapsed;
        SideResizeGuide.Translation = System.Numerics.Vector3.Zero;
    }
}
