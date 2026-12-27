using DeskNotifier.PluginSdk;
using DeskNotifier.PluginSdk.Testing;
using Microsoft.Extensions.Time.Testing;
using Xunit;

namespace DeskNotifier.Plugins;

/// <summary>和主程式一樣執行插件，等它補完漏。</summary>
internal sealed class PluginRun(INotifierPlugin plugin, RecordingContext context, FakeTimeProvider time)
{
    private readonly CancellationTokenSource _stop = new();
    private Task _running = Task.CompletedTask;

    public Task Running => _running;

    public async Task StartAsync()
    {
        _running = Task.Run(() => plugin.RunAsync(context, _stop.Token));

        // 插件出錯時要看到它的例外，不要變成「等不到」
        var caughtUp = context.WaitForAsync(c => c.Contains("CatchUpFinished"));
        if (await Task.WhenAny(_running, caughtUp) == _running) await _running;
        await caughtUp;
    }

    /// <summary>一直往前推時間，直到成立。插件在等下一輪的時候推才有用，所以不能只推一次。</summary>
    public async Task AdvanceUntilAsync(Func<bool> isEnough)
    {
        var giveUp = DateTime.UtcNow.AddSeconds(10);
        while (!isEnough())
        {
            if (DateTime.UtcNow > giveUp) throw new TimeoutException($"等了 10 秒還沒有等到。插件的呼叫：{string.Join("、", context.Calls.TakeLast(10))}");
            time.Advance(TimeSpan.FromMinutes(1));
            await Task.Delay(10);
        }
    }

    public async Task StopAsync()
    {
        await _stop.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _running);
        _stop.Dispose();
    }
}
