using Markdig;
using Markdig.Extensions.Alerts;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Documents;
using Microsoft.UI.Xaml.Media;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Windows.ApplicationModel.DataTransfer;

namespace Krono_Agent;

public static partial class NativeMarkdown
{
    static readonly MarkdownPipeline Pipeline = new MarkdownPipelineBuilder().UseAdvancedExtensions().UseAlertBlocks().Build();
    static readonly Regex CodeTokens = new(
        """(?<comment>//[^\n]*|#[^\n]*)|(?<literal>"(?:\\.|[^"\\])*"|'(?:\\.|[^'\\])*')|(?<keyword>\b(?:const|let|var|function|class|return|if|else|for|while|import|from|export|public|private|async|await|def|true|false|null|None|new|using|void|int|string)\b)|(?<number>\b\d+(?:\.\d+)?\b)""",
        RegexOptions.NonBacktracking | RegexOptions.CultureInvariant);
    public static RichTextBlock Render(string source, string textFont, double textSize, string codeFont, double codeSize,
        string palette, FrameworkElement widthSource, double inset = 0)
        => RenderBlocks(Parse(source), textFont, textSize, codeFont, codeSize, palette, widthSource, inset);

    internal static MarkdownDocument Parse(string source) => Markdig.Markdown.Parse(source, Pipeline);

    static string BoxText(RichTextBlock body) =>
        string.Join("\n\n", body.Blocks.OfType<Paragraph>().Select(paragraph => InlineText(paragraph.Inlines)));

    static string InlineText(InlineCollection inlines) => string.Concat(inlines.Select(inline => inline switch {
        Run run => run.Text,
        LineBreak => "\n",
        Span span => InlineText(span.Inlines),
        InlineUIContainer { Child: StackPanel frame }
            when frame.Children.FirstOrDefault() is Border { Child: StackPanel contents } &&
                 contents.Children.LastOrDefault() is RichTextBlock body => BoxText(body),
        _ => ""
    }));

    internal sealed class StreamingBox
    {
        internal RichTextBlock? Root;
        internal StackPanel? Contents;
        internal TextBlock? Heading;
        internal string? Kind;
        internal string? Code;
    }

    internal static void ReplaceRenderedBlocks(RichTextBlock target, RichTextBlock source)
    {
        var blocks = source.Blocks.ToArray();
        source.Blocks.Clear();
        target.Blocks.Clear();
        foreach (var block in blocks) target.Blocks.Add(block);
    }

    internal static RichTextBlock RenderBlocks(IEnumerable<Markdig.Syntax.Block> blocks, string textFont, double textSize, string codeFont, double codeSize,
        string palette, FrameworkElement widthSource, double inset = 0, StreamingBox? streamingBox = null)
    {
        var resolvedCodeFont = KronoDesign.ResolveFont(codeFont);
        SolidColorBrush? comment = null, literal = null, number = null, keyword = null;
        static SolidColorBrush Ink(byte red, byte green, byte blue) => new(Windows.UI.Color.FromArgb(255, red, green, blue));
        Run CodeRun(string text, SolidColorBrush? color = null)
        {
            var run = new Run { Text = text, FontFamily = resolvedCodeFont, FontSize = codeSize };
            Typography.SetStandardLigatures(run, false);
            Typography.SetContextualLigatures(run, false);
            Typography.SetDiscretionaryLigatures(run, false);
            Typography.SetContextualAlternates(run, false);
            if (color is not null) run.Foreground = color;
            return run;
        }
        var output = new RichTextBlock { IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap, FontFamily = KronoDesign.ResolveFont(textFont), FontSize = textSize, LineHeight = textSize * 1.7 };
        var boxes = new List<(Border Box, double Inset)>();
        void AddBox(RichTextBlock body, string title, string automationId, int depth, bool alert, string? code = null)
        {
            if (streamingBox is { Root: { } root, Contents: { } cached, Heading: { } label } && streamingBox.Kind == automationId) {
                label.Text = title;
                var previousBody = (RichTextBlock)cached.Children[1];
                if (code is not null) {
                    if (streamingBox.Code != code) {
                        ReplaceRenderedBlocks(previousBody, body);
                    }
                    AutomationProperties.SetName(previousBody, title);
                } else {
                    AutomationProperties.SetAutomationId(body, automationId);
                    AutomationProperties.SetName(body, title);
                    KronoDesign.ColorAssistantMessage(body);
                    cached.Children[1] = body;
                }
                streamingBox.Code = code;
                output = root;
                return;
            }
            var contents = new StackPanel { Spacing = 4 };
            var header = new Grid { ColumnSpacing = 6 };
            header.ColumnDefinitions.Add(new ColumnDefinition());
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var heading = new TextBlock { Text = title, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
            header.Children.Add(heading);
            var copy = new Button { Width = 28, Height = 28, Content = new SymbolIcon(Symbol.Copy) };
            KronoInputMotion.StyleButton(copy);
            var copyLabel = alert ? "Copy callout" : "Copy code";
            AutomationProperties.SetName(copy, copyLabel);
            KronoToolTips.Set(copy, copyLabel);
            copy.Click += (_, _) => {
                var data = new DataPackage();
                data.SetText((streamingBox is null ? code : streamingBox.Code) ?? BoxText((RichTextBlock)contents.Children[1]));
                Clipboard.SetContent(data);
            };
            Grid.SetColumn(copy, 1);
            header.Children.Add(copy);
            contents.Children.Add(header);
            contents.Children.Add(body);
            var box = new Border {
                Child = contents, CornerRadius = new CornerRadius(8), Padding = new Thickness(12, 7, 12, 3),
                BorderThickness = new Thickness(alert ? 3 : 1, 1, 1, 1)
            };
            AutomationProperties.SetAutomationId(body, automationId);
            if (title.Length > 0) AutomationProperties.SetName(body, title);
            void Paint()
            {
                box.Background = KronoDesign.ThemeBrush("KronoSurface", box.ActualTheme);
                box.BorderBrush = KronoDesign.ThemeBrush(alert ? "KronoAccentForeground" : "KronoBorder", box.ActualTheme);
                heading.Foreground = KronoDesign.ThemeBrush("KronoAssistantText", box.ActualTheme);
            }
            boxes.Add((box, inset + depth * 18 + 1));
            box.Loaded += (_, _) => Paint();
            box.ActualThemeChanged += (_, _) => Paint();
            KronoDesign.ColorAssistantMessage(body);
            var frame = new StackPanel { Children = { box, new Border { Height = 12, IsHitTestVisible = false } } };
            var paragraph = new Paragraph { Margin = new Thickness(depth * 18, 4, 0, 8) };
            paragraph.Inlines.Add(new InlineUIContainer { Child = frame });
            output.Blocks.Add(paragraph);
            if (streamingBox is not null) {
                streamingBox.Root = output;
                streamingBox.Contents = contents;
                streamingBox.Heading = heading;
                streamingBox.Kind = automationId;
                streamingBox.Code = code;
            }
        }

        void AddBlocks(IEnumerable<Markdig.Syntax.Block> children, int depth = 0, string? marker = null)
        {
            void AddListMarker(Paragraph? paragraph = null)
            {
                if (marker is null) return;
                if (paragraph is null) {
                    paragraph = new Paragraph { Margin = new Thickness(depth * 18, 0, 0, 0) };
                    output.Blocks.Add(paragraph);
                }
                paragraph.Inlines.Add(new Run { Text = marker });
                marker = null;
            }
            foreach (var block in children) {
                if (block is not LeafBlock || block is CodeBlock or ThematicBreakBlock) AddListMarker();
                if (block is ListBlock list) {
                    var ordinal = long.TryParse(list.OrderedStart, NumberStyles.None, CultureInfo.InvariantCulture, out var start) ? start : 1;
                    foreach (var item in list.OfType<ListItemBlock>())
                        AddBlocks(item, depth + 1, list.IsOrdered ? (ordinal++).ToString(CultureInfo.InvariantCulture) + ". " : "• ");
                } else if (block is AlertBlock alert) {
                    var kind = alert.Kind.ToString().ToLowerInvariant();
                    var title = System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(kind);
                    // The callout body starts inside the list indentation, padding and border.
                    var body = RenderBlocks(alert, textFont, textSize, codeFont, codeSize, palette, widthSource, inset + depth * 18 + 29);
                    AddBox(body, title, "MarkdownCallout", depth, true);
                } else if (block is CodeBlock code) {
                    var paragraph = new Paragraph { Margin = new Thickness(0, 0, 0, 4) };
                    var body = new RichTextBlock { IsTextSelectionEnabled = true, TextWrapping = TextWrapping.Wrap,
                        FlowDirection = FlowDirection.LeftToRight,
                        FontFamily = resolvedCodeFont, FontSize = codeSize, LineHeight = codeSize * 1.5 };
                    body.Blocks.Add(paragraph);
                    var content = code.Lines.ToString();
                    if (content.Length > 40_000) {
                        paragraph.Inlines.Add(CodeRun(content));
                    } else {
                        var position = 0;
                        foreach (Match token in CodeTokens.Matches(content)) {
                            if (token.Index > position) paragraph.Inlines.Add(CodeRun(content[position..token.Index]));
                            var color = token.Groups["comment"].Success ? comment ??= Ink(126, 148, 137)
                                : token.Groups["literal"].Success ? literal ??= Ink(143, 215, 199)
                                : token.Groups["number"].Success ? number ??= Ink(225, 169, 112)
                                : keyword ??= palette switch { "halloween" => Ink(245, 158, 80), "mint" => Ink(79, 183, 159), _ => Ink(161, 138, 215) };
                            paragraph.Inlines.Add(CodeRun(token.Value, color));
                            position = token.Index + token.Length;
                        }
                        if (position < content.Length) paragraph.Inlines.Add(CodeRun(content[position..]));
                    }
                    AddBox(body, (code as FencedCodeBlock)?.Info ?? "", "MarkdownCodeBox", depth, false, content);
                } else if (block is LeafBlock leaf) {
                    var paragraph = new Paragraph { Margin = new Thickness(depth * 18, 0, 0, 8) };
                    AddListMarker(paragraph);
                    if (leaf.Inline is not null) AddInlines(leaf.Inline, paragraph.Inlines);
                    else paragraph.Inlines.Add(new Run { Text = leaf.Lines.ToString() });
                    if (block is HeadingBlock heading) { paragraph.FontSize = textSize + (7 - heading.Level) * 2; paragraph.FontWeight = Microsoft.UI.Text.FontWeights.SemiBold; }
                    output.Blocks.Add(paragraph);
                } else if (block is ThematicBreakBlock) {
                    var paragraph = new Paragraph(); paragraph.Inlines.Add(new Run { Text = "────────────────────────" }); output.Blocks.Add(paragraph);
                } else if (block is ContainerBlock container) AddBlocks(container, depth);
            }
            AddListMarker();
        }
        void AddInlines(ContainerInline container, InlineCollection target)
        {
            var underlines = new Stack<InlineCollection>();
            foreach (var inline in container) {
                switch (inline) {
                    case HtmlInline html when html.Tag.Equals("<u>", StringComparison.OrdinalIgnoreCase):
                        var underline = new Underline();
                        target.Add(underline);
                        underlines.Push(target);
                        target = underline.Inlines;
                        break;
                    case HtmlInline html when html.Tag.Equals("</u>", StringComparison.OrdinalIgnoreCase) && underlines.TryPop(out var parent):
                        target = parent;
                        break;
                    case LiteralInline literal: target.Add(new Run { Text = literal.Content.ToString() }); break;
                    case CodeInline code: target.Add(new Run { Text = code.Content, FontFamily = resolvedCodeFont, FontSize = codeSize }); break;
                    case LineBreakInline: target.Add(new LineBreak()); break;
                    case LinkInline link when !link.IsImage && Uri.TryCreate(link.Url, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http":
                        var hyperlink = new Hyperlink(); AddInlines(link, hyperlink.Inlines); hyperlink.Click += (_, _) => Process.Start(new ProcessStartInfo(uri.ToString()) { UseShellExecute = true }); target.Add(hyperlink); break;
                    case EmphasisInline emphasis:
                        Span span = emphasis.DelimiterChar switch {
                            '+' => new Underline(),
                            '~' => new Span { TextDecorations = Windows.UI.Text.TextDecorations.Strikethrough },
                            _ => emphasis.DelimiterCount >= 2 ? new Bold() : new Italic()
                        }; AddInlines(emphasis, span.Inlines); target.Add(span); break;
                    case ContainerInline nested: AddInlines(nested, target); break;
                    default: target.Add(new Run { Text = inline.ToString() ?? "" }); break;
                }
            }
        }
        AddBlocks(blocks);
        if (boxes.Count > 0) {
            void FitBoxes(double width)
            {
                foreach (var (box, boxInset) in boxes)
                    box.Width = Math.Max(0, Math.Floor(width - boxInset));
            }
            void OnWidthChanged(object sender, SizeChangedEventArgs args)
            {
                if (args.PreviousSize.Width != args.NewSize.Width) FitBoxes(args.NewSize.Width);
            }
            FitBoxes(widthSource.ActualWidth);
            output.Loaded += (_, _) => {
                FitBoxes(widthSource.ActualWidth);
                widthSource.SizeChanged += OnWidthChanged;
            };
            output.Unloaded += (_, _) => widthSource.SizeChanged -= OnWidthChanged;
        }
        return output;
    }
}
