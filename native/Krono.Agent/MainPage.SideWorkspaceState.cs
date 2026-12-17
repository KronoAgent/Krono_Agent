using Microsoft.UI.Xaml.Controls;

namespace Krono_Agent;

public sealed partial class MainPage
{
    const string SideConversation = "Side chat";
    sealed class SideWorkspaceState
    {
        public string Kind = WorkspaceHome;
        public bool Open;
        public HashSet<string> TabKinds = [], HiddenChats = [];
        public Dictionary<string, SideChatPanel.ViewState> Views = [];
        public TabViewItem? BrowserTab, TerminalTab;
        public Grid? FilesHost;
        public FileBrowserView? Files;
        public RunFileChange[]? Review;
        public SideChatPanel.ViewState? Conversation;
    }

    readonly Dictionary<string, SideWorkspaceState> sideWorkspaceStates = new(StringComparer.Ordinal);
    string? sideWorkspaceChat;
    SideWorkspaceState? CurrentSideWorkspace => sideWorkspaceChat is { } id ? SideWorkspaceFor(id) : null;

    SideWorkspaceState SideWorkspaceFor(string id)
    {
        if (sideWorkspaceStates.TryGetValue(id, out var state)) return state;
        var saved = workspace.Setting("native.sideWorkspace." + id);
        var stateParts = saved.Split('|', 2);
        state = new SideWorkspaceState();
        if (stateParts.Length == 2 && stateParts[1] is WorkspaceHome or "Browser" or "Terminal" or "Files" or SideConversation) {
            state.Kind = stateParts[1];
            state.Open = stateParts[0] == "open";
        }
        return sideWorkspaceStates[id] = state;
    }

    void RememberSideWorkspace(string kind, bool open)
    {
        if (sideWorkspaceChat is not { } id || CurrentSideWorkspace is not { } state ||
            (state.Kind == kind && state.Open == open)) return;
        state.Kind = kind;
        state.Open = open;
        workspace.SetSetting("native.sideWorkspace." + id, (open ? "open|" : "closed|") + kind);
    }

    void RememberSideWorkspaceView()
    {
        if (CurrentSideWorkspace is not { } state) return;
        switch (splitWorkspace) {
            case "Browser": state.BrowserTab = browser?.SelectedWorkspaceTab; break;
            case "Terminal": state.TerminalTab = terminal?.SelectedWorkspaceTab; break;
            case "Files":
                state.FilesHost = SideBody.Content as Grid;
                state.Files = fileBrowser;
                state.Review = reviewedChanges;
                break;
        }
    }

    void RestoreSideWorkspaceForChat()
    {
        if (sideWorkspaceChat != chatId) {
            RememberSideWorkspaceView();
            CloseSideChat();
            splitWorkspace = null;
            SideBody.Content = null;
            fileBrowser = null;
            reviewedChanges = null;
            SetSideChatVisible(false);
            sideWorkspaceChat = chatId;
        }
        if (CurrentSideWorkspace is not { Open: true } state || sideOpen) return;
        if (state.Kind == SideConversation) OpenSideChat(animate: false);
        else OpenWorkspace(state.Kind, animate: false);
    }
}
