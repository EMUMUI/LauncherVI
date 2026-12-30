#if MODULE_FAULT_TESTS
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace LauncherVI;

internal sealed partial class PluginWorker
{
    private sealed class OfflineDanmaku : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (request.Method != HttpMethod.Get) return new(HttpStatusCode.MethodNotAllowed);
            var path = request.RequestUri?.AbsolutePath;
            if (path == "/api/danmaku/events")
                await Task.Delay(Timeout.InfiniteTimeSpan, token);
            int count = path switch
            {
                "/api/danmaku/history" => 50,
                "/api/danmaku/recent" => 12,
                _ => 0
            };
            if (count == 0) return new(HttpStatusCode.NotFound);
            var messages = Enumerable.Range(1, count).Select(i => new
            {
                id = $"fixture-{i}", text = $"离线回放 · History {i}", nickname = $"Tester {i}"
            });
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent(JsonSerializer.Serialize(new { messages }), Encoding.UTF8, "application/json")
            };
        }
    }
}
#endif
