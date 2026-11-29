#nullable enable

using System.Diagnostics;
using System.Globalization;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;
using DeepSeekHarnessLauncher;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace LauncherVI.InfoHost;

internal sealed record InfoMessage(
    string Command,
    string Title = "",
    string Detail = "",
    string NoticeId = "",
    string[]? Buttons = null,
    bool IsLocal = true,
    bool AutoDismiss = true,
    string PublishedAt = "",
    bool Muted = true,
    string Theme = "System",
    string Material = "Mica",
    string WindowStyle = "Windows11",
    string Accent = "#0078D7");

internal static class Program
{
    private const string SessionPrefix = "DafeiyuGo.Info.";
    private static InfoApplication? _application;

    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length < 2 || !args[0].StartsWith(SessionPrefix, StringComparison.Ordinal) ||
            !Guid.TryParseExact(args[0][SessionPrefix.Length..], "N", out _) ||
            !int.TryParse(args[1], out int parentId) || !IsParentRunning(parentId))
            return;

        string theme = GetOption(args, "--theme=", "System");
        string material = GetOption(args, "--material=", "Mica");
        string windowStyle = GetOption(args, "--window-style=", "Windows11");
        string accent = GetOption(args, "--accent=", "#0078D7");
        try
        {
            WinRT.ComWrappersSupport.InitializeComWrappers();
            Application.Start(_ =>
            {
                var dispatcher = DispatcherQueue.GetForCurrentThread();
                SynchronizationContext.SetSynchronizationContext(new DispatcherQueueSynchronizationContext(dispatcher));
                _application = new InfoApplication(args[0], theme, material, windowStyle, accent);
            });
        }
        catch (Exception error)
        {
            Debug.WriteLine($"Launcher info host failed: {error.Message}");
        }
    }

    private static bool IsParentRunning(int parentId)
    {
        try { return !Process.GetProcessById(parentId).HasExited; }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
    }

    private static string GetOption(string[] args, string prefix, string fallback) =>
        args.FirstOrDefault(value => value.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))?[prefix.Length..] ?? fallback;
}

public sealed partial class InfoApplication : Application
{
    private readonly string _session;
    private readonly string _theme;
    private readonly string _material;
    private readonly string _windowStyle;
    private readonly string _accent;
    private InfoWindow? _window;
    private DispatcherQueueTimer? _closeMonitor;

    internal InfoApplication(string session, string theme, string material, string windowStyle, string accent)
    {
        InitializeComponent();
        _session = session;
        _theme = theme;
        _material = material;
        _windowStyle = windowStyle;
        _accent = accent;
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        ApplyAppearance(_theme, _material, _windowStyle, _accent);
        var window = new InfoWindow(DispatcherQueue.GetForCurrentThread());
        _window = window;
        window.NoticeAction += (_, _) => window.Close();
        _closeMonitor = DispatcherQueue.GetForCurrentThread().CreateTimer();
        _closeMonitor.Interval = TimeSpan.FromMilliseconds(100);
        _closeMonitor.Tick += (_, _) =>
        {
            if (_window?.IsClosed == true)
            {
                _closeMonitor.Stop();
                Exit();
            }
        };
        _closeMonitor.Start();
        _ = ReceiveAsync();
    }

    private async Task ReceiveAsync()
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(8));
            using var pipe = new NamedPipeClientStream(".", _session, PipeDirection.In, PipeOptions.Asynchronous);
            await pipe.ConnectAsync(timeout.Token);
            using var reader = new StreamReader(pipe, Encoding.UTF8);
            string? line = await reader.ReadLineAsync(timeout.Token);
            if (line is null || line.Length > 8192)
                throw new InvalidDataException("Invalid notification payload.");

            var message = JsonSerializer.Deserialize<InfoMessage>(line);
            if (message is not { Command: "Notice" } || string.IsNullOrWhiteSpace(message.NoticeId) ||
                string.IsNullOrWhiteSpace(message.Title) || message.Detail is null || message.Title.Length > 256 ||
                message.Detail.Length > 4096 || message.NoticeId.Length > 128 || message.Accent is null ||
                message.Accent.Length != 7 || (message.Buttons?.Length ?? 0) > 2)
                throw new InvalidDataException("Invalid notification message.");

            ApplyAppearance(message.Theme, message.Material, message.WindowStyle, message.Accent);
            _window!.Show();
            _window.ShowNotice(message.NoticeId, message.Title, message.Detail, message.PublishedAt,
                message.Buttons ?? Array.Empty<string>(), message.IsLocal, message.AutoDismiss);
        }
        catch (Exception error) when (error is IOException or OperationCanceledException or JsonException or InvalidDataException)
        {
            Debug.WriteLine($"Launcher info message was not displayed: {error.Message}");
            _window?.Close();
            Exit();
        }
    }

    private static void ApplyAppearance(string theme, string material, string windowStyle, string accent)
    {
        CornerRadiusHelper.SetWindowStyle(windowStyle);
        LauncherAppearance.SetTheme(theme switch
        {
            "Dark" => ElementTheme.Dark,
            "Light" => ElementTheme.Light,
            _ => ElementTheme.Default
        });
        LauncherAppearance.SetMaterial(Enum.TryParse(material, true, out LauncherMaterialKind kind)
            ? kind : LauncherMaterialKind.Mica);
        if (TryParseAccent(accent, out var color))
            Application.Current.Resources["LauncherInfoAccentBrush"] = new SolidColorBrush(color);
    }

    private static bool TryParseAccent(string value, out Windows.UI.Color color)
    {
        if (value is { Length: 7 } && value[0] == '#' &&
            uint.TryParse(value.AsSpan(1), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out uint rgb))
        {
            color = ColorHelper.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            return true;
        }
        color = default;
        return false;
    }
}
