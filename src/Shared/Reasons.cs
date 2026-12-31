namespace DeskNotifier.Plugins;

/// <summary>每個插件都一樣的原因，寫給使用者看。主程式會在前面加「連不上：」。</summary>
internal static class Reasons
{
    /// <summary>
    /// 連不到、太久沒有回應，或那個網址回應的不是要找的服務。
    /// 沒連 VPN 時，公司的網址可能連到別的主機，所以看不出來是網址打錯還是網路的問題。
    /// </summary>
    public const string CannotConnect = "請確認網址是否正確、伺服器是否有啟動以及您的網路狀態。";
}
