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
        var files = new KronoComboBox { Header = "Log file", ItemsSource = new[] {
            "Agent activity", "Previous agent activity", "App errors", "Previous app errors"
        } };
        var contents = new TextBox { IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.Wrap,
            FontFamily = KronoDesign.CodeFont, Height = 320, HorizontalAlignment = HorizontalAlignment.Stretch };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(contents, "Log contents");
        var selection = 0;
        async Task ReadLog()
        {
            if (files.SelectedIndex < 0) return;
            var revision = ++selection;
            var filename = files.SelectedIndex < 2 ? "agent-activity.log" : "native-errors.log";
            if (files.SelectedIndex % 2 != 0) filename += ".previous";
            try {
                var path = Path.Combine(Workspace.Home, filename);
                using var reader = new StreamReader(File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
                var text = await reader.ReadToEndAsync();
                if (selection == revision) contents.Text = text;
            } catch (FileNotFoundException) {
                if (selection == revision) contents.Text = "No entries in this log yet.";
            } catch (Exception error) when (error is IOException or UnauthorizedAccessException) {
                if (selection == revision) contents.Text = "Krono could not read this log file.";
            }
        }
        files.SelectionChanged += async (_, _) => await ReadLog();
        files.SelectedIndex = 0;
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
