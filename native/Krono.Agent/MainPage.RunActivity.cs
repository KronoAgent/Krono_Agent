using System.Diagnostics;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Krono_Agent;

public sealed partial class MainPage
{
    sealed record LineChanges(int Added, int Removed, bool Partial = false);
    readonly DispatcherTimer workClock = new() { Interval = TimeSpan.FromSeconds(1) };
    long workStarted;
    TextBlock? liveDuration;
    TextBlock? liveChanges;
    WorkView? liveWork;
    long WorkSeconds => workStarted == 0 ? 0 : (long)Stopwatch.GetElapsedTime(workStarted).TotalSeconds;

    MenuFlyout WorkspaceMenu()
    {
        var menu = KronoDesign.CreateMenu();
        foreach (var (name, icon) in new[] { ("Tools", Symbol.AllApps), ("Browser", Symbol.World), ("Terminal", Symbol.Document), ("Files", Symbol.Folder) }) {
            var item = new MenuFlyoutItem { Text = name, Icon = new SymbolIcon(icon) };
            item.Click += (_, _) => { try { OpenWorkspace(name); } catch (Exception error) { Error(error); } };
            menu.Items.Add(item);
        }
        return menu;
    }

    void ToggleWorkspace()
    {
        if (!sideOpen) { OpenWorkspace("Tools"); return; }
        if (splitWorkspace is null) { CloseSideChat(animate: true); return; }
        splitWorkspace = null;
        SetSideChatVisible(false, animate: true, clearContent: true);
    }

    StackPanel BuildWorkspacePicker()
    {
        var choices = new StackPanel { Spacing = 8 };
        foreach (var name in new[] { "Browser", "Terminal", "Files" }) {
            var button = Button(name, () => OpenWorkspace(name));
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
        liveWork = new WorkView();
        var section = new KronoSection("Work details", liveWork.LiveContent, liveDuration) { IsExpanded = true };
        AutomationProperties.SetAutomationId(section, "LiveWorkDetails");
        liveChanges = WorkCaption("");
        AutomationProperties.SetAutomationId(liveChanges, "LiveFileChanges");
        messages.Children.Add(section);
        messages.Children.Add(liveChanges);
        RefreshLiveChanges();
        workClock.Start();
    }

    void EndLiveWork()
    {
        workClock.Stop();
        liveDuration = liveChanges = null;
        liveWork = null;
    }

    void RecordRunCall(RunCall call)
    {
        runCalls[call.Id] = call;
        liveWork?.SetCall(call);
    }

    void RefreshLiveChanges()
    {
        if (liveChanges is not { } label) return;
        label.Text = ChangeCaption(runChanges.Count, CurrentRunCounts());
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
        var section = new KronoSection("Work details", body, duration);
        AutomationProperties.SetAutomationId(section, "CompletedWork-" + messageId);
        section.Expanding += (_, _) => {
            if (body.Children.Count != 0) return;
            var view = new WorkView();
            foreach (var call in summary.Calls ?? summary.Actions.Select((name, index) => new RunCall(index.ToString(), name, null, null)).ToArray())
                view.SetCall(call);
            body.Children.Add(view.LiveContent);
        };
        box.Children.Add(section);
    }

    void AddChangeSummary(StackPanel box, RunSummary summary)
    {
        var totals = summary.Totals ?? TotalLineChanges(summary.Changes.Select(CountLineChanges));
        if (summary.Changes.Length == 0) {
            if (summary.Calls is { Length: > 0 }) box.Children.Add(WorkCaption(ChangeCaption(0, totals)));
            return;
        }
        var contents = new StackPanel { Spacing = 4 };
        var section = KronoDesign.Section(ChangeCaption(summary.Changes.Length, totals), contents);
        section.Expanding += (_, _) => {
            if (contents.Children.Count != 0) return;
            foreach (var change in summary.Changes) {
                var name = Path.GetFileName(change.Path);
                var count = CountLineChanges(change);
                var button = Button($"{name}   {LineCaption(count)}", () => {
                    OpenWorkspace("Files", summary.Changes);
                    ShowChange(change);
                });
                KronoToolTips.Set(button, change.Path);
                contents.Children.Add(button);
            }
        };
        box.Children.Add(section);
    }

    static string ChangeCaption(int files, LineChanges count) => $"{(count.Partial ? "Tracked files" : "Changed files")} · {files}   {LineCaption(count)}";
    static string LineCaption(LineChanges count) => $"{(count.Partial ? "≈ " : "")}+{count.Added} −{count.Removed}";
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
        static string[] Lines(string text)
        {
            if (text.Length == 0) return [];
            var normalized = text.ReplaceLineEndings("\n");
            return (normalized.EndsWith('\n') ? normalized[..^1] : normalized).Split('\n');
        }
        var before = Lines(change.Before);
        var after = Lines(change.After);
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
        readonly StackPanel groups = new() { Spacing = 5 };
        readonly TextBlock waiting = WorkCaption("No tool calls yet");
        readonly Dictionary<string, ToolGroup> tools = new();
        internal StackPanel LiveContent { get; } = new() { Spacing = 5 };

        internal WorkView()
        {
            LiveContent.Children.Add(waiting);
            LiveContent.Children.Add(groups);
        }

        internal void SetCall(RunCall call)
        {
            waiting.Visibility = Visibility.Collapsed;
            if (!tools.TryGetValue(call.Name, out var group)) {
                group = new ToolGroup(call.Name.Replace('_', ' '));
                tools.Add(call.Name, group);
                groups.Children.Add(group.Section);
            }
            group.SetCall(call);
        }
    }

    sealed class ToolGroup
    {
        readonly StackPanel calls = new() { Spacing = 5 };
        readonly TextBlock count = WorkCaption("");
        readonly Dictionary<string, RunCall> entries = new();
        readonly Dictionary<string, TextBlock> statuses = new();
        internal KronoSection Section { get; }

        internal ToolGroup(string title)
        {
            count.Margin = new Thickness(0, 0, 8, 0);
            Section = new KronoSection(title, calls, count);
            Section.Expanding += (_, _) => {
                var index = 0;
                foreach (var entry in entries.Values) {
                    index++;
                    if (!statuses.ContainsKey(entry.Id)) AddEntry(entry, index);
                }
            };
        }

        internal void SetCall(RunCall call)
        {
            entries[call.Id] = call;
            count.Text = entries.Count.ToString();
            if (statuses.TryGetValue(call.Id, out var label)) label.Text = Status(call);
            else if (Section.IsExpanded) AddEntry(call, entries.Count);
        }

        void AddEntry(RunCall call, int index)
        {
            var status = WorkCaption(Status(call));
            status.Margin = new Thickness(0, 0, 8, 0);
            statuses.Add(call.Id, status);
            var detail = new StackPanel();
            var item = new KronoSection($"Call {index}", detail, status);
            item.Expanding += (_, _) => {
                if (detail.Children.Count != 0) return;
                detail.Children.Add(new TextBlock { Text = call.Target ?? call.Name.Replace('_', ' '),
                    TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true, FontFamily = KronoDesign.CodeFont });
            };
            calls.Children.Add(item);
        }

        static string Status(RunCall call) => call.Succeeded switch { true => "Done", false => "Failed", _ => "…" };
    }
}
