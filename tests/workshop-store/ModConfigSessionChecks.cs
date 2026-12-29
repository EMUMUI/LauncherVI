using System.Text.Json;
using LauncherVI;
using LauncherVI.Engine;

internal static class ModConfigSessionChecks
{
    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException(detail);
    }

    internal static void Run(string testRoot)
    {
        const string id = "demo.session", declaration = "mods/demo.session.vi-menu.json", config = "mods/demo.ini";
        string root = Directory.CreateDirectory(Path.Combine(testRoot, "config-session")).FullName;
        WorkshopInstalledRecord Install(string build)
        {
            string path = Path.Combine(root, build);
            Directory.CreateDirectory(Path.Combine(path, "mods"));
            File.WriteAllText(Path.Combine(path, declaration), """
                {"schema":1,"fields":[{"key":"active","type":"toggle","label":{"en":"Active"},"default":true,
                  "binding":{"format":"ini","file":"mods/demo.ini","key":"flag","trueValue":"on","falseValue":"off"}}]}
                """);
            File.WriteAllText(Path.Combine(path, config), "flag=on");
            string[] files = [declaration, config];
            return new WorkshopInstalledRecord
            {
                Kind = "mod", Id = id, Version = "1", InstalledPath = path, TargetRepo = "sample/" + build,
                TargetVersion = "1", TargetBuildId = build, Files = [.. files],
                FileHashes = files.ToDictionary(f => f, f => LauncherWorkshopStore.ComputeFileSha256(Path.Combine(path, f)))
            };
        }
        Require(LauncherPaths.IsInside(testRoot, LauncherPaths.DataDir), "a temporary launcher data root is required");
        string ledger = Path.Combine(root, "installed.json");
        var registry = new LauncherWorkshopRegistry(ledger);
        var a = Install("a");
        var b = Install("b");
        registry.Save([a, b]);
        var operations = new LauncherPortOperation();
        bool current = true, running = false;
        var owner = new ModConfigOwner(operations, () => current, () => running);
        var prefs = Path.Combine(LauncherPaths.DataDir, "mod-menus", "mod-" + id + ".json");
        string first = Path.Combine(a.InstalledPath, config), second = Path.Combine(b.InstalledPath, config);
        void Unchanged(string reason) => Require(File.ReadAllText(first) == "flag=on" &&
            File.ReadAllText(second) == "flag=on" && !File.Exists(prefs) && !operations.IsBusy, reason);

        ModConfigSession Open(ModConfigEntry entry)
        {
            var requested = registry.ReadInventory()[0];
            var opened = ModConfigSession.OpenInstalledAsync(owner, registry, requested, entry).GetAwaiter().GetResult();
            return opened.Session ?? throw new InvalidOperationException($"{entry} open failed: {opened.Status}");
        }

        static Dictionary<string, JsonElement> Edit(ModConfigSession session, bool enable = false)
        {
            var menu = session.Menu ?? throw new InvalidOperationException("missing verified menu");
            var edited = menu.Read();
            edited["active"] = JsonSerializer.SerializeToElement(enable);
            return edited;
        }

        foreach (var entry in Enum.GetValues<ModConfigEntry>())
        {
            foreach (var changed in new[] { a, b })
            {
                using var stale = Open(entry);
                var edit = Edit(stale);
                changed.Version = "2";
                registry.Save([a, b]);
                Require(stale.Save(edit) == ModConfigStatus.Changed, $"{entry} accepted a replaced {changed.TargetRepo}");
                changed.Version = "1";
                registry.Save([a, b]);
                Require(stale.Check() == ModConfigStatus.Changed, $"{entry} revived a stale form");
                Unchanged($"{entry} wrote files after a same-path replacement");
            }

            using var canceled = Open(entry);
            var values = Edit(canceled);
            canceled.Dispose();
            Require(canceled.Save(values) == ModConfigStatus.Changed, $"{entry} accepted a canceled form");
            using var retired = Open(entry);
            values = Edit(retired);
            current = false;
            Require(retired.Save(values) == ModConfigStatus.Changed, $"{entry} saved after window close");
            current = true;
            Require(retired.Check() == ModConfigStatus.Changed, $"{entry} reused the previous window");
            Unchanged($"{entry} wrote on close or cancel");
        }

        int checks = 0;
        var superseded = owner with { Current = () => ++checks == 1 };
        var late = ModConfigSession.OpenInstalledAsync(superseded, registry, registry.ReadInventory()[0],
            ModConfigEntry.Management).GetAwaiter().GetResult();
        Require(late is (ModConfigStatus.Changed, null), "late resolution escaped a closed page");
        using (var editing = Open(ModConfigEntry.Discovery))
        {
            var values = Edit(editing);
            Require(!operations.IsBusy, "editing retained an exclusive lease");
            using (operations.TryEnter())
                Require(editing.Save(values) == ModConfigStatus.Busy, "launch lease bypassed");
            using (operations.TryEnterUpdate())
                Require(editing.Save(values) == ModConfigStatus.Busy, "update lease bypassed");
            WithOtherMutation(() => Require(editing.Save(values) == ModConfigStatus.Busy, "inventory gate bypassed"));
            running = true;
            Require(editing.Save(values) == ModConfigStatus.Conflict, "running game bypassed");
            running = false;
            string healthy = File.ReadAllText(ledger);
            File.WriteAllText(ledger, "{}");
            Require(editing.Save(values) == ModConfigStatus.Conflict && File.ReadAllText(ledger) == "{}",
                "unreadable inventory was treated as empty or repaired");
            File.WriteAllText(ledger, healthy);
            Unchanged("a blocked save changed data or leaked the lease");
            File.WriteAllText(second, "flag=on\n# external edit");
            Require(editing.Save(values) == ModConfigStatus.Conflict && File.ReadAllText(second) == "flag=on\n# external edit",
                "an external edit was overwritten");
            File.WriteAllText(second, "flag=on");
            Unchanged("a digest conflict leaked a partial edit");
        }

        using (var editing = Open(ModConfigEntry.Management))
        {
            var values = Edit(editing);
            string path = Path.Combine(b.InstalledPath, declaration), original = File.ReadAllText(path);
            File.WriteAllText(path, "{}");
            Require(editing.Save(values) == ModConfigStatus.Changed, "a tampered sibling declaration was accepted");
            File.WriteAllText(path, original);
            Unchanged("tampered menu caused a partial write");
        }

        var local = Install("local");
        local.SourceType = "local";
        var pack = Install("pack");
        pack.PackComponents = [];
        Require(ModConfigSession.ConfigurableRows([a, b, local, pack]).SetEquals([a, b]),
            "management buttons offered for an unrelated local import or a pack");
        foreach (var entry in Enum.GetValues<ModConfigEntry>())
        {
            using var editing = Open(entry);
            bool enable = entry == ModConfigEntry.Discovery;
            var values = Edit(editing, enable);
            local.Version += "1";
            registry.Save([a, b, local, pack]);
            Require(editing.Save(values) == ModConfigStatus.Ready, $"{entry} normal save rejected");
            string expected = enable ? "flag=on" : "flag=off";
            Require(File.ReadAllText(first) == expected && File.ReadAllText(second) == expected &&
                File.ReadAllText(Path.Combine(local.InstalledPath, config)) == "flag=on" &&
                File.ReadAllText(Path.Combine(pack.InstalledPath, config)) == "flag=on" && File.Exists(prefs),
                $"{entry} wrote the wrong installations");
            Require(editing.Save(values) == ModConfigStatus.Changed && !operations.IsBusy, "commit was replayable");
        }

        foreach (var excluded in registry.ReadInventory().Skip(2))
            Require(ModConfigSession.OpenInstalledAsync(owner, registry, excluded, ModConfigEntry.Management)
                .GetAwaiter().GetResult() is (ModConfigStatus.Changed, null), "local import or pack acquired a workshop menu");

        a.Files = [config];
        a.ConfigPath = "{repoDir}/generated";
        registry.Save([a]);
        using (var folder = Open(ModConfigEntry.Discovery))
        {
            Require(folder.Check() == ModConfigStatus.DirectoryMissing, "missing folder opened the installer");
            string expected = Directory.CreateDirectory(Path.Combine(a.InstalledPath, "generated")).FullName;
            Require(folder.Check() == ModConfigStatus.Ready && folder.ConfigDirectory == expected,
                "verified folder was not retained");
            a.ConfigPath = "";
            registry.Save([a]);
            Require(folder.Check() == ModConfigStatus.Changed, "replaced folder opened the installer");
        }
        using var empty = Open(ModConfigEntry.Discovery);
        Require(empty.Check() == ModConfigStatus.NoConfig, "unchanged mod without settings lost installer fallback");
        Require(ModConfigSession.OpenInstalledAsync(owner, registry, registry.ReadInventory()[0], ModConfigEntry.Management)
            .GetAwaiter().GetResult() is (ModConfigStatus.Changed, null), "missing management menu became an installation request");

        // A menu without native bindings writes only the launcher's preferences. It still
        // needs the same ownership checks, even when two installations have the same version.
        string package = Path.Combine(a.InstalledPath, declaration);
        File.WriteAllText(package, """
            {"schema":1,"fields":[{"key":"active","type":"toggle","label":{"en":"Active"},"default":true}]}
            """);
        a.Files = [declaration];
        a.FileHashes[declaration] = LauncherWorkshopStore.ComputeFileSha256(package);
        registry.Save([a]);
        var oldRow = registry.ReadInventory()[0];
        string previous = File.ReadAllText(prefs);
        using (var stale = Open(ModConfigEntry.Management))
        {
            var changes = Edit(stale);
            a.InstallId = Guid.NewGuid().ToString();
            registry.Save([a]);
            Require(stale.Save(changes) == ModConfigStatus.Changed && File.ReadAllText(prefs) == previous,
                "identical release with a new install ID accepted stale preferences");
        }
        Require(ModConfigSession.OpenInstalledAsync(owner, registry, oldRow, ModConfigEntry.Discovery)
            .GetAwaiter().GetResult() is (ModConfigStatus.Changed, null), "stale discovery selection was reopened");
        using (var preferences = Open(ModConfigEntry.Management))
        {
            var values = Edit(preferences);
            running = true;
            Require(preferences.Save(values) == ModConfigStatus.Conflict && File.ReadAllText(prefs) == previous,
                "a preference-only menu ignored the running game");
            running = false;
            File.WriteAllText(prefs, "{");
            Require(preferences.Save(values) == ModConfigStatus.WriteFailed && File.ReadAllText(prefs) == "{",
                "corrupt preferences were overwritten");
            File.WriteAllText(prefs, previous);
            Require(preferences.Save(values) == ModConfigStatus.Ready && File.ReadAllText(prefs) != previous,
                "preference-only save failed after a transient conflict");
        }
        CheckLegacyExtra(root, owner);
    }

    private static void WithOtherMutation(Action check)
    {
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var writer = Task.Run(() =>
        {
            lock (LauncherWorkshopRegistry.MutationGate)
            {
                entered.Set();
                Require(release.Wait(TimeSpan.FromSeconds(5)), "save blocked on the inventory gate");
            }
        });
        try
        {
            Require(entered.Wait(TimeSpan.FromSeconds(5)), "writer did not start");
            check();
        }
        finally
        {
            release.Set();
            writer.GetAwaiter().GetResult();
        }
    }

    private static void CheckLegacyExtra(string root, ModConfigOwner owner)
    {
        const string id = "community.vi-emotes";
        using var profiles = JsonDocument.Parse(typeof(ModMenu).Assembly.GetManifestResourceStream("LauncherVI.ModConfigProfiles")!);
        var profile = profiles.RootElement.EnumerateArray().Single(p => p.GetProperty("id").GetString() == id);
        string extra = Path.Combine(root, "extra");
        Directory.CreateDirectory(Path.Combine(extra, "scripts/.data"));
        string path = Path.Combine(extra, "scripts/.data/vi_emotes.json");
        const string original = """{"settings":{"music":true,"sync_radius":220,"unknown":27},"version":10}""";
        File.WriteAllText(Path.Combine(extra, "scripts/vi_emotes.luau"), "fixture");
        File.WriteAllText(path, original);
        var build = new InstalledBuild
        {
            Directory = extra, Repo = "sample/extra", Version = "1", BuildId = "1", FileName = "fixture.exe",
            Extras = new() { ["emotes"] = new() { Target = extra, SourceSha256 = profile.GetProperty("sha256").GetString()!,
                Files = [new() { RelativePath = "scripts/vi_emotes.luau" }] } }
        };
        LauncherInstalledBuilds.Record(build);
        try
        {
            foreach (bool replace in new[] { true, false })
            {
                var menu = ModMenu.ExtraMenus([build]).Single().Menu;
                using var editing = ModConfigSession.OpenExtra(owner, menu);
                Require(editing.Check() == ModConfigStatus.Ready, "unadopted component requires a workshop record");
                var values = menu.Read();
                foreach (var field in menu.Inputs) values.TryAdd(field.Key, field.Default);
                values["music"] = JsonSerializer.SerializeToElement(false);
                if (replace)
                {
                    build.InstalledAt = "replacement";
                    LauncherInstalledBuilds.Record(build);
                    Require(editing.Save(values) == ModConfigStatus.Changed && File.ReadAllText(path) == original,
                        "replaced legacy build still accepted a form");
                }
                else
                {
                    Require(editing.Save(values) == ModConfigStatus.Ready, "verified legacy component rejected");
                    using var json = JsonDocument.Parse(File.ReadAllText(path));
                    var settings = json.RootElement.GetProperty("settings");
                    Require(!settings.GetProperty("music").GetBoolean() && settings.GetProperty("unknown").GetInt32() == 27,
                        "legacy component settings lost");
                }
            }
        }
        finally { LauncherInstalledBuilds.Forget(build.Repo, build.Version, build.BuildId); }
    }
}
