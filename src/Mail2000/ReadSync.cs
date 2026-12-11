using DeskNotifier.Plugins.Mail2000.Imap;
using DeskNotifier.Plugins.Mail2000.Rules;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Mail2000;

/// <summary>使用者在工具標的已讀、未讀，改信箱裡的已讀記號（已讀同步的設計「Mail2000」）。</summary>
internal sealed class ReadSync(IMailServer server, Action<string> log)
{
    /// <returns>新的 checkpoint。標成未讀的放回「通知過、還沒讀」的清單，之後在網頁讀過才收得回來。</returns>
    public async Task<string> ApplyAsync(string checkpointText, IReadOnlyList<ReadChange> changes, CancellationToken ct)
    {
        // 同一封以最後一次為準
        var latest = new Dictionary<TrackedMail, bool>();
        foreach (var change in changes)
        {
            if (TrackedMail.TryParse(change.ItemId) is { } mail) latest[mail] = change.IsRead;
        }

        var checkpoint = Checkpoint.Parse(checkpointText);
        var unread = checkpoint?.Unread.ToList() ?? [];
        foreach (var group in latest.GroupBy(p => (p.Key.Folder, p.Key.UidValidity, IsRead: p.Value)))
        {
            var uids = group.Select(p => p.Key.Uid).ToList();
            if (!await server.SetSeenAsync(group.Key.Folder, group.Key.UidValidity, uids, group.Key.IsRead, ct))
            {
                log($"{group.Key.Folder}：資料夾重建過或打不開，{uids.Count} 封信的已讀狀態沒有同步");
                continue;
            }

            if (!group.Key.IsRead) unread.AddRange(group.Select(p => p.Key).Where(m => !unread.Contains(m)));
        }

        return checkpoint is null ? checkpointText : (checkpoint with { Unread = unread }).Serialize();
    }
}
