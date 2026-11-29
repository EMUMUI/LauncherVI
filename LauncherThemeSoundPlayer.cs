using System.IO;
using System.Runtime.InteropServices;

namespace LauncherVI;

internal sealed class LauncherThemeSoundPlayer : IDisposable
{
    private const uint SoundAsync = 0x0001;
    private const uint SoundNoDefault = 0x0002;
    private const uint SoundFileName = 0x00020000;
    private bool _disposed;

    internal bool Play(LauncherThemePack? theme, string? profileId, string actionId)
    {
        if (_disposed || theme is null || string.IsNullOrWhiteSpace(profileId))
            return false;

        var sound = FindSound(theme, profileId, actionId);
        if (sound is null)
            return false;

        string root = Path.GetFullPath(theme.RootPath);
        string path = Path.GetFullPath(Path.Combine(root, sound.RelativePath.Replace('/', Path.DirectorySeparatorChar)));
        string rootPrefix = Path.TrimEndingDirectorySeparator(root) + Path.DirectorySeparatorChar;
        if (!path.StartsWith(rootPrefix, StringComparison.OrdinalIgnoreCase) || !File.Exists(path))
            return false;

        try
        {
            return PlaySound(path, 0, SoundFileName | SoundAsync | SoundNoDefault);
        }
        catch (DllNotFoundException) { return false; }
        catch (EntryPointNotFoundException) { return false; }
    }

    private static LauncherThemeSound? FindSound(LauncherThemePack theme, string profileId, string actionId)
    {
        var profileSounds = theme.ButtonSounds
            .Where(sound => string.Equals(sound.ProfileId, profileId, StringComparison.Ordinal)).ToArray();
        var direct = profileSounds.FirstOrDefault(sound => sound.Id == actionId);
        if (direct is not null)
            return direct;

        string? fallback = actionId switch
        {
            "click" => "select",
            "selected" => "select",
            "move-setting" => "selected",
            "seek-drag" => "progress",
            _ => null
        };
        return fallback is null ? null : profileSounds.FirstOrDefault(sound => sound.Id == fallback);
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        try { PlaySound(null, 0, 0); }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    [DllImport("winmm.dll", EntryPoint = "PlaySoundW", CharSet = CharSet.Unicode, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool PlaySound(string? soundFile, nint module, uint flags);
}
