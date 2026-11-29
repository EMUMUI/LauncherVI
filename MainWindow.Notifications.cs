namespace LauncherVI;

using Windows.UI;

public sealed partial class MainWindow
{
    private readonly LauncherInfoWindowClient _infoWindowClient = new();

    private void ShowLauncherNotice(string title, string detail)
    {
        string theme = _appearance.Theme.ToString();
        string material = _appearance.Material.ToString();
        string windowStyle = _appearance.WindowStyle.ToString();
        Color accent = _palette.AccentStrong;
        string accentHex = $"#{accent.R:X2}{accent.G:X2}{accent.B:X2}";
        _infoWindowClient.Show(title, detail, theme, material, windowStyle, accentHex);
    }
}
