using LauncherVI;

internal static class WorkshopUpdateNotificationChecks
{
    private static void Require(bool ok, string detail)
    {
        if (!ok) throw new InvalidOperationException(detail);
    }

    // Suppressing callbacks after stop is not enough. A live publisher must also release
    // its references to the retired view. Keep the test target out of the caller's frame.
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference RetireView(WorkshopUpdateNotifications source)
    {
        using var window = new ModuleManager(_ => { });
        var view = new object();
        source.Checked.Subscribe(window.Plugin, "catalog", _ => GC.KeepAlive(view));
        source.Failed.Subscribe(window.Update, "failure", _ => GC.KeepAlive(view));
        source.Progress.Subscribe(window.Mod, "progress", _ => GC.KeepAlive(view));
        return new WeakReference(view);
    }

    internal static async Task RunAsync()
    {
        var item = LauncherWorkshopCatalogParser.ParseExtensionsJson("""
            {"items":[{"kind":"mod","id":"sample","version":"1.0","package":{"url":"workshop/mods/sample.zip"}}]}
            """).Items.Single();
        var plugin = item with { Kind = "plugin", Id = "sample.plugin" };
        WorkshopModUpdate Update(string build) => new(item, new() { Kind = "mod", Id = item.Id },
            new ModTargetBuild("test/mod", "1", build, build));
        var snapshot = new WorkshopUpdateSnapshot([item, plugin], [Update("a"), Update("b")], [new(plugin, "0.9")]);
        var source = new WorkshopUpdateNotifications();
        var faults = new List<ModuleFault>();
        using var window = new ModuleManager(faults.Add);
        var deliveries = new List<string>();
        var failures = new List<string>();
        var phases = new List<ModUpdatePhase>();
        source.Checked.Subscribe(window.Mod, "workshop.mod-catalog", _ => throw new InvalidOperationException());
        source.Checked.Subscribe(window.Plugin, "workshop.plugin-updates", value =>
        {
            deliveries.Add(value.Plugins.Single().Item.Id);
            throw new IOException();
        });
        source.Checked.Subscribe(window.Update, "workshop.update-center", value =>
            deliveries.Add($"catalog={value.Catalog.Count},installations={value.Mods.Count}"));
        IModuleNotifications<IWorkshopUpdateCounts> counts = source.Checked;
        counts.Subscribe(window.Update, "workshop.title-counts", value =>
            deliveries.Add($"mods={value.ModCount},plugins={value.PluginCount}"));
        source.Failed.Subscribe(window.Update, "workshop.check-failed", _ => throw new ArgumentException());
        source.Failed.Subscribe(window.Update, "failure-display", failures.Add);
        source.Progress.Subscribe(window.Mod, "workshop.mod-update-progress", _ => throw new InvalidOperationException());
        source.Progress.Subscribe(window.Mod, "remaining-progress", value => phases.Add(value.Phase));

        bool current = true;
        Task<IReadOnlyList<WorkshopModUpdate>> Check(Task<WorkshopUpdateSnapshot?> result, bool interactive = true) =>
            source.CheckAsync(() => result, () => current, interactive, () => "check failed");
        var updates = await Check(Task.FromResult<WorkshopUpdateSnapshot?>(snapshot));
        Require(ReferenceEquals(updates, snapshot.Mods) && deliveries.SequenceEqual(
            ["sample.plugin", "catalog=2,installations=2", "mods=1,plugins=1"]) && failures.Count == 0,
            "a faulty observer masked a successful check or split the counts");
        Require(faults.Count == 2 && faults[0].Module == ModuleId.Mod && faults[1].Module == ModuleId.Plugin &&
            window.Update.Health.Failures == 0, "observer failure was attributed to the publisher");

        foreach (var phase in new[] { ModUpdatePhase.Queued, ModUpdatePhase.Active, ModUpdatePhase.Done, ModUpdatePhase.Idle })
            source.ReportProgress(new(updates[0], phase, .5, "progress"));
        Require(phases.SequenceEqual([ModUpdatePhase.Queued, ModUpdatePhase.Active, ModUpdatePhase.Done, ModUpdatePhase.Idle]),
            "progress receiver interrupted completion or cleanup");

        var original = new IOException("fixture");
        bool propagated = false;
        try { await Check(Task.FromException<WorkshopUpdateSnapshot?>(original)); }
        catch (IOException error) when (ReferenceEquals(error, original)) { propagated = true; }
        var background = await Check(Task.FromException<WorkshopUpdateSnapshot?>(original), interactive: false);
        Require(propagated && background.Count == 0 && failures.SequenceEqual(["check failed", "check failed"]) &&
            deliveries.Count == 3, "failure display masked the original error or fabricated a successful check");

        var late = new TaskCompletionSource<WorkshopUpdateSnapshot?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var replaced = Check(late.Task);
        current = false;
        late.SetResult(snapshot);
        Require((await replaced).Count == 0 && deliveries.Count == 3, "late result reached a newer check");
        current = true;
        var canceled = new TaskCompletionSource<WorkshopUpdateSnapshot?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = Check(canceled.Task);
        current = false;
        canceled.SetCanceled();
        Require((await pending).Count == 0 && failures.Count == 2, "canceled check became an error");

        window.Dispose();
        using var replacement = new ModuleManager(_ => { });
        int received = 0;
        counts.Subscribe(replacement.Update, "workshop.title-counts", _ => received++);
        current = true;
        await Check(Task.FromResult<WorkshopUpdateSnapshot?>(snapshot));
        source.ReportFailure("offline");
        source.ReportProgress(new(snapshot.Mods[0], ModUpdatePhase.Idle, 0, ""));
        Require(received == 1 && deliveries.Count == 3 && failures.Count == 2 && phases.Count == 4 && faults.Count == 8,
            "a closed window received a check, failure or progress from its replacement");
        var retired = RetireView(source);
        GC.Collect();
        Require(!retired.IsAlive, "the publisher retained a closed view");
        GC.KeepAlive(source);
    }
}
