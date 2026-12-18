using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Controls.Primitives;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Krono_Agent;

public sealed partial class MainPage
{
    readonly List<DraftAttachment> attachments = [];
    readonly Dictionary<DraftAttachment, Border> attachmentCards = new(ReferenceEqualityComparer.Instance);
    readonly StackPanel attachmentTray = new() { Orientation = Orientation.Horizontal, Spacing = 8,
        Visibility = Visibility.Collapsed };
    static readonly string[] ImageAttachmentExtensions = [".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp"];
    const int AttachmentCountLimit = 24;
    const int AttachmentTotalLimit = 30_000_000;
    sealed record DraftAttachment(string Name, byte[] Data, string? MediaType, TextAttachment? Text = null,
        BitmapImage? Preview = null, byte[]? Thumbnail = null);
    sealed record SentAttachment(string Name, byte[]? Thumbnail = null);
    sealed record SentAttachments(string Prompt, SentAttachment[] Files);
    static readonly Regex LegacyAttachment = new(
        "\\n\\n(?:\\*\\*Attached text: `(?<name>[^`\\r\\n]+)`\\*\\*\\n\\n(?<fence>`{3,}|~{3,})\\n[\\s\\S]*?\\n\\k<fence>(?:\\n\\[Text preview shortened; the complete file is available in attachments\\.\\])?|\\[Attached file: (?<name>[^\\r\\n]+)\\])(?=\\n\\n|\\z)",
        RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(100));
    static readonly Dictionary<string, string> DocumentMediaTypes = new(StringComparer.OrdinalIgnoreCase) {
        [".pdf"] = "application/pdf", [".doc"] = "application/msword",
        [".docx"] = "application/vnd.openxmlformats-officedocument.wordprocessingml.document",
        [".rtf"] = "application/rtf", [".odt"] = "application/vnd.oasis.opendocument.text",
        [".xls"] = "application/vnd.ms-excel",
        [".xlsx"] = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
        [".ppt"] = "application/vnd.ms-powerpoint",
        [".pptx"] = "application/vnd.openxmlformats-officedocument.presentationml.presentation",
        [".tsv"] = "text/tab-separated-values"
    };
    string? attachmentChat;
    bool pickingAttachment;
    int draftVersion;

    FrameworkElement CreateAttachmentStrip(StackPanel? cards = null)
    {
        var tray = cards ?? attachmentTray;
        var scroll = new ScrollViewer {
            Content = tray, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollMode = ScrollMode.Enabled, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollMode = ScrollMode.Disabled
        };
        AutomationProperties.SetAutomationId(scroll, cards is null ? "AttachmentScrollViewport" : "SentAttachmentScrollViewport");
        var bar = new ScrollBar {
            Orientation = Orientation.Horizontal, Visibility = Visibility.Collapsed, IsTabStop = false,
            VerticalAlignment = VerticalAlignment.Bottom,
            AllowFocusOnInteraction = false, Style = (Style)Application.Current.Resources["KronoAttachmentScrollBar"]
        };
        AutomationProperties.SetName(bar, "Scroll attachments");
        AutomationProperties.SetAutomationId(bar, cards is null ? "AttachmentScrollBar" : "SentAttachmentScrollBar");
        var strip = new Grid { Children = { scroll, bar } };
        Border? grip = null;
        var syncing = false;
        uint? dragPointer = null;
        double grabOffset = 0;
        void UpdateBar()
        {
            var overflow = scroll.ScrollableWidth;
            bar.Visibility = overflow > 0.5 ? Visibility.Visible : Visibility.Collapsed;
            syncing = true;
            bar.Maximum = overflow;
            bar.ViewportSize = scroll.ViewportWidth;
            bar.SmallChange = 40;
            bar.LargeChange = scroll.ViewportWidth;
            bar.Value = scroll.HorizontalOffset;
            syncing = false;
            if (grip is null || overflow <= 0.5 || bar.ActualWidth <= 0 || scroll.ExtentWidth <= 0) return;
            grip.Width = Math.Min(bar.ActualWidth, Math.Max(24, bar.ActualWidth * scroll.ViewportWidth / scroll.ExtentWidth));
            grip.Margin = new Thickness((bar.ActualWidth - grip.Width) * scroll.HorizontalOffset / overflow, 0, 0, 0);
        }
        bar.Loaded += (_, _) => {
            bar.ApplyTemplate();
            grip = KronoInputMotion.Descendants(bar).OfType<Border>().FirstOrDefault(element => element.Name == "AttachmentScrollGrip");
            UpdateBar();
        };
        bar.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, args) => {
            var point = args.GetCurrentPoint(bar);
            if (grip is null || dragPointer.HasValue ||
                (args.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse && !point.Properties.IsLeftButtonPressed)) return;
            if (point.Position.X < grip.Margin.Left) bar.Value -= bar.LargeChange;
            else if (point.Position.X > grip.Margin.Left + grip.ActualWidth) bar.Value += bar.LargeChange;
            else if (bar.CapturePointer(args.Pointer)) {
                dragPointer = args.Pointer.PointerId;
                grabOffset = point.Position.X - grip.Margin.Left;
            }
            args.Handled = true;
        }), handledEventsToo: true);
        bar.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler((_, args) => {
            if (dragPointer != args.Pointer.PointerId || grip is null) return;
            var travel = bar.ActualWidth - grip.ActualWidth;
            if (travel <= 0) return;
            var fraction = (args.GetCurrentPoint(bar).Position.X - grabOffset) / travel;
            bar.Value = Math.Clamp(fraction, 0, 1) * scroll.ScrollableWidth;
            args.Handled = true;
        }), handledEventsToo: true);
        bar.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler((_, args) => {
            if (dragPointer != args.Pointer.PointerId) return;
            dragPointer = null;
            bar.ReleasePointerCapture(args.Pointer);
            args.Handled = true;
        }), handledEventsToo: true);
        bar.PointerCaptureLost += (_, _) => dragPointer = null;
        bar.ValueChanged += (_, args) => {
            if (!syncing) scroll.ChangeView(args.NewValue, null, null, disableAnimation: true);
        };
        scroll.PointerWheelChanged += (_, args) => {
            var wheel = args.GetCurrentPoint(scroll).Properties;
            if (wheel.IsHorizontalMouseWheel || scroll.ScrollableWidth <= 0.5) return;
            var target = Math.Clamp(scroll.HorizontalOffset - wheel.MouseWheelDelta, 0, scroll.ScrollableWidth);
            if (target != scroll.HorizontalOffset) args.Handled = scroll.ChangeView(target, null, null, disableAnimation: true);
        };
        scroll.ViewChanged += (_, _) => UpdateBar();
        scroll.SizeChanged += (_, _) => UpdateBar();
        tray.SizeChanged += (_, _) => UpdateBar();
        bar.SizeChanged += (_, _) => UpdateBar();
        strip.Loaded += (_, _) => UpdateBar();
        return strip;
    }

    void PasteComposerImage(object sender, TextControlPasteEventArgs args)
    {
        if (TryPasteComposerImage()) args.Handled = true;
    }

    bool TryPasteComposerImage()
    {
        try {
            var clipboard = Clipboard.GetContent();
            if (clipboard.Contains(StandardDataFormats.Text)) return false;
            var hasBitmap = clipboard.Contains(StandardDataFormats.Bitmap);
            var fallback = hasBitmap ? null : ClipboardBitmap.Read();
            if (!hasBitmap && fallback is null) return false;
            _ = AttachClipboardImage(clipboard, fallback);
            return true;
        } catch (Exception error) { Error(error); return true; }
    }

    async Task AttachClipboardImage(DataPackageView clipboard, ClipboardBitmap.Pixels? fallback)
    {
        try {
            var generation = sessionGeneration;
            var target = chatId;
            using var output = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
            if (fallback is not null) {
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, fallback.Width, fallback.Height, 96, 96, fallback.Data);
                await encoder.FlushAsync();
            } else {
                using var input = await (await clipboard.GetBitmapAsync()).OpenReadAsync();
                await EncodeAttachmentImage(input, encoder);
            }
            var image = await ReadAttachmentImage("Clipboard image.png", output);
            if (generation != sessionGeneration || chatId != target) return;
            AddDraftAttachments([image]);
            attachmentChat = target;
            RenderAttachments();
        } catch (Exception error) { Error(error); }
    }
    static async Task EncodeAttachmentImage(IRandomAccessStream input, BitmapEncoder encoder)
    {
        if (input.Size > 32 * 1024 * 1024) throw new InvalidOperationException("The image file is too large.");
        var decoder = await BitmapDecoder.CreateAsync(input);
        if (decoder.PixelWidth > 4096 || decoder.PixelHeight > 4096)
            throw new InvalidOperationException("Choose an image no larger than 4096 × 4096 pixels.");
        using var bitmap = await decoder.GetSoftwareBitmapAsync();
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync();
    }

    static async Task<DraftAttachment> ReadAttachmentImage(string name, InMemoryRandomAccessStream output)
    {
        if (output.Size > TextAttachment.MaxBytes) throw new InvalidOperationException("Choose a smaller image (up to 10 MB as PNG).");
        using var reader = new DataReader(output.GetInputStreamAt(0));
        await reader.LoadAsync((uint)output.Size);
        var bytes = new byte[(int)output.Size];
        reader.ReadBytes(bytes);
        output.Seek(0);
        var preview = new BitmapImage { DecodePixelWidth = 320 };
        await preview.SetSourceAsync(output);
        return new(name, bytes, "image/png", Preview: preview, Thumbnail: await EncodeAttachmentThumbnail(output));
    }

    const string ProjectFileDragFormat = "Krono.ProjectFile";

    static void SetAttachmentDrag(DataPackage data, string path)
    {
        data.RequestedOperation = DataPackageOperation.Copy;
        data.SetData(ProjectFileDragFormat, path);
    }

    void EnableAttachmentDrop(Grid conversation)
    {
        conversation.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        conversation.AllowDrop = true;
        conversation.AddHandler(UIElement.DragOverEvent, new DragEventHandler((_, args) => {
            if (!args.DataView.Contains(StandardDataFormats.StorageItems) && !args.DataView.Contains(ProjectFileDragFormat)) return;
            args.AcceptedOperation = DataPackageOperation.Copy;
            args.DragUIOverride.Caption = "Attach to message";
            args.Handled = true;
        }), true);
        conversation.AddHandler(UIElement.DropEvent, new DragEventHandler(async (_, args) => {
            var projectFile = args.DataView.Contains(ProjectFileDragFormat);
            if (!projectFile && !args.DataView.Contains(StandardDataFormats.StorageItems)) return;
            args.Handled = true;
            args.AcceptedOperation = DataPackageOperation.Copy;
            var deferral = args.GetDeferral();
            var context = AttachmentContext();
            try {
                string[] paths;
                if (projectFile) {
                    if (await args.DataView.GetDataAsync(ProjectFileDragFormat) is not string path ||
                        !Path.IsPathFullyQualified(path)) return;
                    paths = [path];
                } else {
                    paths = (await args.DataView.GetStorageItemsAsync()).OfType<StorageFile>()
                        .Select(file => file.Path).Where(path => !string.IsNullOrEmpty(path)).ToArray();
                }
                await AttachFiles(paths, context);
            } catch (Exception error) {
                if (context == AttachmentContext()) Error(error);
            } finally { deferral.Complete(); }
        }), true);
    }

    (int Session, string? Chat, string? Context, int Draft) AttachmentContext() =>
        (sessionGeneration, chatId, loadedContext, draftVersion);

    async Task AttachFiles(string[] paths, (int Session, string? Chat, string? Context, int Draft) context)
    {
        if (context != AttachmentContext() || paths.Length == 0) return;
        if (paths.Length > AttachmentCountLimit - attachments.Count)
            throw new InvalidOperationException("A message can include up to 24 files.");
        var selected = new List<DraftAttachment>(paths.Length);
        long total = attachments.Sum(file => (long)file.Data.Length);
        foreach (var path in paths) {
            var item = await ReadDraftAttachment(path);
            if (context != AttachmentContext()) return;
            total += item.Data.Length;
            if (total > AttachmentTotalLimit) throw new InvalidOperationException("Attachments can total up to 30 MB per message.");
            selected.Add(item);
        }
        AddDraftAttachments(selected);
        attachmentChat = context.Chat;
        RenderAttachments();
    }

    async Task PickAttachments()
    {
        if (pickingAttachment || workspace.AccountId.Length == 0) return;
        pickingAttachment = true; var context = AttachmentContext();
        try {
            var path = new KronoTextBox { Header = "Or paste one local path per line", AcceptsReturn = true, MinWidth = 340, PlaceholderText = "C:\\…\\notes.txt" }; AutomationProperties.SetAutomationId(path, "AttachmentPath");
            var content = new StackPanel { Spacing = 10 }; content.Children.Add(new TextBlock { Text = "Attach up to 24 files. Up to 10 MB per file and 30 MB per message.", TextWrapping = TextWrapping.Wrap }); content.Children.Add(path);
            var dialog = new KronoDialog {
                XamlRoot = XamlRoot, Title = "Attach files", Content = content,
                PrimaryButtonText = "Browse…", SecondaryButtonText = "Attach path", CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Secondary, IsSecondaryButtonEnabled = false
            };
            path.TextChanged += (_, _) => dialog.IsSecondaryButtonEnabled = !string.IsNullOrWhiteSpace(path.Text);
            var entered = false;
            path.PreviewKeyDown += (_, args) => {
                if (args.Key != Windows.System.VirtualKey.Enter || !dialog.IsSecondaryButtonEnabled ||
                    Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift)
                        .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) return;
                args.Handled = true;
                entered = true;
                dialog.Hide();
            };
            dialog.Opened += (_, _) => path.Focus(FocusState.Programmatic);
            var choice = await dialog.ShowAsync();
            if ((choice == ContentDialogResult.None && !entered) || context != AttachmentContext()) return;
            string[] paths;
            if (choice == ContentDialogResult.Primary) {
                var picker = new Windows.Storage.Pickers.FileOpenPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary };
                picker.FileTypeFilter.Add("*");
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(MainWindow.Instance!));
                paths = (await picker.PickMultipleFilesAsync()).Select(file => file.Path).ToArray();
            } else {
                paths = path.Text.Split(['\r', '\n'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
                    .Select(line => line.Trim('"')).ToArray();
                if (paths.Any(file => !Path.IsPathFullyQualified(file) || file.StartsWith("\\\\", StringComparison.Ordinal)))
                    throw new InvalidOperationException("Paste full paths to files on this device.");
            }
            await AttachFiles(paths, context);
        } finally { pickingAttachment = false; }
    }
    async Task<DraftAttachment> ReadDraftAttachment(string path)
    {
        var name = Path.GetFileName(path);
        var extension = Path.GetExtension(name);
        if (new FileInfo(path).Length > TextAttachment.MaxBytes)
            throw new InvalidOperationException("Each attached file must be 10 MB or smaller.");
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 8192, FileOptions.Asynchronous);
        if (stream.Length > TextAttachment.MaxBytes) throw new InvalidOperationException("Each attached file must be 10 MB or smaller.");
        var data = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(data);
        if (ImageAttachmentExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase)) {
            using var image = new MemoryStream(data).AsRandomAccessStream();
            var preview = new BitmapImage { DecodePixelWidth = 320 };
            await preview.SetSourceAsync(image);
            var mediaType = extension.ToLowerInvariant() switch {
                ".png" => "image/png", ".jpg" or ".jpeg" => "image/jpeg",
                ".webp" => "image/webp", ".gif" => "image/gif", _ => null
            };
            return new(name, data, mediaType, Preview: preview, Thumbnail: await EncodeAttachmentThumbnail(image));
        }
        if (TextAttachment.Extensions.Contains(extension, StringComparer.OrdinalIgnoreCase)) {
            try {
                var text = TextAttachment.Decode(name, data);
                return new(name, data, extension.ToLowerInvariant() switch {
                    ".csv" => "text/csv", ".tsv" => "text/tab-separated-values", _ => "text/plain"
                }, text);
            } catch (InvalidOperationException) {
                return new(name, data, null);
            }
        }
        return new(name, data, DocumentMediaTypes.GetValueOrDefault(extension));
    }

    void AddDraftAttachments(IReadOnlyCollection<DraftAttachment> files)
    {
        if (attachments.Count + files.Count > AttachmentCountLimit)
            throw new InvalidOperationException("A message can include up to 24 files.");
        if (attachments.Sum(file => (long)file.Data.Length) + files.Sum(file => (long)file.Data.Length) > AttachmentTotalLimit)
            throw new InvalidOperationException("Attachments can total up to 30 MB per message.");
        attachments.AddRange(files);
    }

    string? draftKey;
    readonly DispatcherTimer draftSaveTimer = new() { Interval = TimeSpan.FromMilliseconds(450) };
    readonly Dictionary<string, DraftAttachment[]> draftFiles = new();

    void SaveComposerDraft()
    {
        draftSaveTimer.Stop();
        if (draftKey is not { } key) return;
        if (composer.Text.Length > 0) workspace.SetSetting(key, composer.Text);
        else workspace.Execute("DELETE FROM settings WHERE key=$p0", key);
        if (attachments.Count == 0) draftFiles.Remove(key);
        else draftFiles[key] = attachments.ToArray();
    }

    void SwitchComposerDraft(string? project)
    {
        var next = $"native.draft.{workspace.AccountId}." + (chatId is null ? "new." + project : "chat." + chatId);
        if (draftKey == next) return;
        SaveComposerDraft();
        draftVersion++;
        ClearAttachments();
        draftKey = next;
        NativeMarkdown.RestoreDraft(composer, workspace.Setting(next));
        draftSaveTimer.Stop();
        if (draftFiles.Remove(next, out var files)) {
            AddDraftAttachments(files);
            attachmentChat = chatId;
            RenderAttachments();
        }
    }

    void ClearAttachments()
    {
        attachments.Clear();
        attachmentCards.Clear();
        attachmentChat = null;
        attachmentTray.Children.Clear();
        attachmentTray.Visibility = Visibility.Collapsed;
    }

    static async Task<byte[]> EncodeAttachmentThumbnail(IRandomAccessStream input)
    {
        input.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(input);
        var scale = Math.Min(1, 192d / Math.Max(decoder.PixelWidth, decoder.PixelHeight));
        var width = Math.Max(1u, (uint)(decoder.PixelWidth * scale));
        var height = Math.Max(1u, (uint)(decoder.PixelHeight * scale));
        var pixels = await decoder.GetPixelDataAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight,
            new BitmapTransform { ScaledWidth = width, ScaledHeight = height },
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage);
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
        encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Straight, width, height, 96, 96, pixels.DetachPixelData());
        await encoder.FlushAsync();
        using var reader = new DataReader(output.GetInputStreamAt(0));
        await reader.LoadAsync((uint)output.Size);
        var thumbnail = new byte[(int)output.Size];
        reader.ReadBytes(thumbnail);
        return thumbnail;
    }

    static SentAttachments? ReadSentAttachments(string text, string? display)
    {
        if (display is not null) {
            try { return JsonSerializer.Deserialize<SentAttachments>(display); }
            catch (JsonException) { }
        }
        if (!text.Contains("\n\n**Attached text: ", StringComparison.Ordinal) &&
            !text.Contains("\n\n[Attached file: ", StringComparison.Ordinal)) return null;
        try {
            var files = new List<SentAttachment>();
            var start = text.Length;
            var end = 0;
            foreach (Match match in LegacyAttachment.Matches(text)) {
                if (match.Index != end) { files.Clear(); start = match.Index; }
                files.Add(new(match.Groups["name"].Value));
                end = match.Index + match.Length;
            }
            if (end != text.Length || files.Count == 0 || files.Count > AttachmentCountLimit) return null;
            var prompt = text[..start];
            return new(prompt == "Review the attached files." ? "" : prompt, files.ToArray());
        } catch (RegexMatchTimeoutException) { return null; }
    }

    FrameworkElement CreateSentAttachmentStrip(SentAttachment[] files)
    {
        var tray = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        foreach (var file in files) {
            FrameworkElement leading = new SymbolIcon(Symbol.Document);
            if (file.Thumbnail is { Length: > 0 } thumbnail) {
                var preview = AttachmentPreview(file.Name);
                AutomationProperties.SetAutomationId(preview, "SentAttachmentImagePreview");
                preview.Loaded += DecodePreview;
                async void DecodePreview(object sender, RoutedEventArgs args)
                {
                    preview.Loaded -= DecodePreview;
                    try {
                        using var stream = new MemoryStream(thumbnail).AsRandomAccessStream();
                        var source = new BitmapImage();
                        await source.SetSourceAsync(stream);
                        preview.Source = source;
                    } catch (Exception) { }
                }
                leading = preview;
            }
            tray.Children.Add(AttachmentCard(leading, AttachmentLabels(file.Name)));
        }
        return CreateAttachmentStrip(tray);
    }

    static Image AttachmentPreview(string name, BitmapImage? source = null)
    {
        var image = new Image { Source = source, Width = 88, Height = 56, Stretch = Stretch.Uniform };
        AutomationProperties.SetName(image, name);
        KronoToolTips.Set(image, name);
        return image;
    }

    void RenderAttachments()
    {
        attachmentTray.Visibility = attachments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        for (var index = 0; index < attachments.Count; index++) {
            var file = attachments[index];
            if (attachmentCards.ContainsKey(file)) continue;
            var remove = AttachmentRemoveButton("Remove " + file.Name);
            FrameworkElement leading;
            if (file.Preview is not null) {
                leading = AttachmentPreview(file.Name, file.Preview);
            } else leading = new SymbolIcon(Symbol.Document);
            var card = AttachmentCard(leading, AttachmentLabels(file.Name), remove);
            card.Loaded += AnimateAttachmentIn;
            remove.Click += async (_, _) => {
                remove.IsEnabled = false;
                attachments.RemoveAt(attachments.FindIndex(item => ReferenceEquals(item, file)));
                attachmentCards.Remove(file);
                RefreshAttachmentPreviewIds();
                await KronoDesign.FadeItemOut(card);
                attachmentTray.Children.Remove(card);
                if (attachmentTray.Children.Count == 0) attachmentTray.Visibility = Visibility.Collapsed;
            };
            attachmentCards.Add(file, card);
            attachmentTray.Children.Add(card);
        }
        RefreshAttachmentPreviewIds();
    }

    void RefreshAttachmentPreviewIds()
    {
        var first = true;
        for (var index = 0; index < attachments.Count; index++) {
            if (attachmentCards[attachments[index]].Child is not Grid row || row.Children[0] is not Image preview) continue;
            AutomationProperties.SetAutomationId(preview, first ? "AttachmentImagePreview" : "AttachmentImagePreview" + index);
            first = false;
        }
    }

    static void AnimateAttachmentIn(object sender, RoutedEventArgs args)
    {
        if (sender is not FrameworkElement card) return;
        card.Loaded -= AnimateAttachmentIn;
        if (new Windows.UI.ViewManagement.UISettings().AnimationsEnabled) KronoDesign.SlideItemIn(card);
    }

    static StackPanel AttachmentLabels(string name)
    {
        var labels = new StackPanel { Spacing = 2, MaxWidth = 230, VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock { Text = name, TextWrapping = TextWrapping.Wrap,
            MaxLines = 2, TextTrimming = TextTrimming.CharacterEllipsis };
        KronoToolTips.Set(title, name);
        labels.Children.Add(title);
        labels.Children.Add(new TextBlock { Text = FileAttachmentType(name), FontSize = 12, Opacity = .72 });
        return labels;
    }

    Border AttachmentCard(FrameworkElement leading, StackPanel labels, Button? remove = null)
    {
        var row = new Grid { ColumnSpacing = 8, MinHeight = 56 };
        for (var column = 0; column < (remove is null ? 2 : 3); column++)
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        leading.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(labels, 1);
        row.Children.Add(leading);
        row.Children.Add(labels);
        if (remove is not null) {
            Grid.SetColumn(remove, 2);
            row.Children.Add(remove);
        }
        var card = new Border {
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8), VerticalAlignment = VerticalAlignment.Center, Child = row
        };
        void Repaint() {
            card.Background = KronoDesign.ThemeBrush("KronoSurface", ActualTheme);
            card.BorderBrush = KronoDesign.ThemeBrush("KronoBorder", ActualTheme);
        }
        Repaint();
        KronoInputMotion.RegisterPaletteRefresh(card, Repaint);
        card.ActualThemeChanged += (_, _) => Repaint();
        return card;
    }

    static Button AttachmentRemoveButton(string label)
    {
        var button = new Button { Width = 24, Height = 24, Content = new SymbolIcon(Symbol.Cancel),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(button, label);
        KronoToolTips.Set(button, label);
        KronoInputMotion.StyleButton(button);
        return button;
    }

    static string FileAttachmentType(string name) => Path.GetExtension(name).ToLowerInvariant() switch {
        ".txt" => "Plain text",
        ".md" or ".markdown" => "Markdown document",
        ".csv" => "CSV table",
        ".log" => "Log file",
        ".jsonl" => "JSON Lines data",
        ".json" => "JSON data",
        ".xml" => "XML document",
        ".yaml" or ".yml" => "YAML configuration",
        ".toml" => "TOML configuration",
        ".html" => "HTML document",
        ".css" => "CSS stylesheet",
        ".svg" => "SVG source",
        ".pdf" => "PDF document",
        ".png" => "PNG image",
        ".jpg" or ".jpeg" => "JPEG image",
        ".webp" => "WebP image",
        ".gif" => "GIF image",
        ".bmp" => "Bitmap image",
        ".doc" or ".docx" or ".odt" or ".rtf" => "Document",
        ".xls" or ".xlsx" or ".tsv" => "Spreadsheet",
        ".ppt" or ".pptx" => "Presentation",
        var extension => extension.Length == 0 ? "File" : extension.TrimStart('.').ToUpperInvariant() + " file"
    };
}
