using DeskNotifier.Plugins.GitHub.Api;

namespace DeskNotifier.Plugins.GitHub;

/// <summary>一次執行共用的連線。</summary>
internal sealed class GitHubSession(IGitHubApi api, Me me, TimeProvider time) : IDisposable
{
    // 計時器可能早幾毫秒醒來，差這麼一點不要多等一輪
    private static readonly TimeSpan Tolerance = TimeSpan.FromSeconds(1);

    private long _askedAt;
    private TimeSpan _interval;

    public IGitHubApi Api => api;

    public Me Me => me;

    /// <summary>GitHub 平常要求隔 1 分鐘以上，忙的時候會要求更久。</summary>
    public bool IsTooSoon => time.GetElapsedTime(_askedAt) < _interval - Tolerance;

    public void Dispose() => api.Dispose();

    // 記經過多久，不記幾點：電腦的時鐘可能被往回調
    public void WaitAtLeast(TimeSpan interval) => (_askedAt, _interval) = (time.GetTimestamp(), interval);
}
