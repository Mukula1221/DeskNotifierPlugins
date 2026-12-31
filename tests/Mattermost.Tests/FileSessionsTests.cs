using DeskKit.Forms;
using DeskNotifier.Plugins.Mattermost.Api;
using DeskNotifier.Plugins.Mattermost.Tests.Fakes;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Plugins.Mattermost.Tests;

public class FileSessionsTests
{
    private readonly FakeTimeProvider _time = new();
    private readonly List<FakeMattermostApi> _apis = [];
    private readonly FileSessions _sessions;
    private Exception? _failure;

    public FileSessionsTests() => _sessions = new FileSessions(_time, async (_, ct) =>
    {
        if (_failure is { } failure) throw failure;
        var api = new FakeMattermostApi();
        _apis.Add(api);
        await api.SignInAsync("ming", FakeMattermostApi.Password, ct);
        return api;
    });

    private static FieldValues Values(string account = "ming") => new(new Dictionary<string, string> { ["server"] = "https://chat.example.com", ["account"] = account }, _ => "pw");

    private Task<bool> LoadAsync(string account = "ming") => _sessions.UseAsync(Values(account), api => api.SaveFileAsync("f1", Stream.Null, CancellationToken.None), CancellationToken.None);

    // 一則訊息有好幾張圖時，主機上只有一筆登入紀錄
    [Fact]
    public async Task FilesInARow_ShareOneSignIn_AndSignOutWhenIdle()
    {
        await Task.WhenAll(LoadAsync(), LoadAsync(), LoadAsync());
        _time.Advance(FileSessions.IdleTime / 2);
        await LoadAsync();
        _time.Advance(FileSessions.IdleTime / 2);
        Assert.Equal(1, _apis.Single().Calls.Count(c => c.StartsWith("SignIn", StringComparison.Ordinal)));
        Assert.DoesNotContain("SignOut", _apis[0].Calls);

        _time.Advance(FileSessions.IdleTime);
        Assert.Contains("SignOut", _apis[0].Calls);
        await LoadAsync();
        Assert.Equal(2, _apis.Count);
    }

    [Fact]
    public async Task AnotherAccount_OrAFailedSignIn_SignsInAgain()
    {
        await LoadAsync();
        await LoadAsync("hua");
        Assert.Equal(2, _apis.Count);

        _failure = new PluginSignInException("密碼不對");
        await Assert.ThrowsAsync<PluginSignInException>(() => LoadAsync("lin"));
        _failure = null;
        await LoadAsync("lin");
        Assert.Equal(3, _apis.Count);
    }
}
