namespace DeskNotifier.Plugins;

/// <summary>GitLab、Jira、GitHub 插件共用的上限和時間。插件在沙箱裡讀不到設定檔，所以集中放在這裡。</summary>
internal static class CommonLimits
{
    /// <summary>補漏最多補多久以前的。和「通知」清單保留沒看過的天數一樣。</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);

    /// <summary>一輪最多送幾則，超過的留最新的。</summary>
    public const int MaxItemsPerRound = 200;

    /// <summary>最多記幾則還沒讀的，用來在別的地方讀過後標成已讀。</summary>
    public const int MaxTracked = 200;

    /// <summary>最多記幾個處理過的編號。要比 <see cref="Overlap"/> 這段時間會發生的事多。</summary>
    public const int MaxRecent = 500;

    public static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(30);

    public const int MaxResponseSize = 16 * 1024 * 1024;

    /// <summary>兩輪查詢的時間範圍重疊多少。服務晚一點才寫進清單的，下一輪還看得到。</summary>
    public static readonly TimeSpan Overlap = TimeSpan.FromMinutes(5);
}
