using System.Reflection;
using System.Runtime.Loader;
using System.Text.Json;
using LauncherVI.Plugins;

// Run with a fresh GTAVI_TMP after building the desktop host. All scan roots must
// belong to the test. The only code plugin is a second copy of this probe.
string scratch = Path.GetFullPath(Environment.GetEnvironmentVariable("GTAVI_TMP") ?? throw new InvalidOperationException());
string output = AppContext.BaseDirectory;
string data = Path.Combine(scratch, $"plugin-fixture-{Guid.NewGuid():N}");
if (!output.StartsWith(Path.Combine(scratch, "plugin-host") + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
    || Directory.Exists(Path.Combine(output, "widgets")) || Directory.Exists(Path.Combine(output, "plugins")))
    throw new InvalidOperationException("Expected isolated output with no bundled plugins.");
Directory.CreateDirectory(data);
foreach (string name in new[] { "LAUNCHER_VI_DATA", "LAUNCHER_APPEARANCE_DIR", "LAUNCHER_CONNECTION_DIR" })
    Environment.SetEnvironmentVariable(name, data);
Environment.SetEnvironmentVariable("LAUNCHER_VI_DECLARATIVE_ONLY", null);
Environment.SetEnvironmentVariable("LAUNCHER_VI_PROBE", "1");

var probe = Assembly.GetExecutingAssembly();
string source = Path.GetFullPath(probe.GetCustomAttributes<AssemblyMetadataAttribute>()
    .Single(item => item.Key == "LauncherVIHost").Value!);
var dependencies = new AssemblyDependencyResolver(source);
AssemblyLoadContext.Default.Resolving += (context, name) =>
    dependencies.ResolveAssemblyToPath(name) is { } path ? context.LoadFromAssemblyPath(path) : null;
var app = AssemblyLoadContext.Default.LoadFromAssemblyPath(source);

// Exercise internal production entry points without changing the public plugin contract.
const BindingFlags Members = BindingFlags.Instance | BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
var hostType = app.GetType("LauncherVI.LauncherPluginHost", throwOnError: true)!;
var servicesType = app.GetType("LauncherVI.LauncherPluginServices", throwOnError: true)!;
string Root(string method) => (string)hostType.GetMethod(method, Members)!.Invoke(null, null)!;
string plugins = Root("UserPluginRoot");
if (!StringComparer.OrdinalIgnoreCase.Equals(plugins, Path.Combine(data, "plugins")) ||
    !StringComparer.OrdinalIgnoreCase.Equals(Root("BuiltInPluginRoot"), Path.Combine(output, "plugins")))
    throw new InvalidOperationException("Unexpected plugin scan roots.");

static object Call(object host, string method, params object[] args) =>
    host.GetType().GetMethod(method, Members)!.Invoke(host, args)!;
static bool Flag(object value, string name) => (bool)value.GetType().GetProperty(name, Members)!.GetValue(value)!;
static bool PluginFlag(object host, string id, string name) => Flag(Call(host, "FindPlugin", id), name);
static bool SetMode(object host, bool allow) => (bool)Call(host, "TrySetCompatibility", allow);
object Start()
{
    var services = servicesType.GetConstructors(Members).Single(ctor => !ctor.IsStatic)
        .Invoke([new Func<string>(() => "zh-CN"), new Func<string>(() => "Test"), null, null, null]);
    var host = hostType.GetConstructors(Members).Single(ctor => !ctor.IsStatic).Invoke([services]);
    Call(host, "Start");
    return host;
}

void Install(string id, bool code)
{
    string folder = Directory.CreateDirectory(Path.Combine(plugins, id)).FullName;
    var manifest = new PluginManifest { Id = id, Name = id, ContractVersion = PluginContract.Version };
    if (code)
    {
        manifest.EntryAssembly = Path.GetFileName(probe.Location);
        manifest.EntryType = nameof(PluginFixture);
        File.Copy(probe.Location, Path.Combine(folder, manifest.EntryAssembly));
    }
    else manifest.Widgets.Add(new DeclarativeWidget { Id = "clock" });
    File.WriteAllText(Path.Combine(folder, "plugin.json"), JsonSerializer.Serialize(manifest));
}

int count = 0;
void Check(bool ok, string name)
{
    if (!ok) throw new InvalidOperationException("FAIL " + name);
    Console.WriteLine("PASS " + name);
    count++;
}

const string Main = "probe.main", Disabled = "probe.disabled", Swap = "probe.swap", Widget = "probe.widget";
string list = Path.Combine(data, "plugins-disabled.json");
File.WriteAllText(list, "[]");
File.WriteAllText(Path.Combine(data, "plugins-prefs.json"), """{"plugin:probe.disabled:enabled":false}""");
Install(Main, true);
Install(Disabled, true);
Install(Swap, false);
Install(Widget, false);

var host = Start();
Check(!Flag(host, "StrictMode") && !PluginFlag(host, Main, "EntryBlocked") &&
    PluginFlag(host, Main, "Enabled") && PluginFixture.Starts == 1,
    "DLL plugin starts directly when strict mode is disabled");
Check(PluginFlag(host, Widget, "Enabled"), "declarative widget starts normally");
Check(PluginFlag(host, Disabled, "UserDisabled"), "manual disable survives a missing list entry");
Check((bool)Call(host, "Reload", Main) && PluginFixture.Starts == 2, "DLL plugin reload");
Install("probe.new", true);
Call(host, "ScanForNew", false);
Check(PluginFlag(host, "probe.new", "Enabled") && PluginFixture.Starts == 3, "rescan loads new DLLs");
Check((bool)Call(host, "PreparePluginReplace", Swap), "prepare replacement of a declarative plugin");
Install(Swap, true);
Call(host, "CompletePluginReplace", Swap, true);
Check(PluginFlag(host, Swap, "Enabled") && PluginFixture.Starts == 4, "hot replacement can load updated code");
Check((bool)Call(host, "Reload", Widget), "declarative plugins can still reload");
Check(SetMode(host, false) && !Flag(host, "DllEntryBlocked") && !Flag(host, "StrictMode"),
    "strict mode toggle is disabled");
Call(host, "Shutdown");

Environment.SetEnvironmentVariable("LAUNCHER_VI_DECLARATIVE_ONLY", "1");
var forced = Start();
Check(!Flag(forced, "StrictForced") && !Flag(forced, "StrictMode"), "strict env flag is ignored while disabled");
Call(forced, "Shutdown");
Environment.SetEnvironmentVariable("LAUNCHER_VI_DECLARATIVE_ONLY", null);
File.WriteAllText(list, "null");
var badList = Start();
Check(File.ReadAllText(list) == "null", "invalid disabled list is preserved");
Call(badList, "Shutdown");

/* 严格模式宿主检查已暂时注释停用
var strict = Start();
Check(Flag(strict, "StrictMode") && PluginFlag(strict, Main, "EntryBlocked") && PluginFixture.Starts == 0, "strict startup");
Check(PluginFlag(strict, Widget, "Enabled"), "declarative widget starts in strict mode");
Check(PluginFlag(strict, Disabled, "UserDisabled"), "manual disable survives a missing list entry");
Check(SetMode(strict, true) && !(bool)Call(strict, "SetEnabled", Main, true) && PluginFixture.Starts == 0, "grant requires restart");
Call(strict, "Shutdown");

var compatible = Start();
Check(PluginFlag(compatible, Main, "Enabled") && PluginFixture.Starts == 1, "approved DLL starts in a fresh host");
Check((bool)Call(compatible, "Reload", Main) && PluginFixture.Starts == 2, "approved reload");
Check(SetMode(compatible, false) && Flag(compatible, "DllEntryBlocked") && !Flag(compatible, "StrictMode"),
    "revocation blocks new entries without claiming existing code is gone");
Check(!(bool)Call(compatible, "Reload", Main) && PluginFixture.Starts == 2 && PluginFlag(compatible, Main, "Enabled"),
    "revoked reload leaves the current instance alone");
Check(!(bool)Call(compatible, "SetEnabled", Disabled, true) && PluginFlag(compatible, Disabled, "UserDisabled"),
    "revoked enable preserves the disabled choice");
Install("probe.new", true);
Call(compatible, "ScanForNew", false);
Check(PluginFlag(compatible, "probe.new", "EntryBlocked") && PluginFixture.Starts == 2, "rescan blocks new DLLs");
Check((bool)Call(compatible, "PreparePluginReplace", Swap), "prepare replacement of a declarative plugin");
Install(Swap, true);
Call(compatible, "CompletePluginReplace", Swap, true);
Check(PluginFlag(compatible, Swap, "EntryBlocked") && PluginFixture.Starts == 2, "hot replacement cannot introduce code");
Check((bool)Call(compatible, "Reload", Widget), "declarative plugins can still reload");
Check(SetMode(compatible, true) && !(bool)Call(compatible, "SetEnabled", Main, true) && PluginFixture.Starts == 2,
    "granting again still requires restart");
Call(compatible, "Shutdown");

Environment.SetEnvironmentVariable("LAUNCHER_VI_DECLARATIVE_ONLY", "1");
var forced = Start();
Check(Flag(forced, "StrictForced") && PluginFixture.Starts == 2 && !SetMode(forced, false), "forced strict mode");
Call(forced, "Shutdown");
Environment.SetEnvironmentVariable("LAUNCHER_VI_DECLARATIVE_ONLY", null);
File.WriteAllText(list, "null");
var badList = Start();
Check(Flag(badList, "StrictMode") && PluginFixture.Starts == 2 && File.ReadAllText(list) == "null",
    "invalid disabled list is preserved");
Call(badList, "Shutdown");
File.WriteAllText(list, "[]");
File.WriteAllBytes(Path.Combine(data, "plugins-dll-consent.v1"), [1, 0]);
var badGrant = Start();
Check(Flag(badGrant, "StrictMode") && PluginFixture.Starts == 2 && PluginFlag(badGrant, Widget, "Enabled"),
    "damaged grant blocks code and preserves data widgets");
Call(badGrant, "Shutdown");
*/
Console.WriteLine($"{count} plugin host checks passed");

public sealed class PluginFixture : ILauncherPlugin
{
    // Each load has its own AssemblyLoadContext. Use a counter shared by this test process.
    private const string Counter = "LauncherVI.PluginHostChecks.Starts";
    internal static int Starts => AppContext.GetData(Counter) as int? ?? 0;
    public void Initialize(IPluginHost host) => AppContext.SetData(Counter, Starts + 1);
    public void Shutdown() { }
}
