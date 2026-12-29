using System.Diagnostics;
using System.Globalization;
using System.IO;
using LauncherVI.Engine;
using LauncherVI.Plugins;
using LauncherVI.Shared;

namespace LauncherVI;

internal static class GamePathRequirements
{
    /// <summary>
    /// 契约 / 适配清单说这个端口要不要游戏路径。<c>null</c> = 两边都查不到（目录还没拉到、
    /// 也不是适配清单里的仓库），此时无法判断 —— 状态行按"可能就是缺游戏目录"提示，
    /// 但启动预检不会拿它去拦人。
    /// </summary>
    internal static bool? NeedsGamePath(RepositoryVersion? contract, LauncherAdapter? adapter)
    {
        if (contract is not null) return LauncherVersionContract.NeedsGamePath(contract);
        return adapter is null ? null : AdapterNeedsGamePath(adapter);
    }

    /// <summary>适配清单里的参数模板 / 环境变量有没有引用游戏路径（契约缺失时的兜底）。</summary>
    internal static bool AdapterNeedsGamePath(LauncherAdapter? adapter)
    {
        if (adapter is null)
            return false;

        if (adapter.Launch is { } launch)
        {
            if (TemplateNeedsGamePath(launch.ArgsTemplate) || TemplateNeedsGamePath(launch.AlwaysArgs))
                return true;
            if (launch.Env.Values.Any(LauncherVersionContract.ReferencesGamePlaceholder))
                return true;
        }

        if (adapter.Preload is { } preload)
        {
            if (TemplateNeedsGamePath(preload.ArgsTemplate))
                return true;
            if (preload.Env.Values.Any(LauncherVersionContract.ReferencesGamePlaceholder))
                return true;
        }

        return false;
    }

    internal static bool TemplateNeedsGamePath(IEnumerable<LaunchTemplateItem> items)
    {
        foreach (LaunchTemplateItem item in items)
        {
            if (LauncherVersionContract.ReferencesGamePlaceholder(item.Literal)
                || LauncherVersionContract.ReferencesGamePlaceholder(item.Value))
                return true;
            if (item.Args is { } nested && TemplateNeedsGamePath(nested))
                return true;
        }
        return false;
    }
}
