using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;

namespace Krono_Agent;

public sealed partial class MainPage
{
    sealed record LineChanges(int Added, int Removed, bool Partial = false);
    readonly DispatcherTimer workClock = new() { Interval = TimeSpan.FromSeconds(1) };
    long workStarted;
    StackPanel? liveTranscript;
    long? lastWorkText;
    TextBlock? liveDuration;
    TextBlock? liveChanges;
    WorkView? liveWork;
    KronoSection? liveWorkSection;
    bool liveAnswerStarted;
    string? liveTextPhase;
    bool workAutoCollapsed;
    bool workScrollQueued;
    long WorkSeconds => workStarted == 0 ? 0 : (long)Stopwatch.GetElapsedTime(workStarted).TotalSeconds;
    const string WorkspaceHome = "New tab";

    MenuFlyout WorkspaceMenu()
    {
        var menu = KronoDesign.CreateMenu();
        foreach (var (name, icon) in new[] { (SideConversation, Symbol.Comment), ("Browser", Symbol.World), ("Terminal", Symbol.Document), ("Files", Symbol.Folder) }) {
            var item = new MenuFlyoutItem { Text = name, Icon = new SymbolIcon(icon) };
            item.Click += (_, _) => { try { AddSideTab(name); } catch (Exception error) { Error(error); } };
            menu.Items.Add(item);
        }
        return menu;
    }

    void ToggleWorkspace()
    {
        if (!sideOpen) {
            var kind = CurrentSideWorkspace?.Kind ?? WorkspaceHome;
            if (kind == SideConversation) OpenSideChat();
            else OpenWorkspace(kind);
            return;
        }
        if (splitWorkspace is null) { HideSideConversation(); return; }
        RememberSideWorkspaceView();
        RememberSideWorkspace(splitWorkspace, open: false);
        SetSideChatVisible(false, animate: true);
    }

    StackPanel BuildWorkspacePicker()
    {
        var choices = new StackPanel { Spacing = 8 };
        foreach (var name in new[] { SideConversation, "Browser", "Terminal", "Files" }) {
            var button = Button(name, () => AddSideTab(name));
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            choices.Children.Add(button);
        }
        return choices;
    }

    static string WorkTime(long seconds)
    {
        var time = TimeSpan.FromSeconds(seconds);
        return seconds >= 3600 ? $"{(long)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}" : $"{time.Minutes}:{time.Seconds:00}";
    }

    static TextBlock WorkCaption(string text) => new() {
        Text = text, FontSize = 12, Opacity = .72, VerticalAlignment = VerticalAlignment.Center,
        TextWrapping = TextWrapping.Wrap
    };

    void AddLiveWork()
    {
        liveDuration = WorkCaption(WorkTime(0));
        AutomationProperties.SetAutomationId(liveDuration, "LiveWorkTime");
        liveDuration.Margin = new Thickness(0, 0, 8, 0);
        var project = scheduledRun is { } scheduled
            ? workspace.Query("SELECT project_id FROM chats WHERE id=$p0", scheduled.Chat).FirstOrDefault()?["project_id"]?.ToString()
            : ComposerProject;
        liveWork = new WorkView(RenderRunNarration, workspace.ProjectDirectories(project), live: true);
        liveTranscript = new StackPanel { Spacing = 6 };
        AutomationProperties.SetAutomationId(liveTranscript, "LiveRunTranscript");
        liveWorkSection = new KronoSection("Work details", liveWork.LiveContent, liveDuration, compact: true, inline: true) { IsExpanded = true };
        AutomationProperties.SetAutomationId(liveWorkSection, "LiveWorkDetails");
        liveAnswerStarted = false;
        liveTextPhase = null;
        workAutoCollapsed = false;
        liveTranscript.Children.Add(liveWorkSection);
        liveChanges = WorkCaption("");
        AutomationProperties.SetAutomationId(liveChanges, "LiveFileChanges");
        liveTranscript.Children.Add(ChangeStatusCard(liveChanges));
        RefreshLiveChanges();
        if (!inTray) workClock.Start();
    }

    void EndLiveWork()
    {
        workClock.Stop();
        liveDuration = liveChanges = null;
        liveWork = null;
        liveWorkSection = null;
        liveTranscript = null;
    }

    void SetLiveAnswerStarted(bool value)
    {
        if (liveAnswerStarted == value || liveWorkSection is null) return;
        liveAnswerStarted = value;
        if (value) {
            workAutoCollapsed = liveWorkSection.IsExpanded;
            liveWorkSection.IsExpanded = false;
        } else if (workAutoCollapsed) {
            workAutoCollapsed = false;
            liveWorkSection.IsExpanded = true;
        }
    }

    void BeginStreamingText(string? phase)
    {
        var final = phase == "final" || (phase is null && liveAnswerStarted);
        if (final != liveAnswerStarted || (streaming is not null && !final && phase != liveTextPhase)) {
            SealRunNarration();
            SetLiveAnswerStarted(final);
        }
        liveWork?.ShowThinking(false);
        if (streaming is not null || liveTranscript is null || liveWork is null) return;
        liveTextPhase = phase;
        streaming = new StreamingMarkdown(workspace.Setting("native.codePalette"), messages, final ? 0 : 32);
        var host = final ? liveTranscript : liveWork.LiveContent;
        host.Children.Insert(host.Children.Count - 1, streaming);
    }

    FrameworkElement RenderRunNarration(string text)
    {
        var body = Markdown(text, messages, 32);
        KronoDesign.ColorAssistantMessage(body);
        AutomationProperties.SetAutomationId(body, "RunNarration");
        return body;
    }

    void SealRunNarration()
    {
        if (responseBuffer.Length == narrationOffset) return;
        var segment = responseBuffer.ToString(narrationOffset, responseBuffer.Length - narrationOffset);
        narrationOffset = responseBuffer.Length;
        if (!string.IsNullOrWhiteSpace(segment))
            RecordRunCall(new(Guid.NewGuid().ToString("N"), "", null, null, Narration: segment));
        if (streaming?.Parent is Panel host) host.Children.Remove(streaming);
        streaming = null;
        streamDirty = false;
    }

    void StopUnfinishedWork()
    {
        foreach (var id in runActivityOrder) {
            var call = runCalls[id];
            if (call.Reasoning is null && call.Narration is null && call.Succeeded is null) RecordRunCall(call with { Stopped = true });
        }
    }

    void SaveStoppedRun(string chat, string responseModel, string reason)
    {
        StopUnfinishedWork();
        if (!liveAnswerStarted) SealRunNarration();
        var response = responseBuffer.ToString(narrationOffset, responseBuffer.Length - narrationOffset).Trim();
        var partial = response.Length > 0 ? response + "\n\n" : "";
        SaveRunSummary(workspace.AddMessage(chat, "assistant", partial + "_Run stopped._ " + reason, responseModel));
    }

    static readonly System.Text.RegularExpressions.Regex FinalReply = new(
        """(?im)^(?:(?:#{1,6}[ \t]+)?(?:\*\*)?final (?:answer|response)(?:\*\*)?[ \t]*:?[ \t]*\r?$|[^\r\n]{0,180}\b(?:I['’]ll|I will|let me) (?:respond|reply|answer)\b[^\r\n:]{0,140}:[ \t]*\r?$)""",
        System.Text.RegularExpressions.RegexOptions.NonBacktracking);

    static (string Answer, string? Narration) SplitFinalReply(string text)
    {
        foreach (System.Text.RegularExpressions.Match match in FinalReply.Matches(text)) {
            var answer = text[(match.Index + match.Length)..].Trim();
            if (answer.Length == 0) continue;
            var lines = answer.Split('\n');
            var quoted = answer.StartsWith('>') && lines.All(line => string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('>'));
            if (!quoted && !match.Value.Contains("final ", StringComparison.OrdinalIgnoreCase)) continue;
            if (quoted) answer = string.Join("\n", lines.Select(line => {
                var quotedLine = line.TrimStart();
                if (quotedLine.Length == 0) return "";
                return quotedLine.StartsWith("> ", StringComparison.Ordinal) ? quotedLine[2..] : quotedLine[1..];
            })).Trim();
            if (answer.Length == 0) continue;
            var narration = text[..match.Index].Trim();
            return (answer, narration.Length > 0 ? narration : null);
        }
        return (text, null);
    }

    string FinalizeRunResponse()
    {
        // Providers without phase metadata may omit the final marker. When the
        // run succeeds, the last unclassified text after the last tool is the reply.
        if (!liveAnswerStarted && streaming is not null && liveTextPhase is null &&
            !string.IsNullOrWhiteSpace(responseBuffer.ToString(narrationOffset, responseBuffer.Length - narrationOffset)))
            SetLiveAnswerStarted(true);
        if (!liveAnswerStarted) SealRunNarration();
        var result = SplitFinalReply(responseBuffer.ToString(narrationOffset, responseBuffer.Length - narrationOffset).Trim());
        if (result.Narration is { } narration)
            RecordRunCall(new(Guid.NewGuid().ToString("N"), "", null, null, Narration: narration));
        return result.Answer;
    }

    void RecordRunCall(RunCall call)
    {
        if (!runCalls.ContainsKey(call.Id)) runActivityOrder.Add(call.Id);
        runCalls[call.Id] = call;
        if (inTray || liveWork is null) return;
        var follow = liveTranscript?.IsLoaded == true && transcript.ScrollableHeight - transcript.VerticalOffset < 90;
        liveWork.SetCall(call);
        if (follow && chatId == activityChatId && !workScrollQueued) {
            workScrollQueued = true;
            var offset = transcript.VerticalOffset;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => {
                workScrollQueued = false;
                if (!inTray && liveTranscript?.IsLoaded == true && chatId == activityChatId && transcript.VerticalOffset >= offset - 4) {
                    transcript.UpdateLayout();
                    transcript.ChangeView(null, transcript.ScrollableHeight, null, disableAnimation: true);
                }
            });
        }
    }

    void RefreshLiveChanges()
    {
        if (liveChanges is not { } label) return;
        var totals = CurrentRunCounts();
        PaintLineCounts(label, ChangeCaption(runChanges.Count, totals), totals);
    }

    RunSummary? ReadRunSummary(string messageId)
    {
        var saved = workspace.Setting("native.runSummary." + messageId);
        try { return saved.Length == 0 ? null : JsonSerializer.Deserialize<RunSummary>(saved); }
        catch (JsonException) { return null; }
    }

    void AddCompletedWork(StackPanel box, string messageId, RunSummary summary)
    {
        var body = new StackPanel();
        var duration = summary.WorkSeconds is { } seconds ? WorkCaption(WorkTime(seconds)) : null;
        if (duration is not null) duration.Margin = new Thickness(0, 0, 8, 0);
        var section = new KronoSection("Work details", body, duration, compact: true, inline: true);
        AutomationProperties.SetAutomationId(section, "CompletedWork-" + messageId);
        section.Expanding += (_, _) => {
            if (body.Children.Count != 0) return;
            var view = new WorkView(RenderRunNarration, workspace.ProjectDirectories(ComposerProject));
            foreach (var call in summary.Calls ?? summary.Actions.Select((name, index) => new RunCall(index.ToString(), name, null, null)).ToArray())
                view.SetCall(call);
            body.Children.Add(view.LiveContent);
        };
        box.Children.Add(section);
        section.IsExpanded = summary.WorkExpanded;
    }

    void AddChangeSummary(StackPanel box, RunSummary summary)
    {
        var totals = summary.Totals ?? TotalLineChanges(summary.Changes.Select(CountLineChanges));
        if (summary.Changes.Length == 0) {
            if (summary.Calls is not { Length: > 0 } && !totals.Partial) return;
            var caption = ChangeCaption(0, totals);
            var status = ChangeStatusCard(ColoredCounts(caption, totals));
            AutomationProperties.SetAutomationId(status, "CompletedFileChanges");
            box.Children.Add(status);
            return;
        }
        var contents = new StackPanel { Spacing = 4 };
        var section = new KronoSection(ChangeCaption(summary.Changes.Length, totals), contents);
        AutomationProperties.SetAutomationId(section, "CompletedFileChanges");
        section.SetHeadingContent(label => PaintLineCounts(label, ChangeCaption(summary.Changes.Length, totals), totals));
        section.Expanding += (_, _) => {
            if (contents.Children.Count != 0) return;
            foreach (var change in summary.Changes) {
                var name = Path.GetFileName(change.Path);
                var count = CountLineChanges(change);
                var button = Button($"{name}   {LineCaption(count)}", () => {
                    OpenWorkspace("Files", summary.Changes);
                    ShowChange(change);
                });
                var caption = $"{name}   {LineCaption(count)}";
                SetChangeButtonContent(button, name, count);
                AutomationProperties.SetName(button, caption);
                KronoToolTips.Set(button, change.Path);
                contents.Children.Add(button);
            }
        };
        box.Children.Add(section);
    }

    static Border ChangeStatusCard(TextBlock label)
    {
        var card = new Border {
            Child = label, Padding = new Thickness(12, 7, 12, 7),
            CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1)
        };
        void Paint() {
            card.Background = KronoDesign.ThemeBrush("KronoSurface", card.ActualTheme);
            card.BorderBrush = KronoDesign.ThemeBrush("KronoBorder", card.ActualTheme);
        }
        card.Loaded += (_, _) => Paint();
        card.ActualThemeChanged += (_, _) => Paint();
        KronoInputMotion.RegisterPaletteRefresh(card, Paint);
        return card;
    }

    static string ChangeCaption(int files, LineChanges count) => $"{(count.Partial ? "Tracked files" : "Changed files")} · {files}   {LineCaption(count)}";
    static string LineCaption(LineChanges count) => $"{(count.Partial ? "≈ " : "")}+{count.Added} −{count.Removed}";
    static TextBlock ColoredCounts(string caption, LineChanges count)
    {
        var label = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        PaintLineCounts(label, caption, count);
        return label;
    }

    static void SetChangeButtonContent(Button button, string name, LineChanges count)
    {
        var row = new Grid { ColumnSpacing = 8 };
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center });
        var totals = ColoredCounts(LineCaption(count), count);
        totals.TextTrimming = TextTrimming.None;
        AutomationProperties.SetAutomationId(totals, "FileChangeCounts");
        Grid.SetColumn(totals, 1);
        row.Children.Add(totals);
        button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Content = row;
    }

    static void PaintLineCounts(TextBlock label, string caption, LineChanges count)
    {
        var removed = $"−{count.Removed}";
        var added = $"+{count.Added}";
        var prefix = caption[..^(removed.Length + added.Length + 1)];
        var plus = new Run { Text = added };
        var minus = new Run { Text = removed };
        label.Inlines.Clear();
        label.Inlines.Add(new Run { Text = prefix });
        label.Inlines.Add(plus);
        label.Inlines.Add(new Run { Text = " " });
        label.Inlines.Add(minus);
        AutomationProperties.SetName(label, caption);
        var colors = ChangeColors(label);
        colors.Added = [plus];
        colors.Removed = [minus];
        colors.Paint(label);
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<TextBlock, DiffColors> LineChangeColors = new();
    static DiffColors ChangeColors(TextBlock label) => LineChangeColors.GetValue(label, field => {
        var colors = new DiffColors();
        field.ActualThemeChanged += (_, _) => colors.Paint(field);
        return colors;
    });
    sealed class DiffColors
    {
        internal List<Run> Added = [], Removed = [];
        internal void Paint(TextBlock label)
        {
            foreach (var run in Added) run.Foreground = KronoDesign.ThemeBrush("KronoDiffAdded", label.ActualTheme);
            foreach (var run in Removed) run.Foreground = KronoDesign.ThemeBrush("KronoDangerForeground", label.ActualTheme);
        }
    }
    static LineChanges TotalLineChanges(IEnumerable<LineChanges> counts)
    {
        var added = 0; var removed = 0; var partial = false;
        foreach (var count in counts) {
            added += count.Added; removed += count.Removed; partial |= count.Partial;
        }
        return new(added, removed, partial);
    }

    static LineChanges CountLineChanges(RunFileChange change)
    {
        if (change.Before == change.After) return new(0, 0, change.Partial || change.Before.Length >= 24_000);
        var before = FileLines(change.Before);
        var after = FileLines(change.After);
        var first = 0;
        while (first < Math.Min(before.Length, after.Length) && before[first] == after[first]) first++;
        var beforeEnd = before.Length;
        var afterEnd = after.Length;
        while (beforeEnd > first && afterEnd > first && before[beforeEnd - 1] == after[afterEnd - 1]) { beforeEnd--; afterEnd--; }
        var oldCount = beforeEnd - first;
        var newCount = afterEnd - first;
        var partial = change.Partial || change.Before.Length >= 24_000 || change.After.Length >= 24_000;
        if (oldCount == 0 || newCount == 0) return new(newCount, oldCount, partial);
        if ((long)oldCount * newCount > 120_000) return new(newCount, oldCount, true);
        var common = new int[newCount + 1];
        for (var i = first; i < beforeEnd; i++) {
            var diagonal = 0;
            for (var j = 1; j <= newCount; j++) {
                var above = common[j];
                common[j] = before[i] == after[first + j - 1] ? diagonal + 1 : Math.Max(above, common[j - 1]);
                diagonal = above;
            }
        }
        return new(newCount - common[newCount], oldCount - common[newCount], partial);
    }

    sealed class WorkView
    {
        readonly FrameworkElement waiting;
        readonly ProgressRing? spinner;
        readonly Dictionary<string, Action<RunCall>> refreshTools = new();
        readonly Dictionary<string, RunCall> entries = new();
        readonly Dictionary<string, TextBlock> openReasoning = new();
        readonly HashSet<string> visibleActiveTools = new();
        static readonly TimeSpan MinimumToolStatus = TimeSpan.FromMilliseconds(550);
        bool thinkingRequested = true;
        readonly bool live;
        readonly string[] projectDirectories;
        readonly Func<string, FrameworkElement> renderNarration;
        internal StackPanel LiveContent { get; } = new() { Spacing = 4 };

        internal WorkView(Func<string, FrameworkElement> renderNarration, string[] projectDirectories, bool live = false)
        {
            this.live = live;
            this.projectDirectories = projectDirectories;
            this.renderNarration = renderNarration;
            if (live) {
                spinner = new ProgressRing { Width = 15, Height = 15, IsActive = true, VerticalAlignment = VerticalAlignment.Center };
                var caption = WorkCaption("Thinking…");
                AutomationProperties.SetAutomationId(caption, "LiveThinking");
                waiting = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8,
                    Children = { spinner, caption } };
            } else waiting = WorkCaption("No activity was reported by the model.");
            LiveContent.Children.Add(waiting);
        }

        internal void ShowThinking(bool show)
        {
            thinkingRequested = show;
            RefreshThinking();
        }

        void RefreshThinking()
        {
            var show = thinkingRequested && visibleActiveTools.Count == 0;
            if (spinner is not null) spinner.IsActive = show;
            waiting.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        }

        internal void SetCall(RunCall call)
        {
            var first = entries.TryAdd(call.Id, call);
            entries[call.Id] = call;
            if (call.Narration is { } narration) {
                if (!live) waiting.Visibility = Visibility.Collapsed;
                if (first) LiveContent.Children.Insert(LiveContent.Children.Count - 1, renderNarration(narration));
                return;
            }
            if (call.Reasoning is not null) {
                if (openReasoning.TryGetValue(call.Id, out var text)) text.Text = call.Reasoning;
                if (first) AddReasoning(call.Id);
                return;
            }
            if (refreshTools.TryGetValue(call.Id, out var refresh)) {
                refresh(call);
                return;
            }

            if (!live) waiting.Visibility = Visibility.Collapsed;
            var status = WorkCaption(Status(call));
            var shownAt = Stopwatch.GetTimestamp();
            if (live && call.Succeeded is null && !call.Stopped) {
                visibleActiveTools.Add(call.Id);
                RefreshThinking();
            }
            status.Margin = new Thickness(6, 0, 8, 0);

            var details = new StackPanel { Spacing = 6 };
            var row = new KronoSection(CallTitle(call), details, status, compact: true);
            AutomationProperties.SetAutomationId(row, "ToolCall-" + call.Id);
            TextBlock? code = null;
            Button? copy = null;
            void RefreshTool(RunCall current) {
                row.SetTitle(CallTitle(current));
                if (visibleActiveTools.Contains(current.Id) && current.Succeeded is not null &&
                    Stopwatch.GetElapsedTime(shownAt) < MinimumToolStatus)
                    _ = FinishStatus(current);
                else UpdateStatus(current);
                if (code is not null) code.Text = current.InputJson ?? (live && !current.Stopped && current.Succeeded is null
                    ? "Waiting for tool input…" : "No complete JSON input was received for this call.");
                if (copy is not null) copy.IsEnabled = current.InputJson is not null;
            }
            async Task FinishStatus(RunCall current)
            {
                var remaining = MinimumToolStatus - Stopwatch.GetElapsedTime(shownAt);
                if (remaining > TimeSpan.Zero) await Task.Delay(remaining);
                if (entries[current.Id] == current) UpdateStatus(current);
            }
            void UpdateStatus(RunCall current)
            {
                status.Text = Status(current);
                if ((current.Succeeded is not null || current.Stopped) && visibleActiveTools.Remove(current.Id))
                    RefreshThinking();
            }
            refreshTools.Add(call.Id, RefreshTool);
            row.Expanding += (_, _) => {
                if (details.Children.Count != 0) return;
                var header = new Grid { ColumnSpacing = 6 };
                header.ColumnDefinitions.Add(new ColumnDefinition());
                header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                header.Children.Add(WorkCaption("Raw JSON"));
                copy = new Button { Content = new SymbolIcon(Symbol.Copy), Width = 28, Height = 28, MinHeight = 0,
                    Padding = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Right };
                KronoInputMotion.AttachFlatHover(copy);
                KronoToolTips.Set(copy, "Copy JSON");
                AutomationProperties.SetName(copy, "Copy JSON");
                KronoDesign.WireCopy(copy, () => entries[call.Id].InputJson);
                Grid.SetColumn(copy, 1);
                header.Children.Add(copy);
                details.Children.Add(header);
                code = new TextBlock { FontFamily = KronoDesign.CodeFont, FontSize = KronoDesign.CodeSize,
                    TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FlowDirection = FlowDirection.LeftToRight };
                AutomationProperties.SetAutomationId(code, "ToolInput-" + call.Id);
                details.Children.Add(new ScrollViewer { Content = code, MaxHeight = 240, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
                RefreshTool(entries[call.Id]);
            };
            LiveContent.Children.Insert(LiveContent.Children.Count - 1, row);
        }

        void AddReasoning(string id)
        {
            if (!live) waiting.Visibility = Visibility.Collapsed;
            var body = new StackPanel();
            var row = new KronoSection("Reasoning", body, compact: true);
            AutomationProperties.SetAutomationId(row, "ModelReasoningBlock");
            row.Expanding += (_, _) => {
                if (openReasoning.ContainsKey(id)) return;
                var text = new TextBlock { Text = entries[id].Reasoning, TextWrapping = TextWrapping.Wrap,
                    IsTextSelectionEnabled = true };
                AutomationProperties.SetAutomationId(text, "ModelReasoningText");
                openReasoning.Add(id, text);
                body.Children.Add(live ? text : new ScrollViewer { Content = text, MaxHeight = 240, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
            };
            LiveContent.Children.Insert(LiveContent.Children.Count - 1, row);
            row.IsExpanded = true;
        }

        string CallTitle(RunCall call)
        {
            var action = call.Name switch {
                "run_command" => "Run command",
                "read_file" => "Read file",
                "write_file" => "Write file",
                "list_directory" or "list_files" => "List files",
                _ => call.Name.Replace('_', ' ')
            };
            var target = call.Target?.Split(['\r', '\n'], 2)[0].Trim();
            if (target is not null && call.Name is "read_file" or "write_file" or "list_files" or "list_directory")
                target = DisplayProjectPath(target);
            if (string.IsNullOrEmpty(target)) return action;
            if (target.Length > 130) target = target[..129] + "…";
            return action + " · " + target;
        }

        string DisplayProjectPath(string target)
        {
            if (projectDirectories.Length == 0 || target == "[redacted]") return target;
            try {
                var absolute = Path.GetFullPath(target.Length == 0 ? "." : target, projectDirectories[0]);
                foreach (var directory in projectDirectories.OrderByDescending(path => path.Length)) {
                    var relative = Path.GetRelativePath(directory, absolute);
                    if (Path.IsPathRooted(relative) || relative == ".." ||
                        relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)) continue;
                    var root = Path.TrimEndingDirectorySeparator(directory);
                    var name = Path.GetFileName(root);
                    if (name.Length == 0) name = root;
                    return relative == "." ? name : Path.Combine(name, relative);
                }
            } catch (ArgumentException) { }
            return target;
        }

        static string Status(RunCall call) => call.Succeeded switch { true => "Done", false => "Failed", _ => call.Stopped ? "Stopped" : "In progress" };
    }
}
