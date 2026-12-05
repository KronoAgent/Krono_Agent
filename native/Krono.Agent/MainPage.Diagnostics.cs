using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Windows.Storage;
using Windows.System;

namespace Krono_Agent;

public sealed partial class MainPage
{
    void AddDiagnosticsSettings(StackPanel panel)
    {
        panel.Children.Add(Heading("Diagnostic logs"));
        panel.Children.Add(new TextBlock { Text = "Review agent runs, provider connection failures, and app errors.", TextWrapping = TextWrapping.Wrap });
        string[] labels = ["Agent activity", "Previous agent activity", "App errors", "Previous app errors"];
        var menu = KronoDesign.CreateMenu();
        var files = new DropDownButton { Content = labels[0], Flyout = menu };
        KronoInputMotion.StyleButton(files);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(files, "DiagnosticLogPicker");
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(files, "Log file");
        var contents = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap,
            FontFamily = KronoDesign.CodeFont, Height = 320, HorizontalAlignment = HorizontalAlignment.Stretch };
        ScrollViewer.SetHorizontalScrollBarVisibility(contents, ScrollBarVisibility.Auto);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(contents, "Log contents");
        var selection = 0;
        var revision = 0;
        async Task ReadLog()
        {
            var request = ++revision;
            var filename = selection < 2 ? "agent-activity.log" : "native-errors.log";
            if (selection % 2 != 0) filename += ".previous";
            try {
                var text = await Task.Run(() => {
                    const int window = 24 * 1024;
                    using var stream = File.Open(Path.Combine(Workspace.Home, filename), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    var truncated = stream.Length > window;
                    if (truncated) stream.Seek(-window, SeekOrigin.End);
                    using var reader = new StreamReader(stream);
                    if (truncated) reader.ReadLine();
                    return (truncated ? "Showing the latest entries. Open the log folder for the full file.\n\n" : "") + reader.ReadToEnd();
                });
                if (request == revision) contents.Text = text;
            } catch (FileNotFoundException) {
                if (request == revision) contents.Text = "No entries in this log yet.";
            } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                if (request == revision) contents.Text = "Krono could not read this log file.";
            }
        }
        for (var index = 0; index < labels.Length; index++) {
            var choice = index;
            var item = new RadioMenuFlyoutItem { Text = labels[choice], GroupName = "DiagnosticLogs", IsChecked = choice == 0 };
            item.Click += async (_, _) => {
                if (selection == choice) return;
                selection = choice;
                files.Content = labels[choice];
                await ReadLog();
            };
            menu.Items.Add(item);
        }
        files.Loaded += async (_, _) => await ReadLog();
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actions.Children.Add(Button("Refresh", async () => await ReadLog()));
        actions.Children.Add(Button("Open log folder", async () => {
            try {
                var folder = await StorageFolder.GetFolderFromPathAsync(Workspace.Home);
                if (!await Launcher.LaunchFolderAsync(folder)) ShowNotice("Krono could not open the log folder.", success: false);
            } catch (Exception error) { Error(error); }
        }));
        panel.Children.Add(files);
        panel.Children.Add(actions);
        panel.Children.Add(contents);
    }
}
