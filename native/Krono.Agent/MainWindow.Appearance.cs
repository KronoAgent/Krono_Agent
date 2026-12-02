namespace Krono_Agent;

public sealed partial class MainWindow
{
    bool? halloweenIcon;

    void ApplyThemeIcon(bool enabled)
    {
        if (halloweenIcon == enabled) return;
        halloweenIcon = enabled;
        WindowLogo.Source = KronoDesign.LogoSource(enabled);
    }
}
