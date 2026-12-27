using DeskNotifier.Plugins.GitLab.Api;
using DeskNotifier.Plugins.GitLab.Rules;

namespace DeskNotifier.Plugins.GitLab;

/// <summary>一次執行共用的連線，加上不用每一輪都問的東西：專案資料和通知等級，記 <see cref="Limits.SettingsCache"/>。</summary>
internal sealed class GitLabSession(IGitLabApi api, Person me, TimeProvider time) : IDisposable
{
    // 記多久以前問的，不記幾點：電腦的時鐘可能被往回調
    private readonly Dictionary<string, (object? Value, long AskedAt)> _cache = [];

    public IGitLabApi Api => api;

    public Person Me => me;

    public void Dispose() => api.Dispose();

    /// <summary>看不到的專案是 null。</summary>
    public Task<Project?> GetProjectAsync(long id, CancellationToken ct) => CachedAsync($"project:{id}", () => api.GetProjectAsync(id, ct));

    /// <summary>照 GitLab 寄信的順序找：專案自己的，再由近到遠的群組，最後是帳號的全域設定。用第一個不是 global 的。</summary>
    public async Task<EffectiveLevel> GetLevelAsync(Project project, CancellationToken ct)
    {
        var level = await CachedAsync($"level:{project.Id}", () => api.GetProjectLevelAsync(project.Id, ct));
        foreach (var group in project.Groups)
        {
            if (!IsGlobal(level)) break;
            level = await CachedAsync($"group:{group}", () => api.GetGroupLevelAsync(group, ct));
        }

        return EffectiveLevel.From(IsGlobal(level) ? (await CachedAsync("account", async () => (NotificationLevel?)await api.GetGlobalLevelAsync(ct)))! : level!);
    }

    // 看不到的群組當成沒設過，繼續往上找
    private static bool IsGlobal(NotificationLevel? level) => level is null or { Name: "global" or "" };

    private async Task<T?> CachedAsync<T>(string key, Func<Task<T?>> ask) where T : class
    {
        if (_cache.TryGetValue(key, out var saved) && time.GetElapsedTime(saved.AskedAt) < Limits.SettingsCache) return (T?)saved.Value;
        var value = await ask();
        _cache[key] = (value, time.GetTimestamp());
        return value;
    }
}
