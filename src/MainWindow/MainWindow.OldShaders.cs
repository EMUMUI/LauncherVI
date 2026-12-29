using LauncherVI.Engine;
using LauncherVI.Mcp;
using Microsoft.UI.Xaml.Controls;

namespace LauncherVI;

public sealed partial class MainWindow
{
    private readonly OldShaderCleanup _oldShaders = new();

    private Task<(bool, string, string)> ManageAiOldShaderCacheAsync(OldShaderRequest request) =>
        _oldShaders.RunAsync(request, _settingsSession, _portOperation, _text, _modules.Token,
            () => !_closed && !ShaderCacheInUse() && Volatile.Read(ref _autoPruningShaders) == 0,
            () => _clearingShaders, SetOldShaderBusy, ConfirmOldShaderCleanupAsync);

    private void SetOldShaderBusy(bool busy)
    {
        _clearingShaders = busy;
        if (_closed) return;
        PreferencesPane.SetShaderCleanupBusy(busy);
        if (!busy) UpdateLaunchAvailability();
    }

    private async Task<bool> ConfirmOldShaderCleanupAsync(string repo, string version, OldShaderSnapshot snapshot,
        CancellationToken ct)
    {
        string detail = $"{repo} · {version}\n{snapshot.Root}\n\n" +
            string.Format(_text.Get("aiOldShaderDetail"), snapshot.Files, LauncherPaths.FormatBytes(snapshot.Bytes));
        var theme = LauncherDialogTheme.FromPalette(_palette, _appearance.WindowStyle == AppearanceWindowStyle.Windows11);
        var dialog = LauncherDialog.Create(Root.XamlRoot, theme, _text.Get("aiOldShaderTitle"), LauncherDialog.Text(detail, theme),
            primaryButtonText: _text.Get("precompileClearCache"), closeButtonText: _text.Get("cancel"),
            defaultButton: ContentDialogButton.Close);
        using var cancel = ct.Register(() => DispatcherQueue.TryEnqueue(() => dialog.Hide()));
        return !_closed && !ct.IsCancellationRequested &&
            await LauncherDialog.ShowSerializedAsync(dialog, "precompile") == ContentDialogResult.Primary;
    }
}
