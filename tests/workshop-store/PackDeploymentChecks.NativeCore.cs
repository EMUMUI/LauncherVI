using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LauncherVI.Engine;

namespace LauncherVI;

internal static partial class PackDeploymentChecks
{
    // All files, including the DLL, contain synthetic text. Only the workshop ZIP reader opens them.
    private static async Task CheckNativeCoreAsync(WorkshopItem template, ModTargetBuild target,
        LauncherWorkshopRegistry registry, string ledger)
    {
        const string id = "community.vi-gangnamstyle";
        const string dll = "mods/vi_dance_core.dll";
        const string menu = "mods/vi_dance/community.vi-gangnamstyle.vi-menu.json";
        const string config = "mods/vi_dance/config.ini";
        const string unbound = "mods/vi_dance/other.ini";
        const string data = "mods/vi_dance/dance.dat";
        const string music = "mods/vi_dance/music.ogg";
        const string declaration = """
            {"schema":1,"fields":[
              {"key":"key","type":"hotkey","label":{"en":"Dance"},"default":"F2",
               "binding":{"format":"ini","file":"mods/vi_dance/config.ini","key":"hotkey"}},
              {"key":"volume","type":"slider","label":{"en":"Volume"},"min":0,"max":100,"default":40,
               "binding":{"format":"ini","file":"mods/vi_dance/config.ini","key":"volume"}}]}
            """;
        const string initial = "hotkey=F3\r\nvolume=55\r\nother=keep\r\n";
        const string updated = "hotkey=F4\r\nvolume=65\r\nother=new\r\n";
        string At(string rel) => Path.Combine(target.Directory, rel);
        var archives = new Dictionary<string, string>();
        PackComponent Zip(string part, string version, params (string Path, string Content)[] files)
        {
            string path = archives[part] = At(part == "core" ? "00_core.zip" : "01_addon.zip");
            using (var zip = new ZipArchive(File.Create(path), ZipArchiveMode.Create))
                foreach (var file in files)
                {
                    using var stream = zip.CreateEntry(file.Path).Open();
                    stream.Write(Encoding.UTF8.GetBytes(file.Content));
                }
            return new(part, version, new Dictionary<string, string>(), part == "core", "", "",
                new FileInfo(path).Length, Hash(File.ReadAllBytes(path)), [], "", "");
        }
        static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        WorkshopItem Pack(PackComponent core, params PackComponent[] extras) => template with
        {
            Id = id, Version = core.Version, Pack = new("mods-dir", [core, .. extras], "")
        };
        Task<WorkshopOperationResult> Apply(WorkshopItem item, WorkshopInstalledRecord? previous = null,
            params string[] selected) => LauncherWorkshopStore.ApplyPackAsync(item, target, previous,
                WorkshopPackPlanner.Plan(item.Pack!, previous, selected, [], "en"), archives, "en", default, registry, _ => null);
        WorkshopInstalledRecord Current() => registry.ReadInventory().Single();
        var owner = new ModConfigOwner(new(), () => true, () => false);
        Task<(ModConfigStatus Status, ModConfigSession? Session)> Open(WorkshopInstalledRecord record) =>
            ModConfigSession.OpenInstalledAsync(owner, registry, record, ModConfigEntry.Management);

        int maxStem = 255 - ".dll".Length - LauncherWorkshopStore.DisabledSuffix.Length;
        string tooLongToDisable = "mods/" + new string('x', maxStem + 1) + ".dll";
        foreach (string bad in new[] { "mods/.dll", "mods/vi_dance/x.dll", @"mods\vi_dance\x.dll", tooLongToDisable,
            "mods/x.dll.disabled", "mods/x.asi", "mods/x.exe", "mods/x.cmd", "mods/x.ps1", "mods/x.bat" })
        {
            var blocked = await Apply(Pack(Zip("core", "1.0", (bad, "stub"))));
            Require(!blocked.Ok && !File.Exists(At(bad)) && registry.ReadInventory().Count == 0,
                $"A core published a forbidden member: {bad}");
        }
        var optional = Zip("addon", "1.0", (dll, "untrusted"));
        var basis = Zip("core", "1.0", (data, "data"));
        foreach (bool required in new[] { false, true })
        {
            // Select the add-on first: download order must never grant the core's DLL permission.
            var result = await Apply(Pack(basis, optional with { Required = required }), null, "addon");
            Require(!result.Ok && !File.Exists(At(dll)) && !File.Exists(At(data)) && registry.ReadInventory().Count == 0,
                $"A non-core component installed a DLL (required={required}).");
        }
        Require((await Apply(Pack(basis))).Ok, "Data-only control package failed to install.");
        var dataOnly = Current();
        Require(!(await Apply(Pack(basis, optional), dataOnly, "addon")).Ok && !File.Exists(At(dll)) &&
            Current().PackComponents is [{ Id: "core" }] && File.ReadAllText(At(data)) == "data",
            "An add-on downloaded on its own inherited the retained core's DLL permission.");
        dataOnly.DisabledFiles.Add("mods/unrelated.dll.disabled");
        Require(!LauncherWorkshopStore.ValidPackInventory(dataOnly) &&
            LauncherWorkshopStore.UninstallModRecord(Current(), registry, _ => null).Ok,
            "A data-only inventory gained an unrelated disabled entry.");
        File.WriteAllText(At("vise_core.dll"), "active");
        var hook = await Apply(Pack(Zip("core", "1.0", ("mods/ViceHook.dll", "stub"), (data, "asset"))));
        Require(!hook.Ok && !File.Exists(At("mods/ViceHook.dll")) && !File.Exists(At(data)) &&
            File.ReadAllText(At("vise_core.dll")) == "active", "Native pack bypassed the VISE loader conflict.");
        File.Delete(At("vise_core.dll"));
        var dotted = Zip("core", "1.0", ("mods/vendor.plugin.DLL", "stub"));
        Require((await Apply(Pack(dotted))).Ok && LauncherWorkshopStore.ValidPackInventory(Current()) &&
            LauncherWorkshopStore.UninstallModRecord(Current(), registry, _ => null).Ok,
            "A single-level DLL with a dotted name and upper-case extension was rejected.");

        var addon = Zip("addon", "1.0", (music, "sound"));
        WorkshopItem Release(string version, string defaults) => Pack(Zip("core", version,
            (dll, "stub-" + version), (menu, declaration), (config, defaults), (unbound, "other=" + version),
            (data, version)), addon);
        var v1 = Release("1.0", initial);
        var first = v1.Pack!.Components[0];
        var mismatched = first with { Sha256 = Hash("different archive"u8.ToArray()) };
        Require(!(await Apply(Pack(mismatched))).Ok && !File.Exists(At(dll)) && registry.ReadInventory().Count == 0,
            "An unverified core installed its native entry.");
        string otherSlot = At(dll + LauncherWorkshopStore.DisabledSuffix);
        Directory.CreateDirectory(Path.GetDirectoryName(otherSlot)!);
        File.WriteAllText(otherSlot, "local");
        Require(!(await Apply(v1)).Ok && !File.Exists(At(dll)) && !File.Exists(At(config)) &&
            File.ReadAllText(otherSlot) == "local" && registry.ReadInventory().Count == 0,
            "Installing the active core collided with an unmanaged disabled DLL.");
        File.Delete(otherSlot);
        var installed = await Apply(v1, null, "addon");
        Require(installed.Ok && installed.DownloadedComponentCount == 2 && File.ReadAllText(At(dll)) == "stub-1.0" &&
            Current().FileHashes[dll] == Hash("stub-1.0"u8.ToArray()) && LauncherWorkshopStore.ValidPackInventory(Current()),
            "Verified native core was not registered: " + installed.Message);

        void RejectLedger(Action<WorkshopInstalledRecord> change, string reason, bool rehash = true)
        {
            var invalid = Current();
            change(invalid);
            if (rehash) invalid.Sha256 = Hash(JsonSerializer.SerializeToUtf8Bytes(invalid.PackComponents));
            Require(!LauncherWorkshopStore.ValidPackInventory(invalid) &&
                !ModConfigSession.ConfigurableRows([invalid]).Contains(invalid), "Forged ledger accepted: " + reason);
        }
        RejectLedger(r => r.PackComponents![0] = r.PackComponents[0] with { Required = false }, "optional first component");
        RejectLedger(r => r.PackComponents![0] = r.PackComponents[0] with { Required = null }, "unknown core role");
        RejectLedger(r => r.PackComponents![0] = r.PackComponents[0] with { Sha256 = new string('x', 64) }, "invalid archive hash");
        RejectLedger(r => r.FileHashes[dll] = new string('x', 64), "invalid DLL hash");
        RejectLedger(r => r.PackComponents![0].Files.Remove(dll), "unowned entry");
        RejectLedger(r => { r.PackComponents![0].Files.Remove(dll); r.PackComponents[1].Files.Add(dll); }, "addon owner");
        RejectLedger(r => r.Sha256 = mismatched.Sha256, "bad component digest", rehash: false);
        RejectLedger(r => r.DisabledFiles.Add(dll + LauncherWorkshopStore.DisabledSuffix), "invalid disabled mapping");

        Require(LauncherWorkshopStore.SetModEnabled(Current(), false, registry, _ => null).Ok, "Could not disable a pack.");
        var disabled = Current();
        Require(LauncherWorkshopStore.ValidPackInventory(disabled) && !File.Exists(At(dll)) &&
            File.Exists(At(dll + LauncherWorkshopStore.DisabledSuffix)) &&
            (await Open(disabled)).Session is null,
            "Disabled native pack remained configurable or lost its DLL slot.");
        var sibling = Current();
        sibling.InstalledPath = At("disabled-build");
        sibling.TargetBuildId = "disabled-build";
        sibling.InstallId = Guid.NewGuid().ToString("N");
        foreach (string file in sibling.Files)
        {
            string path = LauncherModRollback.RecordedPath(sibling, file);
            string copy = Path.Combine(sibling.InstalledPath, path);
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            File.Copy(At(path), copy);
        }
        Require(LauncherWorkshopStore.SetModEnabled(disabled, true, registry, _ => null).Ok && File.Exists(At(dll)),
            "Could not re-enable a native pack.");
        Console.WriteLine("PASS  Native pack core, archive verification, data-only add-ons and inventory guards");

        var current = Current();
        File.AppendAllText(At(menu), " ");
        Require(!ModConfigSession.ConfigurableRows([current]).Contains(current) && (await Open(current)).Session is null,
            "An edited declaration was treated as the signed menu.");
        File.WriteAllText(At(menu), declaration);
        Require(ModConfigSession.ConfigurableRows([current]).Contains(current), "Missing pack menu entry.");
        registry.Save([current, sibling]);
        var opened = await Open(current);
        using (var session = opened.Session ?? throw new InvalidOperationException("Pack menu unavailable: " + opened.Status))
        {
            var values = session.Menu!.Read();
            Require(values["key"].GetString() == "F3" && values["volume"].GetInt32() == 55,
                "Menu used field defaults instead of the installed INI.");
            values["key"] = JsonSerializer.SerializeToElement("Ctrl+F8");
            values["volume"] = JsonSerializer.SerializeToElement(73);
            Require(session.Save(values) == ModConfigStatus.Ready, "The pack menu could not save player settings.");
        }
        Require(File.ReadAllText(Path.Combine(sibling.InstalledPath, config)) == initial,
            "Saving the active pack also edited a disabled installation.");
        registry.Save([current]);
        var player = File.ReadAllBytes(At(config));
        Require(Encoding.UTF8.GetString(player) == "hotkey=Ctrl+F8\r\nvolume=73\r\nother=keep\r\n" &&
            ModMenu.ModifiedConfigs(Current()).SetEquals([config]) &&
            LauncherWorkshopStore.GetModHealth(Current(), true) == ModHealth.Ready,
            "The menu changed unrelated fields or failed to identify the player configuration.");
        Console.WriteLine("PASS  Verified nested pack menu reads and writes hotkey and volume");

        bool Preserved(string defaults) => File.ReadAllBytes(At(config)).SequenceEqual(player) &&
            Current().FileHashes[config] == Hash(Encoding.UTF8.GetBytes(defaults));
        Task<WorkshopOperationResult> Repair(WorkshopItem item)
        {
            var record = Current();
            var repair = WorkshopPackPlanner.PlanRepair(item.Pack!, record, ["core"], "en");
            return LauncherWorkshopStore.ApplyPackAsync(item, target, record, repair, archives, "en", default, registry, _ => null);
        }

        // There is no persisted PlayerConfigs hint yet. A missing declaration must be
        // recovered from the exact reviewed archive before exempting its bound INI.
        Require(Current().PlayerConfigs is not { Count: > 0 }, "Fixture bypassed first repair with a saved exception.");
        File.Delete(At(menu));
        var clean = Current();
        var forged = Current();
        forged.FileHashes[menu] = Hash("other menu"u8.ToArray());
        registry.Save([forged]);
        Require(!(await Repair(v1)).Ok && !File.Exists(At(menu)) && Preserved(initial),
            "Repair trusted an unverified staged menu.");
        registry.Save([clean]);
        using (File.Open(At(config), FileMode.Open, FileAccess.Read, FileShare.Read))
            Require((await Repair(v1)).Ok && File.ReadAllText(At(menu)) == declaration && Preserved(initial),
                "Repair could not restore the original menu without touching the edited INI.");

        File.Delete(At(data));
        foreach (string file in new[] { dll, unbound, menu })
        {
            var original = File.ReadAllBytes(At(file));
            File.AppendAllText(At(file), " ");
            Require(!(await Repair(v1)).Ok && !File.Exists(At(data)) && Preserved(initial),
                "Repair ignored a changed sibling: " + file);
            File.WriteAllBytes(At(file), original);
        }
        var repaired = await Repair(v1);
        Require(repaired.Ok && repaired.DownloadedComponentCount == 0 && File.ReadAllText(At(data)) == "1.0" && Preserved(initial),
            "Repair blocked a bound configuration or adopted the player's hash.");
        var v2 = Release("2.0", updated);
        foreach (string file in new[] { dll, unbound, data, menu })
        {
            var original = File.ReadAllBytes(At(file));
            File.AppendAllText(At(file), " ");
            Require(!(await Apply(v2, Current(), "addon")).Ok && Preserved(initial) && Current().Version == "1.0",
                "Upgrade ignored a changed sibling: " + file);
            File.WriteAllBytes(At(file), original);
        }
        using (File.Open(ledger, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var rollback = await Apply(v2, Current(), "addon");
            Require(!rollback.Ok && rollback.Deployment?.Compensation == ModCompensation.Restored &&
                Preserved(initial) && File.ReadAllText(At(dll)) == "stub-1.0", "Failed upgrade lost the prior core.");
        }
        using (File.Open(At(config), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            var upgrade = await Apply(v2, Current(), "addon");
            Require(upgrade.Ok && upgrade.DownloadedComponentCount == 1 && Preserved(updated) && Current().PlayerConfigs is [config] &&
                File.ReadAllText(At(dll)) == "stub-2.0" && File.ReadAllText(At(unbound)) == "other=2.0" &&
                LauncherWorkshopStore.GetModHealth(Current(), true) == ModHealth.Ready,
                "Upgrade did not preserve the INI with the new default digest: " + upgrade.Message);
        }
        var configured = LauncherWorkshopStore.ConfigureInstalledPack(Current(), target, ["core"], [], "en", default,
            registry, _ => null);
        Require(configured.Ok && configured.DownloadedComponentCount == 0 && !File.Exists(At(music)) && Preserved(updated) &&
            Current().PlayerConfigs is [config], "Removing an optional component changed the configuration.");
        var addedAddon = await Apply(v2, Current(), "addon");
        Require(addedAddon.Ok && addedAddon.DownloadedComponentCount == 1 && File.Exists(At(music)) && Preserved(updated) &&
            Current().PlayerConfigs is [config], "Adding an optional component lost the configuration.");
        File.Delete(At(data));
        Require((await Repair(v2)).Ok && File.ReadAllText(At(data)) == "2.0" && Preserved(updated),
            "The upgraded core was no longer repairable.");
        Require(LauncherWorkshopStore.UninstallModRecord(Current(), registry, _ => null).Ok &&
            !File.Exists(At(dll)) && File.ReadAllBytes(At(config)).SequenceEqual(player),
            "Uninstall deleted the edited player configuration or left the DLL installed.");
        Console.WriteLine("PASS  Bound pack settings survive repair, rollback, upgrade and component selection");
    }
}
