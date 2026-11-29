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
    readonly List<TextAttachment> attachments = [];
    readonly StackPanel attachmentTray = new() { Orientation = Orientation.Horizontal, Spacing = 8,
        Visibility = Visibility.Collapsed };
    static readonly string[] ImageAttachmentExtensions = [".png", ".jpg", ".jpeg", ".webp", ".gif", ".bmp"];
    sealed record ImageAttachment(string Name, string Base64, BitmapImage Preview);
    string? attachmentChat;
    bool pickingAttachment;
    ImageAttachment? attachedImage;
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
            if (provider != "openai") throw new InvalidOperationException("Choose an OpenAI model that supports images before pasting an image.");
            using var output = new InMemoryRandomAccessStream();
            var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
            if (fallback is not null) {
                encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, fallback.Width, fallback.Height, 96, 96, fallback.Data);
                await encoder.FlushAsync();
            } else {
                using var input = await (await clipboard.GetBitmapAsync()).OpenReadAsync();
                await EncodeAttachmentImage(input, encoder);
            }
            var image = await ReadAttachmentImage("Clipboard image", output);
            if (generation != sessionGeneration || chatId != target) return;
            attachedImage = image;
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

    static async Task<ImageAttachment> ReadAttachmentImage(string name, InMemoryRandomAccessStream output)
    {
        if (output.Size > 4 * 1024 * 1024) throw new InvalidOperationException("Choose a smaller image (up to 4 MB as PNG).");
        using var reader = new DataReader(output.GetInputStreamAt(0));
        await reader.LoadAsync((uint)output.Size);
        var bytes = new byte[(int)output.Size];
        reader.ReadBytes(bytes);
        output.Seek(0);
        var preview = new BitmapImage { DecodePixelWidth = 320 };
        await preview.SetSourceAsync(output);
        return new(name, Convert.ToBase64String(bytes), preview);
    }

    async Task PickAttachments()
    {
        if (pickingAttachment || workspace.AccountId.Length == 0) return;
        pickingAttachment = true; var generation = sessionGeneration; var target = chatId;
        try {
            var path = new KronoTextBox { Header = "Or paste a local file path", MinWidth = 340, PlaceholderText = "C:\\…\\notes.txt" }; AutomationProperties.SetAutomationId(path, "AttachmentPath");
            var content = new StackPanel { Spacing = 10 }; content.Children.Add(new TextBlock { Text = "Attach up to four text files (64 KB each) or an image.", TextWrapping = TextWrapping.Wrap }); content.Children.Add(path);
            var dialog = new KronoDialog {
                XamlRoot = XamlRoot, Title = "Attach files", Content = content,
                PrimaryButtonText = "Browse…", SecondaryButtonText = "Attach path", CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Secondary, IsSecondaryButtonEnabled = false
            };
            path.TextChanged += (_, _) => dialog.IsSecondaryButtonEnabled = !string.IsNullOrWhiteSpace(path.Text);
            dialog.Opened += (_, _) => path.Focus(FocusState.Programmatic);
            var choice = await dialog.ShowAsync();
            if (choice == ContentDialogResult.None || generation != sessionGeneration || target != chatId) return;
            string[] paths;
            if (choice == ContentDialogResult.Primary) {
                var picker = new Windows.Storage.Pickers.FileOpenPicker { SuggestedStartLocation = Windows.Storage.Pickers.PickerLocationId.DocumentsLibrary };
                foreach (var extension in TextAttachment.Extensions.Concat(ImageAttachmentExtensions)) picker.FileTypeFilter.Add(extension);
                WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(MainWindow.Instance!));
                paths = (await picker.PickMultipleFilesAsync()).Select(file => file.Path).ToArray();
            } else {
                var entered = path.Text.Trim().Trim('"');
                if (!Path.IsPathFullyQualified(entered) || entered.StartsWith("\\\\", StringComparison.Ordinal)) throw new InvalidOperationException("Paste the full path of a file on this device.");
                paths = [entered];
            }
            if (generation != sessionGeneration || target != chatId || paths.Length == 0) return;
            var selected = new List<TextAttachment>();
            ImageAttachment? image = null;
            foreach (var file in paths) {
                if (!ImageAttachmentExtensions.Contains(Path.GetExtension(file), StringComparer.OrdinalIgnoreCase)) {
                    if (attachments.Count + selected.Count >= 4)
                        throw new InvalidOperationException("A message can include up to four text files.");
                    selected.Add(await TextAttachment.Read(file));
                    continue;
                }
                if (provider != "openai") throw new InvalidOperationException("Choose an OpenAI model that supports images before attaching an image.");
                if (image is not null) throw new InvalidOperationException("Choose one image per message.");
                var storageFile = await StorageFile.GetFileFromPathAsync(file);
                using var input = await storageFile.OpenReadAsync();
                using var output = new InMemoryRandomAccessStream();
                var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, output);
                await EncodeAttachmentImage(input, encoder);
                image = await ReadAttachmentImage(storageFile.Name, output);
            }
            if (generation != sessionGeneration || target != chatId) return;
            attachmentChat = target;
            attachments.AddRange(selected);
            if (image is not null) attachedImage = image;
            RenderAttachments();
        } finally { pickingAttachment = false; }
    }
    void ClearAttachments() { attachments.Clear(); attachedImage = null; attachmentChat = null; RenderAttachments(); }

    void RenderAttachments()
    {
        attachmentTray.Children.Clear();
        attachmentTray.Visibility = attachments.Count > 0 || attachedImage is not null ? Visibility.Visible : Visibility.Collapsed;
        if (attachedImage is { } image) {
            var preview = new Image { Source = image.Preview, Width = 112, Height = 72, Stretch = Stretch.Uniform };
            AutomationProperties.SetAutomationId(preview, "AttachmentImagePreview");
            AutomationProperties.SetName(preview, image.Name);
            var remove = AttachmentRemoveButton("Remove image", () => { attachedImage = null; RenderAttachments(); });
            attachmentTray.Children.Add(AttachmentCard(preview, remove));
        }
        foreach (var file in attachments) {
            var labels = new StackPanel { Spacing = 2, MaxWidth = 230, VerticalAlignment = VerticalAlignment.Center };
            labels.Children.Add(new TextBlock { Text = file.Name, TextWrapping = TextWrapping.Wrap });
            var type = FileAttachmentType(file.Name);
            labels.Children.Add(new TextBlock { Text = type, FontSize = 12, Opacity = .72 });
            var content = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 9 };
            content.Children.Add(new SymbolIcon(Symbol.Document) { VerticalAlignment = VerticalAlignment.Center });
            content.Children.Add(labels);
            var remove = AttachmentRemoveButton("Remove " + file.Name, () => { attachments.Remove(file); RenderAttachments(); });
            attachmentTray.Children.Add(AttachmentCard(content, remove));
        }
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
        var extension => extension.TrimStart('.').ToUpperInvariant() + " source file"
    };
}
