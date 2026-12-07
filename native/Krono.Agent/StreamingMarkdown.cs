using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;

namespace Krono_Agent;

internal sealed class StreamingMarkdown : Grid
{
    readonly StackPanel blocks = new();
    ContentControl tail = NewTail();
    NativeMarkdown.StreamingBox? tailBox;
    readonly string palette;
    readonly FrameworkElement widthSource;
    readonly double inset;
    int renderedBlocks;
    bool rendering;

    internal StreamingMarkdown(string palette, FrameworkElement widthSource, double inset = 0)
    {
        this.palette = palette;
        this.widthSource = widthSource;
        this.inset = inset;
        blocks.Children.Add(tail);
        Children.Add(blocks);
    }

    internal bool CanUpdate => !rendering;

    internal async void Update(string source, Action afterLayout)
    {
        rendering = true;
        try {
            var document = await Task.Run(() => NativeMarkdown.Parse(source));
            if (!IsLoaded) return;
            // While text is appended, only the last Markdown block is normally open.
            // Final rendering reparses the complete answer, including forward references.
            var stable = Math.Max(0, document.Count - 1);
            if (stable < renderedBlocks) {
                while (blocks.Children.Count > 1) blocks.Children.RemoveAt(0);
                renderedBlocks = 0;
                tailBox = null;
                tail.Content = null;
            }
            if (stable > renderedBlocks && tail.Content is not null) {
                UpdateTail(document[renderedBlocks++]);
                tailBox = null;
                tail = NewTail();
                blocks.Children.Add(tail);
            }
            if (stable > renderedBlocks) {
                blocks.Children.Insert(blocks.Children.Count - 1, Render(document.Skip(renderedBlocks).Take(stable - renderedBlocks)));
                renderedBlocks = stable;
            }
            if (document.Count > stable) UpdateTail(document[stable]);
            else {
                tailBox = null;
                tail.Content = null;
            }
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, afterLayout.Invoke);
        } catch (Exception) {
            // Keep the latest text visible even if a partial block could not be rendered.
            if (IsLoaded) {
                while (blocks.Children.Count > 1) blocks.Children.RemoveAt(0);
                renderedBlocks = 0;
                tailBox = null;
                tail.Content = new TextBlock { Text = source, TextWrapping = TextWrapping.Wrap };
            }
        } finally { rendering = false; }
    }

    static ContentControl NewTail() => new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };

    void UpdateTail(Markdig.Syntax.Block block)
    {
        var kind = block switch {
            Markdig.Extensions.Alerts.AlertBlock => "MarkdownCallout",
            Markdig.Syntax.CodeBlock => "MarkdownCodeBox",
            _ => null
        };
        if (kind is null) tailBox = null;
        else if (tailBox?.Kind != kind) tailBox = new NativeMarkdown.StreamingBox();
        var next = Render(new[] { block }, tailBox);
        if (!ReferenceEquals(next, tail.Content)) tail.Content = next;
    }

    FrameworkElement Render(IEnumerable<Markdig.Syntax.Block> source, NativeMarkdown.StreamingBox? box = null)
    {
        var existing = box?.Root;
        var rendered = NativeMarkdown.RenderBlocks(source, KronoDesign.TextFont.Source, KronoDesign.TextSize,
            KronoDesign.CodeFont.Source, KronoDesign.CodeSize, palette, widthSource, inset, box);
        if (ReferenceEquals(existing, rendered)) return rendered;
        KronoDesign.ColorAssistantMessage(rendered);
        AutomationProperties.SetAutomationId(rendered, "StreamingMarkdownBlock");
        return rendered;
    }
}
