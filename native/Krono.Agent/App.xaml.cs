using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.Windows.AppLifecycle;
using System.Security.Cryptography;
using System.Text;

namespace Krono_Agent;
public partial class App : Application
{
    static readonly object faultLock = new();
    MainWindow? window;
    AppInstance? activation;
    public App()
    {
        var english = System.Globalization.CultureInfo.GetCultureInfo("en-US");
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = english;
        System.Globalization.CultureInfo.DefaultThreadCurrentUICulture = english;
        Microsoft.Windows.Globalization.ApplicationLanguages.PrimaryLanguageOverride = "en-US";
        SetThreadPreferredUILanguages(8, "en-US\0", out _);
        UnhandledException += (_, args) => RecordFault("WinUI", args.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, args) => {
            if (args.ExceptionObject is Exception error) RecordFault("Managed runtime", error);
        };
        InitializeComponent();
    }

    internal static void RecordFault(string component, Exception error)
    {
        // Keep stack frames and error types only. Exception messages can contain user inputs or credentials.
        var trace = new System.Diagnostics.StackTrace(error, false).ToString();
        WriteLog("native-errors.log", $"{component}: {error.GetType().Name} (0x{error.HResult:X8})\n{trace}");
    }

    internal static void RecordAgentDiagnostic(string entry) => WriteLog("agent-activity.log", entry);

    static void WriteLog(string name, string entry)
    {
        try {
            lock (faultLock) {
                Directory.CreateDirectory(Workspace.Home);
                var file = Path.Combine(Workspace.Home, name);
                if (File.Exists(file) && new FileInfo(file).Length > 256 * 1024)
                    File.Move(file, file + ".previous", true);
                File.AppendAllText(file, $"[{DateTimeOffset.Now:O}] {entry}\n");
            }
        } catch (Exception loggingError) when (loggingError is IOException or UnauthorizedAccessException) { }
    }
    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern bool SetThreadPreferredUILanguages(uint flags, string languages, out uint count);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern int MessageBoxW(nint window, string text, string caption, uint type);

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        try {
            using var maintenance = File.Open(Path.Combine(AppContext.BaseDirectory, "Krono-Maintenance.lock"),
                FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        } catch (FileNotFoundException) { }
        catch (IOException error) when ((error.HResult & 0xffff) is 32 or 33) {
            MessageBoxW(0, "Krono Agent is being updated or repaired. Open it again when setup finishes.", "Krono Agent", 0x40);
            Exit();
            return;
        }
        var profile = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Workspace.Home)).ToUpperInvariant();
        var key = "Krono-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(profile)).AsSpan(0, 16));
        activation = AppInstance.FindOrRegisterForKey(key);
        if (!activation.IsCurrent) {
            try {
                await activation.RedirectActivationToAsync(AppInstance.GetCurrent().GetActivatedEventArgs());
                Exit();
                return;
            } catch (Exception error) {
                RecordFault("Window activation", error);
                activation = AppInstance.FindOrRegisterForKey(key);
                if (!activation.IsCurrent) { Exit(); return; }
            }
        }
        var dispatcher = DispatcherQueue.GetForCurrentThread();
        activation.Activated += (_, _) => dispatcher.TryEnqueue(() => window?.RestoreFromTray());
        var startInTray = Environment.GetCommandLineArgs().Contains("--tray", StringComparer.Ordinal);
        window = new MainWindow(startInTray);
        if (!startInTray || !window.TryStartInTray()) window.Activate();
    }
}
