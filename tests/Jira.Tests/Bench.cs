using System.Text.Json;
using DeskKit.Forms;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Plugins.Jira.Tests;

/// <summary>一輪一輪地查，和主程式一樣把上一輪的進度交給下一輪。</summary>
internal sealed class Bench
{
    private JiraSession? _session;

    public Bench(Flavor flavor = Flavor.Old, HashSet<string>? scopes = null)
    {
        Time = new FakeTimeProvider(new DateTimeOffset(2026, 12, 27, 2, 0, 0, TimeSpan.Zero));
        Host = new FakeJira(Time, flavor) { Scopes = scopes };
        Settings = new Dictionary<string, string>
        {
            ["server"] = "https://jira.example.com", ["signIn"] = flavor == Flavor.Cloud ? "cloud" : "password", ["account"] = "ming.lee", ["email"] = Host.Email,
        };
    }

    public FakeTimeProvider Time { get; }

    public FakeJira Host { get; }

    public Dictionary<string, string> Settings { get; }

    public List<string> Logs { get; } = [];

    public string? Checkpoint { get; private set; }

    public FieldValues Values
    {
        get
        {
            // 主程式會幫沒設過的欄位補預設值
            var values = new JiraPlugin().Fields.Where(f => f.Kind != FieldKind.Secret).ToDictionary(f => f.Key, f => f.Default);
            foreach (var (key, value) in Settings) values[key] = value;
            return new FieldValues(values, key => key switch
            {
                "password" => FakeJira.Password,
                "token" or "apiToken" => FakeJira.AccessToken,
                _ => null,
            });
        }
    }

    public void Choose(params string[] topics) => Settings["topics"] = JsonSerializer.Serialize(topics);

    /// <summary>查一輪，再過一分鐘。</summary>
    public async Task<PollResult> PollAsync()
    {
        _session ??= await JiraPlugin.ConnectAsync(Values, Host, Time, Logs.Add, CancellationToken.None);
        var result = await new JiraPoller(_session, JiraSettings.From(Values), Logs.Add).PollAsync(Checkpoint, CancellationToken.None);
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
        return await new JiraPlugin(() => Host, Time).LoadFileAsync(reference, Values, file, CancellationToken.None) ? file.ToArray() : null;
    }
}
