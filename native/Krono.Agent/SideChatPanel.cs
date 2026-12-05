using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json.Nodes;

namespace Krono_Agent;

// Separate worker and run with the parent conversation supplied as context.
public sealed class SideChatPanel : Grid, IDisposable
{
    const double TranscriptInset = 14;
    readonly Workspace workspace;
    readonly AgentWorker worker = new();
    readonly Func<JsonObject> providerConfig;
    readonly Action close;
    readonly Action<string> openChat;
    readonly Action transferQueued;
    readonly Action responseCompleted;
    readonly StackPanel transcript = new() { Spacing = 14 };
    readonly ComboBox saved = new KronoComboBox { Header = "Side chats", DisplayMemberPath = "Name" };
    readonly TextBlock expiry = new() { FontSize = 12, Opacity = .7, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock status = new() { TextWrapping = TextWrapping.Wrap, FontSize = 12, Opacity = .8 };
    readonly KronoTextBox input = new() { PlaceholderText = "Ask in this side chat…", AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MinHeight = 70, MaxHeight = 120 };
    readonly ScrollViewer scroll;
    readonly Button send = new() { Content = "Send side message" }, stop = new() { Content = "Stop", IsEnabled = false };
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(1) };
    readonly DispatcherTimer previewClock = new() { Interval = TimeSpan.FromMilliseconds(240) };
    readonly System.Text.StringBuilder response = new();
    string chatId, parent = "";
    string? runId;
    public bool IsRunning => runId is not null;
    internal Task StopRun() => runId is { } id ? worker.Send(Guid.NewGuid().ToString(), "cancel", new { id }) : Task.CompletedTask;
    internal void SetBackgroundMode(bool hidden)
    {
        if (hidden) previewClock.Stop();
        else if (runId is not null) previewClock.Start();
    }
    StreamingMarkdown? streaming;
    bool previewDirty;
    ContentDialog? transferDialog;
    bool disposed;
    record SavedSide(string Id, string Name);
    public string ParentChatId => parent;
    internal sealed record ViewState(string Id, string Draft, double ScrollOffset);
    internal ViewState CaptureView() => new(chatId, input.Text, scroll.VerticalOffset);
    internal void RestoreView(ViewState view)
    {
        input.Text = view.Draft;
        DispatcherQueue.TryEnqueue(() => {
            if (disposed) return;
            scroll.UpdateLayout();
            scroll.ChangeView(null, view.ScrollOffset, null, true);
        });
    }
    public void FocusComposer() { if (!disposed) NativeMarkdown.Focus(input); }

    public SideChatPanel(Workspace workspace, string id, Func<JsonObject> providerConfig, Action close, Action<string> openChat, Action transferQueued, Action responseCompleted)
    {
        this.workspace = workspace; chatId = id; this.providerConfig = providerConfig; this.close = close; this.openChat = openChat; this.transferQueued = transferQueued;
        this.responseCompleted = responseCompleted;
        RowSpacing = 12; foreach (var height in new[] { GridLength.Auto, new GridLength(1, GridUnitType.Star), GridLength.Auto, GridLength.Auto }) RowDefinitions.Add(new RowDefinition { Height = height });
        var header = new StackPanel { Spacing = 10 };
        header.Children.Add(new TextBlock { Text = "Side chat", FontFamily = (Microsoft.UI.Xaml.Media.FontFamily)Application.Current.Resources["KronoDisplayFont"], FontSize = 23, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold });
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(ActionButton("Parent chat", () => openChat(parent)));
        actions.Children.Add(ActionButton("Close side chat", close)); header.Children.Add(actions); header.Children.Add(saved); header.Children.Add(expiry);
        header.Children.Add(new TextBlock { Text = "Uses parent context · Chat only", FontSize = 12, Opacity = .6, TextWrapping = TextWrapping.Wrap }); Children.Add(header);
        scroll = new ScrollViewer { Content = transcript, Padding = new Thickness(0, 0, TranscriptInset, 0),
            HorizontalContentAlignment = HorizontalAlignment.Stretch };
        var scrollPage = KronoDesign.ScrollPage(scroll, "KronoSidebar");
        Grid.SetRow(scrollPage, 1);
        Children.Add(scrollPage);
        Grid.SetRow(status, 2); Children.Add(status);
        var footer = new StackPanel { Spacing = 8 }; footer.Children.Add(NativeMarkdown.Editor(input, workspace, sendMessage: Send));
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 }; buttons.Children.Add(send); buttons.Children.Add(stop); footer.Children.Add(buttons);
        footer.Children.Add(ActionButton("Keep as independent chat", Keep)); footer.Children.Add(ActionButton("Transfer latest reply…", Transfer)); Grid.SetRow(footer, 3); Children.Add(footer);
        AutomationProperties.SetAutomationId(input, "SideComposer"); AutomationProperties.SetAutomationId(send, "SideSend"); AutomationProperties.SetAutomationId(status, "SideStatus"); AutomationProperties.SetAutomationId(expiry, "SideExpiry"); AutomationProperties.SetAutomationId(saved, "SideChatSelector");
        send.Click += async (_, _) => await Send(); stop.Click += async (_, _) => { if (runId is not null) await worker.Send(Guid.NewGuid().ToString(), "cancel", new { id = runId }); };
        worker.Event += (requestId, type, data) => {
            if (disposed || requestId != runId) return;
            if (type == "chunk" && data?["type"]?.ToString() == "text") { response.Append(data["content"]?.ToString()); previewDirty = true; }
        };
        previewClock.Tick += (_, _) => {
            if (!previewDirty || streaming is not { CanUpdate: true } preview) return;
            previewDirty = false;
            var nearEnd = scroll.ScrollableHeight - scroll.VerticalOffset < 80;
            preview.Update(response.ToString(), () => { if (nearEnd && ReferenceEquals(streaming, preview)) scroll.ChangeView(null, scroll.ScrollableHeight, null, true); });
        };
        saved.SelectionChanged += (_, _) => {
            if (runId is null && saved.SelectedItem is SavedSide side && side.Id != chatId) {
                chatId = side.Id;
                Render();
            }
        };
        Render(); RefreshList(); timer.Tick += (_, _) => UpdateExpiry(); timer.Start();
    }
    Button ActionButton(string text, Action action) { var button = new Button { Content = text }; button.Click += (_, _) => { try { action(); } catch (Exception error) { status.Text = error.Message; } }; return button; }
    Button ActionButton(string text, Func<Task> action) { var button = new Button { Content = text }; button.Click += async (_, _) => { try { await action(); } catch (Exception error) { if (!disposed) status.Text = error.Message; } }; return button; }
    bool Available() => workspace.Query("SELECT chat_id FROM side_chats WHERE chat_id=$p0 AND expires_at>$p1", chatId, Workspace.Now).Count > 0;
    void RefreshList()
    {
        var items = workspace.Query("SELECT c.id,c.name FROM chats c JOIN side_chats s ON s.chat_id=c.id WHERE s.parent_chat_id=$p0 AND s.expires_at>$p1 ORDER BY c.updated_at DESC", parent, Workspace.Now).Select(row => new SavedSide(row["id"]!.ToString(), row["name"]!.ToString())).ToArray();
        saved.ItemsSource = items; saved.SelectedItem = items.FirstOrDefault(item => item.Id == chatId);
    }
    void Render(bool animateScroll = false)
    {
        transcript.Children.Clear(); if (!Available()) { UpdateExpiry(); return; }
        parent = workspace.Query("SELECT parent_chat_id FROM side_chats WHERE chat_id=$p0", chatId).First()["parent_chat_id"]!.ToString();
        foreach (var message in workspace.Query("SELECT role,content,created_at,model FROM messages WHERE chat_id=$p0 AND deleted_at IS NULL ORDER BY created_at,rowid", chatId)) {
            var user = message["role"]?.ToString() == "user";
            var text = message["content"]?.ToString() ?? "";
            var createdAt = message["created_at"]!.GetValue<long>();
            transcript.Children.Add(new TextBlock { Text = user ? "You" : "Krono", Opacity = .6, FontSize = 12 });
            var body = NativeMarkdown.Render(text, KronoDesign.TextFont.Source, KronoDesign.TextSize, KronoDesign.CodeFont.Source,
                KronoDesign.CodeSize, workspace.Setting("native.codePalette"), scroll, TranscriptInset);
            if (!user) KronoDesign.ColorAssistantMessage(body);
            transcript.Children.Add(body);
            transcript.Children.Add(MainPage.MessageActions(text, createdAt, user ? null : message["model"]?.ToString(), user));
        }
        UpdateExpiry(); timer.Start(); DispatcherQueue.TryEnqueue(() => {
            if (!disposed) {
                scroll.UpdateLayout();
                scroll.ChangeView(null, scroll.ScrollableHeight, null, disableAnimation: !animateScroll);
            }
        });
    }
    void UpdateExpiry()
    {
        if (disposed) return;
        var entry = workspace.Query("SELECT expires_at FROM side_chats WHERE chat_id=$p0", chatId).FirstOrDefault();
        var remaining = entry is null ? TimeSpan.Zero : TimeSpan.FromMilliseconds(entry["expires_at"]!.GetValue<long>() - Workspace.Now);
        if (remaining <= TimeSpan.Zero) {
            if (runId is not null) { _ = worker.Send(Guid.NewGuid().ToString(), "cancel", new { id = runId }); runId = null; }
            workspace.PurgeExpiredSideChats(); timer.Stop(); previewClock.Stop(); ClearPreview(); response.Clear(); streaming = null;
            transcript.Children.Clear(); input.Text = ""; input.IsEnabled = send.IsEnabled = stop.IsEnabled = false; RefreshList();
            expiry.Text = "Expired · temporary messages deleted"; status.Text = "This side chat is no longer available."; return;
        }
        input.IsEnabled = true; send.IsEnabled = runId is null;
        expiry.Text = $"Expires in {(int)remaining.TotalHours}h {remaining.Minutes:00}m · 24h after the last message";
    }
    async Task Send()
    {
        if (disposed || runId is not null || string.IsNullOrWhiteSpace(input.Text) || !Available()) return;
        try {
            var request = providerConfig(); var message = input.Text; workspace.AddMessage(chatId, "user", message); NativeMarkdown.Clear(input);
            workspace.Execute("UPDATE chats SET name=$p0 WHERE id=$p1", "Side · " + message[..Math.Min(32, message.Length)], chatId);
            Render(animateScroll: true); streaming = new StreamingMarkdown(workspace.Setting("native.codePalette"), scroll, TranscriptInset);
            transcript.Children.Add(streaming); response.Clear(); previewDirty = false; previewClock.Start();
            var context = JsonNode.Parse(workspace.Query("SELECT context FROM side_chats WHERE chat_id=$p0", chatId).First()["context"]!.ToString())!;
            var project = workspace.Query("SELECT project_id FROM chats WHERE id=$p0 AND deleted_at IS NULL", parent).FirstOrDefault()?["project_id"]?.ToString();
            request["mode"] = "chat"; request["permissions"] = "ask";
            request["projectDirs"] = new JsonArray(workspace.ProjectDirectories(project).Select(path => (JsonNode?)JsonValue.Create(path)).ToArray());
            request["instructions"] = workspace.Instructions(project) + "\nThis is a temporary side conversation with its parent's context. No tools or automatic memory updates are available.";
            var entries = workspace.Query("SELECT role,content FROM messages WHERE chat_id=$p0 AND deleted_at IS NULL ORDER BY created_at,rowid", chatId).AsEnumerable();
            var parentEntries = workspace.Query("SELECT role,content FROM messages WHERE chat_id=$p0 AND deleted_at IS NULL ORDER BY created_at,rowid", parent).AsEnumerable();
            request["memories"] = new JsonArray(workspace.Query("SELECT content FROM memories WHERE deleted_at IS NULL AND (project_id IS NULL OR project_id=$p0)", project)
                .Select(row => (JsonNode?)JsonValue.Create(row["content"]!.ToString())).ToArray());
            if (parentEntries.Any()) {
                // Older side chats only recorded a transcript copy. Copied messages predate
                // the side chat's creation, while replies in the side chat follow it.
                var copied = context["copiedMessages"]?.GetValue<long>() ?? workspace.Query(
                    "SELECT COUNT(*) AS count FROM messages WHERE chat_id=$p0 AND deleted_at IS NULL AND created_at<(SELECT created_at FROM chats WHERE id=$p0)",
                    chatId).First()["count"]!.GetValue<long>();
                if (workspace.GetChatOptions(parent)?.Context == "Recent messages") parentEntries = parentEntries.TakeLast(20);
                entries = parentEntries.Concat(entries.Skip((int)copied));
            }
            request["messages"] = new JsonArray(entries.Select(row => (JsonNode?)new JsonObject { ["role"] = row["role"]!.ToString(), ["content"] = row["content"]?.ToString() ?? "" }).ToArray());
            runId = Guid.NewGuid().ToString(); saved.IsEnabled = send.IsEnabled = false; stop.IsEnabled = true; status.Text = "Working independently…";
            await worker.Request(runId, "run", request);
            if (!disposed && Available()) {
                workspace.AddMessage(chatId, "assistant", response.ToString(), request["modelId"]?.ToString());
                status.Text = "Done";
                responseCompleted();
            }
        } catch (Exception error) { if (!disposed) status.Text = error.Message; }
        finally { runId = null; previewClock.Stop(); streaming = null; if (!disposed) { saved.IsEnabled = true; stop.IsEnabled = false; if (Available()) RefreshList(); Render(animateScroll: true); } }
    }
    void Keep() { if (runId is not null || !Available()) return; workspace.KeepSideChat(chatId); openChat(chatId); close(); }
    async Task Transfer()
    {
        if (runId is not null || !Available()) return;
        var latest = workspace.Query("SELECT content FROM messages WHERE chat_id=$p0 AND role='assistant' AND deleted_at IS NULL ORDER BY created_at DESC,rowid DESC LIMIT 1", chatId).FirstOrDefault()?["content"]?.ToString();
        if (string.IsNullOrWhiteSpace(latest)) { status.Text = "There is no assistant reply to transfer."; return; }
        var preview = new KronoTextBox { Text = latest, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, MaxHeight = 320, MinWidth = 320 }; AutomationProperties.SetAutomationId(preview, "SideTransferPreview");
        var dialog = new KronoDialog { XamlRoot = XamlRoot, Title = "Append context to parent", Content = NativeMarkdown.Editor(preview, workspace), PrimaryButtonText = "Transfer", CloseButtonText = "Cancel", DefaultButton = ContentDialogButton.Close }; transferDialog = dialog;
        var accepted = await dialog.ShowAsync(); transferDialog = null;
        if (accepted != ContentDialogResult.Primary || disposed || !Available() || string.IsNullOrWhiteSpace(preview.Text)) return;
        workspace.QueueSideTransfer(parent, preview.Text); transferQueued(); status.Text = "Transfer accepted · appended when the parent's current run finishes.";
    }
    void ClearPreview() { if (transferDialog?.Content is TextBox preview) preview.Text = ""; transferDialog?.Hide(); transferDialog = null; }
    public void Dispose() { if (disposed) return; disposed = true; timer.Stop(); previewClock.Stop(); ClearPreview(); response.Clear(); input.Text = ""; transcript.Children.Clear(); worker.Dispose(); }
}
