using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Mattermost;

/// <summary>
/// 一次連線結束時還沒處理的已讀、未讀變動，留給下一次連線。和 <see cref="TokenCache"/> 一樣跨 <c>RunAsync</c> 沿用，只放記憶體。
/// 主程式交給插件之後就拿不回來，重新登入、斷線那一刻還在佇列裡的不留在這裡就不見了。
/// </summary>
internal sealed class UnsyncedReadChanges
{
    // 和主程式交給插件的通道一樣
    private const int Capacity = 1000;

    // 上一個 RunAsync 停不下來被放棄時，新的會同時讀寫
    private readonly Lock _gate = new();

    // 同一則只留最後一次，順序照最後一次變動
    private readonly List<ReadChange> _changes = [];

    /// <summary>留到下一次連線。最多 1000 則，超過丟最舊的。</summary>
    public void Keep(IEnumerable<ReadChange> changes)
    {
        lock (_gate)
        {
            foreach (var change in changes)
            {
                _changes.RemoveAll(c => c.ItemId == change.ItemId);
                _changes.Add(change);
                if (_changes.Count > Capacity) _changes.RemoveAt(0);
            }
        }
    }

    /// <summary>拿走留著的全部。</summary>
    public IReadOnlyList<ReadChange> TakeAll()
    {
        lock (_gate)
        {
            List<ReadChange> taken = [.. _changes];
            _changes.Clear();
            return taken;
        }
    }

    public void Clear()
    {
        lock (_gate) _changes.Clear();
    }
}
