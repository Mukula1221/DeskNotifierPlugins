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
            var next = await _queue.Reader.ReadAsync(ct);
            yield return next();
        }
    }
}
