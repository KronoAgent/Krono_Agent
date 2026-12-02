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
    readonly CancellationTokenSource updateLifetime = new();
    readonly record struct AvailableUpdate(Version Version, Uri Url, long Size, string Hash);
    AvailableUpdate? availableUpdate;
    string? downloadedInstaller;
    Button? settingsUpdateButton;
    ProgressBar? settingsUpdateProgress;
    int? updateDownloadPercent;
    bool installingUpdate;
    Task<(string Message, bool Success)>? updateCheck;
    bool updateInProgress;
    bool inTray;
    long trayIdleSince;
    long lastTrayCheck;
    static Version InstalledVersion => typeof(MainPage).Assembly.GetName().Version ?? new Version(0, 0);
    bool HasRunningWork => runId is not null || scheduledRun is not null || sideChat?.IsRunning == true;
    internal bool HasBackgroundWork => HasRunningWork || updateInProgress || terminal?.HasRunningCommands == true || browser?.HasActiveDownloads == true;
    bool CanCheckFromTray => inTray && !HasBackgroundWork && worker?.HasPendingRequests != true &&
        syncRun is null && !refreshingSession && !pickingAttachment && !Approval.IsOpen &&
        (workspace.AccountId.Length == 0 || workspace.Setting("native.automaticUpdates") != "false");

    internal void SetTrayMode(bool hidden)
    {
        inTray = hidden;
        trayIdleSince = lastTrayCheck = 0;
        if (hidden) {
            PauseGames("Krono was hidden to the tray");
            trayUpdateTimer.Start();
            streamTimer.Stop();
            workClock.Stop();
        } else trayUpdateTimer.Stop();
        browser?.SetBackgroundMode(hidden);
        terminal?.SetBackgroundMode(hidden);
        sideChat?.SetBackgroundMode(hidden);
        if (!hidden) {
            RefreshUpdateButton();
            if (runId is not null) { streamTimer.Start(); if (liveWork is not null) workClock.Start(); }
            if (liveWork is not null) foreach (var id in runActivityOrder) liveWork.SetCall(runCalls[id]);
            if (streamDirty) FlushStream();
        }
    }

    void InitializeUpdates()
    {
        Loaded += async (_, _) => { updateTimer.Start(); await CheckUpdates(); };
        updateTimer.Tick += async (_, _) => { if (!inTray) await CheckUpdates(); };
        trayUpdateTimer.Tick += async (_, _) => {
            if (!CanCheckFromTray) { trayIdleSince = 0; return; }
            if (trayIdleSince == 0) trayIdleSince = Stopwatch.GetTimestamp();
            if (Stopwatch.GetElapsedTime(trayIdleSince) < TimeSpan.FromMinutes(5) ||
                lastTrayCheck != 0 && Stopwatch.GetElapsedTime(lastTrayCheck) < updateTimer.Interval) return;
            lastTrayCheck = Stopwatch.GetTimestamp();
            await CheckUpdates();
        };
        Unloaded += (_, _) => { updateTimer.Stop(); trayUpdateTimer.Stop(); updateLifetime.Cancel(); DeleteDownload(downloadedInstaller); };
    }

    void AddUpdateSettings(StackPanel panel)
    {
        var version = InstalledVersion.ToString(3);
        panel.Children.Add(new TextBlock { Text = "Krono Agent " + version });
        panel.Children.Add(Button("Check for updates", async () => {
            var result = await CheckUpdates();
            if (!inTray && !updateLifetime.IsCancellationRequested) ShowNotice(result.Message, result.Success);
        }));
        var automatic = KronoDesign.Toggle("Check for updates in the tray", workspace.Setting("native.automaticUpdates") != "false");
        AutomationProperties.SetAutomationId(automatic, "AutomaticUpdates");
        automatic.Toggled += (_, _) => {
            workspace.SetSetting("native.automaticUpdates", automatic.IsOn ? "true" : "false");
            trayIdleSince = lastTrayCheck = 0;
        };
        panel.Children.Add(automatic);
        panel.Children.Add(new TextBlock { Text = "After five idle minutes in the tray, Krono checks for updates in the background. Install updates from this page.",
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
        if ((updateInProgress || downloadedInstaller is not null) && availableUpdate is { } update)
            return ($"Krono Agent v{update.Version.ToString(3)} is available.", true);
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
            if (!tag.StartsWith('v') || !Version.TryParse(tag[1..], out var version))
                throw new InvalidDataException("The published release has an invalid version.");
            if (version <= current) {
                availableUpdate = null;
                return ("Krono Agent is up to date.", true);
            }
            var url = new Uri($"{ReleaseRoot}/download/v{version}/{InstallerName}");
            foreach (var asset in release.GetProperty("assets").EnumerateArray()) {
                if (asset.GetProperty("name").GetString() != InstallerName) continue;
                var digest = asset.GetProperty("digest").GetString() ?? "";
                var size = asset.GetProperty("size").GetInt64();
                if (size is <= 0 or > 512L * 1024 * 1024 || digest.Length != 71 ||
                    !digest.StartsWith("sha256:", StringComparison.Ordinal) ||
                    asset.GetProperty("browser_download_url").GetString() != url.AbsoluteUri) break;
                availableUpdate = new(version, url, size, Convert.ToHexString(Convert.FromHexString(digest[7..])));
                return ($"Krono Agent v{version.ToString(3)} is available.", true);
            }
            throw new InvalidDataException("The release has no verified Windows installer.");
        } catch (Exception error) {
            return ("Couldn’t check for updates. " + FriendlyError(error), false);
        }
    }

    void RefreshUpdateButton()
    {
        UpdateButton.Visibility = availableUpdate.HasValue ? Visibility.Visible : Visibility.Collapsed;
        UpdateButton.IsEnabled = availableUpdate.HasValue && !updateInProgress;
        var label = installingUpdate ? "Starting installer…" : updateDownloadPercent.HasValue ? "Downloading update…" : "Download and install update";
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
        if (updateInProgress || availableUpdate is not { } update) return;
        updateInProgress = true;
        RefreshUpdateButton();
        try {
            downloadedInstaller ??= await DownloadInstaller(update);
            updateDownloadPercent = null;
            RefreshUpdateButton();
            updateLifetime.Token.ThrowIfCancellationRequested();
            var window = MainWindow.Instance ?? throw new InvalidOperationException("Krono Agent is closing.");
            installingUpdate = true;
            RefreshUpdateButton();
            var setupInfo = new ProcessStartInfo(downloadedInstaller) { UseShellExecute = false };
            foreach (var argument in new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/SP-", "/NORESTART",
                "/NORESTARTAPPLICATIONS", "/CLOSEAPPLICATIONS", "/KRONOUPDATE=1", $"/KRONOPID={Environment.ProcessId}" })
                setupInfo.ArgumentList.Add(argument);
            using var setup = Process.Start(setupInfo);
            if (setup is null) throw new InvalidOperationException("The update installer could not be started.");
            downloadedInstaller = null; // The setup process still needs the file.
            window.CloseApproved();
        } catch (Exception error) {
            if (!updateLifetime.IsCancellationRequested) Error(error);
        } finally {
            updateInProgress = installingUpdate = false;
            updateDownloadPercent = null;
            RefreshUpdateButton();
        }
    }

    async Task<string> DownloadInstaller(AvailableUpdate update)
    {
        updateDownloadPercent = 0;
        RefreshUpdateButton();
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
                int count;
                while ((count = await source.ReadAsync(buffer, token)) != 0) {
                    received += count;
                    if (received > update.Size) throw new InvalidDataException("Unexpected update size.");
                    hash.AppendData(buffer, 0, count);
                    await file.WriteAsync(buffer.AsMemory(0, count), token);
                    var percent = (int)(100 * received / update.Size);
                    if (percent != updateDownloadPercent) {
                        updateDownloadPercent = percent;
                        if (settingsUpdateProgress is { } progress) progress.Value = percent;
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

    static void DeleteDownload(string? path)
    {
        if (path is null) return;
        try { File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }
}
