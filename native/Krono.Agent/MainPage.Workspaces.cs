using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using System.Diagnostics;

namespace Krono_Agent;

public sealed record ProjectFileEntry(string Name, string Path, bool IsFile);

public sealed class FilePaneSplitter : Control
{
    public FilePaneSplitter() => ProtectedCursor = Microsoft.UI.Input.InputSystemCursor.Create(Microsoft.UI.Input.InputSystemCursorShape.SizeNorthSouth);
}

public sealed partial class MainPage
{
    sealed record RunFileChange(string Path, string Before, string After, bool Partial = false);
    sealed record RunCall(string Id, string Name, string? Target, bool? Succeeded, string? InputJson = null, string? Reasoning = null, bool Stopped = false, string? Narration = null);
    sealed record RunSummary(string[] Actions, RunFileChange[] Changes, RunCall[]? Calls = null, long? WorkSeconds = null, LineChanges? Totals = null, int ResponseStart = 0, bool WorkExpanded = false);
    readonly Dictionary<string, RunFileChange> runChanges = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, RunCall> runCalls = new();
    readonly List<string> runActivityOrder = [];
    string? thinkingEntry;
    readonly Dictionary<string, LineChanges> lineChanges = new(StringComparer.OrdinalIgnoreCase);
    readonly StackPanel conversationMap = new() { Spacing = 2, Margin = new Thickness(5) };
    sealed record ChatEntry(string Id, string Role, string Text, long CreatedAt, string? Model, string? AttachmentDisplay);
    readonly List<ChatEntry> renderedEntries = [];
    string? renderedChatId;
    (string Text, double TextSize, string Code, double CodeSize, string Palette) renderedTypography;
    readonly DispatcherTimer streamTimer = new() { Interval = TimeSpan.FromMilliseconds(240) };
    readonly System.Text.StringBuilder responseBuffer = new();
    int narrationOffset;
    string? splitWorkspace;
    Grid? browserSideHost, terminalSideHost;
    FileBrowserView? fileBrowser;
    string? fileChangesChat;
    RunFileChange[]? reviewedChanges;
    bool streamDirty;
    bool filesDirty;
    bool partialTracking;

    void ResetRenderedChat()
    {
        renderedChatId = null;
        renderedEntries.Clear();
        messages.Children.Clear();
        conversationMap.Children.Clear();
    }

    void RenderChatTranscript(string id)
    {
        var typography = (KronoDesign.TextFont.Source, KronoDesign.TextSize, KronoDesign.CodeFont.Source,
            KronoDesign.CodeSize, workspace.Setting("native.codePalette"));
        if (renderedChatId != id || renderedTypography != typography) {
            ResetRenderedChat();
            renderedChatId = id;
            renderedTypography = typography;
        }
        var entries = workspace.Query("SELECT id,role,content,created_at,model,attachment_display FROM messages WHERE chat_id=$p0 AND deleted_at IS NULL ORDER BY created_at,rowid", id)
            .Select(row => new ChatEntry(row["id"]!.ToString(), row["role"]!.ToString(), row["content"]?.ToString() ?? "",
                row["created_at"]!.GetValue<long>(), row["model"]?.ToString(), row["attachment_display"]?.ToString())).ToArray();
        var matching = 0;
        var userMarks = 0;
        while (matching < entries.Length && matching < renderedEntries.Count && entries[matching] == renderedEntries[matching]) {
            if (entries[matching].Role == "user") userMarks++;
            matching++;
        }
        while (messages.Children.Count > matching) messages.Children.RemoveAt(messages.Children.Count - 1);
        while (conversationMap.Children.Count > userMarks) conversationMap.Children.RemoveAt(conversationMap.Children.Count - 1);
        renderedEntries.RemoveRange(matching, renderedEntries.Count - matching);
        foreach (var entry in entries.Skip(matching)) {
            AddBubble(entry.Role, entry.Text, entry.Id, entry.CreatedAt, entry.Model, entry.AttachmentDisplay);
            renderedEntries.Add(entry);
        }
    }

    void InitializeChatWorkspace()
    {
        streamTimer.Tick += (_, _) => FlushStream();
        workClock.Tick += (_, _) => {
            if (liveDuration is { } duration) duration.Text = WorkTime(WorkSeconds);
            if (lastWorkText is { } stamp && Stopwatch.GetElapsedTime(stamp) >= TimeSpan.FromSeconds(2)) {
                lastWorkText = null;
                liveWork?.ShowThinking(true);
            }
        };
        AutomationProperties.SetName(conversationMap, "Conversation map");
    }

    void ScrollToSentMessage(string conversation)
    {
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => {
            if (inTray || chatId != conversation || !transcript.IsLoaded || !ReferenceEquals(Body.Content, chatView)) return;
            transcript.UpdateLayout();
            transcript.ChangeView(null, transcript.ScrollableHeight, null, disableAnimation: false);
        });
    }

    void FlushStream()
    {
        if (inTray) return;
        if (filesDirty) RefreshRunFiles();
        if (!streamDirty || streaming is not { CanUpdate: true } preview) return;
        streamDirty = false;
        var scrollOffset = transcript.VerticalOffset;
        var nearEnd = transcript.ScrollableHeight - scrollOffset < 90;
        preview.Update(responseBuffer.ToString(narrationOffset, responseBuffer.Length - narrationOffset), () => {
            if (nearEnd && ReferenceEquals(streaming, preview) && transcript.VerticalOffset >= scrollOffset - 4)
                transcript.ChangeView(null, transcript.ScrollableHeight, null, true);
        });
    }

    void BeginRunSummary()
    {
        lastWorkText = null;
        runCalls.Clear();
        runActivityOrder.Clear();
        thinkingEntry = null;
        narrationOffset = 0;
        runChanges.Clear();
        fileChangesChat = scheduledRun?.Chat ?? chatId;
        lineChanges.Clear();
        if (fileChangesChat == chatId) reviewedChanges = null;
        workStarted = Stopwatch.GetTimestamp();
        filesDirty = false;
        partialTracking = false;
        if (fileChangesChat == chatId) RefreshRunFiles();
    }

    void SaveRunSummary(string messageId)
    {
        workspace.SetSetting("native.runSummary." + messageId,
            JsonSerializer.Serialize(new RunSummary([], runChanges.Values.ToArray(), runActivityOrder.Select(id => runCalls[id]).ToArray(),
                WorkSeconds, CurrentRunCounts(), WorkExpanded: liveWorkSection?.IsExpanded == true)));
    }

    LineChanges CurrentRunCounts()
    {
        var total = TotalLineChanges(lineChanges.Values);
        return partialTracking ? total with { Partial = true } : total;
    }

    void ConfigureWorkspaceWorker(AgentWorker instance)
    {
        instance.PluginCredentialsChanged = data => PluginCatalog.AcceptRefresh(workspace, data);
        instance.BrowserRequest = async (_, request) => {
            browser ??= new BrowserWorkspace(workspace, this);
            if (splitWorkspace != "Browser" || SideSurface.Visibility != Visibility.Visible) OpenWorkspace("Browser");
            return await browser.RunAgentBrowser(request);
        };
    }

    string? shownAgentTerminal;

    void ReceiveAgentWorkspace(string id, string type, JsonNode? data)
    {
        if (type == "terminal-agent" && terminal is null && worker is not null) terminal = new TerminalWorkspace(worker);
        terminal?.Receive(id, type, data);
        if (type == "terminal-agent" && activeSection == "chats" && chatId == activityChatId && id != shownAgentTerminal) {
            shownAgentTerminal = id;
            OpenWorkspace("Terminal");
            terminal?.SelectAgentRun(id);
        }
        if (id != runId && id != scheduledRun?.Id) return;
        if (type == "chunk") {
            var kind = data?["type"]?.ToString();
            if (kind == "thinking") {
                lastWorkText = null;
                SealRunNarration();
                SetLiveAnswerStarted(false);
                thinkingEntry = null;
                liveWork?.ShowThinking(true);
                return;
            }
            if (kind == "reasoning" && data?["content"]?.ToString() is { Length: > 0 } delta) {
                lastWorkText = Stopwatch.GetTimestamp();
                if (thinkingEntry is { } key && runCalls.TryGetValue(key, out var priorReasoning)) {
                    RecordRunCall(priorReasoning with { Reasoning = priorReasoning.Reasoning + delta });
                } else {
                    SealRunNarration();
                    SetLiveAnswerStarted(false);
                    thinkingEntry = "reasoning-" + Guid.NewGuid().ToString("N");
                    RecordRunCall(new(thinkingEntry, "Reasoning", null, null, Reasoning: delta));
                }
                liveWork?.ShowThinking(false);
            } else if (kind == "text" && !string.IsNullOrWhiteSpace(data?["content"]?.ToString())) {
                thinkingEntry = null;
                BeginStreamingText(data?["textPhase"]?.ToString());
                lastWorkText = liveAnswerStarted ? null : Stopwatch.GetTimestamp();
            }
        }
        if (type == "file-tracking-partial") { partialTracking = true; RefreshLiveChanges(); return; }
        if (type == "tool-activity" && data?["id"]?.ToString() is { Length: > 0 } callId) {
            var name = data["name"]?.ToString();
            var result = data["succeeded"]?.GetValue<bool>();
            var input = data["inputJson"]?.ToString();
            if (runCalls.TryGetValue(callId, out var call)) {
                RecordRunCall(call with { Name = name ?? call.Name, Target = data["target"]?.ToString() ?? call.Target,
                    Succeeded = result ?? call.Succeeded, InputJson = input ?? call.InputJson });
            } else if (!string.IsNullOrEmpty(name)) {
                SetLiveAnswerStarted(false);
                SealRunNarration();
                thinkingEntry = null;
                RecordRunCall(new(callId, name, data["target"]?.ToString(), result, input));
            }
            if (runCalls.ContainsKey(callId)) {
                lastWorkText = null;
                liveWork?.ShowThinking(false);
            }
            return;
        }
        if (type != "file-change" || data?["path"]?.ToString() is not { Length: > 0 } path) return;
        if (!runChanges.TryGetValue(path, out var prior) && runChanges.Count >= 100) {
            partialTracking = true;
            RefreshLiveChanges();
            return;
        }
        runChanges[path] = new(path, prior?.Before ?? data["before"]?.ToString() ?? "", data["after"]?.ToString() ?? "",
            prior?.Partial == true || data["partial"]?.GetValue<bool>() == true);
        lineChanges[path] = CountLineChanges(runChanges[path]);
        RefreshLiveChanges();
        if (splitWorkspace == "Files") {
            if (runId is null) RefreshRunFiles();
            else filesDirty = true;
        }
    }

    void OpenWorkspace(string kind, RunFileChange[]? review = null, bool animate = true)
    {
        if (kind == splitWorkspace && SideBody.Content is Grid && (kind != "Files" || fileBrowser?.Project == ComposerProject)) {
            if (kind == "Files" && review is not null) { reviewedChanges = review; RefreshRunFiles(); }
            RememberSideWorkspace(kind, open: true);
            SetSideChatVisible(true, animate);
            return;
        }
        RememberSideWorkspaceView();
        var saved = CurrentSideWorkspace;
        if (kind == "Files" && saved?.FilesHost is { } filesHost && saved.Files is { } files && files.Project == ComposerProject) {
            fileBrowser = files;
            reviewedChanges = review ?? saved.Review;
            splitWorkspace = kind;
            SideBody.Content = filesHost;
            if (review is not null || fileChangesChat == chatId) RefreshRunFiles();
            RememberSideWorkspace(kind, open: true);
            SetSideChatVisible(true, animate);
            return;
        }
        reviewedChanges = review;
        if (kind != "Files") fileBrowser = null;
        FrameworkElement content;
        switch (kind) {
            case "Browser":
                browser ??= new BrowserWorkspace(workspace, this);
                browser.SetBrowserHost(split: true);
                browser.RestoreWorkspaceTab(saved?.BrowserTab);
                content = browser;
                break;
            case "Terminal":
                if (worker is null) return;
                terminal ??= new TerminalWorkspace(worker);
                terminal.SetSplit(true);
                if ((runId ?? scheduledRun?.Id) is { } active) terminal.SelectAgentRun(active);
                else terminal.RestoreWorkspaceTab(saved?.TerminalTab);
                content = terminal;
                break;
            case WorkspaceHome: content = BuildWorkspacePicker(); break;
            default: content = BuildFileWorkspace(); break;
        }
        splitWorkspace = kind;

        if (ReferenceEquals(Body.Content, content)) {
            Body.Content = null;
            ShowChats();
        }
        var host = new Grid();
        TakeWorkspaceFromSideHost(content)?.Children.Remove(content);
        Grid.SetRow(content, 0);
        host.Children.Add(content);
        if (ReferenceEquals(content, browser)) browserSideHost = host;
        else if (ReferenceEquals(content, terminal)) terminalSideHost = host;
        SideBody.Content = host;
        RememberSideWorkspace(kind, open: true);
        SetSideChatVisible(true, animate);
    }

    void DetachWorkspace(FrameworkElement content)
    {
        if (ReferenceEquals(content, terminal)) terminal?.SetSplit(false);
        var parent = TakeWorkspaceFromSideHost(content);
        if (parent is null) return;
        if (ReferenceEquals(SideBody.Content, parent)) RememberSideWorkspaceView();
        parent.Children.Remove(content);
        if (!ReferenceEquals(SideBody.Content, parent)) return;
        SideBody.Content = null;
        splitWorkspace = null;
        SetSideChatVisible(false);
    }

    Panel? TakeWorkspaceFromSideHost(FrameworkElement content)
    {
        // An unloaded host retains its Children even when WinUI no longer reports a visual Parent.
        var parent = content.Parent as Panel;
        if (ReferenceEquals(content, browser)) { parent = browserSideHost ?? parent; browserSideHost = null; }
        else if (ReferenceEquals(content, terminal)) { parent = terminalSideHost ?? parent; terminalSideHost = null; }
        return parent;
    }

    sealed class FileBrowserView(string? project)
    {
        internal string? Project { get; } = project;
        internal StackPanel Changes { get; } = new() { Spacing = 5 };
        internal readonly TextBlock Title = new() { TextTrimming = TextTrimming.CharacterEllipsis, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold };
        internal readonly TextBlock Text = new() { Tag = "code", FontFamily = KronoDesign.CodeFont, FontSize = KronoDesign.CodeSize,
            TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        internal string? Path;
        internal RunFileChange? DisplayedChange;
        internal int Generation;
        internal Action UpdatePanes = null!;
    }

    FrameworkElement BuildFileWorkspace()
    {
        var files = fileBrowser = new FileBrowserView(ComposerProject);
        var layout = new Grid { RowSpacing = 8 };
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(new RowDefinition());
        layout.RowDefinitions.Add(new RowDefinition());
        var treeVisible = true;
        var treeFraction = .5;
        var visibility = 1d;
        var animation = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        var started = 0L;
        var from = 1d;
        var toggleTree = Button("Hide file tree", () => {
            treeVisible = !treeVisible;
            from = visibility;
            animation.Stop();
            if (new Windows.UI.ViewManagement.UISettings().AnimationsEnabled) {
                started = Stopwatch.GetTimestamp();
                animation.Start();
            } else visibility = treeVisible ? 1 : 0;
            files.UpdatePanes();
        });
        AutomationProperties.SetAutomationId(toggleTree, "ToggleFileTree");
        layout.Children.Add(toggleTree);
        var browser = new StackPanel { Spacing = 6, Margin = new Thickness(0, 0, 14, 0) };
        browser.Children.Add(files.Changes);
        if (files.Project is { } project) {
            var tree = new TreeView { SelectionMode = TreeViewSelectionMode.None, CanDragItems = false, CanReorderItems = false,
                ItemTemplate = (DataTemplate)Resources["ProjectFileTreeEntry"] };
            AutomationProperties.SetName(tree, "Project files");
            TreeViewNode FileNode(string path, bool directory)
            {
                var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(path));
                return new TreeViewNode {
                    Content = new ProjectFileEntry(name.Length == 0 ? Path.GetPathRoot(path) ?? path : name, path, !directory),
                    HasUnrealizedChildren = directory
                };
            }
            foreach (var row in workspace.Query("SELECT path FROM project_directories WHERE project_id=$p0", project)) {
                if (row["path"]?.ToString() is not { } path || !Directory.Exists(path)) continue;
                tree.RootNodes.Add(FileNode(path, true));
            }
            tree.Expanding += async (_, args) => {
                if (!args.Node.HasUnrealizedChildren || args.Node.Content is not ProjectFileEntry { Path: var path }) return;
                args.Node.HasUnrealizedChildren = false;
                var entries = await Task.Run(() => {
                    try {
                        return new DirectoryInfo(path).EnumerateFileSystemInfos().Where(item => (item.Attributes & FileAttributes.ReparsePoint) == 0 &&
                            item.Name is not (".git" or "node_modules" or "bin" or "obj")).Take(200)
                            .OrderBy(item => item is not DirectoryInfo).ThenBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                            .Select(item => (item.FullName, Folder: item is DirectoryInfo)).ToArray();
                    } catch (IOException) { return []; } catch (UnauthorizedAccessException) { return []; }
                });
                foreach (var entry in entries) args.Node.Children.Add(FileNode(entry.FullName, entry.Folder));
            };
            tree.ItemInvoked += (_, args) => {
                if (args.InvokedItem is TreeViewNode { Content: ProjectFileEntry { IsFile: false } } node)
                    node.IsExpanded = !node.IsExpanded;
            };
            tree.AddHandler(UIElement.KeyDownEvent, new Microsoft.UI.Xaml.Input.KeyEventHandler(async (_, args) => {
                if (args.Key != Windows.System.VirtualKey.Enter || args.KeyStatus.WasKeyDown) return;
                var element = args.OriginalSource as DependencyObject;
                while (element is not null && element is not TreeViewItem) element = VisualTreeHelper.GetParent(element);
                if (element is TreeViewItem row && tree.NodeFromContainer(row)?.Content is ProjectFileEntry { IsFile: true } file) {
                    args.Handled = true;
                    await ToggleProjectFile(file.Path);
                }
            }), true);
            if (tree.RootNodes.Count > 0) browser.Children.Add(tree);
        }
        var fileList = KronoDesign.ScrollPage(browser, "KronoSidebar");
        AutomationProperties.SetAutomationId(fileList, "SideFileTree");
        Grid.SetRow(fileList, 1);
        layout.Children.Add(fileList);
        var previewPane = new Grid { RowSpacing = 8 };
        AutomationProperties.SetAutomationId(files.Title, "SideFilePreview");
        AutomationProperties.SetAutomationId(files.Text, "FilePreviewText");
        previewPane.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        previewPane.RowDefinitions.Add(new RowDefinition());
        previewPane.Children.Add(files.Title);
        var content = KronoDesign.ScrollPage(new ScrollViewer { Content = files.Text, Padding = new Thickness(0, 0, 14, 0) }, "KronoSidebar");
        Grid.SetRow(content, 0);
        previewPane.Children.Add(content);
        Grid.SetRow(previewPane, 3);
        layout.Children.Add(previewPane);
        var divider = new FilePaneSplitter { Height = 14, HorizontalAlignment = HorizontalAlignment.Stretch, IsTabStop = true,
            Template = (ControlTemplate)Resources["FilePaneSplitterTemplate"] };
        AutomationProperties.SetAutomationId(divider, "FilePaneDivider");
        AutomationProperties.SetName(divider, "Resize file tree and preview");
        Grid.SetRow(divider, 2);
        layout.Children.Add(divider);
        void Resize(double delta) {
            var height = fileList.ActualHeight + previewPane.ActualHeight;
            if (height <= 0) return;
            var minimum = Math.Min(.35, 56 / height);
            treeFraction = Math.Clamp(treeFraction + delta / height, minimum, 1 - minimum);
            files.UpdatePanes();
        }
        uint? dragPointer = null;
        var previousY = 0d;
        layout.AddHandler(UIElement.PointerPressedEvent, new Microsoft.UI.Xaml.Input.PointerEventHandler((_, args) => {
            if (divider.Visibility != Visibility.Visible) return;
            var point = args.GetCurrentPoint(divider);
            var pressed = args.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse
                ? point.Properties.IsLeftButtonPressed : args.Pointer.IsInContact;
            if (dragPointer is not null || !pressed || point.Position.X < 0 || point.Position.X > divider.ActualWidth ||
                point.Position.Y < 0 || point.Position.Y > divider.ActualHeight || !layout.CapturePointer(args.Pointer)) return;
            dragPointer = args.Pointer.PointerId;
            previousY = args.GetCurrentPoint(layout).Position.Y;
            args.Handled = true;
        }), true);
        layout.PointerMoved += (_, args) => {
            if (dragPointer != args.Pointer.PointerId) return;
            var y = args.GetCurrentPoint(layout).Position.Y;
            Resize(y - previousY);
            previousY = y;
            args.Handled = true;
        };
        layout.PointerReleased += (_, args) => {
            if (dragPointer != args.Pointer.PointerId) return;
            layout.ReleasePointerCapture(args.Pointer);
            dragPointer = null;
            args.Handled = true;
        };
        layout.PointerCaptureLost += (_, _) => dragPointer = null;
        layout.PointerCanceled += (_, _) => dragPointer = null;
        divider.KeyDown += (_, args) => {
            if (args.Key is not (Windows.System.VirtualKey.Up or Windows.System.VirtualKey.Down)) return;
            Resize(args.Key == Windows.System.VirtualKey.Up ? -16 : 16);
            args.Handled = true;
        };
        files.UpdatePanes = () => {
            var showPreview = files.Path is not null;
            var label = treeVisible ? "Hide file tree" : "Show file tree";
            toggleTree.Content = label;
            AutomationProperties.SetName(toggleTree, label);
            fileList.Visibility = visibility > 0 || treeVisible ? Visibility.Visible : Visibility.Collapsed;
            fileList.Opacity = visibility;
            fileList.IsHitTestVisible = treeVisible;
            previewPane.Visibility = showPreview ? Visibility.Visible : Visibility.Collapsed;
            var share = visibility * (showPreview ? treeFraction : 1);
            var showDivider = showPreview && treeVisible && !animation.IsEnabled;
            divider.Visibility = showDivider ? Visibility.Visible : Visibility.Collapsed;
            layout.RowDefinitions[1].Height = new GridLength(share, GridUnitType.Star);
            layout.RowDefinitions[2].Height = new GridLength(showDivider ? divider.Height : 0);
            layout.RowDefinitions[3].Height = new GridLength(1 - share, GridUnitType.Star);
        };
        animation.Tick += (_, _) => {
            var progress = Math.Min(1, Stopwatch.GetElapsedTime(started).TotalMilliseconds / 180);
            visibility = from + ((treeVisible ? 1 : 0) - from) * (1 - Math.Pow(1 - progress, 3));
            if (progress == 1) animation.Stop();
            files.UpdatePanes();
        };
        layout.Unloaded += (_, _) => {
            animation.Stop();
            visibility = treeVisible ? 1 : 0;
            files.UpdatePanes();
        };
        files.UpdatePanes();
        RefreshRunFiles();
        return layout;
    }

    async void TapFileTreeLabel(object sender, Microsoft.UI.Xaml.Input.TappedRoutedEventArgs args)
    {
        if (sender is not FrameworkElement { CanDrag: true, Tag: string path }) return;
        args.Handled = true;
        await ToggleProjectFile(path);
    }

    async Task ToggleProjectFile(string path, RunFileChange? selectedChange = null)
    {
        if (fileBrowser is not { } files) return;
        if (string.Equals(path, files.Path, StringComparison.OrdinalIgnoreCase)) {
            files.Generation++;
            files.Path = null;
            files.DisplayedChange = null;
            files.UpdatePanes();
            return;
        }
        var change = selectedChange ?? WorkspaceFileChanges().FirstOrDefault(item => string.Equals(item.Path, path, StringComparison.OrdinalIgnoreCase));
        if (change is not null) { ShowChange(change); return; }
        var generation = SelectPreview(files, path);
        var preview = files.Text;
        files.DisplayedChange = null;
        preview.Text = "Loading…";
        var name = Path.GetFileName(path);
        if (name.StartsWith(".env", StringComparison.OrdinalIgnoreCase) || name.Contains("credential", StringComparison.OrdinalIgnoreCase) ||
            name.Contains("secret", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".key") || name.EndsWith(".pem") || name == ".npmrc") {
            preview.Text = "This file can contain credentials.";
            return;
        }
        try {
            using var reader = File.OpenText(path);
            var chars = new char[16_384];
            var count = await reader.ReadBlockAsync(chars);
            var value = new string(chars, 0, count);
            if (generation == files.Generation)
                preview.Text = value.Contains('\0') ? "Preview unavailable for binary files." : NumberFile(value);
        } catch (Exception error) {
            if (generation == files.Generation) preview.Text = FriendlyError(error);
        }
    }

    void DragFileTreeLabel(UIElement sender, DragStartingEventArgs args)
    {
        if (sender is FrameworkElement { Tag: string path }) SetAttachmentDrag(args.Data, path);
    }

    void RefreshRunFiles()
    {
        filesDirty = false;
        if (fileBrowser is not { } files) return;
        var changes = files.Changes;
        changes.Children.Clear();
        foreach (var change in WorkspaceFileChanges()) {
            var name = Path.GetFileName(change.Path);
            var count = CountLineChanges(change);
            var entry = Button(name, async () => await ToggleProjectFile(change.Path, change));
            SetChangeButtonContent(entry, name, count);
            AutomationProperties.SetName(entry, name);
            entry.HorizontalAlignment = HorizontalAlignment.Stretch;
            entry.CanDrag = File.Exists(change.Path);
            entry.DragStarting += (_, args) => SetAttachmentDrag(args.Data, change.Path);
            changes.Children.Add(entry);
            if (files.Path is { } path && string.Equals(change.Path, path, StringComparison.OrdinalIgnoreCase) && files.DisplayedChange != change)
                ShowChange(change);
        }
    }

    IEnumerable<RunFileChange> WorkspaceFileChanges() => reviewedChanges?.AsEnumerable() ??
        (fileChangesChat == chatId ? runChanges.Values : Enumerable.Empty<RunFileChange>());

    static int SelectPreview(FileBrowserView files, string path)
    {
        files.Path = path;
        files.Title.Text = Path.GetFileName(path);
        KronoToolTips.Set(files.Title, path);
        files.UpdatePanes();
        return ++files.Generation;
    }

    void ShowChange(RunFileChange change)
    {
        if (fileBrowser is not { } files) return;
        SelectPreview(files, change.Path);
        files.DisplayedChange = change;
        var before = FileLines(change.Before);
        var after = FileLines(change.After);
        var start = 0;
        while (start < Math.Min(before.Length, after.Length) && before[start] == after[start]) start++;
        var end = 0;
        while (end < Math.Min(before.Length, after.Length) - start && before[^(end + 1)] == after[^(end + 1)]) end++;
        var preview = files.Text;
        if (start == before.Length && start == after.Length) { preview.Text = "No text difference available."; return; }
        var colors = ChangeColors(preview);
        colors.Added.Clear(); colors.Removed.Clear();
        preview.Inlines.Clear();
        var width = after.Length.ToString().Length;
        void Line(string value, int? number, string marker, List<Run>? paint = null) {
            var gutter = (number?.ToString() ?? "").PadLeft(width);
            var run = new Run { Text = gutter + "  " + marker + " " + value + "\n" };
            preview.Inlines.Add(run);
            paint?.Add(run);
        }
        for (var index = 0; index < start; index++) Line(after[index], index + 1, " ");
        var oldEnd = before.Length - end;
        var newEnd = after.Length - end;
        var oldIndex = start;
        var newIndex = start;
        void Hunk(int nextOld, int nextNew) {
            for (; oldIndex < nextOld; oldIndex++) Line(before[oldIndex], null, "−", colors.Removed);
            for (; newIndex < nextNew; newIndex++) Line(after[newIndex], newIndex + 1, "+", colors.Added);
        }
        var oldCount = oldEnd - start;
        var newCount = newEnd - start;
        if (oldCount > 0 && newCount > 0 && (long)oldCount * newCount <= 120_000) {
            var matches = new int[oldCount + 1, newCount + 1];
            for (var i = oldCount - 1; i >= 0; i--)
                for (var j = newCount - 1; j >= 0; j--)
                    matches[i, j] = before[start + i] == after[start + j] ? 1 + matches[i + 1, j + 1] : Math.Max(matches[i + 1, j], matches[i, j + 1]);
            for (int i = 0, j = 0; i < oldCount && j < newCount;) {
                if (before[start + i] == after[start + j]) {
                    Hunk(start + i, start + j);
                    Line(after[newIndex], newIndex + 1, " ");
                    oldIndex++; newIndex++; i++; j++;
                } else if (matches[i + 1, j] >= matches[i, j + 1]) i++;
                else j++;
            }
        }
        Hunk(oldEnd, newEnd);
        for (var index = newEnd; index < after.Length; index++) Line(after[index], index + 1, " ");
        colors.Paint(preview);
    }

    static string[] FileLines(string text)
    {
        if (text.Length == 0) return [];
        var normalized = text.ReplaceLineEndings("\n");
        return (normalized.EndsWith('\n') ? normalized[..^1] : normalized).Split('\n');
    }

    static string NumberFile(string text)
    {
        var lines = FileLines(text);
        var width = lines.Length.ToString().Length;
        return string.Join('\n', lines.Select((line, index) => (index + 1).ToString().PadLeft(width) + "  " + line));
    }

    static Button CopyAction(string label, Func<string?> getText)
    {
        var button = new Button { Content = new SymbolIcon(Symbol.Copy), Width = 28, Height = 28 };
        KronoInputMotion.StyleButton(button);
        AutomationProperties.SetName(button, label);
        KronoToolTips.Set(button, label);
        KronoDesign.WireCopy(button, getText);
        return button;
    }

    internal static Grid MessageActions(string text, long createdAt, string? model = null, bool user = false)
    {
        var actions = new Grid { ColumnSpacing = 6 };
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        actions.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        actions.Children.Add(CopyAction(user ? "Copy message" : "Copy response", () => text));
        var time = MessageTimestamp(createdAt);
        Grid.SetColumn(time, 1);
        actions.Children.Add(time);
        if (!string.IsNullOrWhiteSpace(model)) {
            actions.ColumnDefinitions.Add(new ColumnDefinition());
            var label = new TextBlock { Text = model, FontSize = 11, Opacity = .66,
                VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Left,
                FlowDirection = FlowDirection.LeftToRight, TextTrimming = TextTrimming.CharacterEllipsis };
            AutomationProperties.SetAutomationId(label, "ResponseModel");
            KronoToolTips.Set(label, model);
            Grid.SetColumn(label, 2);
            actions.Children.Add(label);
        }
        return actions;
    }

    internal static TextBlock MessageTimestamp(long createdAt)
    {
        var local = DateTimeOffset.FromUnixTimeMilliseconds(createdAt).ToLocalTime();
        return new TextBlock { Text = local.Date == DateTime.Today ? local.ToString("t") : local.ToString("D") + " · " + local.ToString("t"),
            FontSize = 11, Opacity = .66, VerticalAlignment = VerticalAlignment.Center };
    }

    void AddMapMark(FrameworkElement bubble, string text)
    {
        var preview = text.ReplaceLineEndings(" ").Trim();
        if (preview.Length > 110) preview = preview[..109] + "…";
        var mark = new Button { Width = 20, Height = 14, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
            CornerRadius = new CornerRadius(5),
            Content = new Border { Width = 13, Height = 3, CornerRadius = new CornerRadius(2),
                Background = KronoDesign.ThemeBrush("KronoAccentForeground", ActualTheme) } };
        void PaintMark() => ((Border)mark.Content).Background =
            KronoDesign.ThemeBrush("KronoAccentForeground", mark.ActualTheme);
        mark.ActualThemeChanged += (_, _) => PaintMark();
        KronoInputMotion.RegisterPaletteRefresh(mark, PaintMark);
        KronoInputMotion.AttachFlatHover(mark);
        AutomationProperties.SetName(mark, preview.Length > 0 ? preview : "Message");
        AutomationProperties.SetAutomationId(mark, "ConversationMapMarker");
        KronoToolTips.Set(mark, preview);
        mark.Click += (_, _) => bubble.StartBringIntoView(new BringIntoViewOptions { AnimationDesired = true, VerticalAlignmentRatio = 0 });
        conversationMap.Children.Add(mark);
    }
}
