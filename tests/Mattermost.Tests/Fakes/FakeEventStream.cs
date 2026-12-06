using System.Runtime.CompilerServices;
using System.Threading.Channels;
using DeskNotifier.Plugins.Mattermost.Events;

namespace DeskNotifier.Plugins.Mattermost.Tests.Fakes;

/// <summary>
/// 測試推事件給插件。每次連上先送 <see cref="OnConnect"/> 的事件（預設是 Hello），之後送 <see cref="Push"/> 的。
/// 推的事件放在同一個佇列，斷線重連之後還沒送的會由下一條連線送。
/// </summary>
internal sealed class FakeEventStream : IEventStream
{
    private readonly Channel<Func<ServerEvent>> _queue = Channel.CreateUnbounded<Func<ServerEvent>>();
    private readonly Lock _gate = new();
    private readonly List<string> _tokens = [];

    /// <summary>第幾次連線（從 0 開始）一連上就送的事件。</summary>
    public Func<int, IEnumerable<ServerEvent>> OnConnect { get; set; } = _ => [new Hello()];

    /// <summary>
    /// 用這個 token 連上的連線還收不收得到事件。回 false 的連線不再送事件、也不斷線，留給別條連線送，像主機撤銷了這個登入。
    /// </summary>
    public Func<string, bool> Delivers { get; set; } = _ => true;

    /// <summary>每次連線用的 token，依照順序。</summary>
    public IReadOnlyList<string> Tokens
    {
        get
        {
            lock (_gate) return [.. _tokens];
        }
    }

    public void Push(params ServerEvent[] events)
    {
        foreach (var serverEvent in events) _queue.Writer.TryWrite(() => serverEvent);
    }

    /// <summary>讓目前的連線丟出例外，像斷線。</summary>
    public void Fail(Exception error) => _queue.Writer.TryWrite(() => throw error);

    public async IAsyncEnumerable<ServerEvent> ListenAsync(Uri server, string token, [EnumeratorCancellation] CancellationToken ct)
    {
        int connection;
        lock (_gate)
        {
            connection = _tokens.Count;
            _tokens.Add(token);
        }

        foreach (var serverEvent in OnConnect(connection)) yield return serverEvent;

        while (true)
        {
            // 先等有事件再看能不能送，不能送的不要拿走，不然別條連線就收不到了
            await _queue.Reader.WaitToReadAsync(ct);
            if (!Delivers(token)) await Task.Delay(Timeout.Infinite, ct);
            if (_queue.Reader.TryRead(out var next)) yield return next();
        }
    }
}
