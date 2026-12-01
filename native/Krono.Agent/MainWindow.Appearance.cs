using System.Runtime.InteropServices;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Krono_Agent;

public sealed partial class MainWindow
{
    bool? halloweenIcon;

    void ApplyThemeIcon(bool enabled)
    {
        if (halloweenIcon == enabled) return;
        halloweenIcon = enabled;
        WindowLogo.Source = new SvgImageSource(new Uri(enabled ? "ms-appx:///Assets/KronoHalloween.svg" : "ms-appx:///Assets/Krono.svg"));
        var icon = Path.Combine(AppContext.BaseDirectory, "Assets", enabled ? "AppIconHalloween.ico" : "AppIcon.ico");
        AppWindow.SetIcon(icon);
        tray.SetIcon(icon);
        try {
            var current = Path.Combine(Workspace.Home, "CurrentAppIcon.ico");
            Directory.CreateDirectory(Workspace.Home);
            var bytes = File.ReadAllBytes(icon);
            if (File.Exists(current) && File.ReadAllBytes(current).AsSpan().SequenceEqual(bytes)) return;
            File.WriteAllBytes(current + ".tmp", bytes);
            File.Move(current + ".tmp", current, overwrite: true);
            if (Environment.GetEnvironmentVariable("KRONO_USER_DATA") is not null) return;
            NotifyIconChanged(0x2000, 0x0005, current, 0);
            NotifyIconChanged(0x2000, 0x0005, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Krono Agent.lnk"), 0);
            NotifyIconChanged(0x2000, 0x0005, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "Krono Agent", "Krono Agent.lnk"), 0);
        } catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    [DllImport("shell32.dll", EntryPoint = "SHChangeNotify", CharSet = CharSet.Unicode)]
    static extern void NotifyIconChanged(uint eventId, uint flags, string path, nint second);
}
