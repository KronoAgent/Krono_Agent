using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace Krono_Agent;

public static partial class NativeMarkdown
{
    internal const string LiveEditorSetting = "native.liveMarkdown";
    internal const string SendShortcutSetting = "native.sendShortcut";
    static readonly ConditionalWeakTable<TextBox, LiveEditor> liveEditors = new();

    internal static FrameworkElement Editor(TextBox input, Workspace workspace, Func<bool>? pasteImage = null, Func<Task>? sendMessage = null)
        => liveEditors.GetValue(input, field => new(field, workspace, pasteImage, sendMessage)).View;

    internal static string SendShortcut(Workspace workspace) => workspace.Setting(SendShortcutSetting) switch {
        "Ctrl+Enter" => "Ctrl+Enter",
        "None" => "None",
        _ => "Enter"
    };

    internal static void Focus(TextBox input)
    {
        if (liveEditors.TryGetValue(input, out var editor) && editor.Rich.Visibility == Visibility.Visible)
            editor.Rich.Focus(FocusState.Programmatic);
        else input.Focus(FocusState.Programmatic);
    }

    internal static void Clear(TextBox input)
    {
        if (liveEditors.TryGetValue(input, out var editor)) editor.Clear();
        else input.Text = "";
        KronoInputUndo.Reset(input);
    }

    internal static void RestoreDraft(TextBox input, string draft)
    {
        if (liveEditors.TryGetValue(input, out var editor)) editor.RestoreDraft(draft);
        else {
            input.Text = draft;
            input.Select(draft.Length, 0);
        }
        KronoInputUndo.Reset(input);
    }

    internal static void ShowSaved(TextBox input)
    {
        if (liveEditors.TryGetValue(input, out var editor)) editor.ShowSaved();
    }

    internal static void RefreshEditors(Workspace workspace)
    {
        foreach (var (_, editor) in liveEditors)
            if (ReferenceEquals(editor.Workspace, workspace) && editor.View.IsLoaded) editor.RefreshMode();
    }

    sealed class LiveEditor
    {
        readonly TextBox source;
        MarkdownDecoration[] decorations = [];
        string parsedSource = "";
        string? formattedText;
        string? directedText;
        HashSet<MarkdownDecoration> shownMarkers = [];
        bool hadDecorations;
        int? pendingSpaceCaret;
        double formattedSize;
        string formattedFont = "";
        bool syncing, showingSaved, formatQueued, selecting, composing;
        readonly KronoInputUndo history = new();
        public Workspace Workspace { get; }
        public Grid View { get; } = new();
        public RichEditBox Rich { get; }

        public LiveEditor(TextBox input, Workspace workspace, Func<bool>? pasteImage, Func<Task>? sendMessage)
        {
            source = input;
            Workspace = workspace;
            // Keep word-boundary autocorrection from repositioning the caret after Space.
            source.IsSpellCheckEnabled = false;
            source.IsTextPredictionEnabled = false;
            Rich = new RichEditBox {
                Header = input.Header, PlaceholderText = input.PlaceholderText,
                TextWrapping = input.TextWrapping, MinHeight = input.MinHeight, MaxHeight = input.MaxHeight,
                Padding = new Thickness(12, 8, 12, 8), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
                FlowDirection = input.FlowDirection, IsEnabled = input.IsEnabled,
                HorizontalTextAlignment = TextAlignment.DetectFromContent, TextReadingOrder = TextReadingOrder.DetectFromContent,
                HorizontalAlignment = input.HorizontalAlignment, VerticalAlignment = input.VerticalAlignment,
                VerticalContentAlignment = VerticalAlignment.Top,
                IsSpellCheckEnabled = false, IsTextPredictionEnabled = false,
                InputScope = new InputScope { Names = { new InputScopeName(InputScopeNameValue.Default) } },
                Visibility = Visibility.Collapsed
            };
            AutomationProperties.SetAutomationId(Rich, AutomationProperties.GetAutomationId(input));
            AutomationProperties.SetName(Rich, input.Header?.ToString() ?? input.PlaceholderText);
            void AlignEditor()
            {
                var empty = source.Text.Length == 0;
                Rich.HorizontalTextAlignment = empty ? TextAlignment.Left : TextAlignment.DetectFromContent;
                Rich.TextReadingOrder = empty ? TextReadingOrder.UseFlowDirection : TextReadingOrder.DetectFromContent;
            }
            AlignEditor();
            Rich.GettingFocus += (_, _) => {
                AlignEditor();
                if (source.Text.Length == 0) ApplyParagraphDirections(Rich, "", null);
            };
            void Paint()
            {
                Rich.Background = KronoDesign.ThemeBrush("KronoInputFace", Rich.ActualTheme);
                Rich.BorderBrush = KronoDesign.ThemeBrush("KronoInputRim", Rich.ActualTheme);
            }
            KronoInputMotion.Attach(Rich, animatePress: input is not KronoTextBox { PressMotionEnabled: false });
            KronoInputMotion.RegisterPaletteRefresh(Rich, () => { formattedFont = ""; QueueFormat(); });
            Rich.ActualThemeChanged += (_, _) => { Paint(); formattedFont = ""; QueueFormat(); };
            Paint();
            View.Children.Add(source);
            View.Children.Add(Rich);
            View.Loaded += (_, _) => RefreshMode();
            View.Unloaded += (_, _) => { selecting = composing = false; };
            source.TextChanged += (_, _) => {
                AlignEditor();
                if (syncing) return;
                history.Clear();
                if (Rich.Visibility == Visibility.Visible) SetDocument();
            };
            source.IsEnabledChanged += (_, _) => Rich.IsEnabled = source.IsEnabled;
            Rich.TextChanged += (_, _) => {
                if (syncing || composing || Rich.Visibility != Visibility.Visible) return;
                SyncSource();
            };
            void SyncSource()
            {
                Rich.Document.GetText(TextGetOptions.UseLf, out var raw);
                var text = Normalize(raw);
                if (text != Normalize(source.Text)) {
                    history.Record(CaptureEdit(), text);
                    syncing = true;
                    try { source.Text = text.Length <= source.MaxLength || source.MaxLength == 0 ? text : text[..source.MaxLength]; }
                    finally { syncing = false; }
                    if (Normalize(source.Text) != text) SetDocument();
                }
                QueueFormat();
            }
            // Keep native hit testing and IME composition on the same layout until the gesture commits.
            Rich.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, args) =>
            {
                selecting = args.GetCurrentPoint(Rich).Properties.IsLeftButtonPressed || args.Pointer.IsInContact;
                history.BreakGroup();
            }), true);
            void FinishSelection() { selecting = false; QueueFormat(); }
            Rich.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, _) => FinishSelection()), true);
            Rich.PointerCaptureLost += (_, _) => FinishSelection();
            Rich.PointerCanceled += (_, _) => FinishSelection();
            Rich.TextCompositionStarted += (_, _) => {
                composing = true;
                history.Separate(CaptureEdit());
            };
            Rich.TextCompositionEnded += (_, _) => { composing = false; SyncSource(); };
            Rich.PreviewKeyDown += (_, args) => {
                if (composing || Rich.IsReadOnly || !KronoInputUndo.IsVerticalCaretKey(args.Key)) return;
                var selection = Rich.Document.Selection;
                if (selection.StartPosition != selection.EndPosition) return;
                var up = args.Key == VirtualKey.Up;
                var before = selection.StartPosition;
                var moved = up ? selection.MoveUp(TextRangeUnit.Line, 1, false) : selection.MoveDown(TextRangeUnit.Line, 1, false);
                if (moved == 0 || selection.StartPosition == before) {
                    if (up) selection.StartOf(TextRangeUnit.Story, false);
                    else selection.EndOf(TextRangeUnit.Story, false);
                }
                selection.ScrollIntoView(PointOptions.Start);
                args.Handled = true;
            };
            if (sendMessage is not null) {
                var sourceComposing = false;
                source.TextCompositionStarted += (_, _) => sourceComposing = true;
                source.TextCompositionEnded += (_, _) => sourceComposing = false;
                source.LostFocus += (_, _) => sourceComposing = false;
                View.PreviewKeyDown += async (_, args) => {
                    if (args.Key != VirtualKey.Enter || KronoInputUndo.KeyDown(VirtualKey.Menu)) return;
                    var rich = Rich.Visibility == Visibility.Visible;
                    if (rich ? Rich.IsReadOnly || composing : source.IsReadOnly || sourceComposing) return;
                    var shift = KronoInputUndo.KeyDown(VirtualKey.Shift);
                    var control = KronoInputUndo.KeyDown(VirtualKey.Control);
                    if (!shift && SendShortcut(workspace) == (control ? "Ctrl+Enter" : "Enter")) {
                        args.Handled = true;
                        if (!args.KeyStatus.WasKeyDown) await sendMessage();
                    } else if (shift || control) {
                        args.Handled = true;
                        // WinUI's rich editor can produce a soft break for Shift+Enter.
                        // Insert the same line break in the draft as an ordinary Enter.
                        if (rich) ReplaceEdit(CaptureEdit(), "\r");
                        else {
                            var trailingLength = source.Text.Length - source.SelectionStart - source.SelectionLength;
                            source.SelectedText = "\r\n";
                            source.Select(source.Text.Length - trailingLength, 0);
                        }
                    }
                };
            }
            Rich.SelectionChanged += (_, _) => { if (!syncing) QueueFormat(); };
            Rich.GotFocus += (_, _) => {
                if (showingSaved) {
                    showingSaved = false;
                    // Let pointer or keyboard focus finish positioning the selection before changing editors.
                    Rich.DispatcherQueue.TryEnqueue(RefreshMode);
                } else QueueFormat();
            };
            Rich.LostFocus += (_, _) => QueueFormat();
            history.BindShortcuts(Rich, () => !Rich.IsReadOnly, CaptureEdit, step => {
                syncing = true;
                try { source.Text = step.Text; }
                finally { syncing = false; }
                SetDocument(step.Start, step.End);
            });
            KronoInputUndo.Bind(Rich, Windows.System.VirtualKey.V, Windows.System.VirtualKeyModifiers.Control, () => !Rich.IsReadOnly, () => {
                if (!KronoInputUndo.TryReadClipboard(out var clipboard)) return pasteImage?.Invoke() == true;
                _ = PasteText(clipboard, CaptureEdit());
                return true;
            });
            Rich.PreviewKeyDown += (_, args) => {
                if (Rich.IsReadOnly || composing) return;
                var before = CaptureEdit();
                if (before.Start != before.End && args.Key is Windows.System.VirtualKey.Back or Windows.System.VirtualKey.Delete &&
                    !KronoInputUndo.KeyDown(Windows.System.VirtualKey.Shift) &&
                    !KronoInputUndo.KeyDown(Windows.System.VirtualKey.Control) &&
                    !KronoInputUndo.KeyDown(Windows.System.VirtualKey.Menu)) {
                    args.Handled = true;
                    ReplaceEdit(before, "");
                    return;
                }
                history.PrepareKey(before, args.Key);
            };
            Rich.Paste += (_, args) => {
                if (!KronoInputUndo.TryReadClipboard(out var clipboard)) {
                    args.Handled = pasteImage?.Invoke() == true;
                    return;
                }
                args.Handled = true;
                _ = PasteText(clipboard, CaptureEdit());
            };
            async Task PasteText(DataPackageView clipboard, KronoInputUndo.State before)
            {
                try {
                    var text = Normalize(await clipboard.GetTextAsync()).Replace('\n', '\r');
                    if (!Rich.IsEnabled || Rich.IsReadOnly || Rich.Visibility != Visibility.Visible ||
                        Normalize(source.Text) != before.Text) return;
                    ReplaceEdit(before, text);
                } catch (System.Runtime.InteropServices.COMException) { }
            }

            void ReplaceEdit(KronoInputUndo.State before, string text)
            {
                history.Separate(before);
                syncing = true;
                try {
                    Rich.Document.GetRange(before.Start, before.End).SetText(TextSetOptions.Unhide | TextSetOptions.Unlink, text);
                    var caret = before.Start + text.Length;
                    Rich.Document.Selection.SetRange(caret, caret);
                } finally { syncing = false; }
                SyncSource();
            }
        }

        KronoInputUndo.State CaptureEdit()
        {
            var selection = Rich.Document.Selection;
            return new(Normalize(source.Text), selection.StartPosition, selection.EndPosition);
        }

        public void ShowSaved()
        {
            if (Workspace.Setting(LiveEditorSetting) == "true" || string.IsNullOrEmpty(source.Text)) return;
            showingSaved = true;
            RefreshMode();
        }

        public void Clear()
        {
            syncing = true;
            try { source.Text = ""; }
            finally { syncing = false; }
            history.Clear();
            if (Rich.Visibility == Visibility.Visible) SetDocument(0, 0);
        }

        public void RestoreDraft(string draft)
        {
            selecting = composing = showingSaved = false;
            syncing = true;
            try {
                source.Text = draft;
                source.Select(draft.Length, 0);
            } finally { syncing = false; }
            history.Clear();
            RefreshMode();
            var end = Normalize(draft).Length;
            if (Rich.Visibility == Visibility.Visible) SetDocument(end, end);
        }

        public void RefreshMode()
        {
            var live = Workspace.Setting(LiveEditorSetting) == "true";
            if (live) showingSaved = false;
            var enabled = live || showingSaved;
            Rich.IsReadOnly = showingSaved || source.IsReadOnly;
            if (enabled == (Rich.Visibility == Visibility.Visible)) return;
            var focus = enabled ? source.FocusState != FocusState.Unfocused : Rich.FocusState != FocusState.Unfocused;
            if (enabled) {
                var raw = source.Text;
                var start = Normalize(raw[..source.SelectionStart]).Length;
                var end = Normalize(raw[..(source.SelectionStart + source.SelectionLength)]).Length;
                Rich.Visibility = Visibility.Visible;
                source.Visibility = Visibility.Collapsed;
                SetDocument(start, end);
                if (focus && !showingSaved) Rich.Focus(FocusState.Programmatic);
            } else {
                var selection = Rich.Document.Selection;
                var start = SourceOffset(source.Text, selection.StartPosition);
                var end = SourceOffset(source.Text, selection.EndPosition);
                source.Visibility = Visibility.Visible;
                Rich.Visibility = Visibility.Collapsed;
                if (focus) source.Focus(FocusState.Programmatic);
                source.Select(start, end - start);
            }
        }

        void SetDocument(int? selectionStart = null, int? selectionEnd = null)
        {
            syncing = true;
            try {
                var text = Normalize(source.Text);
                var selection = Rich.Document.Selection;
                var start = Math.Clamp(selectionStart ?? selection.StartPosition, 0, text.Length);
                var end = Math.Clamp(selectionEnd ?? selection.EndPosition, start, text.Length);
                // RichEdit positions count one character per paragraph break, like the parser’s LF source.
                Rich.Document.SetText(TextSetOptions.Unhide | TextSetOptions.Unlink, text.Replace('\n', '\r'));
                formattedText = null;
                directedText = null;
                pendingSpaceCaret = null;
                selection.SetRange(start, end);
            } finally { syncing = false; }
            QueueFormat();
        }

        void QueueFormat()
        {
            if (!View.IsLoaded || Rich.Visibility != Visibility.Visible || formatQueued || composing || selecting) return;
            formatQueued = Rich.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => {
                formatQueued = false;
                ApplyFormat();
            });
        }

        void ApplyFormat()
        {
            if (syncing || selecting || composing || !View.IsLoaded || Rich.Visibility != Visibility.Visible) return;
            var document = Rich.Document;
            var text = Normalize(source.Text);
            var font = KronoDesign.TextFont.Source;
            var size = KronoDesign.TextSize;
            var selection = document.Selection;
            var start = selection.StartPosition;
            var end = selection.EndPosition;
            var selectionOptions = selection.Options;
            var editing = !showingSaved && Rich.FocusState != FocusState.Unfocused;
            if (text != parsedSource) {
                var previous = decorations;
                decorations = ReadDecorations(text);
                var added = text.Length - parsedSource.Length;
                var at = FindSpaceInsertion(parsedSource, text, added);
                if (at >= 0) {
                    if (formattedText == parsedSource && formattedFont == font && formattedSize == size &&
                        TryKeepSpaceFormatting(previous, at, added))
                        formattedText = text;
                    if (editing && start == end) pendingSpaceCaret = start;
                } else pendingSpaceCaret = null;
                parsedSource = text;
            }
            // Leave the visible caret with RichEdit after the key press. Repaint on the next
            // non-space edit, a deliberate selection change, or focus loss.
            if (editing && start == end && pendingSpaceCaret == start) return;
            pendingSpaceCaret = null;
            var revealed = editing
                ? decorations.Where(span => start == end
                    ? span.Start <= start && start < span.End
                    : span.Start < end && span.End > start).ToHashSet()
                : [];
            var updateStyles = text != formattedText || formattedFont != font || formattedSize != size;
            if (!updateStyles && directedText == text && shownMarkers.SetEquals(revealed)) return;

            syncing = true;
            document.BatchDisplayUpdates();
            try {
                if (directedText != text) {
                    ApplyParagraphDirections(Rich, text, directedText);
                    directedText = text;
                }
                var baseline = document.GetDefaultCharacterFormat();
                if (formattedFont != font || formattedSize != size) {
                    // RichEdit uses font family names. Bundled XAML font URIs include a family after '#'.
                    baseline.Name = FontName(font);
                    baseline.Size = (float)(size * .75);
                    document.SetDefaultCharacterFormat(baseline);
                    formattedSize = size;
                    formattedFont = font;
                }
                if (updateStyles && text.Length > 0 && (decorations.Length > 0 || formattedText is null || hadDecorations)) {
                    baseline.Hidden = FormatEffect.Off;
                    baseline.Bold = baseline.Italic = baseline.Strikethrough = FormatEffect.Off;
                    baseline.Underline = UnderlineType.None;
                    document.GetRange(0, text.Length).CharacterFormat = baseline;
                }
                foreach (var span in decorations) {
                    if (updateStyles) {
                        var format = document.GetRange(span.ContentStart, span.ContentEnd).CharacterFormat;
                        switch (span.Kind) {
                            case "bold": format.Bold = FormatEffect.On; break;
                            case "italic": format.Italic = FormatEffect.On; break;
                            case "bold-italic": format.Bold = format.Italic = FormatEffect.On; break;
                            case "underline": format.Underline = UnderlineType.Single; break;
                            case "strike": format.Strikethrough = FormatEffect.On; break;
                            case "code": format.Name = FontName(KronoDesign.CodeFont.Source); break;
                            case "heading":
                                format.Bold = FormatEffect.On;
                                format.Size = (float)((size + (7 - span.Level) * 2) * .75);
                                break;
                        }
                    }
                    var visible = revealed.Contains(span);
                    if (!updateStyles && visible == shownMarkers.Contains(span)) continue;
                    var hidden = visible ? FormatEffect.Off : FormatEffect.On;
                    if (span.Start < span.ContentStart)
                        document.GetRange(span.Start, span.ContentStart).CharacterFormat.Hidden = hidden;
                    if (span.ContentEnd < span.End)
                        document.GetRange(span.ContentEnd, span.End).CharacterFormat.Hidden = hidden;
                }
                shownMarkers = revealed;
                formattedText = text;
                hadDecorations = decorations.Length > 0;
            } finally {
                document.ApplyDisplayUpdates();
                if (selection.StartPosition != start || selection.EndPosition != end) selection.SetRange(start, end);
                if (selection.Options != selectionOptions) selection.Options = selectionOptions;
                if (start == end && selection.CharacterFormat.Hidden == FormatEffect.On) selection.CharacterFormat.Hidden = FormatEffect.Off;
                syncing = false;
            }
        }

        // RichEdit keeps range formatting while inserting spaces. If the Markdown did not
        // change, keep that layout so the caret retains its affinity in bidirectional text.
        static int FindSpaceInsertion(string before, string after, int added)
        {
            if (added <= 0) return -1;
            var at = 0;
            while (at < before.Length && before[at] == after[at]) at++;
            return after.AsSpan(at, added).IndexOfAnyExcept(' ') < 0 &&
                before.AsSpan(at).SequenceEqual(after.AsSpan(at + added)) ? at : -1;
        }

        bool TryKeepSpaceFormatting(MarkdownDecoration[] previous, int at, int added)
        {
            if (previous.Length != decorations.Length) return false;
            var mappedVisible = new HashSet<MarkdownDecoration>();
            for (var i = 0; i < previous.Length; i++) {
                var span = previous[i];
                if (span.Start < at && at <= span.ContentStart || span.ContentEnd <= at && at < span.End)
                    return false;
                var shifted = span with {
                    Start = span.Start >= at ? span.Start + added : span.Start,
                    ContentStart = span.ContentStart >= at ? span.ContentStart + added : span.ContentStart,
                    ContentEnd = span.ContentEnd > at ? span.ContentEnd + added : span.ContentEnd,
                    End = span.End > at ? span.End + added : span.End
                };
                if (shifted != decorations[i]) return false;
                if (shownMarkers.Contains(span)) mappedVisible.Add(shifted);
            }
            shownMarkers = mappedVisible;
            return true;
        }
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool GetStringTypeW(uint type, string text, int length, [Out] ushort[] classes);

    static void ApplyParagraphDirections(RichEditBox editor, string text, string? previous)
    {
        var document = editor.Document;
        const uint bidiClass = 2;
        const ushort leftToRight = 1, rightToLeft = 2;
        var first = 0;
        var last = text.Length;
        if (previous is not null) {
            var limit = Math.Min(previous.Length, text.Length);
            while (first < limit && text[first] == previous[first]) first++;
            var previousEnd = previous.Length;
            while (last > first && previousEnd > first && text[last - 1] == previous[previousEnd - 1]) { last--; previousEnd--; }
            first = first == 0 ? 0 : text.LastIndexOf('\n', first - 1) + 1;
            var paragraphEnd = text.IndexOf('\n', last);
            last = paragraphEnd < 0 ? text.Length : paragraphEnd;
        }
        var workingText = text[first..last];
        var classes = new ushort[workingText.Length];
        if (workingText.Length > 0 && !GetStringTypeW(bidiClass, workingText, workingText.Length, classes)) return;
        for (var start = first; start <= last;) {
            var end = text.IndexOf('\n', start);
            if (end < 0) end = text.Length;
            var rtl = false;
            for (var index = start; index < end; index++) {
                var directionClass = classes[index - first];
                if (directionClass != leftToRight && directionClass != rightToLeft) continue;
                rtl = directionClass == rightToLeft;
                break;
            }
            var format = document.GetRange(start, end).ParagraphFormat;
            var direction = rtl ? FormatEffect.On : FormatEffect.Off;
            var alignment = rtl ? ParagraphAlignment.Right : ParagraphAlignment.Left;
            if (format.RightToLeft != direction) format.RightToLeft = direction;
            if (format.Alignment != alignment) format.Alignment = alignment;
            start = end + 1;
        }
    }

    static string Normalize(string text) => text.Replace("\r\n", "\n").Replace('\r', '\n');

    static int SourceOffset(string source, int offset)
    {
        int index = 0;
        while (offset-- > 0 && index < source.Length) {
            if (source[index] == '\r' && index + 1 < source.Length && source[index + 1] == '\n') index++;
            index++;
        }
        return index;
    }
    static string FontName(string source) => source[(source.LastIndexOf('#') + 1)..];

    sealed record MarkdownDecoration(int Start, int ContentStart, int ContentEnd, int End, string Kind, int Level = 0);

    static MarkdownDecoration[] ReadDecorations(string text)
    {
        var spans = new List<MarkdownDecoration>();
        void Add(int start, int contentStart, int contentEnd, int end, string kind, int level = 0)
        {
            if (start >= 0 && start <= contentStart && contentStart < contentEnd && contentEnd <= end && end <= text.Length)
                spans.Add(new(start, contentStart, contentEnd, end, kind, level));
        }

        void ReadInlines(ContainerInline container)
        {
            var underlines = new Stack<HtmlInline>();
            foreach (var inline in container) {
                var start = inline.Span.Start;
                var end = inline.Span.End + 1;
                switch (inline) {
                    case EmphasisInline emphasis:
                        var count = emphasis.DelimiterCount;
                        var kind = emphasis.DelimiterChar switch {
                            '+' => "underline", '~' => "strike",
                            _ => count switch { 1 => "italic", 2 => "bold", _ => "bold-italic" }
                        };
                        Add(start, start + count, end - count, end, kind);
                        break;
                    case CodeInline code:
                        Add(start, start + code.DelimiterCount, end - code.DelimiterCount, end, "code");
                        break;
                    case LinkInline { IsImage: false, FirstChild: { } first, LastChild: { } last }:
                        Add(start, first.Span.Start, last.Span.End + 1, end, "underline");
                        break;
                    case HtmlInline html when html.Tag.Equals("<u>", StringComparison.OrdinalIgnoreCase):
                        underlines.Push(html);
                        break;
                    case HtmlInline html when html.Tag.Equals("</u>", StringComparison.OrdinalIgnoreCase) && underlines.TryPop(out var open):
                        Add(open.Span.Start, open.Span.End + 1, start, end, "underline");
                        break;
                }
                if (inline is ContainerInline nested) ReadInlines(nested);
            }
        }

        void ReadBlocks(ContainerBlock blocks)
        {
            foreach (var block in blocks) {
                if (block is HeadingBlock { Inline: { FirstChild: { } first, LastChild: { } last } } heading)
                    Add(heading.Span.Start, first.Span.Start, last.Span.End + 1, heading.Span.End + 1, "heading", heading.Level);
                if (block is FencedCodeBlock fence) {
                    var start = fence.Span.Start;
                    var end = Math.Min(text.Length, fence.Span.End + 1);
                    if (start >= 0 && end > start) {
                        var firstLine = text.IndexOf('\n', start, end - start);
                        var lastLine = text.LastIndexOf('\n', end - 1, end - start);
                        if (firstLine >= 0 && lastLine > firstLine && text.AsSpan(lastLine + 1, end - lastLine - 1).TrimStart().StartsWith(new string(fence.FencedChar, 3)))
                            Add(start, firstLine + 1, lastLine, end, "code");
                    }
                }
                if (block is LeafBlock { Inline: { } inlines }) ReadInlines(inlines);
                else if (block is ContainerBlock nested) ReadBlocks(nested);
            }
        }
        ReadBlocks(Markdig.Markdown.Parse(text, Pipeline));
        return spans.ToArray();
    }
}
