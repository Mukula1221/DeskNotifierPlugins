namespace DeskNotifier.Plugins.Mattermost;

/// <summary>
/// 登入拿到的 token，同一次程式執行中跨 <c>RunAsync</c> 沿用，不然每次斷線、睡醒，Mattermost「登入中的裝置」就多一筆（設計文件第 8 節）。
/// 只放記憶體。key 是伺服器網址加帳號，換了其中一個就拿不到。
/// </summary>
internal sealed class TokenCache
{
    // 上一個 RunAsync 停不下來被放棄時，新的會同時讀寫
    private readonly Lock _gate = new();
    private readonly Dictionary<(string Server, string Account), string> _tokens = [];

    public string? Get(Uri server, string account)
    {
        lock (_gate) return _tokens.GetValueOrDefault(Key(server, account));
    }

    public void Set(Uri server, string account, string token)
    {
        lock (_gate) _tokens[Key(server, account)] = token;
    }

    // 只移除自己那一個：上一個 RunAsync 晚一步登出時，存的可能已經換成新的這一次登入拿到的
    public void Remove(Uri server, string account, string token)
    {
        lock (_gate)
        {
            if (_tokens.TryGetValue(Key(server, account), out var stored) && stored == token) _tokens.Remove(Key(server, account));
        }
    }

    // AbsoluteUri 已經把主機名稱轉成小寫。帳號區分大小寫：Mattermost 帳號雖然不分，但多登入一次比拿錯 token 安全
    private static (string, string) Key(Uri server, string account) => (server.AbsoluteUri, account);
}
