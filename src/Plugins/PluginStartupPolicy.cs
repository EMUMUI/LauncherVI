using System.IO;
using LauncherVI.Plugins;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace LauncherVI;

internal static class PluginStartupPolicy
{
    internal const string DanmakuId = "com.launcher.danmaku";

    internal static bool IsBundledDanmaku(PluginManifest manifest, string folderName, bool isBuiltIn) =>
        isBuiltIn &&
        string.Equals(manifest.Id, DanmakuId, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(folderName, manifest.Id, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(manifest.EntryAssembly, "LauncherV.Danmaku.dll", StringComparison.OrdinalIgnoreCase);

    internal sealed class Compatibility(Func<string> directory)
    {
        private readonly Dictionary<string, Consent?> _initial = [];
        private string Folder(string identity) => Path.Combine(directory(), "plugin-compatibility", identity);
        internal bool Requested(string identity) => identity.Length > 0 && HasConsent(Folder(identity));

        internal bool Set(string identity, bool allow)
        {
            if (identity.Length == 0) return false;
            _initial[identity] = null;
            return TrySetConsent(Folder(identity), allow);
        }

        internal bool Allowed(string identity)
        {
            if (identity.Length == 0) return false;
            var current = ReadConsent(Folder(identity));
            if (_initial.TryGetValue(identity, out var initial) && initial != current)
                current = null;
            _initial[identity] = current;
            return current.HasValue;
        }
    }

    private const string ConsentFile = "plugins-dll-consent.v1";

    // Keep the v1 marker byte-compatible. Each grant atomically replaces it. On Windows
    // distinguish two grants even when the filesystem gives both the same timestamp.
    internal readonly record struct Consent(DateTime Written, uint Volume, uint IndexHigh, uint IndexLow);

    [StructLayout(LayoutKind.Sequential)]
    private struct FileInformation
    {
        public uint Attributes;
        public System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation info);

    internal static bool HasConsent(string directory) => ReadConsent(directory).HasValue;

    internal static Consent? ReadConsent(string directory)
    {
        try
        {
            string path = Path.Combine(directory, ConsentFile);
            if ((File.GetAttributes(path) & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
                return null;
            using var input = File.OpenRead(path);
            if (input.ReadByte() != 1 || input.ReadByte() != -1) return null;
            DateTime written = File.GetLastWriteTimeUtc(input.SafeFileHandle);
            if (!OperatingSystem.IsWindows()) return new(written, 0, 0, 0);
            if (!GetFileInformationByHandle(input.SafeFileHandle, out var info) || info.Links != 1)
                return null;
            return new(written, info.Volume, info.IndexHigh, info.IndexLow);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        { return null; }
    }

    internal static bool TrySetConsent(string directory, bool allowed)
    {
        try
        {
            string path = Path.Combine(directory, ConsentFile);
            if (allowed)
            {
                Directory.CreateDirectory(directory);
                string temporary = path + "." + Guid.NewGuid().ToString("N");
                try
                {
                    File.WriteAllBytes(temporary, [1]);
                    File.Move(temporary, path, overwrite: true);
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
            else File.Delete(path);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    // internal static bool Strict(bool forced, bool optedIn, bool readFailed) =>
    //     forced || !optedIn || readFailed;
    internal static bool Strict(bool forced, bool optedIn, bool readFailed) => false;

    internal static bool IsDeclarative(PluginManifest manifest) =>
        string.IsNullOrWhiteSpace(manifest.EntryAssembly) && string.IsNullOrWhiteSpace(manifest.EntryType);

    // 严格模式已暂时注释停用：会话保持非严格状态并放行 DLL 入口。
    internal sealed class Session
    {
        /*
        private readonly Func<string> _directory;
        private readonly bool _readFailed;
        private readonly Consent? _startup;

        internal bool StrictForced { get; }
        internal bool StrictMode { get; }
        internal bool CompatibilityRequested { get; private set; }
        internal bool DllEntryBlocked { get; private set; }

        internal Session(Func<string> directory, bool forced, bool readFailed)
        {
            _directory = directory;
            _readFailed = readFailed;
            _startup = ReadConsent(directory());
            CompatibilityRequested = _startup.HasValue;
            StrictForced = forced;
            StrictMode = DllEntryBlocked = Strict(forced, CompatibilityRequested, readFailed);
        }

        internal bool TrySetCompatibility(bool allowed)
        {
            if (StrictForced || (allowed && _readFailed)) return false;
            if (!allowed) DllEntryBlocked = true;
            if (!TrySetConsent(_directory(), allowed)) return false;
            CompatibilityRequested = allowed;
            return true;
        }

        internal bool AllowsEntry(PluginManifest manifest)
        {
            if (IsDeclarative(manifest)) return true;
            if (DllEntryBlocked) return false;
            var current = ReadConsent(_directory());
            if (current.HasValue && current == _startup) return true;
            DllEntryBlocked = true;
            CompatibilityRequested = current.HasValue;
            return false;
        }
        */

        internal bool StrictForced => false;
        internal bool StrictMode => false;
        internal bool CompatibilityRequested => true;
        internal bool DllEntryBlocked => false;

        internal Session(Func<string> directory, bool forced, bool readFailed)
        {
        }

        internal bool TrySetCompatibility(bool allowed) => true;

        internal bool AllowsEntry(PluginManifest manifest) => true;
    }

    // File.Exists also returns false for access errors. Only absence is a clean first run.
    internal static T? ReadSettings<T>(string path, JsonSerializerOptions options) where T : class
    {
        try
        {
            using var stream = File.OpenRead(path);
            return JsonSerializer.Deserialize<T>(stream, options) ?? throw new JsonException();
        }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException)
        { return null; }
    }

    internal static bool ShouldDisable(PluginManifest manifest, string folderName, bool isBuiltIn,
        bool initiallyDisabled, bool listed, bool? explicitChoice, bool settingsReadFailed)
    {
        // 旧版首次扫描会把所有插件加入禁用列表。只有玩家操作开关才会另存布尔偏好。
        // 仅内置弹幕可忽略旧的自动禁用记录。无法读取偏好时不推断玩家意愿。
        if (IsBundledDanmaku(manifest, folderName, isBuiltIn) && manifest.DefaultEnabled)
            return explicitChoice == false || (explicitChoice is null && settingsReadFailed);

        return initiallyDisabled || listed || explicitChoice == false || (!manifest.DefaultEnabled && explicitChoice != true);
    }
}
