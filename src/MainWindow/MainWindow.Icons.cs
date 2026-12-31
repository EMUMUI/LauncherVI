namespace LauncherVI;

public sealed partial class MainWindow
{
    private readonly RepositoryIcons _icons;
    private CancellationTokenSource? _iconPrefetchAction;
    private Task _selectedIconLoad = Task.CompletedTask;

    private async Task LoadSelectedIconAsync(string repo, string? logo)
    {
        if (_closed) return;
        try
        {
            bool Current() => !_closed && string.Equals(SelectedRepository, repo, StringComparison.OrdinalIgnoreCase);
            string path = await _icons.SelectedAsync(repo, logo, () => !_network.ManualOffline, Current);
            if (Current() && path.Length > 0) RepositoryPicker.UpdateSelectionIcon(repo, path);
        }
        catch (OperationCanceledException) when (_closed) { }
    }

    private void StartIconPrefetch() => _ = _modules.Repository.RunAsync("icons.prefetch", PrefetchAsync);

    private async Task PrefetchAsync()
    {
        DisposeIconPrefetch();
        using var request = CancellationTokenSource.CreateLinkedTokenSource(_modules.Repository.Token);
        _iconPrefetchAction = request;
        try
        {
            string selected = RepositoryPickerPanel.SelectedRepo;
            var projects = _repositories.Local().Projects().Select(project => (project.Repo, project.Logo));
            await _icons.PrefetchAsync(projects, selected, path => _appearanceDispatcher?.TryEnqueue(() =>
            {
                if (!_closed && !request.IsCancellationRequested)
                    RepositoryPicker.UpdateSelectionIcon(selected, path);
            }), request.Token);
            if (!_closed && !request.IsCancellationRequested) PreferencesPane.RefreshRepositoryIcons();
        }
        catch (OperationCanceledException) when (request.IsCancellationRequested) { }
        finally
        {
            if (_iconPrefetchAction == request) _iconPrefetchAction = null;
        }
    }

    private void DisposeIconPrefetch() => _iconPrefetchAction?.Cancel();
}
