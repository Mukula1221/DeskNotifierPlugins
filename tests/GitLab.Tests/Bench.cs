using System.Text.Json;
using DeskKit.Forms;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Plugins.GitLab.Tests;

/// <summary>一輪一輪地查，和主程式一樣把上一輪的進度交給下一輪。</summary>
internal sealed class Bench
{
    private GitLabSession? _session;

    public Bench()
    {
        Time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 2, 0, 0, TimeSpan.Zero));
        Host = new FakeGitLab(Time);
    }

    public FakeTimeProvider Time { get; }

    public FakeGitLab Host { get; }

    public Dictionary<string, string> Settings { get; } = new() { ["server"] = "https://gitlab.example.com" };

    public List<string> Logs { get; } = [];

    public string? Checkpoint { get; set; }

    public FieldValues Values
    {
        get
        {
            // 主程式會幫沒設過的欄位補預設值
            var values = new GitLabPlugin().Fields.Where(f => f.Kind != FieldKind.Secret).ToDictionary(f => f.Key, f => f.Default);
            foreach (var (key, value) in Settings) values[key] = value;
            return new FieldValues(values, key => key == "token" ? FakeGitLab.Token : null);
        }
    }

    public void Choose(params string[] topics) => Settings["topics"] = JsonSerializer.Serialize(topics);

    /// <summary>查一輪，再過一分鐘。</summary>
    public async Task<PollResult> PollAsync()
    {
        _session ??= await GitLabPlugin.ConnectAsync(Values, Host, Time, Logs.Add, CancellationToken.None);
        var result = await new GitLabPoller(_session, GitLabSettings.From(Values), Logs.Add).PollAsync(Checkpoint, CancellationToken.None);
        Checkpoint = result.Checkpoint;
        Host.ForgetRequests();
        Time.Advance(TimeSpan.FromMinutes(1));
        return result;
    }

    /// <summary>重開程式：進度還在，連線和記住的東西都不見了。</summary>
    public void Restart()
    {
        _session?.Dispose();
        _session = null;
    }

    /// <summary>用新的連線下載通知裡的檔案，和主程式打開通知時一樣。不見了是 null。</summary>
    public async Task<byte[]?> LoadAsync(string reference)
    {
        using var file = new MemoryStream();
        return await new GitLabPlugin(() => Host, Time).LoadFileAsync(reference, Values, file, CancellationToken.None) ? file.ToArray() : null;
    }
}
