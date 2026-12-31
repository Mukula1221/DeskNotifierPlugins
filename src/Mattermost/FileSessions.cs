using DeskKit.Forms;
using DeskNotifier.Plugins.Mattermost.Api;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.Mattermost;

/// <summary>
/// 下載檔案用的登入。一則訊息可能有好幾張圖，一張登入一次的話，主機會多好幾筆登入紀錄，所以接連的下載共用一次。
/// 一陣子沒有用就登出。
/// </summary>
/// <param name="signIn">連線並登入。</param>
internal sealed class FileSessions(TimeProvider time, Func<FieldValues, CancellationToken, Task<IMattermostApi>> signIn)
{
    // 主程式 30 秒沒有呼叫就會關掉插件執行程式，要在那之前登出
    internal static readonly TimeSpan IdleTime = TimeSpan.FromSeconds(15);
    private static readonly TimeSpan SignOutLimit = TimeSpan.FromSeconds(5);

    private readonly object _gate = new();
    private Shared? _latest;

    public async Task<T> UseAsync<T>(FieldValues values, Func<IMattermostApi, Task<T>> use, CancellationToken ct)
    {
        var key = (values.Text("server"), values.Text("account"), values.Secret("password") ?? "");
        Shared shared;
        lock (_gate)
        {
            // 換了帳號，或上次登入失敗，就重新登入。舊的自己會登出
            if (_latest is null || _latest.Key != key || _latest.IsClosed || _latest.Api.IsFaulted || _latest.Api.IsCanceled)
                _latest = new Shared(key, Task.Run(() => signIn(values, CancellationToken.None), CancellationToken.None));
            shared = _latest;
            shared.Users++;
            shared.Idle?.Dispose();
            shared.Idle = null;
        }

        try
        {
            return await use(await shared.Api.WaitAsync(ct));
        }
        finally
        {
            lock (_gate)
            {
                if (--shared.Users == 0) shared.Idle = time.CreateTimer(_ => _ = CloseAsync(shared), null, IdleTime, Timeout.InfiniteTimeSpan);
            }
        }
    }

    private async Task CloseAsync(Shared shared)
    {
        lock (_gate)
        {
            // 計時器的回呼可能在又開始用之後才跑到這裡
            if (shared.Users > 0 || shared.IsClosed) return;
            shared.IsClosed = true;
            shared.Idle?.Dispose();
        }

        if (!shared.Api.IsCompletedSuccessfully) return;
        using var api = shared.Api.Result;
        using var limit = new CancellationTokenSource(SignOutLimit, time);
        try
        {
            await api.SignOutAsync(limit.Token);
        }
        catch (Exception ex) when (ex is PluginUnreachableException or MattermostUnauthorizedException or OperationCanceledException)
        {
            // 登出只是客氣一下，主機的登入紀錄自己會過期
        }
    }

    private sealed class Shared((string, string, string) key, Task<IMattermostApi> api)
    {
        public (string, string, string) Key { get; } = key;

        public Task<IMattermostApi> Api { get; } = api;

        public int Users { get; set; }

        public bool IsClosed { get; set; }

        public ITimer? Idle { get; set; }
    }
}
