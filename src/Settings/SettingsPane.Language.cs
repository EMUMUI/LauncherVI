using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;

namespace LauncherVI;

/// <summary>
/// 设置 → 通用：界面语言。
///
/// 语言本身一直由 <see cref="LauncherText"/> 按系统区域解析（跟随系统）；这里只让人
/// 显式指定其中一种。选择存进 <c>Ui.Language</c>（空串 = 跟随系统），真正的界面重刷
/// 在外壳那边做 —— 主窗口所有文案都由它手里的那一份 <see cref="LauncherText"/> 现取，
/// 本页只管把"用户选了哪个语言"发出去。
/// </summary>
public sealed partial class SettingsPane
{
    /// <summary>用户切换了界面语言；参数是语言代码，空串表示跟随系统。</summary>
    internal event Action<string>? LanguageChangeRequested;

    // 建条目与回显选中都会触发 SelectionChanged，用它在程序化赋值期间挡住回调，
    // 免得把"界面正在重设自己"当成用户改设置。
    private bool _languageReady;

    /// <summary>
    /// 重设语言下拉框：标签、说明、候选条目与当前选中。
    ///
    /// 条目只在第一次本地化时建好（候选集合 = 词表里真实存在的语言，见
    /// <see cref="LauncherText.AvailableLanguages"/>），之后只改"跟随系统"那条的文字。
    /// 换语言时不整份重建是有原因的：本方法正是在下拉框自己的 SelectionChanged
    /// 回调链里跑（用户选择 → 外壳重刷界面 → 这里重设），把正在回显的控件清空重填，
    /// 选中态会被 WinUI 丢掉。
    /// </summary>
    private void UpdateLanguageControls()
    {
        if (LanguageSelector is null)
            return;

        LanguageLabel.Text = _text("settingsLanguage");
        LanguageDescription.Text = _text("settingsLanguageDescription");
        AutomationProperties.SetName(LanguageSelector, _text("settingsLanguage"));
        AutomationProperties.SetLabeledBy(LanguageSelector, LanguageLabel);

        IReadOnlyList<(string Code, string Self)> available = _launcherText is null
            ? Array.Empty<(string Code, string Self)>()
            : _launcherText.AvailableLanguages();
        bool rebuild = LanguageSelector.Items.Count != available.Count + 1;
        _languageReady = false;
        try
        {
            if (rebuild)
            {
                LanguageSelector.Items.Clear();
                LanguageSelector.Items.Add(new ComboBoxItem { Content = _text("settingsLanguageFollowSystem"), Tag = string.Empty });
                foreach (var (code, self) in available)
                    LanguageSelector.Items.Add(new ComboBoxItem { Content = self, Tag = code });
            }
            else if (LanguageSelector.Items[0] is ComboBoxItem followSystem)
            {
                followSystem.Content = _text("settingsLanguageFollowSystem");
            }

            // 选中项以设置里存的覆盖值为准：空串就是"跟随系统"这一行。
            string current = _launcherText?.LanguageOverride ?? string.Empty;
            LanguageSelector.SelectedIndex = IndexOfLanguage(current);
        }
        finally
        {
            _languageReady = true;
        }
    }

    private int IndexOfLanguage(string code)
    {
        for (int index = 0; index < LanguageSelector.Items.Count; index++)
        {
            if (LanguageSelector.Items[index] is ComboBoxItem { Tag: string tag } &&
                string.Equals(tag, code, StringComparison.OrdinalIgnoreCase))
                return index;
        }
        return 0;
    }

    private void LanguageSelector_SelectionChanged(object sender, SelectionChangedEventArgs args)
    {
        if (!_languageReady || LanguageSelector.SelectedItem is not ComboBoxItem { Tag: string code })
            return;
        // 回显（选中项本来就等于已存的值）不算改动，别为它白跑一遍整窗重建。
        if (string.Equals(code, _launcherText?.LanguageOverride ?? string.Empty, StringComparison.Ordinal))
            return;

        LanguageChangeRequested?.Invoke(code);
    }
}
