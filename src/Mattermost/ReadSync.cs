namespace DeskNotifier.Plugins.Mattermost;

/// <summary>一個頻道或一個討論串要改成什麼：IsRead 是看到 Post 為止，不是的話從 Post 開始未讀。</summary>
internal sealed record ReadTarget(UnreadEntry Post, bool IsRead, bool InThread)
{
    /// <summary>這個頻道或討論串裡標成未讀的每一則，改完要放回「通知過、還沒讀」的清單。</summary>
    public IReadOnlyList<UnreadEntry> MarkedUnread { get; init; } = [];
}

/// <summary>決定在工具標的已讀、未讀要怎麼改 Mattermost（已讀同步的設計「Mattermost」）。</summary>
internal static class ReadSync
{
    /// <summary>同一則以最後一次為準。同一個頻道或討論串只改一次：有標成未讀的取最早那則，只有已讀的取最新那則。</summary>
    /// <param name="collapsedThreads">開了收合回覆時，回覆改的是討論串自己的時間點，不是頻道。</param>
    public static IReadOnlyList<ReadTarget> Decide(IEnumerable<(UnreadEntry Post, bool IsRead)> changes, bool collapsedThreads)
    {
        var latest = new Dictionary<string, (UnreadEntry Post, bool IsRead)>();
        foreach (var change in changes) latest[change.Post.PostId] = change;

        return [.. latest.Values
            .GroupBy(c => collapsedThreads && c.Post.RootId.Length > 0 ? (InThread: true, Id: c.Post.RootId) : (InThread: false, Id: c.Post.ChannelId))
            .Select(group =>
            {
                var unread = group.Where(c => !c.IsRead).Select(c => c.Post).ToList();
                return unread.Count > 0
                    ? new ReadTarget(unread.MinBy(p => p.CreateAt)!, false, group.Key.InThread) { MarkedUnread = unread }
                    : new ReadTarget(group.MaxBy(c => c.Post.CreateAt).Post, true, group.Key.InThread);
            })];
    }
}
