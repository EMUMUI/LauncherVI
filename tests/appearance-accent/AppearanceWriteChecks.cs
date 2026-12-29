using LauncherVI;
using LauncherVI.Engine;

internal static class AppearanceWriteChecks
{
    private static void Check(bool valid, string message)
    {
        if (!valid) throw new InvalidOperationException(message);
        Console.WriteLine("PASS appearance " + message);
    }

    internal static void Run()
    {
        var savedRoot = LauncherPaths.DataDir;
        string? savedOverride = Environment.GetEnvironmentVariable("LAUNCHER_APPEARANCE_DIR");
        var directory = Directory.CreateTempSubdirectory("launcher-appearance-write-");
        try
        {
            LauncherPaths.DataDir = directory.FullName;
            Environment.SetEnvironmentVariable("LAUNCHER_APPEARANCE_DIR", null);
            var path = LauncherSettingsPaths.Current("appearance.json");
            var backup = LauncherSettingsPaths.Backup("appearance.json");
            File.WriteAllText(path, "{}");
            var dark = LauncherAppearanceSettings.Defaults with { Theme = AppearanceTheme.Dark };
            var light = dark with { Theme = AppearanceTheme.Light };
            Check(LauncherAppearanceFile.Save(dark) && LauncherAppearanceFile.Save(light), "seed live and backup");
            string live = File.ReadAllText(path);
            string previous = File.ReadAllText(backup);
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                Check(!LauncherAppearanceFile.Save(dark), "locked live file rejects replacement");
            Check(File.ReadAllText(path) == live && File.ReadAllText(backup) == previous,
                "failed replacement keeps the previous backup");

            var window = new LauncherAppearanceSession();
            var initial = window.Reload();
            AppearanceCommit failed;
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                failed = window.Commit(initial, initial with { Theme = AppearanceTheme.Dark });
            Check(failed is { Saved: false, HasPreview: true, Display.Theme: AppearanceTheme.Dark } &&
                LauncherAppearanceFile.Load().Theme == AppearanceTheme.Light, "refused selection remains a local preview");
            var resized = window.Commit(failed.Display, failed.Display with { WindowRatio = AppearanceAspectRatio.Free });
            Check(resized is { Saved: true, HasPreview: true, Display.Theme: AppearanceTheme.Dark } &&
                LauncherAppearanceFile.Load() is { Theme: AppearanceTheme.Light, WindowRatio: AppearanceAspectRatio.Free },
                "later ratio persists without committing the rejected theme");
            Check(File.ReadAllText(backup) == live, "backup contains the previous committed document");

            live = File.ReadAllText(path);
            previous = File.ReadAllText(backup);
            var reset = resized.Display with { WindowRatio = AppearanceAspectRatio.Ratio16x9 };
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                failed = window.Commit(resized.Display, reset, AppearanceEdit.Reset);
            Check(!failed.Saved && failed.Display.WindowRatio == AppearanceAspectRatio.Free &&
                File.ReadAllText(path) == live && File.ReadAllText(backup) == previous,
                "failed explicit reset neither publishes nor writes a rollback");
            var restored = window.Commit(failed.Display, failed.Display with { WindowRatio = reset.WindowRatio }, AppearanceEdit.Reset);
            Check(restored.Saved && restored.HasPreview && LauncherAppearanceFile.Load() is
                { WindowRatio: AppearanceAspectRatio.Ratio16x9, Theme: AppearanceTheme.Light },
                "explicit retry resets only the reviewed preference");

            var other = new LauncherAppearanceSession();
            var current = other.Reload();
            initial = window.Reload();
            Check(initial.Theme == AppearanceTheme.Light, "reload discards the session-only preview");
            var external = other.Commit(current, current with { Theme = AppearanceTheme.System });
            var merged = window.Commit(initial, initial with { RememberWindowBounds = false });
            Check(external.Saved && merged is { Saved: true, HasPreview: false, Display.Theme: AppearanceTheme.System } &&
                LauncherAppearanceFile.Load() is { Theme: AppearanceTheme.System, RememberWindowBounds: false },
                "disjoint windows merge against the latest file");
            live = File.ReadAllText(path);
            previous = File.ReadAllText(backup);
            Check(!LauncherAppearanceFile.Save(initial with { Theme = AppearanceTheme.Dark }) &&
                File.ReadAllText(path) == live && File.ReadAllText(backup) == previous,
                "stale full-document writer cannot overwrite a newer save");
            Check(!window.Commit(initial, initial with { Theme = AppearanceTheme.Dark }).Saved &&
                File.ReadAllText(path) == live, "stale in-process edit cannot replace the current selection");

            initial = window.Reload();
            Check(LauncherAppearanceFile.Save(initial with { Theme = AppearanceTheme.Light }), "external same-field change");
            live = File.ReadAllText(path);
            previous = File.ReadAllText(backup);
            failed = window.Commit(initial, initial with { Theme = AppearanceTheme.Dark, PageMotion = "fade" });
            Check(!failed.Saved && File.ReadAllText(path) == live && File.ReadAllText(backup) == previous,
                "one conflicting field rejects the whole gesture without rotating a backup");
            var subsequent = window.Commit(failed.Display, failed.Display with { DialogMotion = "slide" });
            Check(subsequent.Saved && LauncherAppearanceFile.Load() is
                { Theme: AppearanceTheme.Light, PageMotion: "theme", DialogMotion: "slide" },
                "later edits cannot indirectly persist any part of a stale gesture");

            Check(LauncherAppearanceFile.Save(dark with { ActiveThemePackId = "old", UseLauncherIntro = true }),
                "seed active theme");
            initial = window.Reload();
            Check(LauncherAppearanceFile.Save(initial with { ActiveThemePackId = "new" }), "switch theme outside the GUI");
            var missing = window.RemoveMissingTheme(window.ThemeSelectionVersion)!.Value;
            Check(!missing.Saved && missing.Display.ActiveThemePackId == "new" &&
                LauncherAppearanceFile.Load() is { ActiveThemePackId: "new", UseLauncherIntro: true },
                "stale inventory cannot clear a newer active pack or its switches");
            using (File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                failed = window.Commit(missing.Display, missing.Display with { ActiveThemePackId = "preview" });
            missing = window.RemoveMissingTheme(window.ThemeSelectionVersion)!.Value;
            Check(!missing.Saved && LauncherAppearanceFile.Load().ActiveThemePackId == "new",
                "removing a preview cannot delete the saved selection");
            initial = window.Reload();
            int scan = window.ThemeSelectionVersion;
            var away = window.Commit(initial, initial with { ActiveThemePackId = "another" });
            var back = window.Commit(away.Display, away.Display with { ActiveThemePackId = "new" });
            Check(away.Saved && back.Saved && window.RemoveMissingTheme(scan) is null &&
                LauncherAppearanceFile.Load().ActiveThemePackId == "new",
                "reselecting the same pack invalidates an older inventory");
            scan = window.ThemeSelectionVersion;
            window.Reload();
            Check(window.RemoveMissingTheme(scan) is null && LauncherAppearanceFile.Load().ActiveThemePackId == "new",
                "hot reload invalidates a pending inventory");
            missing = window.RemoveMissingTheme(window.ThemeSelectionVersion)!.Value;
            Check(missing.Saved && LauncherAppearanceFile.Load() is { ActiveThemePackId: null, UseLauncherIntro: false },
                "confirmed removal clears only the missing selection");

            Check(LauncherAppearanceFile.Save(dark with { ScaleMode = AppearanceScaleMode.Adaptive }), "seed adaptive scale");
            initial = window.Reload() with { UiScale = 124 };
            Check(window.Commit(initial, initial with { WallpaperDimPercent = 50 }).Saved &&
                File.ReadAllText(path).Contains("\"uiScale\": null") && LauncherAppearanceFile.Load().WallpaperDimPercent == 50,
                "viewport-only adaptive scale never becomes a stored preference");
            previous = File.ReadAllText(backup);
            using (File.Open(backup, FileMode.Open, FileAccess.Read, FileShare.Read))
                Check(LauncherAppearanceFile.Save(light) && File.ReadAllText(backup) == previous &&
                    LauncherAppearanceFile.Load().Theme == AppearanceTheme.Light, "locked backup cannot reject a live save");
            File.WriteAllText(path, "{");
            initial = window.Reload();
            Check(initial.ScaleMode == AppearanceScaleMode.Adaptive &&
                window.Commit(initial, initial with { Theme = AppearanceTheme.System }).Saved &&
                LauncherAppearanceFile.Load().Theme == AppearanceTheme.System && File.ReadAllText(backup) == previous,
                "repair from valid backup never rotates a corrupted live file");
            live = File.ReadAllText(path);
            Check(!LauncherAppearanceFile.Save(light with { WallpaperTitle = new string('x', 17000) }) &&
                File.ReadAllText(path) == live && File.ReadAllText(backup) == previous,
                "writes over the read limit leave both files intact");

            const string externalText = """{"theme":"Light","newPreference":{"value":42}}""";
            Check(!LauncherAppearanceFile.TryWrite(latest =>
            {
                File.WriteAllText(path, externalText);
                return latest with { Theme = AppearanceTheme.Dark };
            }, out _) && File.ReadAllText(path) == externalText && File.ReadAllText(backup) == previous,
                "concurrent manual file replacement wins before publish");
            bool competing = true;
            Check(LauncherAppearanceFile.TryWrite(latest =>
            {
                competing = Task.Factory.StartNew(() => LauncherAppearanceFile.Save(latest with { Theme = AppearanceTheme.Dark }),
                    CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default).GetAwaiter().GetResult();
                return latest with { DialogMotion = "fade" };
            }, out _) && !competing && File.ReadAllText(backup) == externalText,
                "concurrent writer refuses immediately and leaves the winning backup alone");
            initial = window.Reload();
            Check(window.Commit(initial, initial with { WindowRatio = AppearanceAspectRatio.Free }).Saved &&
                LauncherAppearanceFile.Load() is { Theme: AppearanceTheme.Light, DialogMotion: "fade" } reopened &&
                reopened.AdditionalPreferences?["newPreference"].GetProperty("value").GetInt32() == 42,
                "unknown preferences survive a narrow update");
            live = File.ReadAllText(path);
            previous = File.ReadAllText(backup);
            initial = window.Reload();
            using (File.Open(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                failed = window.Commit(initial, initial with { Theme = AppearanceTheme.Dark });
            Check(!failed.Saved && failed.HasPreview && File.ReadAllText(path) == live && File.ReadAllText(backup) == previous,
                "unreadable live file never falls back to a write based on another document");
            var recovered = window.Commit(failed.Display, failed.Display with { Theme = AppearanceTheme.System });
            Check(recovered.Saved && !recovered.HasPreview && LauncherAppearanceFile.Load().Theme == AppearanceTheme.System,
                "a new explicit choice replaces the failed preview after access returns");
            Environment.SetEnvironmentVariable("LAUNCHER_APPEARANCE_DIR", directory.FullName);
            File.WriteAllText(path, "{");
            previous = File.ReadAllText(backup);
            Check(!LauncherAppearanceFile.Save(light) && File.ReadAllText(path) == "{" && File.ReadAllText(backup) == previous,
                "isolated unreadable file does not adopt a backup or overwrite damaged content");
            File.Delete(path);
            initial = window.Reload();
            Check(window.Commit(initial, initial with { Theme = AppearanceTheme.Light }).Saved &&
                LauncherAppearanceFile.Load().Theme == AppearanceTheme.Light && File.ReadAllText(backup) == previous,
                "isolated first save creates the missing file and does not roll backups");
            live = File.ReadAllText(path);
            Check(!live.Contains("diskRevision", StringComparison.OrdinalIgnoreCase) &&
                !directory.EnumerateFiles("*.tmp").Any(), "no private revision or temporary files leaked");
        }
        finally
        {
            LauncherPaths.DataDir = savedRoot;
            Environment.SetEnvironmentVariable("LAUNCHER_APPEARANCE_DIR", savedOverride);
            LauncherWallpaperStore.Released.Clear();
            foreach (var file in directory.EnumerateFiles()) file.Delete();
            directory.Delete();
        }
    }
}
