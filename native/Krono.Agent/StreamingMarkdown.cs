using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Automation;

namespace Krono_Agent;

internal sealed class StreamingMarkdown : Grid
{
    readonly StackPanel blocks = new();
    readonly ContentControl tail = new() { HorizontalContentAlignment = HorizontalAlignment.Stretch };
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
            }
            if (stable > renderedBlocks) {
                blocks.Children.Insert(blocks.Children.Count - 1, Render(document.Skip(renderedBlocks).Take(stable - renderedBlocks)));
                renderedBlocks = stable;
            }
            tail.Content = document.Count > stable ? Render(document.Skip(stable)) : null;
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, afterLayout.Invoke);
        } catch (Exception) {
            // Keep the latest text visible even if a partial block could not be rendered.
            if (IsLoaded) {
                while (blocks.Children.Count > 1) blocks.Children.RemoveAt(0);
                renderedBlocks = 0;
                tail.Content = new TextBlock { Text = source, TextWrapping = TextWrapping.Wrap };
            }
        } finally { rendering = false; }
    }

    FrameworkElement Render(IEnumerable<Markdig.Syntax.Block> source)
    {
        var rendered = NativeMarkdown.RenderBlocks(source, KronoDesign.TextFont.Source, KronoDesign.TextSize,
            KronoDesign.CodeFont.Source, KronoDesign.CodeSize, palette, widthSource, inset);
        KronoDesign.ColorAssistantMessage(rendered);
        AutomationProperties.SetAutomationId(rendered, "StreamingMarkdownBlock");
        return rendered;
    }
}
