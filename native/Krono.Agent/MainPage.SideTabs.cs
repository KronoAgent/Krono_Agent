using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;

namespace Krono_Agent;

public sealed partial class MainPage
{
    readonly TabView sideTabs = new();
    readonly HashSet<TabView> watchedTabs = [];
    bool syncingTabs, syncQueued;
    sealed record SideTarget(string Kind, TabViewItem? Source = null, string? Chat = null);

    void AddSideTab(string kind)
    {
        if (kind == SideConversation) {
            if (chatId is null || sideChat?.IsRunning == true) { OpenSideChat(); return; }
            OpenSideChat(target: workspace.CreateSideChat(chatId));
            return;
        }
        var another = CurrentSideWorkspace?.TabKinds.Contains(kind) == true;
        OpenWorkspace(kind);
        if (!another) return;
        if (kind == "Browser") browser?.NewSideTab();
        if (kind == "Terminal") terminal?.NewSideTab();
    }

    void WatchTabs(TabView tabs)
    {
        if (!watchedTabs.Add(tabs)) return;
        void QueueSync()
        {
            if (syncQueued || !sideOpen || pageClosing) return;
            syncQueued = true;
            DispatcherQueue.TryEnqueue(() => {
                syncQueued = false;
                if (sideOpen && !pageClosing) SyncSideTabs();
            });
        }
        tabs.TabItemsChanged += (_, _) => QueueSync();
        tabs.SelectionChanged += (_, _) => QueueSync();
    }

    void SelectSideTarget(SideTarget target)
    {
        if (target.Kind == SideConversation) { OpenSideChat(target: target.Chat); return; }
        OpenWorkspace(target.Kind);
        if (target.Kind == "Browser") browser?.RestoreWorkspaceTab(target.Source);
        if (target.Kind == "Terminal") terminal?.RestoreWorkspaceTab(target.Source);
        SyncSideTabs();
    }

    async Task CloseSideTarget(SideTarget target)
    {
        if (CurrentSideWorkspace is not { } state) return;
        var selected = Equals((sideTabs.SelectedItem as TabViewItem)?.Tag, target);
        var next = sideTabs.TabItems.OfType<TabViewItem>().Select(t => (SideTarget)t.Tag).FirstOrDefault(t => t != target);
        if (target.Chat is not null) {
            if (sideChat?.ConversationId == target.Chat && sideChat.IsRunning) return;
            state.HiddenChats.Add(target.Chat);
            if (sideChat?.ConversationId == target.Chat) CloseSideChat();
        } else if (target.Source is { } tab) {
            var source = target.Kind == "Browser" ? browser!.WorkspaceTabs : terminal!.WorkspaceTabs;
            if (target.Kind == "Browser") await browser!.CloseSideTab(tab);
            else await terminal!.CloseSideTab(tab);
            if (state != CurrentSideWorkspace || source.TabItems.Contains(tab)) return;
            if (source.TabItems.Count == 0) state.TabKinds.Remove(target.Kind);
        } else {
            state.TabKinds.Remove(target.Kind);
            state.FilesHost = null;
            state.Files = null;
            state.Review = null;
        }
        if (selected && next is not null) SelectSideTarget(next);
        else if (selected) {
            RememberSideWorkspace(WorkspaceHome, false);
            splitWorkspace = null;
            SetSideChatVisible(false, animate: true, clearContent: true);
        } else SyncSideTabs();
    }

    void SyncSideTabs()
    {
        if (syncingTabs || CurrentSideWorkspace is not { } state) return;
        syncingTabs = true;
        try {
            if (SideTabsHost.Children.Count == 0) {
                var add = new Button {
                    Style = (Style)Application.Current.Resources["KronoCompactButton"],
                    Content = new SymbolIcon(Symbol.Add), Flyout = WorkspaceMenu(),
                    Width = 34, Height = 34, Padding = new Thickness(0)
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(add, "Add side tab");
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(add, "AddSideTab");
                SideTabsHost.Children.Add(KronoDesign.CreateTabStrip(sideTabs, () => add.Flyout.ShowAt(add), add));
                sideTabs.IsAddTabButtonVisible = false;
                sideTabs.SelectionChanged += (_, _) => {
                    if (!syncingTabs && sideTabs.SelectedItem is TabViewItem { Tag: SideTarget target }) SelectSideTarget(target);
                };
                sideTabs.TabCloseRequested += async (_, args) => {
                    if (args.Tab.Tag is SideTarget target) await CloseSideTarget(target);
                };
            }
            SideTabsHost.Visibility = splitWorkspace == WorkspaceHome ? Visibility.Collapsed : Visibility.Visible;
            var active = splitWorkspace ?? SideConversation;
            if (active != WorkspaceHome) state.TabKinds.Add(active);
            var wanted = new List<SideTarget>();
            foreach (var kind in state.TabKinds) {
                if (kind == SideConversation) {
                    if (sideChat is not null) state.HiddenChats.Remove(sideChat.ConversationId);
                    foreach (var row in workspace.Query("SELECT chat_id FROM side_chats WHERE parent_chat_id=$p0 AND expires_at>$p1 ORDER BY rowid", chatId, Workspace.Now)) {
                        var id = row["chat_id"]!.ToString();
                        if (!state.HiddenChats.Contains(id)) wanted.Add(new(kind, Chat: id));
                    }
                } else if (kind == "Files") wanted.Add(new(kind));
                else if ((kind == "Browser" ? browser?.WorkspaceTabs : terminal?.WorkspaceTabs) is { } tabs) {
                    WatchTabs(tabs);
                    wanted.AddRange(tabs.TabItems.OfType<TabViewItem>().Select(tab => new SideTarget(kind, tab)));
                }
            }
            foreach (var stale in sideTabs.TabItems.OfType<TabViewItem>().Where(t => !wanted.Contains((SideTarget)t.Tag)).ToArray())
                sideTabs.TabItems.Remove(stale);
            int number = 0;
            foreach (var target in wanted) {
                var item = sideTabs.TabItems.OfType<TabViewItem>().FirstOrDefault(t => Equals(t.Tag, target));
                if (item is null) {
                    item = new TabViewItem { Tag = target, Header = target.Kind };
                    KronoDesign.StyleTabHeader(item);
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(item, "SideTab-" + target.Kind);
                    if (target.Source is { } source) {
                        var title = (source.Header as Grid)?.Children.OfType<TextBlock>().FirstOrDefault();
                        item.SetBinding(TabViewItem.HeaderProperty, new Binding { Source = (object?)title ?? source,
                            Path = new PropertyPath(title is null ? "Header" : "Text"), Mode = BindingMode.OneWay });
                    }
                    sideTabs.TabItems.Add(item);
                }
                if (target.Chat is not null) item.Header = $"Side chat {++number}";
                if (active == target.Kind && (target.Chat is null || target.Chat == sideChat?.ConversationId) &&
                    (target.Source is null || target.Source == (active == "Browser" ? browser?.SelectedWorkspaceTab : terminal?.SelectedWorkspaceTab)))
                    sideTabs.SelectedItem = item;
            }
        } finally { syncingTabs = false; }
    }
}
