using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.ApplicationModel.DataTransfer;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Krono_Agent;

public sealed partial class MainPage
{
    readonly List<DraftAttachment> attachments = [];
    readonly StackPanel attachmentTray = new() { Orientation = Orientation.Horizontal, Spacing = 8,
        Visibility = Visibility.Collapsed };
    static readonly string[] ImageAttachmentExtensions = [".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp"];
    const int AttachmentCountLimit = 24;
    const int AttachmentTotalLimit = 30_000_000;
    sealed record DraftAttachment(string Name, byte[] Data, string? MediaType, TextAttachment? Text = null, BitmapImage? Preview = null);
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
        return new(name, bytes, "image/png", Preview: preview);
    }

    async Task PickAttachments()
    {
        if (pickingAttachment || workspace.AccountId.Length == 0) return;
        pickingAttachment = true; var generation = sessionGeneration; var target = chatId;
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
            if ((choice == ContentDialogResult.None && !entered) || generation != sessionGeneration || target != chatId) return;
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
            if (generation != sessionGeneration || target != chatId || paths.Length == 0) return;
            if (paths.Length > AttachmentCountLimit - attachments.Count)
                throw new InvalidOperationException("A message can include up to 24 files.");
            var selected = new List<DraftAttachment>();
            long total = attachments.Sum(file => (long)file.Data.Length);
            foreach (var file in paths) {
                var item = await ReadDraftAttachment(file);
                total += item.Data.Length;
                if (total > AttachmentTotalLimit) throw new InvalidOperationException("Attachments can total up to 30 MB per message.");
                selected.Add(item);
            }
            if (generation != sessionGeneration || target != chatId) return;
            AddDraftAttachments(selected);
            attachmentChat = target;
            RenderAttachments();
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
            return new(name, data, mediaType, Preview: preview);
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

    void ClearAttachments() { attachments.Clear(); attachmentChat = null; RenderAttachments(); }

    void RenderAttachments()
    {
        attachmentTray.Children.Clear();
        attachmentTray.Visibility = attachments.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        for (var index = 0; index < attachments.Count; index++) {
            var file = attachments[index];
            var remove = AttachmentRemoveButton("Remove " + file.Name, () => { attachments.Remove(file); RenderAttachments(); });
            if (file.Preview is not null) {
                var preview = new Image { Source = file.Preview, Width = 112, Height = 72, Stretch = Stretch.Uniform };
                AutomationProperties.SetAutomationId(preview, index == 0 || attachments.Take(index).All(item => item.Preview is null)
                    ? "AttachmentImagePreview" : "AttachmentImagePreview" + index);
                AutomationProperties.SetName(preview, file.Name);
                KronoToolTips.Set(preview, file.Name);
                var details = AttachmentLabels(file.Name, 112, wrap: false);
                attachmentTray.Children.Add(AttachmentCard(new StackPanel {
                    Spacing = 4, Children = { preview, details }
                }, remove));
                continue;
            }
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9 };
            content.Children.Add(new SymbolIcon(Symbol.Document) { VerticalAlignment = VerticalAlignment.Center });
            content.Children.Add(AttachmentLabels(file.Name, 230, wrap: true));
            attachmentTray.Children.Add(AttachmentCard(content, remove));
        }
    }

    static StackPanel AttachmentLabels(string name, double width, bool wrap)
    {
        var labels = new StackPanel { Spacing = 2, MaxWidth = width, VerticalAlignment = VerticalAlignment.Center };
        var title = new TextBlock { Text = name, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
            MaxLines = wrap ? 2 : 1, TextTrimming = TextTrimming.CharacterEllipsis };
        KronoToolTips.Set(title, name);
        labels.Children.Add(title);
        labels.Children.Add(new TextBlock { Text = FileAttachmentType(name), FontSize = 12, Opacity = .72 });
        return labels;
    }

    Border AttachmentCard(FrameworkElement content, Button remove)
    {
        var row = new StackPanel { Spacing = 8, Orientation = Orientation.Horizontal };
        row.Children.Add(content);
        row.Children.Add(remove);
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

    static Button AttachmentRemoveButton(string label, Action remove)
    {
        var button = new Button { Width = 24, Height = 24, Content = new SymbolIcon(Symbol.Cancel) };
        AutomationProperties.SetName(button, label);
        KronoToolTips.Set(button, label);
        KronoInputMotion.StyleButton(button);
        button.Click += (_, _) => remove();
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
