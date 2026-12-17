using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Krono_Agent;

public sealed partial class MainPage
{
    const string ArchiveRetention = "native.archiveRetentionDays";
    static readonly int[] archiveDays = [0, 14, 30, 60, 90];
    readonly DispatcherTimer archiveTimer = new() { Interval = TimeSpan.FromHours(1) };
    FrameworkElement? archivedChatsPage;
    StackPanel? archivedChatGroups;

    int ArchiveRetentionIndex()
    {
        var index = int.TryParse(workspace.Setting(ArchiveRetention), out var days) ? Array.IndexOf(archiveDays, days) : -1;
        return Math.Max(0, index);
    }

    void AddArchivedChatSettings(StackPanel panel)
    {
        var open = Button("Archived chats", ShowArchivedChats);
        AutomationProperties.SetAutomationId(open, "OpenArchivedChats");
        panel.Children.Add(open);
        var retention = Choices("Automatically delete archived chats",
            ["Never", "After 2 weeks", "After 30 days", "After 60 days", "After 90 days"], "", _ => { });
        AutomationProperties.SetAutomationId(retention, "ArchiveRetention");
        retention.SelectedIndex = ArchiveRetentionIndex();
        retention.SelectionChanged += (_, _) => {
            if (retention.SelectedIndex < 0) return;
            workspace.SetSetting(ArchiveRetention, archiveDays[retention.SelectedIndex].ToString(System.Globalization.CultureInfo.InvariantCulture));
            PurgeArchivedChats();
        };
        panel.Children.Add(retention);
    }

    void PurgeArchivedChats()
    {
        if (workspace.AccountId.Length == 0) return;
        var days = archiveDays[ArchiveRetentionIndex()];
        if (days == 0) return;
        var now = Workspace.Now;
        if (workspace.Execute("""
            UPDATE chats SET deleted_at=$p0,updated_at=$p0
            WHERE account_id=$p1 AND archived=1 AND deleted_at IS NULL AND COALESCE(archived_at,updated_at)<=$p2
              AND ($p3 IS NULL OR id<>$p3)
              AND NOT EXISTS (SELECT 1 FROM side_chats WHERE chat_id=chats.id)
            """, now, workspace.AccountId, now - (long)TimeSpan.FromDays(days).TotalMilliseconds,
            HasRunningWork ? activityChatId ?? chatId : null) == 0) return;
        if (chatId is not null && workspace.Query("SELECT 1 FROM chats WHERE id=$p0 AND deleted_at IS NULL", chatId).Count == 0)
            chatId = null;
        if (ReferenceEquals(Body.Content, chatView)) { ReloadChats(); LoadChat(); }
        RefreshArchivedChats();
    }

    void ShowArchivedChats()
    {
        PurgeArchivedChats();
        var panel = new StackPanel { Spacing = 14 };
        panel.Children.Add(Button("Back to Conversations", () => ShowSettings("Conversations")));
        var heading = Heading("Archived chats");
        AutomationProperties.SetAutomationId(heading, "ArchivedChatsHeading");
        panel.Children.Add(heading);
        archivedChatGroups = new StackPanel { Spacing = 14 };
        panel.Children.Add(archivedChatGroups);
        if (settingsView is null || !ReferenceEquals(Body.Content, settingsView.Value.Page))
            ShowSettings("Conversations", reuse: true);
        var settings = settingsView!.Value;
        settings.Categories.SelectedItem = null;
        archivedChatsPage = KronoDesign.ScrollPage(panel);
        KronoDesign.Present(settings.Page, archivedChatsPage);
        RefreshArchivedChats();
        RememberNavigation(new("settings", "Archived chats"));
    }

    void PreviewArchive(string id, string name)
    {
        if (settingsView is not { } settings) return;
        var transcript = new StackPanel { Spacing = 22 };
        foreach (var row in workspace.Query("""
            SELECT m.* FROM messages m JOIN chats c ON c.id=m.chat_id
            WHERE c.id=$p0 AND c.account_id=$p1 AND c.archived=1 AND c.deleted_at IS NULL
              AND m.deleted_at IS NULL ORDER BY m.created_at,m.rowid
            """, id, workspace.AccountId))
            AddBubble(row["role"]!.ToString(), row["content"]?.ToString() ?? "", row["id"]!.ToString(),
                row["created_at"]!.GetValue<long>(), row["model"]?.ToString(), row["attachment_display"]?.ToString(), transcript);
        var page = new Grid { RowSpacing = 16 };
        page.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        page.RowDefinitions.Add(new RowDefinition());
        var header = new StackPanel { Spacing = 8 };
        header.Children.Add(Button("Back to archived chats", ShowArchivedChats));
        header.Children.Add(new TextBlock { Text = name, FontSize = 24, TextWrapping = TextWrapping.Wrap });
        header.Children.Add(new TextBlock { Text = "Archived conversation · Read-only preview", Opacity = .75 });
        page.Children.Add(header);
        var scroll = KronoDesign.ScrollPage(transcript);
        Grid.SetRow(scroll, 1);
        page.Children.Add(scroll);
        KronoDesign.Present(settings.Page, page);
    }

    void RefreshArchivedChats()
    {
        if (!ReferenceEquals(settingsView?.Page.Content, archivedChatsPage) || archivedChatGroups is not { } list) return;
        var chats = workspace.Query("""
            SELECT c.id,c.name,p.id AS project_id,p.name AS project_name FROM chats c
            LEFT JOIN projects p ON p.id=c.project_id AND p.deleted_at IS NULL
            WHERE c.account_id=$p0 AND c.archived=1 AND c.deleted_at IS NULL
              AND NOT EXISTS(SELECT 1 FROM side_chats WHERE chat_id=c.id)
            ORDER BY p.name COLLATE NOCASE, p.id, COALESCE(c.archived_at,c.updated_at) DESC,c.id
            """, workspace.AccountId);
        list.Children.Clear();
        foreach (var group in chats.GroupBy(row => row["project_id"]?.ToString())) {
            var title = group.First()["project_name"]?.ToString() ?? "No project";
            var section = new StackPanel { Spacing = 8 };
            section.Children.Add(new TextBlock { Text = title, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap });
            foreach (var row in group) {
                var id = row["id"]!.ToString();
                var name = row["name"]?.ToString() is { Length: > 0 } value ? value : "Conversation";
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                actions.Children.Add(Button("Preview", () => PreviewArchive(id, name)));
                actions.Children.Add(Button("Restore", async () => {
                    await ToggleChatArchive(new(RailKind.Chat, name, id, Archived: true));
                    RefreshArchivedChats();
                }));
                var delete = Button("Delete chat", async () => { await DeleteChat(id); RefreshArchivedChats(); });
                KronoDesign.MarkDestructive(delete);
                actions.Children.Add(delete);
                var chat = new StackPanel { Spacing = 4, Margin = new Thickness(0, 0, 0, 6) };
                AutomationProperties.SetAutomationId(chat, "ArchivedChat-" + id);
                AutomationProperties.SetAccessibilityView(chat, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Content);
                AutomationProperties.SetName(chat, name);
                chat.Children.Add(new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true });
                chat.Children.Add(actions);
                section.Children.Add(chat);
            }
            list.Children.Add(section);
        }
        if (chats.Count == 0) list.Children.Add(new TextBlock { Text = "No archived chats." });
    }
}
