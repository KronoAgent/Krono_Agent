using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace Krono_Agent;

public sealed partial class MainPage
{
    const string ReleaseRoot = "https://github.com/KronoAgent/Krono_Agent/releases";
    const string InstallerName = "Krono-Agent-Setup-x64.exe";
    static readonly HttpClient UpdateHttp = new() { Timeout = TimeSpan.FromSeconds(30) };
    readonly DispatcherTimer updateTimer = new() { Interval = TimeSpan.FromHours(4) };
    readonly DispatcherTimer trayUpdateTimer = new() { Interval = TimeSpan.FromSeconds(20) };
    static readonly TimeSpan TrayUpdateRetry = TimeSpan.FromMinutes(5);
    readonly CancellationTokenSource updateLifetime = new();
    readonly record struct AvailableUpdate(Version Version, Uri Url, long Size, string Hash);
    AvailableUpdate? availableUpdate;
    (AvailableUpdate Update, string Path)? stagedInstaller;
    Button? settingsUpdateButton;
    ProgressBar? settingsUpdateProgress;
    int? updateDownloadPercent;
    bool installingUpdate;
    Task<(string Message, bool Success)>? updateCheck;
    bool updateInProgress;
    bool inTray, checkingFromTray;
    long nextTrayCheck, nextTrayInstall;
    static Version InstalledVersion => typeof(MainPage).Assembly.GetName().Version ?? new Version(0, 0);
    bool HasRunningWork => runId is not null || scheduledRun is not null || sideChat?.IsRunning == true;
    internal bool HasBackgroundWork => HasRunningWork || updateInProgress || terminal?.HasRunningCommands == true || browser?.HasActiveDownloads == true;
    bool CanUpdateFromTray => inTray && MainWindow.Instance?.AppWindow.IsVisible == false &&
        !StartupProgress.IsActive && !updateLifetime.IsCancellationRequested &&
        (workspace.AccountId.Length == 0 || workspace.Setting("native.automaticUpdates") != "false");
    bool CanInstallFromTray => CanUpdateFromTray && !HasBackgroundWork && worker?.HasPendingRequests != true &&
        syncRun is null && !refreshingSession && !pickingAttachment && !pickingAgentSound && Approval.Visibility != Visibility.Visible && CanUpdateInPlace.Value;
    static readonly Lazy<bool> CanUpdateInPlace = new(IsInstalledApplication);

    static bool IsInstalledApplication()
    {
        if (Environment.GetEnvironmentVariable("KRONO_USER_DATA") is not null) return false;
        try {
            using var root = Microsoft.Win32.RegistryKey.OpenBaseKey(Microsoft.Win32.RegistryHive.CurrentUser, Microsoft.Win32.RegistryView.Registry64);
            using var uninstall = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall\KronoAgent_is1");
            return uninstall?.GetValue("InstallLocation") is string installed &&
                string.Equals(Path.TrimEndingDirectorySeparator(installed), Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase);
        } catch (System.Security.SecurityException) { return false; }
        catch (UnauthorizedAccessException) { return false; }
    }

    internal void SetTrayMode(bool hidden)
    {
        inTray = hidden;
        if (hidden) {
            PauseGames("Krono was hidden to the tray");
            trayUpdateTimer.Start();
            streamTimer.Stop();
            workClock.Stop();
        } else trayUpdateTimer.Stop();
        DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => {
            if (pageClosing || inTray != hidden) return;
            browser?.SetBackgroundMode(hidden);
            terminal?.SetBackgroundMode(hidden);
            sideChat?.SetBackgroundMode(hidden);
            if (hidden) _ = CheckAndDownloadFromTray();
            else {
                RefreshUpdateButton();
                if (runId is not null || scheduledRun is not null) { streamTimer.Start(); if (liveWork is not null) workClock.Start(); }
                if (liveWork is not null) foreach (var id in runActivityOrder) liveWork.SetCall(runCalls[id]);
                if (streamDirty) FlushStream();
            }
        });
    }

    void InitializeUpdates()
    {
        updateTimer.Tick += async (_, _) => { if (!inTray) await CheckUpdates(); };
        trayUpdateTimer.Tick += async (_, _) => await CheckAndDownloadFromTray();
        Unloaded += (_, _) => ForgetInstaller();
    }

    void StartUpdateChecks()
    {
        updateTimer.Start();
        _ = inTray ? CheckAndDownloadFromTray() : CheckUpdates();
    }

    async Task CheckAndDownloadFromTray()
    {
        if (checkingFromTray || updateInProgress || !CanUpdateFromTray) return;
        checkingFromTray = true;
        try {
            if (Stopwatch.GetTimestamp() >= nextTrayCheck) {
                nextTrayCheck = NextTrayCheck(TrayUpdateRetry);
                var result = await CheckUpdates();
                if (result.Success && CanUpdateFromTray && !updateInProgress) {
                    if (availableUpdate is { } update && !IsStaged(update)) {
                        updateInProgress = true;
                        try { await StageInstaller(update); }
                        finally {
                            updateInProgress = false;
                            updateDownloadPercent = null;
                            if (!inTray && !updateLifetime.IsCancellationRequested) RefreshUpdateButton();
                        }
                    }
                    nextTrayCheck = NextTrayCheck(updateTimer.Interval);
                }
            }
            if (availableUpdate is { } stagedUpdate && IsStaged(stagedUpdate) && stagedInstaller is { } staged &&
                Stopwatch.GetTimestamp() >= nextTrayInstall && CanInstallFromTray) {
                nextTrayInstall = NextTrayCheck(TrayUpdateRetry);
                await LaunchUpdate(staged.Path, background: true);
            }
        } catch (Exception error) {
            if (!updateLifetime.IsCancellationRequested) App.RecordFault("Background update", error);
        } finally { checkingFromTray = false; }
    }

    static long NextTrayCheck(TimeSpan interval) => Stopwatch.GetTimestamp() + (long)(interval.TotalSeconds * Stopwatch.Frequency);

    void AddUpdateSettings(StackPanel panel)
    {
        var version = InstalledVersion.ToString(3);
        panel.Children.Add(new TextBlock { Text = "Krono Agent " + version });
        panel.Children.Add(Button("Check for updates", async () => {
            var result = await CheckUpdates();
            if (!inTray && !updateLifetime.IsCancellationRequested) ShowNotice(result.Message, result.Success);
        }));
        var automatic = KronoDesign.Toggle("Automatically update in the tray", workspace.Setting("native.automaticUpdates") != "false");
        AutomationProperties.SetAutomationId(automatic, "AutomaticUpdates");
        automatic.Toggled += (_, _) => {
            workspace.SetSetting("native.automaticUpdates", automatic.IsOn ? "true" : "false");
            nextTrayCheck = 0;
        };
        panel.Children.Add(automatic);
        panel.Children.Add(new TextBlock { Text = "Krono checks for and downloads updates in the tray right away and every four hours. It installs when idle and restarts in the tray.",
            TextWrapping = TextWrapping.Wrap, Opacity = .75 });
        settingsUpdateButton = new Button { Style = (Style)Application.Current.Resources["KronoPrimaryButton"] };
        settingsUpdateButton.Click += (_, _) => UpdateAction();
        panel.Children.Add(settingsUpdateButton);
        settingsUpdateProgress = new ProgressBar { Maximum = 100, HorizontalAlignment = HorizontalAlignment.Stretch };
        AutomationProperties.SetName(settingsUpdateProgress, "Update download progress");
        panel.Children.Add(settingsUpdateProgress);
        RefreshUpdateButton();
    }

    internal async Task<(string Message, bool Success)> CheckUpdates()
    {
        if (updateInProgress && availableUpdate is { } update)
            return (UpdateMessage(update), true);
        if (updateCheck is { } pending) return await pending;
        updateCheck = FindUpdate();
        try { return await updateCheck; }
        finally {
            updateCheck = null;
            if (!inTray && !updateLifetime.IsCancellationRequested) RefreshUpdateButton();
        }
    }

    async Task<(string Message, bool Success)> FindUpdate()
    {
        try {
            using var request = new HttpRequestMessage(HttpMethod.Get,
                "https://api.github.com/repos/KronoAgent/Krono_Agent/releases/latest");
            request.Headers.UserAgent.ParseAdd("KronoAgent/" + InstalledVersion.ToString(3));
            using var response = await UpdateHttp.SendAsync(request, updateLifetime.Token);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(updateLifetime.Token));
            var release = json.RootElement;
            var tag = release.GetProperty("tag_name").GetString() ?? "";
            var current = new Version(InstalledVersion.ToString(3));
            var prefix = tag.StartsWith("v.", StringComparison.Ordinal) ? "v." : "v";
            if (!tag.StartsWith(prefix, StringComparison.Ordinal) || !Version.TryParse(tag[prefix.Length..], out var version) ||
                version.Build < 0 || tag != prefix + version.ToString(3))
                throw new InvalidDataException("The published release has an invalid version.");
            if (version <= current) {
                SetAvailableUpdate(null);
                return ("Krono Agent is up to date.", true);
            }
            var url = new Uri($"{ReleaseRoot}/download/{tag}/{InstallerName}");
            foreach (var asset in release.GetProperty("assets").EnumerateArray()) {
                if (asset.GetProperty("name").GetString() != InstallerName) continue;
                var digest = asset.GetProperty("digest").GetString() ?? "";
                var size = asset.GetProperty("size").GetInt64();
                if (size is <= 0 or > 512L * 1024 * 1024 || digest.Length != 71 ||
                    !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
                    asset.GetProperty("browser_download_url").GetString() != url.AbsoluteUri) break;
                var update = new AvailableUpdate(version, url, size, Convert.ToHexString(Convert.FromHexString(digest[7..])));
                SetAvailableUpdate(update);
                return (UpdateMessage(update), true);
            }
            throw new InvalidDataException("The release has no verified Windows installer.");
        } catch (Exception error) {
            return ("Couldn’t check for updates. " + FriendlyError(error), false);
        }
    }

    void SetAvailableUpdate(AvailableUpdate? update)
    {
        if (stagedInstaller is { } staged && staged.Update != update) {
            ForgetInstaller();
        }
        availableUpdate = update;
    }

    bool IsStaged(AvailableUpdate update) =>
        stagedInstaller is { } staged && staged.Update == update && File.Exists(staged.Path);

    string UpdateMessage(AvailableUpdate update) =>
        $"Krono Agent v{update.Version.ToString(3)} is " + (IsStaged(update) ? "ready to install." : "available.");

    void RefreshUpdateButton()
    {
        UpdateButton.Visibility = availableUpdate.HasValue ? Visibility.Visible : Visibility.Collapsed;
        UpdateButton.IsEnabled = availableUpdate.HasValue && !updateInProgress;
        var label = installingUpdate ? "Starting installer…" : updateDownloadPercent.HasValue ? "Downloading update…" :
            availableUpdate is { } update && IsStaged(update) ? "Install downloaded update" : "Download and install update";
        UpdateLabel.Text = label;
        AutomationProperties.SetName(UpdateButton, label);
        KronoToolTips.Set(UpdateButton, label);
        if (settingsUpdateButton is not null) {
            settingsUpdateButton.Content = label;
            settingsUpdateButton.IsEnabled = availableUpdate.HasValue && !updateInProgress;
        }
        if (settingsUpdateProgress is { } progress) {
            progress.Visibility = updateDownloadPercent.HasValue ? Visibility.Visible : Visibility.Collapsed;
            progress.Value = updateDownloadPercent ?? 0;
        }
    }

    async void UpdateAction()
    {
        if (updateCheck is { } pending) await pending;
        if (updateInProgress || availableUpdate is not { } update) return;
        updateInProgress = true;
        RefreshUpdateButton();
        try {
            var installer = await StageInstaller(update);
            updateDownloadPercent = null;
            RefreshUpdateButton();
            installingUpdate = true;
            RefreshUpdateButton();
            await LaunchUpdate(installer, background: false);
        } catch (Exception error) {
            if (!updateLifetime.IsCancellationRequested) Error(error);
        } finally {
            updateInProgress = installingUpdate = false;
            updateDownloadPercent = null;
            if (!pageClosing) RefreshUpdateButton();
        }
    }

    async Task LaunchUpdate(string installer, bool background)
    {
        updateLifetime.Token.ThrowIfCancellationRequested();
        var window = MainWindow.Instance ?? throw new InvalidOperationException("Krono Agent is closing.");
        var setupInfo = new ProcessStartInfo(installer) { UseShellExecute = false };
        foreach (var argument in new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/SP-", "/NORESTART",
            "/NORESTARTAPPLICATIONS", "/CLOSEAPPLICATIONS", "/KRONOUPDATE=1", $"/KRONOPID={Environment.ProcessId}" })
            setupInfo.ArgumentList.Add(argument);
        if (background) setupInfo.ArgumentList.Add("/KRONOBACKGROUND=1");
        stagedInstaller = null; // Keep the verified installer while Windows opens it.
        try {
            await Task.Run(() => {
                using var setup = Process.Start(setupInfo);
                if (setup is null) throw new InvalidOperationException("The update installer could not be started.");
            });
        } catch {
            _ = Task.Run(() => DeleteDownload(installer));
            throw;
        }
        if (!pageClosing) window.CloseApproved();
    }

    async Task<string> StageInstaller(AvailableUpdate update)
    {
        if (IsStaged(update) && stagedInstaller is { } staged) return staged.Path;
        updateDownloadPercent = 0;
        if (!inTray) RefreshUpdateButton();
        var progress = new Progress<int>(percent => {
            if (pageClosing || !updateInProgress || updateDownloadPercent == percent || updateDownloadPercent is null) return;
            updateDownloadPercent = percent;
            if (settingsUpdateProgress is { } bar) bar.Value = percent;
        });
        var path = await Task.Run(() => DownloadInstaller(update, progress));
        if (updateLifetime.IsCancellationRequested) {
            _ = Task.Run(() => DeleteDownload(path));
            updateLifetime.Token.ThrowIfCancellationRequested();
        }
        stagedInstaller = (update, path);
        return path;
    }

    async Task<string> DownloadInstaller(AvailableUpdate update, IProgress<int> progress)
    {
        var path = Path.Combine(Path.GetTempPath(), $"Krono-{Guid.NewGuid():N}-Setup.exe");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(updateLifetime.Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        var token = timeout.Token;
        try {
            using var response = await UpdateHttp.GetAsync(update.Url, HttpCompletionOption.ResponseHeadersRead, token);
            response.EnsureSuccessStatusCode();
            await using var source = await response.Content.ReadAsStreamAsync(token);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true)) {
                var buffer = new byte[65536];
                long received = 0;
                int count, lastPercent = 0;
                while ((count = await source.ReadAsync(buffer, token)) != 0) {
                    received += count;
                    if (received > update.Size) throw new InvalidDataException("Unexpected update size.");
                    hash.AppendData(buffer, 0, count);
                    await file.WriteAsync(buffer.AsMemory(0, count), token);
                    var percent = (int)(100 * received / update.Size);
                    if (percent != lastPercent) {
                        lastPercent = percent;
                        progress.Report(percent);
                    }
                }
                if (received != update.Size || Convert.ToHexString(hash.GetHashAndReset()) != update.Hash)
                    throw new InvalidDataException("The installer could not be verified.");
            }
            return path;
        } catch {
            DeleteDownload(path);
            throw;
        }
    }

    void ForgetInstaller()
    {
        if (stagedInstaller is not { } staged) return;
        stagedInstaller = null;
        _ = Task.Run(() => DeleteDownload(staged.Path));
    }

    static void DeleteDownload(string? path)
    {
        if (path is null) return;
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
