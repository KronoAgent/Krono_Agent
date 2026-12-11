using Microsoft.UI.Xaml;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Hosting;
using System.Collections.ObjectModel;
using System.Numerics;

namespace Krono_Agent;

public sealed partial class MainPage
{
    const int ProjectChatLimit = 5;
    readonly HashSet<string> collapsedChatProjects = new(StringComparer.Ordinal);
    readonly HashSet<string> expandedChatProjects = new(StringComparer.Ordinal);
    KronoTextBox? chatSearchInput;
    bool loadingChatHistory;
    readonly ObservableCollection<RailEntry> chatRailEntries = [];
    readonly Queue<RailEntry> disclosureQueue = new();
    bool processingDisclosures;
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UIElement, object> railAnimations = new();

    enum RailKind { Heading, Disclosure, More, Chat }

    sealed record RailEntry(RailKind Kind, string Name, string Id = "", bool Indented = false,
        bool Pinned = false, bool Archived = false, bool Expanded = false, bool Project = false, string ProjectName = "", bool Working = false, string? ProjectId = null)
    {
        public bool Expanded { get; set; } = Expanded;
        public Thickness Indent => new(Indented ? 16 : 0, 0, 0, 0);
        public string ActionLabel => Kind == RailKind.Disclosure
            ? (Expanded ? "Collapse " : "Expand ") + Name
            : Name + " in " + ProjectName;
        public string NewChatLabel => "New chat in " + Name;
        public Visibility ProjectActionVisibility => Project ? Visibility.Visible : Visibility.Collapsed;
        public Thickness DisclosurePadding => new(13, 0, Project ? 36 : 6, 0);
        public Visibility PinVisibility => Archived ? Visibility.Collapsed : Visibility.Visible;
        public Visibility WorkingVisibility => Working ? Visibility.Visible : Visibility.Collapsed;
        public string PinLabel => Pinned ? "Unpin chat" : "Pin chat";
        public string ArchiveLabel => Archived ? "Restore chat" : "Archive chat";
        public FrameworkElement? Icon => Project ? KronoDesign.OutlineIcon(KronoDesign.OutlineGlyph.Folder) : null;
    }

    sealed class ChatRailTemplates(ResourceDictionary resources) : DataTemplateSelector
    {
        protected override DataTemplate SelectTemplateCore(object item, DependencyObject container)
            => (DataTemplate)resources[item is RailEntry entry ? entry.Kind switch {
                RailKind.Heading => "ChatRailHeading",
                RailKind.Disclosure => "ChatRailDisclosure",
                RailKind.More => "ChatRailMore",
                _ => "ChatRailConversation"
            } : "ChatRailConversation"];
    }

    void InitializeChatRail()
    {
        AutomationProperties.SetAutomationId(chatList, "ChatList");
        KronoDesign.StyleSidebarSelection(chatList);
        chatList.ItemTemplateSelector = new ChatRailTemplates(Resources);
        chatList.ItemContainerTransitions = new Microsoft.UI.Xaml.Media.Animation.TransitionCollection();
        chatList.ItemsSource = chatRailEntries;
        chatList.SelectionChanged += (_, _) => {
            if (loadingChatHistory) return;
            if (chatList.SelectedItem is not RailEntry { Kind: RailKind.Chat } chat) {
                SelectVisibleChat();
                return;
            }
            chatId = chat.Id;
            if (!ReferenceEquals(Body.Content, chatView)) ShowChats();
            else LoadChat();
        };
        chatList.ContainerContentChanging += (_, args) => {
            if (args.InRecycleQueue || args.ItemContainer is not ListViewItem row || args.Item is not RailEntry entry)
                return;
            row.MinHeight = 34;
            row.Margin = new Thickness(0, entry.Kind is RailKind.Heading or RailKind.Disclosure ? 6 : 1, 0, 1);
            row.Padding = entry.Kind == RailKind.Disclosure ? new Thickness(0) : new Thickness(13, 0, 6, 0);
            row.HorizontalContentAlignment = HorizontalAlignment.Stretch;
            row.IsTabStop = entry.Kind == RailKind.Chat || entry.Project;
            row.IsHitTestVisible = entry.Kind != RailKind.Heading;
            AutomationProperties.SetName(row, entry.Name);
            row.ContextFlyout = entry.Kind == RailKind.Chat ? ChatActions(entry, row) : null;
        };
    }

    MenuFlyout ChatActions(RailEntry chat, FrameworkElement anchor)
    {
        var menu = KronoDesign.CreateMenu();
        menu.Opened += (_, _) => { chatMenusOpen++; chatHoverClose.Stop(); };
        menu.Closed += (_, _) => { chatMenusOpen = Math.Max(0, chatMenusOpen - 1); QueueChatHoverClose(); };
        var pin = new MenuFlyoutItem { Text = chat.PinLabel, Visibility = chat.PinVisibility, Icon = new SymbolIcon(Symbol.Pin) };
        var rename = new MenuFlyoutItem { Text = "Rename chat…", Icon = new SymbolIcon(Symbol.Edit) };
        var archive = new MenuFlyoutItem { Text = chat.ArchiveLabel, Icon = new SymbolIcon(Symbol.Folder) };
        var move = new MenuFlyoutItem { Text = "Move to project…", Icon = new SymbolIcon(Symbol.MoveToFolder) };
        var delete = new MenuFlyoutItem { Text = "Delete chat", Icon = new SymbolIcon(Symbol.Delete) };
        KronoDesign.MarkDestructive(delete);
        pin.Click += (_, _) => ToggleChatPin(chat);
        rename.Click += (_, _) => {
            menu.Hide();
            DispatcherQueue.TryEnqueue(async () => {
                try { await RenameChat(chat.Id); } catch (Exception error) { Error(error); }
            });
        };
        archive.Click += (_, _) => {
            menu.Hide();
            DispatcherQueue.TryEnqueue(async () => await ToggleChatArchive(chat));
        };
        move.Click += (_, _) => {
            menu.Hide();
            DispatcherQueue.TryEnqueue(() => {
                try { ShowChatProjectPicker(anchor, chat.Id); } catch (Exception error) { Error(error); }
            });
        };
        delete.Click += (_, _) => {
            menu.Hide();
            DispatcherQueue.TryEnqueue(async () => {
                try { await DeleteChat(chat.Id); } catch (Exception error) { Error(error); }
            });
        };
        menu.Items.Add(pin);
        menu.Items.Add(rename);
        menu.Items.Add(archive);
        menu.Items.Add(move);
        if (chat.Id == chatId) {
            var side = new MenuFlyoutItem { Text = "Open side chat", Icon = new SymbolIcon(Symbol.OpenPane) };
            side.Click += (_, _) => {
                if (chat.Id == chatId) OpenSideChat();
            };
            menu.Items.Add(side);
        }
        menu.Items.Add(delete);
        return menu;
    }

    async Task RenameChat(string id)
    {
        var generation = sessionGeneration;
        var name = workspace.Query("SELECT name FROM chats WHERE id=$p0 AND deleted_at IS NULL", id)
            .FirstOrDefault()?["name"]?.ToString();
        if (name is null) return;
        var input = new KronoTextBox { Header = "Chat name", Text = name, MaxLength = 100 };
        AutomationProperties.SetAutomationId(input, "ChatRenameInput");
        var dialog = new KronoDialog {
            XamlRoot = XamlRoot, Title = "Rename chat", Content = input,
            PrimaryButtonText = "Rename", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Primary
        };
        input.TextChanged += (_, _) => dialog.IsPrimaryButtonEnabled = !string.IsNullOrWhiteSpace(input.Text);
        dialog.Opened += (_, _) => { input.Focus(FocusState.Programmatic); input.SelectAll(); };
        if (await dialog.ShowAsync() != ContentDialogResult.Primary || generation != sessionGeneration) return;
        var updated = input.Text.Trim();
        if (updated.Length == 0) return;
        workspace.Execute("UPDATE chats SET name=$p0,updated_at=$p1 WHERE id=$p2 AND account_id=$p3 AND deleted_at IS NULL",
            updated, Workspace.Now, id, workspace.AccountId);
        workspace.SetSetting("native.manualChatTitle." + id, "true");
        if (activityChatId == id) RunActivity.Message = updated;
        ReloadChats();
    }

    async Task GenerateChatTitle(AgentWorker activeWorker, int generation, string id, string provisionalName,
        string providerId, string modelId, string endpoint, string key, string prompt, string reply)
    {
        try {
            var generated = await activeWorker.Request(Guid.NewGuid().ToString(), "chat-title", new {
                providerId, modelId, endpoint, apiKey = key, prompt = prompt[..Math.Min(800, prompt.Length)],
                reply = reply[..Math.Min(800, reply.Length)]
            });
            if (generation != sessionGeneration || generated?["title"]?.ToString() is not { Length: > 0 } title) return;
            workspace.Execute("""
                UPDATE chats SET name=$p0,updated_at=$p1
                WHERE id=$p2 AND account_id=$p3 AND deleted_at IS NULL AND name=$p4
                  AND NOT EXISTS(SELECT 1 FROM settings WHERE key='native.manualChatTitle.' || $p2)
                """, title, Workspace.Now, id, workspace.AccountId, provisionalName);
            ReloadChats();
        } catch (Exception error) when (error is InvalidOperationException or IOException or OperationCanceledException) { }
    }

    void ChatActionsClicked(object sender, RoutedEventArgs args)
    {
        if (sender is Button { DataContext: RailEntry chat } anchor)
            ChatActions(chat, anchor).ShowAt(anchor);
    }

    void LoadChatRailButton(object sender, RoutedEventArgs args)
    {
        if (sender is not Button button) return;
        if (button.Name == "RailDisclosureButton") {
            button.Template = (ControlTemplate)Application.Current.Resources["KronoFlatIconTemplate"];
            button.DataContextChanged -= UpdateRailDisclosureName;
            button.DataContextChanged += UpdateRailDisclosureName;
            if (button.DataContext is RailEntry entry) AutomationProperties.SetName(button, entry.ActionLabel);
        }
        else if (button.Width == 28) KronoInputMotion.StyleButton(button);
        else KronoInputMotion.AttachFlatHover(button);
    }

    void UpdateRailDisclosureName(FrameworkElement sender, DataContextChangedEventArgs args)
    {
        if (args.NewValue is RailEntry entry) AutomationProperties.SetName(sender, entry.ActionLabel);
    }

    void SelectVisibleChat()
    {
        loadingChatHistory = true;
        try {
            chatList.SelectedItem = chatList.Items.OfType<RailEntry>()
                .FirstOrDefault(entry => entry.Kind == RailKind.Chat && entry.Id == chatId);
        } finally { loadingChatHistory = false; }
    }

    void ChatRailDisclosureClicked(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: RailEntry entry }) return;
        AfterOrderGesture(() => QueueDisclosure(entry));
    }

    async void QueueDisclosure(RailEntry entry)
    {
        disclosureQueue.Enqueue(entry);
        if (processingDisclosures) return;
        processingDisclosures = true;
        var generation = sessionGeneration;
        try {
            while (generation == sessionGeneration && disclosureQueue.TryDequeue(out var next))
                await ToggleDisclosure(next, generation);
        } catch (Exception error) { if (generation == sessionGeneration) Error(error); }
        finally { disclosureQueue.Clear(); processingDisclosures = false; }
    }

    async Task ToggleDisclosure(RailEntry entry, int generation)
    {
        bool HasChild(RailEntry row) => (row.Indented && row.ProjectId == entry.Id) || (row.Kind == RailKind.More && row.Id == entry.Id);
        var collapsing = !collapsedChatProjects.Contains(entry.Id);
        var animate = sidebarMotionSettings.AnimationsEnabled && chatList.IsLoaded;
        var rows = new Dictionary<RailEntry, double>(ReferenceEqualityComparer.Instance);
        if (animate) {
            foreach (var row in chatRailEntries) {
                if (chatList.ContainerFromItem(row) is not FrameworkElement { IsLoaded: true } element) continue;
                rows[row] = element.TransformToVisual(chatList).TransformPoint(default).Y;
                if (collapsing && HasChild(row)) AnimateRailRow(element, 0, -5, 1, 0, 95);
            }
            if (collapsing && rows.Keys.Any(HasChild)) await Task.Delay(95);
        }
        if (generation != sessionGeneration) return;
        if (collapsing) collapsedChatProjects.Add(entry.Id);
        else collapsedChatProjects.Remove(entry.Id);
        ReloadChats();
        if (!animate || !chatList.IsLoaded) return;
        chatList.UpdateLayout();
        foreach (var row in chatRailEntries) {
            if (chatList.ContainerFromItem(row) is not FrameworkElement { IsLoaded: true } element) continue;
            if (!collapsing && HasChild(row)) AnimateRailRow(element, -9, 0, 0, 1, 145);
            else if (rows.TryGetValue(row, out var before)) {
                var offset = before - element.TransformToVisual(chatList).TransformPoint(default).Y;
                if (Math.Abs(offset) > 1) AnimateRailRow(element, (float)offset, 0, 1, 1, 145);
            }
        }
        await Task.Delay(145);
    }

    static void AnimateRailRow(FrameworkElement element, float fromY, float toY, float fromOpacity, float toOpacity, int milliseconds)
    {
        // Animate the template child so selection and container recycling keep their own state.
        if (element is not ListViewItem { ContentTemplateRoot: UIElement content }) return;
        var operation = new object();
        railAnimations.Remove(content);
        railAnimations.Add(content, operation);
        ElementCompositionPreview.SetIsTranslationEnabled(content, true);
        var visual = ElementCompositionPreview.GetElementVisual(content);
        var offset = visual.Compositor.CreateVector3KeyFrameAnimation();
        offset.Duration = TimeSpan.FromMilliseconds(milliseconds);
        offset.InsertKeyFrame(0, new Vector3(0, fromY, 0));
        offset.InsertKeyFrame(1, new Vector3(0, toY, 0));
        var fade = visual.Compositor.CreateScalarKeyFrameAnimation();
        fade.Duration = offset.Duration;
        fade.InsertKeyFrame(0, fromOpacity);
        fade.InsertKeyFrame(1, toOpacity);
        // Removed items may be recycled. Only the animation owns their temporary opacity.
        fade.StopBehavior = Microsoft.UI.Composition.AnimationStopBehavior.SetToInitialValue;
        var batch = visual.Compositor.CreateScopedBatch(Microsoft.UI.Composition.CompositionBatchTypes.Animation);
        visual.StartAnimation("Translation", offset);
        visual.StartAnimation("Opacity", fade);
        batch.Completed += (_, _) => {
            if (railAnimations.TryGetValue(content, out var current) && ReferenceEquals(current, operation)) {
                railAnimations.Remove(content);
                visual.StopAnimation("Translation");
                visual.StopAnimation("Opacity");
                visual.Properties.InsertVector3("Translation", Vector3.Zero);
                visual.Opacity = 1;
            }
            batch.Dispose();
        };
        batch.End();
    }

    void AfterOrderGesture(Action action)
    {
        var gesture = orderGesture;
        var generation = sessionGeneration;
        DispatcherQueue.TryEnqueue(() => {
            if (gesture != orderGesture || generation != sessionGeneration) return;
            try { action(); } catch (Exception error) { Error(error); }
        });
    }

    void ChatRailMoreClicked(object sender, RoutedEventArgs args)
    {
        if (sender is not Button { DataContext: RailEntry entry }) return;
        if (!expandedChatProjects.Add(entry.Id)) expandedChatProjects.Remove(entry.Id);
        ReloadChats();
    }

    void ToggleChatPin(RailEntry chat)
    {
        if (runId is not null) return;
        workspace.Execute("UPDATE chats SET pinned=1-pinned, updated_at=$p0 WHERE id=$p1 AND deleted_at IS NULL AND archived=0",
            Workspace.Now, chat.Id);
        ReloadChats();
    }

    async Task ToggleChatArchive(RailEntry chat)
    {
        var account = workspace.AccountId;
        bool Running() => (runId is not null || scheduledRun is not null) && activityChatId == chat.Id;
        if (Running()) return;
        try {
            if (!chat.Archived && !await Confirm("Archive this chat?",
                "You can restore the conversation in Settings → Conversations → Archived chats.", "Move to archive")) return;
            if (workspace.AccountId != account || Running()) return;
            workspace.Execute("UPDATE chats SET archived=$p0, updated_at=$p1 WHERE id=$p2 AND deleted_at IS NULL",
                chat.Archived ? 0 : 1, Workspace.Now, chat.Id);
            if (!chat.Archived && chatId == chat.Id) {
                chatId = null;
                draftProject = null;
                LoadChat();
            }
            ReloadChats();
        } catch (Exception error) { Error(error); }
    }

    void AddArchivedChatSettings(StackPanel panel)
    {
        var list = new StackPanel { Spacing = 8 };
        var archive = new KronoSection("Archived chats", list);
        void Refresh()
        {
            list.Children.Clear();
            foreach (var row in workspace.Query("""
                SELECT id,name FROM chats WHERE account_id=$p0 AND archived=1 AND deleted_at IS NULL
                AND NOT EXISTS(SELECT 1 FROM side_chats WHERE chat_id=chats.id) ORDER BY updated_at DESC
                """, workspace.AccountId)) {
                var id = row["id"]!.ToString();
                var name = row["name"]!.ToString();
                var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
                actions.Children.Add(Button("Open", () => OpenNormalChat(id)));
                actions.Children.Add(Button("Restore", async () => { await ToggleChatArchive(new(RailKind.Chat, name, id, Archived: true)); Refresh(); }));
                var delete = Button("Delete chat", async () => {
                    try { await DeleteChat(id); Refresh(); } catch (Exception error) { Error(error); }
                });
                KronoDesign.MarkDestructive(delete);
                actions.Children.Add(delete);
                list.Children.Add(new StackPanel { Spacing = 4, Children = {
                    new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap }, actions
                } });
            }
            if (list.Children.Count == 0) list.Children.Add(new TextBlock { Text = "No archived chats." });
        }
        archive.Expanding += (_, _) => Refresh();
        panel.Children.Add(archive);
    }

    List<JsonObject> ChatOrderRows()
    {
        var order = OrderPositions("native.chatOrder");
        var manual = ManualProjectChats;
        var rows = workspace.Query("""
            SELECT c.id, c.name, p.id AS project_id, c.pinned, c.archived, c.created_at
            FROM chats c
            LEFT JOIN projects p ON p.id = c.project_id AND p.deleted_at IS NULL
            WHERE c.account_id=$p0 AND c.deleted_at IS NULL AND NOT EXISTS (SELECT 1 FROM side_chats side WHERE side.chat_id = c.id)
            ORDER BY c.updated_at DESC, c.id
            """, workspace.AccountId);
        var sorted = rows.OrderBy(row => manual || row["project_id"] is null
            ? order.GetValueOrDefault(row["id"]!.ToString(), -1) : -1)
            .ThenByDescending(row => manual && row["project_id"] is not null && !order.ContainsKey(row["id"]!.ToString())
                ? row["created_at"]?.GetValue<long>() ?? 0 : 0).ToList();
        if (manual && sorted.Any(row => !order.ContainsKey(row["id"]!.ToString())))
            workspace.SetSetting("native.chatOrder", string.Join(" ", sorted.Select(row => row["id"]!.ToString())));
        return sorted;
    }

    void ReloadChats()
    {
        var search = chatSearchInput?.Text.Trim() ?? "";
        var searching = search.Length > 0;
        var rows = ChatOrderRows().Where(row => row["name"]!.ToString().Contains(search, StringComparison.OrdinalIgnoreCase)).ToArray();
        var entries = new List<RailEntry>();
        bool Pinned(JsonObject row) => row["pinned"]?.GetValue<long>() == 1;
        bool Archived(JsonObject row) => row["archived"]?.GetValue<long>() == 1;
        RailEntry Chat(JsonObject row, bool indent = false)
            => new(RailKind.Chat, row["name"]!.ToString(), row["id"]!.ToString(), indent, Pinned(row), Archived(row),
                Working: row["id"]?.ToString() == (scheduledRun?.Chat ?? (runId is not null ? activityChatId : null)), ProjectId: row["project_id"]?.ToString());

        var pinned = rows.Where(row => !Archived(row) && Pinned(row)).ToArray();
        if (pinned.Length > 0) {
            entries.Add(new(RailKind.Heading, "Pinned"));
            entries.AddRange(pinned.Select(row => Chat(row)));
        }
        var unpinned = rows.Where(row => !Archived(row) && !Pinned(row)).ToArray();
        var grouped = unpinned.Where(row => row["project_id"] is not null).ToLookup(row => row["project_id"]!.ToString());
        foreach (var (id, name) in OrderedProjects()) {
            var project = grouped[id];
            if (searching && !project.Any()) continue;
            var expanded = !collapsedChatProjects.Contains(id);
            entries.Add(new(RailKind.Disclosure, name, id, Expanded: expanded, Project: true));
            if (!expanded) continue;
            var showAll = searching || expandedChatProjects.Contains(id);
            entries.AddRange((showAll ? project : project.Take(ProjectChatLimit)).Select(row => Chat(row, true)));
            if (!searching && project.Count() > ProjectChatLimit)
                entries.Add(new(RailKind.More, showAll ? "Show less" : "Show more", id, ProjectName: name));
        }
        var recent = unpinned.Where(row => row["project_id"] is null).ToArray();
        if (recent.Length > 0) {
            entries.Add(new(RailKind.Heading, "Recent"));
            entries.AddRange(recent.Select(row => Chat(row)));
        }

        loadingChatHistory = true;
        try {
            // Identify a row independently of its label, position, or running status.
            static (RailKind, string, bool) Key(RailEntry entry) =>
                (entry.Kind, entry.Id.Length > 0 ? entry.Id : entry.Name, entry.Archived && entry.Kind == RailKind.Disclosure);
            var keep = entries.Select(Key).ToHashSet();
            for (var i = chatRailEntries.Count - 1; i >= 0; i--)
                if (!keep.Contains(Key(chatRailEntries[i]))) chatRailEntries.RemoveAt(i);
            for (var i = 0; i < entries.Count; i++) {
                var entry = entries[i];
                var key = Key(entry);
                var existing = i;
                while (existing < chatRailEntries.Count && Key(chatRailEntries[existing]) != key) existing++;
                if (existing == chatRailEntries.Count) chatRailEntries.Insert(i, entry);
                else {
                    if (existing != i) chatRailEntries.Move(existing, i);
                    var previous = chatRailEntries[i];
                    if (previous.Kind == RailKind.Disclosure && previous.Name == entry.Name) {
                        if (previous.Expanded == entry.Expanded) continue;
                        previous.Expanded = entry.Expanded;
                        if (chatList.ContainerFromItem(previous) is ListViewItem container &&
                            KronoInputMotion.Descendants(container).OfType<Button>().FirstOrDefault(button => button.Name == "RailDisclosureButton") is { } disclosure)
                            AutomationProperties.SetName(disclosure, previous.ActionLabel);
                    } else if (previous != entry) chatRailEntries[i] = entry;
                }
            }
        }
        finally { loadingChatHistory = false; }
        SelectVisibleChat();
    }
}
