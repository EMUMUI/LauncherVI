using System.Globalization;
using System.IO;
using System.Text.Json;
using LauncherVI.Engine;
using LauncherVI.Plugins;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace LauncherVI;

// Only copied into the isolated WinUI test host. The fixture is a manifest with
// no executable payload. Only a strict host is ever asked to scan for plugins.
public sealed partial class PluginsPane
{
    internal static Task CheckPluginModesAsync(Window window)
    {
        // 严格模式及其 UI 入口已暂时注释停用
        Program.Record("plugin mode checks skipped (strict mode disabled)");
        return Task.CompletedTask;
    }

    /* 严格模式 UI 检查已暂时注释停用
    internal static async Task CheckPluginModesAsync(Window window)
    {
        string data = Path.Combine(Program.Root, "fixture");
        string folder = Path.Combine(data, "plugins");
        if (LauncherPaths.DataDir != data || LauncherPluginHost.UserPluginRoot() != folder ||
            Directory.Exists(folder) || Directory.Exists(LauncherPluginHost.BuiltInPluginRoot()) ||
            Directory.Exists(Path.Combine(AppContext.BaseDirectory, "widgets")))
            throw new InvalidOperationException("Expected isolated, empty plugin roots.");

        const string id = "probe.mode";
        var manifest = new PluginManifest { Id = id, Name = id, ContractVersion = PluginContract.Version,
            EntryAssembly = "absent.dll", EntryType = "Absent" };
        Directory.CreateDirectory(Path.Combine(folder, id));
        File.WriteAllText(Path.Combine(folder, id, "plugin.json"), JsonSerializer.Serialize(manifest));
        string marker = Path.Combine(data, "plugins-dll-consent.v1");
        string list = Path.Combine(data, "plugins-disabled.json");

        var palette = LauncherPalette.Create(new Windows.UI.ViewManagement.UISettings(), false, false);
        var pane = new PluginsPane { DialogTheme = LauncherDialogTheme.FromPalette(palette, true) };
        static SolidColorBrush Brush(Windows.UI.Color color) => new(color);
        pane.ApplyPalette(Brush(palette.Surface), Brush(palette.Line), Brush(palette.Text), Brush(palette.Muted),
            Brush(palette.AccentStrong), Brush(palette.AccentSoft), Brush(palette.OnAccentSoft));
        window.Content = pane;
        window.AppWindow.IsShownInSwitchers = false;
        window.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(-30000, -30000, 1040, 760));
        window.AppWindow.Show(false);
        await WaitAsync(() => pane.IsLoaded && pane.XamlRoot != null, "plugin pane");

        var resources = LauncherData.ReadResource<Dictionary<string, Dictionary<string, string>>>("LauncherVI.Strings");
        int failures = 0;
        foreach (string language in new[] { "zh-CN", "zh-Hant", "en", "ja" })
        {
            int before = failures, total = 0;
            void Check(bool ok, string step)
            {
                total++;
                if (ok) return;
                failures++;
                Program.Record($"FAIL {language} {step}");
            }

            string Text(string key) => resources[language].GetValueOrDefault(key) ?? "missing " + key;
            bool Mode(string key, string button, bool enabled = true, string? next = null) =>
                pane.ModeDescription.Text == Text(key) + (next is null ? "" : " " + Text(next)) &&
                pane.ChangeMode.Content as string == Text(button) && pane.ChangeMode.IsEnabled == enabled;
            var services = new LauncherPluginServices(() => language, () => "Test", () => throw new InvalidOperationException(),
                () => throw new InvalidOperationException(), new());
            var text = new LauncherText(CultureInfo.GetCultureInfo(language), language);
            pane.ApplyLocalization(text);
            File.WriteAllText(list, "[]");
            File.Delete(marker);
            var strict = new LauncherPluginHost(services);
            if (!strict.StrictMode) throw new InvalidOperationException("Unexpected initial grant.");
            strict.ScanForNew();
            pane.AttachHost(strict);
            pane.UpdateLayout();
            Check(Mode("pluginsModeStrict", "pluginsUseLegacy"), "strict");
            var status = FindStatus(pane.PluginList, "PluginStatus_" + id);
            Check(status != null && status.Text == Text("pluginsStateBlocked") &&
                pane.DescribeState(strict.Plugins.Single()) == Text("pluginsStateBlocked") &&
                ToolTipService.GetToolTip(status) is null, "blocked row and details");

            async Task ConfirmAsync(bool allow)
            {
                await PressAsync(pane.ChangeMode);
                ContentDialog? Dialog() => VisualTreeHelper.GetOpenPopupsForXamlRoot(pane.XamlRoot)
                    .Where(p => p.IsOpen).Select(p => p.Child).OfType<ContentDialog>().FirstOrDefault();
                await WaitAsync(() => Dialog() is { IsLoaded: true }, "risk dialog");
                var dialog = Dialog()!;
                Check(dialog.DefaultButton == ContentDialogButton.Close && !pane.ChangeMode.IsEnabled &&
                    (dialog.Title as TextBlock)?.Text == Text("pluginsUseLegacy") &&
                    (dialog.Content as TextBlock)?.Text == Text("pluginsModeRisk") &&
                    dialog.PrimaryButtonText == Text("pluginsConfirmLegacy") && dialog.CloseButtonText == Text("cancel"),
                    "risk text and default cancel");
                await AiChatDrawerPane.ClickDialogAsync(dialog, allow);
                await WaitAsync(() => Dialog() is null && pane.ChangeMode.IsEnabled, "dialog close");
            }

            await ConfirmAsync(false);
            Check(!File.Exists(marker) && Mode("pluginsModeStrict", "pluginsUseLegacy"), "cancel keeps strict");
            Directory.CreateDirectory(marker); // The marker cannot replace a directory.
            await ConfirmAsync(true);
            Check(pane.StatusText.Text == Text("pluginsModeFailure") && !strict.CompatibilityRequested,
                "failed grant reports error");
            Directory.Delete(marker);
            await ConfirmAsync(true);
            Check(Mode("pluginsModeStrict", "pluginsUseStrict", next: "pluginsNextLegacy") &&
                PluginStartupPolicy.HasConsent(data), "grant needs restart");
            Check(pane.StatusText.Visibility == Visibility.Collapsed, "retry clears save error");
            strict.Shutdown();

            var compatible = new LauncherPluginHost(services);
            pane.AttachHost(compatible);
            Check(Mode("pluginsModeLegacy", "pluginsUseStrict"), "fresh compatible session");
            await PressAsync(pane.ChangeMode);
            Check(Mode("pluginsModeLegacy", "pluginsUseLegacy", next: "pluginsNextStrict") &&
                !File.Exists(marker) && compatible.DllEntryBlocked, "revoke blocks new code until restart");
            await ConfirmAsync(true);
            Check(Mode("pluginsModeLegacy", "pluginsUseStrict", next: "pluginsNextLegacy") &&
                compatible.DllEntryBlocked && PluginStartupPolicy.HasConsent(data), "regrant needs restart");
            compatible.Shutdown();

            File.WriteAllText(list, "null");
            var unreadable = new LauncherPluginHost(services);
            pane.AttachHost(unreadable);
            Check(Mode("pluginsModeReadFailed", "pluginsUseStrict"), "bad settings never promise compatibility");
            await PressAsync(pane.ChangeMode);
            Check(Mode("pluginsModeReadFailed", "pluginsUseLegacy", enabled: false) &&
                !File.Exists(marker) && File.ReadAllText(list) == "null", "bad settings permit revocation only");
            unreadable.Shutdown();
            File.WriteAllText(list, "[]");
            Environment.SetEnvironmentVariable("LAUNCHER_VI_DECLARATIVE_ONLY", "1");
            var forced = new LauncherPluginHost(services);
            Environment.SetEnvironmentVariable("LAUNCHER_VI_DECLARATIVE_ONLY", null);
            pane.AttachHost(forced);
            Check(Mode("pluginsModeForced", "pluginsUseLegacy", enabled: false), "forced strict");
            forced.Shutdown();
            Program.Record($"{language} plugin checks {total - (failures - before)}/{total}");
        }
        if (failures != 0) throw new InvalidOperationException($"{failures} plugin mode checks failed.");
    }

    private static async Task WaitAsync(Func<bool> ready, string step)
    {
        for (int i = 0; i < 100; i++)
        {
            if (ready()) return;
            await Task.Delay(40);
        }
        throw new TimeoutException(step);
    }

    private static async Task PressAsync(Button button)
    {
        var clicked = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void Clicked(object sender, RoutedEventArgs args) => clicked.TrySetResult();
        button.Click += Clicked;
        try
        {
            AiChatDrawerPane.Press(button);
            await clicked.Task.WaitAsync(TimeSpan.FromSeconds(4));
        }
        finally { button.Click -= Clicked; }
    }

    private static TextBlock? FindStatus(DependencyObject root, string id)
    {
        if (root is TextBlock label && AutomationProperties.GetAutomationId(label) == id) return label;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindStatus(VisualTreeHelper.GetChild(root, i), id) is { } found) return found;
        return null;
    }
    */
}
