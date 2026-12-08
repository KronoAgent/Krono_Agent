using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Hosting;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.UI.ViewManagement;

namespace Krono_Agent;

public sealed partial class MainPage
{
    readonly Dictionary<Border, DispatcherTimer> noticeTimers = [];

    void HideError()
    {
        foreach (var timer in noticeTimers.Values) timer.Stop();
        noticeTimers.Clear();
        SuccessNotices.Children.Clear();
        ErrorNotices.Children.Clear();
        ErrorNoticeScroll.Visibility = Visibility.Collapsed;
    }

    internal static string FriendlyError(Exception error, bool truncate = true)
    {
        if (error is OperationCanceledException) return "The operation was cancelled.";
        if (error is TimeoutException) return "The operation timed out. Try again.";
        if (error is System.Net.Http.HttpRequestException { StatusCode: { } status })
            return (int)status switch {
                401 or 403 => "Access denied. Check your credentials and permissions.",
                404 => "The requested resource is unavailable. Check the address or model.",
                429 => "The service is rate-limiting requests. Try again shortly.",
                >= 500 => "The service is temporarily unavailable. Try again shortly.",
                _ => "The service could not complete the request."
            };
        var message = error.Message.Trim();
        if (error is System.Text.Json.JsonException || message.Length == 0 || message.Contains('{') || message.StartsWith('[') ||
            message.Contains("Required at", StringComparison.OrdinalIgnoreCase))
            return "The service returned an unexpected response. Check the connection and try again.";
        return truncate && message.Length > 240 ? message[..239] + "…" : message;
    }

    static string? ErrorDetail(Exception error) => error switch {
        AgentRequestException request => request.Detail,
        System.Net.Http.HttpRequestException { StatusCode: { } status } => $"HTTP {(int)status}",
        _ => null
    };

    public void Error(Exception error) => ShowNotice(FriendlyError(error, truncate: false), success: false, details: ErrorDetail(error));

    void ShowNotice(string message, bool success = true, string? details = null)
    {
        if (XamlRoot is null) return;
        if (!success) { ShowPersistentError(message, details); return; }
        if (SuccessNotices.Children.Count >= 5 && SuccessNotices.Children[0] is Border oldest) RemoveNotice(oldest);
        var ink = new SolidColorBrush(ActualTheme == ElementTheme.Light
            ? Windows.UI.Color.FromArgb(255, 23, 97, 62)
            : Windows.UI.Color.FromArgb(255, 132, 230, 177));
        var accent = ink.Color;
        var background = ((SolidColorBrush)KronoDesign.ThemeBrush("KronoSurface", ActualTheme)).Color;
        static byte Tint(byte surface, byte ink) => (byte)((surface * 4 + ink) / 5);
        var fill = Windows.UI.Color.FromArgb(255, Tint(background.R, accent.R), Tint(background.G, accent.G), Tint(background.B, accent.B));
        var label = new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
        if (!new AccessibilitySettings().HighContrast)
            label.Foreground = KronoDesign.ThemeBrush("KronoHintText", ActualTheme);
        AutomationProperties.SetLiveSetting(label, AutomationLiveSetting.Polite);
        var row = new Grid { ColumnSpacing = 10 };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.ColumnDefinitions.Add(new ColumnDefinition());
        row.Children.Add(new SymbolIcon(Symbol.Accept) { Foreground = ink, VerticalAlignment = VerticalAlignment.Center });
        Grid.SetColumn(label, 1);
        row.Children.Add(label);
        var surface = new Border {
            Child = row, CornerRadius = new CornerRadius(14), Padding = new Thickness(16, 10, 16, 11),
            Background = new SolidColorBrush(fill), BackgroundSizing = BackgroundSizing.OuterBorderEdge,
            BorderBrush = ink, BorderThickness = new Thickness(1)
        };
        AutomationProperties.SetAutomationId(label, "SuccessNotice");
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        timer.Tick += (_, _) => { timer.Stop(); AnimateNotice(surface, () => RemoveNotice(surface)); };
        noticeTimers.Add(surface, timer);
        SuccessNotices.Children.Add(surface);
        AnimateNotice(surface);
        FrameworkElementAutomationPeer.CreatePeerForElement(label)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        timer.Start();
    }

    sealed class ErrorNoticeCard : Grid
    {
        protected override AutomationPeer OnCreateAutomationPeer() => new FrameworkElementAutomationPeer(this);
    }

    void ShowPersistentError(string message, string? details)
    {
        var host = ErrorNotices;
        if (host.Children.OfType<ErrorNoticeCard>().Any(item => Equals(item.Tag, (message, details)))) return;
        var fullText = details is null ? message : message + "\n\n" + details;
        var content = new StackPanel { Spacing = 6 };
        var surface = new Border { Child = content, CornerRadius = new CornerRadius(12),
            Padding = new Thickness(14, 8, 14, 12), BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 48, 33, 42)),
            BorderBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 117, 76, 88)) };
        var notice = new ErrorNoticeCard { Tag = (message, details), Children = { surface } };
        var icon = new FontIcon { Glyph = "\uEA39", FontSize = 16,
            FontFamily = new FontFamily("Segoe Fluent Icons"), VerticalAlignment = VerticalAlignment.Center,
            Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 155, 164)) };
        AutomationProperties.SetAutomationId(notice, "ErrorNotice");
        AutomationProperties.SetName(notice, "Error");
        var header = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        header.Children.Add(icon);
        header.Children.Add(new TextBlock { Text = "Error", FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
        content.Children.Add(header);
        const int previewLimit = 420;
        var label = new TextBlock { Text = fullText.Length > previewLimit ? fullText[..(previewLimit - 1)] + "…" : fullText,
            TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
        AutomationProperties.SetAutomationId(label, "ErrorMessage");
        AutomationProperties.SetLiveSetting(label, AutomationLiveSetting.Assertive);
        content.Children.Add(label);
        var copy = HistoryAction("Copy error", new SymbolIcon(Symbol.Copy), () => {
            var clipboard = new DataPackage();
            clipboard.SetText(fullText);
            Clipboard.SetContent(clipboard);
        });
        AutomationProperties.SetAutomationId(copy, "CopyError");
        header.Children.Add(copy);
        if (fullText.Length > previewLimit) {
            var full = new TextBlock { Text = fullText,
                TextWrapping = TextWrapping.Wrap, IsTextSelectionEnabled = true };
            AutomationProperties.SetAutomationId(full, "ErrorDetails");
            content.Children.Add(new KronoSection("More info", full, compact: true));
        }
        var closing = false;
        var close = HistoryAction("Close", new SymbolIcon(Symbol.Cancel), () => {
            if (closing) return;
            closing = true;
            AnimateNotice(notice, () => {
                host.Children.Remove(notice);
                if (host.Children.Count == 0) ErrorNoticeScroll.Visibility = Visibility.Collapsed;
            });
        });
        AutomationProperties.SetAutomationId(close, "CloseButton");
        header.Children.Add(close);
        void ApplyTextColor() {
            var color = notice.ActualTheme == ElementTheme.Light
                ? Windows.UI.Color.FromArgb(255, 247, 228, 232)
                : Windows.UI.Color.FromArgb(255, 255, 255, 255);
            var foreground = new SolidColorBrush(color);
            foreach (var text in KronoInputMotion.Descendants(content).OfType<TextBlock>()) text.Foreground = foreground;
            foreach (var button in new[] { copy, close }) button.Foreground = foreground;
        }
        notice.ActualThemeChanged += (_, _) => ApplyTextColor();
        notice.Loaded += (_, _) => ApplyTextColor();
        host.Children.Insert(0, notice);
        ErrorNoticeScroll.Visibility = Visibility.Visible;
        AnimateNotice(notice);
        FrameworkElementAutomationPeer.CreatePeerForElement(label)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    void RemoveNotice(Border surface)
    {
        if (!noticeTimers.Remove(surface, out var timer)) return;
        timer.Stop();
        SuccessNotices.Children.Remove(surface);
    }

    void AnimateNotice(FrameworkElement surface, Action? dismissed = null)
    {
        if (!new UISettings().AnimationsEnabled) { dismissed?.Invoke(); return; }
        var entering = dismissed is null;
        ElementCompositionPreview.SetIsTranslationEnabled(surface, true);
        var visual = ElementCompositionPreview.GetElementVisual(surface);
        var compositor = visual.Compositor;
        var fade = compositor.CreateScalarKeyFrameAnimation();
        fade.InsertKeyFrame(0, entering ? 0 : 1);
        fade.InsertKeyFrame(1, entering ? 1 : 0);
        fade.Duration = TimeSpan.FromMilliseconds(165);
        var slide = compositor.CreateVector3KeyFrameAnimation();
        slide.InsertKeyFrame(0, new(0, entering ? -10 : 0, 0));
        slide.InsertKeyFrame(1, new(0, entering ? 0 : -10, 0));
        slide.Duration = fade.Duration;
        var batch = compositor.CreateScopedBatch(CompositionBatchTypes.Animation);
        batch.Completed += (_, _) => dismissed?.Invoke();
        visual.StartAnimation("Opacity", fade);
        visual.StartAnimation("Translation", slide);
        batch.End();
    }
}
