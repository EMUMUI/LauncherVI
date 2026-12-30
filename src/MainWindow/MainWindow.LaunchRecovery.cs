using LauncherVI.Engine;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace LauncherVI;

public sealed partial class MainWindow
{
    private PortLaunchProfile? RecoveryProfile(InstalledPort installed) =>
        LauncherPortProfiles.ResolveForRepo(installed.Repo, VersionFor(installed.Repo, installed.Version),
            ActiveRepositoryCatalog?.Find(installed.Repo), installed.PortDir);

    private Task RunWithTrialSettingsAsync(string repo, string version, IReadOnlyDictionary<string, string> values)
    {
        var installed = _settingsSession.Current.FindInstalled(repo);
        if (installed is null || RecoveryProfile(installed) is not { } profile)
        {
            SetLaunchHintSticky(_text.Get("recoverySelectionChanged"));
            return Task.CompletedTask;
        }
        return StartTrialAsync(new(repo, version, profile.Id, new Dictionary<string, string>(values))
            { ExpectedDirectory = installed.PortDir });
    }

    private async Task StartTrialAsync(LaunchTrial trial)
    {
        if (_closed) return;
        await NavigateToAsync(ShellPage.Home);
        if (_closed || _launchInFlight || _visiblePage != ShellPage.Home || _settingsSession.Game.IsRunning ||
            !string.Equals(SelectedRepository, trial.Repo, StringComparison.OrdinalIgnoreCase) ||
            !trial.Matches(_settingsSession.Current.FindInstalled(trial.Repo)))
        {
            if (!_closed) SetLaunchHintSticky(_text.Get("recoverySelectionChanged"));
            return;
        }
        await RunLaunchFlowAsync(trial: trial);
    }

    private Task ShowLaunchRecoveryAsync() => ReviewRecoveryAsync(SelectedRepository);

    private async Task ReviewRecoveryAsync(string? repo)
    {
        if (_closed || Root.XamlRoot is not { } root) return;
        try
        {
            var theme = LauncherDialogTheme.FromPalette(GetShellPalette(),
                _appearance.WindowStyle == AppearanceWindowStyle.Windows11);
            var stack = new StackPanel { Spacing = 10 };
            void Line(string value, double size = 14) => stack.Children.Add(LauncherDialog.Text(value, theme, fontSize: size));
            LaunchTrial? trial = null;
            bool versionChanged = false;
            if (string.IsNullOrEmpty(repo) || repo == CustomRepositoryId ||
                _settingsSession.Current.FindInstalled(repo) is not { } installed)
                Line(_text.Get("recoveryNoInstall"));
            else if (await Task.Run(() => KnownGoodRun.Read(LauncherPaths.DataDir, repo)) is not { } prior)
                Line(_text.Get("recoveryNoRun"));
            else
            {
                var profile = RecoveryProfile(installed);
                var now = await _recovery.CaptureAsync(_settingsSession.Current, installed, profile);
                if (_closed) return;
                if (now is null) throw new InvalidOperationException();
                Line(string.Format(_text.Get("recoverySummary"), repo, prior.Version,
                    prior.Started.ToLocalTime().ToString("g"), prior.Seconds / 60), 16);
                versionChanged = prior.Version != now.Version;
                if (versionChanged) Line(string.Format(_text.Get("recoveryVersion"), prior.Version, now.Version));
                var changes = new List<string>();
                var compatible = new Dictionary<string, string>();
                foreach (string key in prior.Graphics.Keys.Union(now.Graphics.Keys).Order(StringComparer.Ordinal))
                {
                    var before = prior.Graphics.GetValueOrDefault(key);
                    var after = now.Graphics.GetValueOrDefault(key);
                    if (before == after) continue;
                    var option = profile?.AllOptions().FirstOrDefault(o => o.Key == key);
                    string label = option?.Label(_text.Language) ?? RecoveryLabel(key);
                    bool usable = prior.Profile == now.Profile && before is not null && (profile is null
                        ? LaunchTrial.ValidClassic(key, before)
                        : option is not null && LaunchTrial.CanApply(profile, option, before));
                    if (usable) compatible[key] = before!;
                    string row = $"{label}    {before ?? "—"} → {after ?? "—"}";
                    changes.Add(usable ? row : string.Format(_text.Get("recoveryViewOnly"), row));
                }
                if (prior.Mods is null || now.Mods is null) changes.Add(_text.Get("recoveryNoMods"));
                else
                {
                    string Describe(KnownGoodRun.Mod? item) => item is null ? "—" :
                        $"{item.Version} {_text.Get(item.Enabled ? "modsStateEnabled" : "modsStateDisabled")}";
                    foreach (var (before, after) in prior.ModChanges(now))
                    {
                        var mod = (after ?? before)!;
                        var name = string.IsNullOrWhiteSpace(mod.Name) ? mod.Id : mod.Name;
                        changes.Add($"{name}    {Describe(before)} → {Describe(after)}");
                    }
                }
                Line(changes.Count > 0 ? string.Join('\n', changes) : _text.Get("recoveryNoChanges"));
                if (compatible.Count > 0)
                {
                    trial = new LaunchTrial(repo, now.Version, now.Profile, compatible)
                        { ExpectedDirectory = installed.PortDir };
                    Line(string.Format(_text.Get("recoveryTrialHint"), compatible.Count), 13);
                }
            }
            if (_closed || Root.XamlRoot != root) return;
            var dialog = LauncherDialog.Create(root, theme, _text.Get("recoveryTitle"), stack,
                primaryButtonText: trial is not null ? _text.Get("recoveryTrial") : null,
                secondaryButtonText: versionChanged ? _text.Get("recoveryVersions") : null,
                closeButtonText: _text.Get("close"), defaultButton: ContentDialogButton.Close, useNativeTitle: true);
            AutomationProperties.SetAutomationId(dialog, "LaunchRecovery");
            var result = await LauncherDialog.TryShowSerializedAsync(dialog, "launch",
                () => !_closed && !_launchInFlight && Root.XamlRoot == root);
            if (_closed) return;
            if (result == ContentDialogResult.Primary && trial is not null)
                await StartTrialAsync(trial);
            else if (result == ContentDialogResult.Secondary && versionChanged)
            {
                await NavigateToAsync(ShellPage.Home);
                if (!_closed && SelectedRepository == repo) OpenRepositoryPicker();
            }
        }
        catch (Exception e)
        {
            LauncherLog.Write("launch", $"Recovery review unavailable ({e.GetType().Name})");
            if (!_closed) SetLaunchHintSticky(_text.Get("recoveryUnavailable"));
        }
    }

    private string RecoveryLabel(string key) => key switch
    {
        "res" => _text.Get("launchParamsResolution"),
        "dlss" => _text.Get("launchParamsDlss"),
        "fps" => "FPS",
        "framegen" => _text.Get("launchParamsFramegenMultiplier"),
        "fgType" => _text.Get("launchParamsFramegen"),
        "seriesS" => "Series S",
        "texture_quality" => _text.Get("launchParamsTextureQuality"),
        "rayTracing" => _text.Get("launchParamsRayTracing"),
        "vsync" => "VSync",
        _ => key
    };
}
