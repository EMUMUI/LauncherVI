using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace LauncherVI;

internal static class Program
{
    private static async Task<int> Main()
    {
        var testRoot = Path.Combine(AppContext.BaseDirectory, "theme-store-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testRoot);

        try
        {
            LauncherThemePackStore.EnsureRequiredSpace(100, 100, testRoot);
            AssertThrows<LauncherThemePackSpaceException>(
                () => LauncherThemePackStore.EnsureRequiredSpace(101, 100, testRoot),
                "insufficient capacity is rejected");

            Assert(LauncherThemePackStore.IsDiskFull(new IOException("disk full", unchecked((int)0x80070070))),
                "ERROR_DISK_FULL is recognized");
            Assert(LauncherThemePackStore.IsDiskFull(new IOException("handle disk full", unchecked((int)0x80070027))),
                "ERROR_HANDLE_DISK_FULL is recognized");
            Assert(!LauncherThemePackStore.IsDiskFull(new IOException("out of paper", unchecked((int)0x80070028))),
                "ERROR_OUT_OF_PAPER is not disk full");
            Assert(!LauncherThemePackStore.IsDiskFull(new IOException("generic I/O", unchecked((int)0x80070005))),
                "access denied is not disk full");
            Assert(LauncherThemePackStore.IsTransientMoveFailure(new IOException("sharing violation", unchecked((int)0x80070020))),
                "sharing violation is retryable");
            Assert(!LauncherThemePackStore.IsTransientMoveFailure(new IOException("disk full", unchecked((int)0x80070070))),
                "disk-full move failure is not retryable");

            var package = Path.Combine(testRoot, "small.vitheme");
            CreateSmallPackage(package);
            var storePath = Path.Combine(testRoot, "store");
            Environment.SetEnvironmentVariable("LAUNCHER_THEME_DIR", storePath);
            var store = new LauncherThemePackStore();
            var installed = await store.InstallArchiveAsync(package);
            Assert(installed.Id == "store-space-test", "small package installs on the test volume");
            Assert(store.LoadInstalled().Single().Id == installed.Id, "installed package reloads");
            Assert(store.Uninstall(installed.Id), "installed package uninstalls");
            Console.WriteLine("PASS exact HRESULT classification and transient move policy");
            Console.WriteLine("PASS capacity boundary and small-package install/reload/uninstall");
            return 0;
        }
        finally
        {
            Environment.SetEnvironmentVariable("LAUNCHER_THEME_DIR", null);
            Directory.Delete(testRoot, recursive: true);
        }
    }

    private static void CreateSmallPackage(string path)
    {
        using var stream = File.Create(path);
        using var archive = new ZipArchive(stream, ZipArchiveMode.Create);
        var manifest = new
        {
            schemaVersion = 1,
            id = "store-space-test",
            displayName = "Store Space Test",
            gameVariant = "vi",
            loadingTextLayout = "VI",
            frameDurationMilliseconds = 100,
            buttonSounds = Array.Empty<object>(),
            launcherIntroFrames = new[] { "intro.webp" },
            gameLaunchLoopFrames = new[] { "loop.webp" }
        };
        var entry = archive.CreateEntry("theme.json");
        using (var writer = new StreamWriter(entry.Open(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
            writer.Write(JsonSerializer.Serialize(manifest));
        using (var intro = archive.CreateEntry("intro.webp").Open())
            intro.WriteByte(0x00);
        using (var loop = archive.CreateEntry("loop.webp").Open())
            loop.WriteByte(0x00);
    }

    private static void Assert(bool condition, string name)
    {
        if (!condition)
            throw new InvalidOperationException($"FAIL {name}");
    }

    private static void AssertThrows<TException>(Action action, string name) where TException : Exception
    {
        try
        {
            action();
        }
        catch (TException)
        {
            Console.WriteLine($"PASS {name}");
            return;
        }

        throw new InvalidOperationException($"FAIL {name}: expected {typeof(TException).Name}");
    }
}
