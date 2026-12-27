using DeskNotifier.Plugins.Jira.Api;

namespace DeskNotifier.Plugins.Jira;

/// <summary>一次執行共用的連線，加上這次執行已經知道的事。</summary>
internal sealed class JiraSession(IJiraApi api, JiraUser me) : IDisposable
{
    // Jira 的更新時間只到秒。剛更新的單同一秒裡可能還有下一筆改動，要多看一輪
    private static readonly TimeSpan Settled = TimeSpan.FromSeconds(5);

    private readonly Dictionary<string, DateTimeOffset> _read = [];

    public IJiraApi Api => api;

    public JiraUser Me => me;

    /// <summary>管理員把關注功能關掉時改成 false，之後的查詢都不用它。</summary>
    public bool CanUseWatchers { get; set; } = true;

    public void Dispose() => api.Dispose();

    /// <summary>這張單上次看過之後有沒有再更新。兩輪的時間範圍會重疊，沒變的不用重查內容。</summary>
    public bool IsUnchanged(IssueStamp stamp) => _read.TryGetValue(stamp.Id, out var updatedAt) && updatedAt == stamp.UpdatedAt;

    public void Remember(IssueStamp stamp, DateTimeOffset now)
    {
        if (now - stamp.UpdatedAt > Settled) _read[stamp.Id] = stamp.UpdatedAt;
    }

    /// <summary>超出時間範圍的不會再搜尋到，不用一直記著。</summary>
    public void Forget(DateTimeOffset before)
    {
        foreach (var old in _read.Where(r => r.Value < before).Select(r => r.Key).ToList()) _read.Remove(old);
    }
}
