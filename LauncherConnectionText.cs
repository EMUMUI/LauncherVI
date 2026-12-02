using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LauncherVI;

internal static class LauncherConnectionText
{
    private static readonly Dictionary<string, (string Zh, string Hant, string En, string Ja)> Strings = new()
    {
        ["routeTitle"] = ("连接源", "連線來源", "Connection source", "接続先"),
        ["routeHint"] = ("对比公开 GitHub 小文件的响应时间，不下载游戏包。jsDelivr 仅支持仓库静态文件。", "比較公開 GitHub 小檔案的回應時間，不下載遊戲套件。jsDelivr 僅支援儲存庫靜態檔案。", "Compare response times for a small public GitHub file, without downloading a game package. jsDelivr supports static repository files only.", "GitHub の小さな公開ファイルで応答時間を比較します。ゲームはダウンロードしません。jsDelivr はリポジトリ内の静的ファイル専用です。"),
        ["runTest"] = ("测试连接源延迟", "測試連線來源延遲", "Test source latency", "接続先の遅延を測定"),
        ["autoTitle"] = ("自动选择最佳路线", "自動選擇最佳路線", "Automatically select the best route", "最適な接続先を自動で選ぶ"),
        ["autoLockedHint"] = ("自动选择已开启：上方显示实际生效的路线，手动选择已锁定。", "自動選擇已開啟：上方顯示實際生效的路線，手動選擇已鎖定。", "Automatic selection is on: the list shows the route in effect and manual selection is locked.", "自動選択がオンです。上は実際に使用中の接続先を表示し、手動選択はロックされています。"),
        ["autoFallbackHint"] = ("自动选择已开启：暂无可用测速结果，先用你保存的手动首选，手动选择已锁定。", "自動選擇已開啟：目前沒有可用的測試結果，先用你儲存的手動首選，手動選擇已鎖定。", "Automatic selection is on: no usable test result yet, so your saved manual choice is used. Manual selection is locked.", "自動選択がオンですが、有効な測定結果がありません。保存した手動選択を使用し、手動選択はロックされています。"),
        ["testInProgress"] = ("正在测试各连接源…", "正在測試各連線來源…", "Testing sources…", "接続先を測定中…"),
        ["testComplete"] = ("测速完成，{0}/{1} 个来源可用。", "測試完成，{0}/{1} 個來源可用。", "Test complete. {0} of {1} sources reachable.", "測定完了。{1} 件中 {0} 件に接続できました。"),
        ["testNotRun"] = ("未测速", "尚未測試", "Not tested", "未測定"),
        ["testTimeout"] = ("超时", "逾時", "Timed out", "タイムアウト"),
        ["testUnavailable"] = ("不可用", "無法使用", "Unavailable", "接続不可"),
        ["proxyTitle"] = ("代理设置", "Proxy 設定", "Proxy settings", "プロキシ設定"),
        ["proxyHint"] = ("先选择代理模式，再决定哪些启动器请求使用它。不修改系统或浏览器的代理。", "先選擇 Proxy 模式，再決定哪些啟動器請求使用它。不會變更系統或瀏覽器的 Proxy。", "Choose a proxy mode, then choose which Launcher requests use it. This does not change system or browser settings.", "プロキシの種類と、適用する Launcher の通信を選びます。システムやブラウザーの設定は変更しません。"),
        ["proxyDisabled"] = ("关闭代理（直连）", "關閉 Proxy（直接連線）", "No proxy (direct connection)", "プロキシを使用しない（直接接続）"),
        ["proxySystem"] = ("系统代理", "系統 Proxy", "System proxy", "システムプロキシ"),
        ["proxyCustom"] = ("自定义代理", "自訂 Proxy", "Custom proxy", "カスタムプロキシ"),
        ["proxyProtocol"] = ("代理协议", "Proxy 通訊協定", "Proxy protocol", "プロキシプロトコル"),
        ["proxyHost"] = ("代理地址", "Proxy 位址", "Proxy host", "プロキシホスト"),
        ["proxyPort"] = ("端口", "連接埠", "Port", "ポート"),
        ["proxyInvalid"] = ("请输入主机名或 IP，以及 1–65535 的端口。不支持账号、密码或 URL。", "請輸入主機名稱或 IP，以及 1–65535 的連接埠。不支援帳號、密碼或網址。", "Enter a hostname or IP and a port from 1 to 65535. Usernames, passwords and URLs are not supported.", "ホスト名または IP アドレスと、1～65535 のポートを入力してください。ユーザー名・パスワード・URL は指定できません。"),
        ["proxyDownloads"] = ("使用代理进行下载加速", "使用 Proxy 加速下載", "Use proxy to speed up downloads", "プロキシでダウンロードを高速化"),
        ["proxyDownloadsHint"] = ("用于连接源测速和启动器的可信更新下载。", "用於連線來源測試及啟動器的可信任更新下載。", "Applies to source tests and trusted Launcher updates.", "接続先の測定と、信頼済みの Launcher 更新に適用します。"),
        ["proxyWebsite"] = ("使用代理对网站加速", "使用 Proxy 加速網站", "Use proxy to speed up website requests", "プロキシでサイトへの通信を高速化"),
        ["proxyWebsiteHint"] = ("仅用于启动器读取网站公开数据和在线人数，不影响登录或外部浏览器。", "僅用於啟動器存取網站公開資料與線上人數，不影響登入或外部瀏覽器。", "Applies to public site data and online counts in the Launcher, not sign-in or the external browser.", "Launcher 内の公開サイトデータとオンライン人数の取得にのみ適用され、ログインや外部ブラウザーには影響しません。"),
        ["saveError"] = ("本次运行已生效，但未能保存。", "本次執行已套用，但無法儲存。", "Applied for now, but could not save the settings.", "設定は適用されましたが、保存できませんでした。"),
        ["on"] = ("开启", "開啟", "On", "オン"),
        ["off"] = ("关闭", "關閉", "Off", "オフ"),
    };

    internal static string Get(string language, string key)
    {
        var values = Strings[key];
        return language switch { "zh-Hant" => values.Hant, "en" => values.En, "ja" => values.Ja, _ => values.Zh };
    }
}
