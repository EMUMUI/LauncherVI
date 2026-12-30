using System.IO;
using System.Net.Http;
using System.Text.Json;
using LauncherVI.Updates;

namespace LauncherVI;

internal sealed class UpdateNotesRequest
{
    private readonly UpdateOperation _operation = new();
    internal bool Busy => _operation.Busy;
    internal void Stop() => _operation.Stop();

    internal async Task<UpdateNotesResult?> ReadAsync(CancellationToken parent,
        Func<CancellationToken> networkToken, Func<CancellationToken, Task<UpdateNotesResult>> read,
        Func<bool> current, Action<Exception> report)
    {
        var network = networkToken();
        if (parent.IsCancellationRequested || network.IsCancellationRequested || !current()) return null;
        using var request = CancellationTokenSource.CreateLinkedTokenSource(parent, network);
        Stop();
        if (!_operation.TryBegin(request)) return null;
        try
        {
            UpdateNotesResult result;
            try { result = await read(request.Token); }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { return null; }
            catch (Exception error) when (error is HttpRequestException or IOException or InvalidOperationException
                or InvalidDataException or JsonException or ArgumentException or OperationCanceledException)
            {
                report(error);
                result = new(null, true);
            }
            return _operation.Owns(request) && !request.IsCancellationRequested &&
                network == networkToken() && current() ? result : null;
        }
        finally { _operation.End(request); }
    }
}
