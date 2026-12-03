using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace LauncherVI.Boot;

/// <summary>安装窗口：解包 → 补运行时 → 建快捷方式 → 启动，一条进度条走完。</summary>
internal sealed class BootForm : Form
{
    private readonly bool _needsDesktop;
    private readonly bool _needsAppRuntime;
    private readonly bool _needsInstall;
    private readonly Label _label;
    private readonly ProgressBar _bar;
    private readonly Label _hint;

    internal BootForm(bool needsDesktop, bool needsAppRuntime, bool needsInstall)
    {
        _needsDesktop = needsDesktop;
        _needsAppRuntime = needsAppRuntime;
        _needsInstall = needsInstall;
        Text = "安装 Launcher VI";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        MinimizeBox = false;
        ClientSize = new Size(430, 132);
        BackColor = Color.FromArgb(28, 28, 32);
        ForeColor = Color.Gainsboro;
        Font = new Font("Microsoft YaHei UI", 9f);

        _label = new Label
        {
            AutoSize = false,
            Bounds = new Rectangle(18, 18, 394, 42),
            ForeColor = Color.Gainsboro,
            Text = "正在准备…",
        };
        _bar = new ProgressBar
        {
            Bounds = new Rectangle(18, 68, 394, 18),
            Minimum = 0,
            Maximum = 1000,
        };
        _hint = new Label
        {
            AutoSize = false,
            Bounds = new Rectangle(18, 94, 394, 24),
            ForeColor = Color.FromArgb(140, 140, 148),
            Text = "装完会自动启动；之后的版本由启动器自己更新。",
        };
        Controls.Add(_label);
        Controls.Add(_bar);
        Controls.Add(_hint);
    }

    protected override async void OnShown(EventArgs e)
    {
        base.OnShown(e);
        try
        {
            await RunAsync().ConfigureAwait(true);
            Program.LaunchMain(Program.InstalledExecutable);
            Close();
        }
        catch (Exception error) when (error is IOException or HttpRequestException or Win32Exception
                                          or InvalidOperationException or OperationCanceledException
                                          or UnauthorizedAccessException or InvalidDataException)
        {
            MessageBox.Show(this,
                $"安装失败：{error.Message}\n\n可以手动装运行时后重试：\n{Program.DesktopRuntimeInstaller}\n{Program.AppRuntimeInstaller}",
                "Launcher VI", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            Close();
        }
    }

    private async Task RunAsync()
    {
        // 1) 解包（占总进度 60%）
        if (_needsInstall)
        {
            SetStatus("正在解包…");
            var installProgress = new Progress<int>(percent =>
            {
                _bar.Value = (int)Math.Clamp(percent * 6.0, 0, 600);
                _label.Text = $"正在安装到 {Program.InstallDirectory}…\n{percent}%";
            });
            await Program.InstallPayloadAsync(installProgress, CancellationToken.None).ConfigureAwait(true);
            Program.CreateShortcuts();
        }

        // 2) 运行时（剩下 40%，两段各一半）
        int runtimeSteps = (_needsDesktop ? 1 : 0) + (_needsAppRuntime ? 1 : 0);
        int done = 0;
        string work = Path.Combine(Path.GetTempPath(), "launcher-vi-boot");
        Directory.CreateDirectory(work);

        if (_needsDesktop)
        {
            string path = Path.Combine(work, "windowsdesktop-runtime-8-win-x64.exe");
            await DownloadWithUiAsync("正在下载 .NET 8 桌面运行时", Program.DesktopRuntimeInstaller, path,
                done, runtimeSteps).ConfigureAwait(true);
            SetBusy("正在安装 .NET 8 桌面运行时…");
            await Program.InstallAsync(path, "/install /quiet /norestart", CancellationToken.None).ConfigureAwait(true);
            Debusy();
            done++;
        }

        if (_needsAppRuntime)
        {
            string path = Path.Combine(work, "WindowsAppRuntimeInstall-x64.exe");
            await DownloadWithUiAsync("正在下载 Windows App Runtime 1.8", Program.AppRuntimeInstaller, path,
                done, runtimeSteps).ConfigureAwait(true);
            SetBusy("正在安装 Windows App Runtime…");
            await Program.InstallAsync(path, "--quiet", CancellationToken.None).ConfigureAwait(true);
            Debusy();
            done++;
        }

        SetStatus("正在启动启动器…");
        _bar.Value = _bar.Maximum;
    }

    private async Task DownloadWithUiAsync(string title, string url, string path, int done, int steps)
    {
        var progress = new Progress<(long Received, long Total)>(value =>
        {
            string amount = value.Total > 0
                ? $"{value.Received / 1048576.0:F1} / {value.Total / 1048576.0:F1} MB"
                : $"{value.Received / 1048576.0:F1} MB";
            double share = value.Total > 0 ? (double)value.Received / value.Total : 0;
            double baseShare = _needsInstall ? 0.6 : 0;
            _bar.Value = (int)Math.Clamp((baseShare + (1 - baseShare) * ((done + share) / Math.Max(1, steps)))
                * _bar.Maximum, 0, _bar.Maximum);
            _label.Text = $"{title}…\n{amount}";
        });

        SetStatus($"{title}…");
        await Program.DownloadAsync(url, path, progress, CancellationToken.None).ConfigureAwait(true);
    }

    private void SetStatus(string text)
    {
        _label.Text = text;
        _bar.Style = ProgressBarStyle.Blocks;
    }

    private void SetBusy(string text)
    {
        _label.Text = text;
        _bar.Style = ProgressBarStyle.Marquee;
    }

    private void Debusy() => _bar.Style = ProgressBarStyle.Blocks;
}
