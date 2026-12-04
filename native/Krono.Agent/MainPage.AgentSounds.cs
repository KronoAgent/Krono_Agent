using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using System.Text.Json;
using Windows.Media.Core;
using Windows.Media.Playback;
using Windows.Storage.Pickers;

namespace Krono_Agent;

public sealed partial class MainPage
{
    enum AgentSound { Attention, Completion }
    const string SoundOff = "Off", DefaultSound = "Default", CustomSound = "Custom file";
    static readonly string[] AudioExtensions = [".wav", ".mp3", ".m4a", ".flac", ".aac", ".wma"];
    sealed record CustomAudio(string File, string Name);
    MediaPlayer? agentSoundPlayer;
    MediaSource? agentSoundSource;
    bool pickingAgentSound;

    static string SoundKey(AgentSound sound) => "native.agentSound." + sound;
    string SoundMode(AgentSound sound) => workspace.Setting(SoundKey(sound)) switch {
        DefaultSound => DefaultSound, CustomSound => CustomSound, _ => SoundOff
    };
    string AgentSoundDirectory => Path.Combine(Workspace.Home, "notification-audio");

    (string Path, string Name)? GetCustomSound(AgentSound sound)
    {
        var saved = workspace.Setting(SoundKey(sound) + ".file");
        if (saved.Length == 0) return null;
        try {
            if (JsonSerializer.Deserialize<CustomAudio>(saved) is { File: { } name } file &&
                Guid.TryParseExact(Path.GetFileNameWithoutExtension(name), "N", out _) &&
                AudioExtensions.Contains(Path.GetExtension(name)) && Path.GetFileName(name) == name)
                return (Path.Combine(AgentSoundDirectory, name), file.Name);
        } catch (JsonException) { }
        return null;
    }

    void AddAgentSoundSettings(StackPanel panel)
    {
        AddAgentSoundSetting(panel, AgentSound.Attention, "Agent needs attention");
        panel.Children.Add(new TextBlock { Text = "Plays when the agent asks for approval.", TextWrapping = TextWrapping.Wrap });
        AddAgentSoundSetting(panel, AgentSound.Completion, "Agent finishes");
    }

    void AddAgentSoundSetting(StackPanel panel, AgentSound sound, string label)
    {
        var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var customStatus = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var preview = Button("Preview", () => PlayAgentSound(sound, preview: true));
        AutomationProperties.SetName(preview, "Preview " + label);
        var choose = new Button { Content = "Choose sound file…" };
        AutomationProperties.SetName(choose, "Choose sound file for " + label);
        var mode = Choices(label, [SoundOff, DefaultSound, CustomSound], SoundMode(sound), value => {
            workspace.SetSetting(SoundKey(sound), value);
            StopAgentSound();
            Refresh();
        });
        AutomationProperties.SetAutomationId(mode, "Agent" + sound + "Sound");
        choose.Click += async (_, _) => {
            try { await ImportAgentSound(sound); }
            catch (Exception error) { Error(error); }
            finally { if (workspace.AccountId.Length > 0) Refresh(); }
        };
        actions.Children.Add(choose);
        actions.Children.Add(preview);
        panel.Children.Add(mode);
        panel.Children.Add(actions);
        panel.Children.Add(customStatus);
        Refresh();

        void Refresh()
        {
            var selected = SoundMode(sound);
            var custom = selected == CustomSound;
            var file = custom ? GetCustomSound(sound) : null;
            var available = File.Exists(file?.Path);
            actions.Visibility = selected == SoundOff ? Visibility.Collapsed : Visibility.Visible;
            choose.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
            preview.IsEnabled = !custom || available;
            customStatus.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
            customStatus.Text = available ? file!.Value.Name
                : "Choose an audio file to enable this sound.";
        }
    }

    async Task ImportAgentSound(AgentSound sound)
    {
        if (pickingAgentSound || MainWindow.Instance is not { } window) return;
        pickingAgentSound = true;
        var generation = sessionGeneration;
        string? pending = null;
        try {
            var picker = new FileOpenPicker { SuggestedStartLocation = PickerLocationId.MusicLibrary };
            foreach (var extension in AudioExtensions) picker.FileTypeFilter.Add(extension);
            WinRT.Interop.InitializeWithWindow.Initialize(picker, WinRT.Interop.WindowNative.GetWindowHandle(window));
            var selected = await picker.PickSingleFileAsync();
            if (selected is null || generation != sessionGeneration) return;
            var extensionName = selected.FileType.ToLowerInvariant();
            const long limit = 20 * 1024 * 1024;
            if (!AudioExtensions.Contains(extensionName) || (await selected.GetBasicPropertiesAsync()).Size > limit)
                throw new InvalidOperationException("Choose a supported audio file up to 20 MB.");
            Directory.CreateDirectory(AgentSoundDirectory);
            var name = Guid.NewGuid().ToString("N") + extensionName;
            pending = Path.Combine(AgentSoundDirectory, name);
            await selected.CopyAsync(await Windows.Storage.StorageFolder.GetFolderFromPathAsync(AgentSoundDirectory), name);
            if (new FileInfo(pending).Length > limit) throw new InvalidOperationException("Choose an audio file up to 20 MB.");
            await VerifyAgentAudio(pending);
            if (generation != sessionGeneration) return;
            var previous = GetCustomSound(sound)?.Path;
            StopAgentSound();
            workspace.SetSetting(SoundKey(sound) + ".file", JsonSerializer.Serialize(new CustomAudio(name, selected.Name)));
            pending = null;
            DeleteDownload(previous);
        } finally {
            DeleteDownload(pending);
            pickingAgentSound = false;
        }
    }

    static async Task VerifyAgentAudio(string path)
    {
        using var source = MediaSource.CreateFromUri(new Uri(path));
        using var player = new MediaPlayer { IsMuted = true };
        var item = new MediaPlaybackItem(source);
        var opened = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        player.MediaOpened += (_, _) => opened.TrySetResult(item.AudioTracks.Count > 0);
        player.MediaFailed += (_, _) => opened.TrySetResult(false);
        player.Source = item;
        player.Play();
        if (!await opened.Task.WaitAsync(TimeSpan.FromSeconds(8)))
            throw new InvalidOperationException("Windows could not play this audio file.");
    }

    void PlayAgentSound(AgentSound sound, bool preview = false)
    {
        try {
            if (workspace.AccountId.Length == 0) return;
            var file = SoundMode(sound) switch {
                DefaultSound => Path.Combine(AppContext.BaseDirectory, "Assets", "NotificationAudio", sound + ".wav"),
                CustomSound => GetCustomSound(sound)?.Path,
                _ => null
            };
            if (!File.Exists(file)) return;
            StopAgentSound();
            var source = agentSoundSource = MediaSource.CreateFromUri(new Uri(file!));
            var player = agentSoundPlayer = new MediaPlayer();
            player.MediaFailed += (_, _) => DispatcherQueue.TryEnqueue(() => {
                if (!ReferenceEquals(agentSoundPlayer, player)) return;
                StopAgentSound();
                if (preview) ShowNotice("Windows could not play this audio file.", success: false);
            });
            player.MediaEnded += (_, _) => DispatcherQueue.TryEnqueue(() => {
                if (ReferenceEquals(agentSoundPlayer, player)) StopAgentSound();
            });
            player.Source = source;
            player.Play();
        } catch (Exception error) {
            StopAgentSound();
            if (preview) Error(error);
            else App.RecordFault("Agent notification sound", error);
        }
    }

    void StopAgentSound()
    {
        var player = agentSoundPlayer;
        agentSoundPlayer = null;
        player?.Dispose();
        agentSoundSource?.Dispose();
        agentSoundSource = null;
    }
}
