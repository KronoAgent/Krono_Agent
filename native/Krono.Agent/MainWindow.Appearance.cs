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
    }
}
