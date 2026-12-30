using System.Diagnostics;
using System.IO;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Threading.Channels;
using LauncherVI.Engine;
using LauncherVI.Plugins;

namespace LauncherVI;

// A single reader owns the process and pipe. No plugin calls on the dispatcher.
internal sealed partial class PluginWorker : IDisposable, ICommandProviderV10, ILaunchHandoffObserver
{
    internal const string Switch = "--plugin-worker";
    private sealed record Request(string Op, string Id = "", string? Argument = null,
        PluginManifest? Manifest = null, string? Folder = null, bool Active = false, bool Minimized = false,
        LaunchSessionInfo? Launch = null, GameExitInfo? Exit = null, GameProcessEvent? ProcessEvent = null,
        [property: System.Text.Json.Serialization.JsonIgnore] TaskCompletionSource<bool>? Ack = null);
    private sealed record Card(string Id, string Title, string Glyph, double Width, double Height, bool Private, bool HideHeader, Dictionary<string, string> Titles, UiNode? Body);
    private sealed record Command(string Id, string Title, string Glyph, string Description);
    private sealed record Reply(Card[] Cards, Command[] Commands, bool Observer, bool Handoff, bool ProcessObserver, bool Released);
    private readonly Channel<Request> _queue = Channel.CreateBounded<Request>(32);
    private readonly CancellationTokenSource _stop = new();
    private readonly LoadedPlugin _plugin;
    private readonly Action _changed;
    private readonly SynchronizationContext? _ui = SynchronizationContext.Current;
    private readonly CancellationToken _token;


    private readonly Request _first;
    internal PluginWorker(LoadedPlugin plugin, PluginHostFacade facade, string language, Action changed)
    {
        _plugin = plugin;
        _facade = facade;
        _first = new("start", language, Manifest: plugin.Manifest, Folder: plugin.Folder,
            Active: facade.Window.IsActive,
            Minimized: facade.Window.IsMinimized);
        Subscribe();
        _changed = changed;
        _token = _stop.Token;

    }

    internal void Start() => _ = Task.Run(RunAsync);

    public bool TryExecuteCommand(string commandId, string? argument) =>
        _queue.Writer.TryWrite(new("command", commandId, argument));

    internal void SettingsChanged() => _queue.Writer.TryWrite(new("settings"));
    private sealed class ProcessObserver(PluginWorker worker) : IGameProcessObserver
    {
        public void OnGameProcessChanged(GameProcessEvent change)
        {
            if (!worker._queue.Writer.TryWrite(new("process", ProcessEvent: change)))
                worker._queue.Writer.TryComplete(new IOException("Plugin process notification queue full"));
        }
    }

    public void OnGameLaunching(LaunchSessionInfo session) => _queue.Writer.TryWrite(new("launch", Launch: session));
    public void OnGameStarted(LaunchSessionInfo session) => _queue.Writer.TryWrite(new("started", Launch: session));
    public void OnGameExited(GameExitInfo session) => _queue.Writer.TryWrite(new("exit", Exit: session));
    public async Task<bool> PrepareForGameLaunchAsync(CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        var ack = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_queue.Writer.TryWrite(new("release", Ack: ack))) return false;
        using var stopped = _token.Register(() => ack.TrySetResult(false));
        using var cancelled = cancellation.Register(() => ack.TrySetCanceled(cancellation));
        try { return await ack.Task.WaitAsync(TimeSpan.FromSeconds(3)).ConfigureAwait(false); }
        catch (TimeoutException) { ack.TrySetResult(false); return false; }
    }

    public void Dispose()
    {
        if (_token.IsCancellationRequested) return;
        _queue.Writer.TryComplete();
        _ = CancelAsync();
        try { Unsubscribe(); }
        catch (Exception error) { LauncherLog.Write("plugins", error.Message); }
    }

    private async Task CancelAsync()
    {
        try { await _stop.CancelAsync().ConfigureAwait(false); }
        catch (Exception error) { LauncherLog.Write("plugins", error.Message); }
    }

    private void Publish(Action update)
    {
        void Apply(object? state)
        {
            if (_token.IsCancellationRequested) return;
            try { update(); _changed(); }
            catch (Exception e) { LauncherLog.Write("plugins", e.Message); }
        }
        if (_ui is null) Apply(null);
        else _ui.Post(Apply, null);
    }

    private async Task RunAsync()
    {
        try
        {
            var start = new ProcessStartInfo(Path.ChangeExtension(typeof(PluginWorker).Assembly.Location, ".exe"))
            {
                UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true,
                CreateNoWindow = true, ArgumentList = { Switch }
            };
            using var child = Process.Start(start) ?? throw new IOException();
            var writer = new Sender(child.StandardInput.BaseStream);
            try
            {
                var input = child.StandardOutput.BaseStream;
                var replies = Channel.CreateBounded<Reply>(1);
                var exit = ReceiveAsync(input, writer, replies.Writer);
                async Task<Reply> Exchange(Request request)
                {
                    await writer.Send(new(Request: request));
                    return await replies.Reader.ReadAsync(_token);
                }
                var request = _first;
                while (true)
                {
                    var reply = await Exchange(request).WaitAsync(TimeSpan.FromSeconds(5), _token);
                    if (reply.Cards.Length > 64 || reply.Commands.Length > 128) throw new InvalidDataException();
                    request.Ack?.TrySetResult(reply.Released);
                    Publish(() =>
                    {
                        if (reply.Observer || reply.ProcessObserver)
                            _plugin.LaunchNotifications ??= new(this, (_, e) => LauncherLog.Write("plugins", e.Message),
                                reply.Handoff, reply.ProcessObserver ? new ProcessObserver(this) : null);
                        _plugin.CodeWidgets.Clear();
                        foreach (var c in reply.Cards)
                            _plugin.CodeWidgets.Add(new WidgetDescriptor { Id = c.Id, Title = c.Title, Glyph = c.Glyph,
                                PreferredWidth = c.Width, PreferredHeight = c.Height, BuiltInSurfaceOnly = c.Private,
                                Titles = c.Titles, HideHeader = c.HideHeader, Body = c.Body });
                        _plugin.Commands.Clear();
                        foreach (var c in reply.Commands)
                            _plugin.Commands.Add(new PluginCommand { Id = c.Id, Title = c.Title, Glyph = c.Glyph,
                                Description = c.Description, Execute = () => TryExecuteCommand(c.Id, null) });
                    });
                    do
                    {
                        var next = _queue.Reader.WaitToReadAsync(_token).AsTask();
                        if (await Task.WhenAny(next, exit) == exit) throw new EndOfStreamException();
                        if (!await next || !_queue.Reader.TryRead(out request!)) return;
                    } while (request.Ack?.Task.IsCompleted == true);
                }
            }
            finally
            {
                if (!child.HasExited)
                {
                    try { await writer.Send(new(Request: new("stop"))).WaitAsync(TimeSpan.FromMilliseconds(150)); }
                    catch (Exception) { }
                    var exited = child.WaitForExitAsync();
                    try { await exited.WaitAsync(TimeSpan.FromMilliseconds(400)); }
                    catch (TimeoutException)
                    {
                        // A worker may have started an independent application, including the game.
                        try { child.Kill(); }
                        catch (InvalidOperationException) when (child.HasExited) { }
                        await exited.WaitAsync(TimeSpan.FromSeconds(1));
                    }
                }
            }
        }
        catch (Exception e)
        {
            _queue.Writer.TryComplete();
            Publish(() =>
            {
                _plugin.Enabled = false;
                _plugin.ReleaseReferences();
                _plugin.Error = $"Plugin worker: {e.GetType().Name}";
                LauncherLog.Write("plugins", $"{_plugin.Manifest.Id} {_plugin.Error}");
            });
        }
    }

    private const int Limit = 512 * 1024;
    private static async Task Write<T>(Stream pipe, T value)
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(value);
        if (bytes.Length > Limit) throw new InvalidDataException();
        await pipe.WriteAsync(BitConverter.GetBytes(bytes.Length));
        await pipe.WriteAsync(bytes);
        await pipe.FlushAsync();
    }

    private static async Task<T> Read<T>(Stream pipe)
    {
        byte[] prefix = new byte[4];
        await pipe.ReadExactlyAsync(prefix);
        int count = BitConverter.ToInt32(prefix);
        if (count is <= 0 or > Limit) throw new InvalidDataException();
        byte[] bytes = new byte[count];
        await pipe.ReadExactlyAsync(bytes);
        return JsonSerializer.Deserialize<T>(bytes) ?? throw new InvalidDataException();
    }

    internal static int Run(string[] args)
    {
        try
        {
            if (args.Length != 1) return 2;
            using var input = Console.OpenStandardInput();
            var inbox = Channel.CreateBounded<Request>(1);
            var results = new ConcurrentDictionary<int, TaskCompletionSource<Result>>();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        var message = await Read<Message>(input);
                        if (message.Result != null)
                        {
                            if (results.TryGetValue(message.Id, out var pending)) pending.TrySetResult(message.Result);
                        }
                        else await inbox.Writer.WriteAsync(message.Request!);
                    }
                }
                catch (Exception) { Environment.Exit(1); }
            });
            Request Next() => inbox.Reader.ReadAsync().AsTask().GetAwaiter().GetResult();
            using var output = Console.OpenStandardOutput();
            Console.SetOut(TextWriter.Null);
            var first = Next();
            var manifest = first.Manifest!;
            string folder = first.Folder!;
            if (!LauncherPaths.TryResolveFileInside(folder, manifest.EntryAssembly, out var path)) return 3;
            var context = new PluginLoadContext(path, file => LauncherPaths.TryResolveFileInside(folder, file, out _));
            var assembly = context.LoadManaged(path);
            var type = manifest.EntryType.Length > 0 ? assembly.GetType(manifest.EntryType, true)! :
                assembly.GetTypes().First(t => !t.IsAbstract && typeof(ILauncherPlugin).IsAssignableFrom(t));
            var instance = (ILauncherPlugin)Activator.CreateInstance(type)!;
            var writer = new Sender(output);
            var host = new WorkerHost(first, writer, results);
            bool released = true;
            instance.Initialize(host);
            var widgets = (instance as IWidgetProvider)?.GetWidgets().Take(65).ToArray() ?? [];
            var commands = (instance as ICommandProvider)?.GetCommands().Take(129).ToArray() ?? [];
            if (widgets.Length > 64 || commands.Length > 128 || widgets.Any(w => w.CreateView != null)
                || instance is ISurfaceProvider or IOverlaySurfaceProvider or IModProvider)
                throw new NotSupportedException();
            while (true)
            {
                var reply = new Reply(widgets.Select(w => new Card(w.Id, w.Title, w.Glyph, w.PreferredWidth,
                    w.PreferredHeight, w.BuiltInSurfaceOnly, w.HideHeader, w.Titles, w.Render?.Invoke(host) ?? w.Body)).ToArray(),
                    commands.Select(c => new Command(c.Id, c.Title, c.Glyph, c.Description)).ToArray(), instance is ILaunchObserver, instance is ILaunchHandoffObserver,
                    instance is IGameProcessObserver, released);
                writer.Send(new(Reply: reply)).GetAwaiter().GetResult();
                var request = Next();
                if (request.Op == "stop") break;
                host.Notify(request);
                if (request.ProcessEvent is { } change && instance is IGameProcessObserver processObserver)
                    processObserver.OnGameProcessChanged(change);
                if (instance is ILaunchObserver observer)
                {
                    if (request.Op == "launch") observer.OnGameLaunching(request.Launch!);
                    if (request.Op == "started") observer.OnGameStarted(request.Launch!);
                    if (request.Op == "exit") observer.OnGameExited(request.Exit!);
                    if (request.Op == "release" && observer is ILaunchHandoffObserver handoff)
                        released = handoff.PrepareForGameLaunchAsync(CancellationToken.None).GetAwaiter().GetResult();
                }
                if (request.Op == "settings") (instance as IPluginSettingsObserver)?.OnSettingsChanged();
                if (request.Op == "command" &&
                    (instance as ICommandProviderV10)?.TryExecuteCommand(request.Id, request.Argument) != true)
                    commands.FirstOrDefault(c => c.Id == request.Id)?.Execute?.Invoke();
            }
            instance.Shutdown();
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private sealed partial class WorkerHost(Request first, Sender writer, ConcurrentDictionary<int, TaskCompletionSource<Result>> results) : IPluginHost, IWidgetContext, IPluginLog
    {
        public PluginManifest Manifest => first.Manifest!;
        public string Language { get; private set; } = first.Id;
        public string Text(string key) => key;
        public IPluginSettings Settings => this;
        public ILauncherInfo Launcher => Sync<LauncherInfoSnapshot>(new("info"));
        public WidgetPlacement Placement { get; } = new();
        public void Info(string message) => Console.Error.WriteLine(message);
        public void Warn(string message) => Info(message);
        public void Error(string message, Exception? error = null) => Info(message);
        public IPluginLog Log => this;
        public bool HasCapability(string capability) => Sync<bool>(new("capability", capability));
        public void RequestRefresh() => Sync<object?>(new("refresh"));
        public void ExecuteCommand(string commandId) => throw new NotSupportedException();
        public void ShowNotice(string title, string detail) => Sync<object?>(new("notice", title, detail));
        public void CopyToClipboard(string text) => throw new NotSupportedException();
        public IPluginServices Services => this;
        public IHttpAccess Http => throw new NotSupportedException();
        public IHostWindowState Window => this;
        public IPluginAccount Account => throw new NotSupportedException();
        public IThemeService Theme => throw new NotSupportedException();
        public IStorageService Storage { get; } = new PluginStorageService(first.Manifest!.Id, () => first.Folder!, () => false);
        public ISystemService System => throw new NotSupportedException();
        public ILauncherEvents Events => this;
        public IRankBadgeService Badges => throw new NotSupportedException();
        public IReadOnlyList<ModDefinition> Mods => throw new NotSupportedException();
        public IFilePickerService Files => throw new NotSupportedException();
        public IPluginBus Bus => throw new NotSupportedException();
    }
}
