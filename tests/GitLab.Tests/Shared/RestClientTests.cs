using System.Net;
using System.Security.Authentication;
using DeskNotifier.PluginSdk;
using Microsoft.Extensions.Time.Testing;

namespace DeskNotifier.Plugins.GitLab.Tests.Shared;

public class RestClientTests
{
    private const string Unreachable = "請確認網址是否正確、伺服器是否有啟動以及您的網路狀態。";
    private static readonly Uri Address = new("https://example.com/api/things");
    private static readonly DateTimeOffset Now = new(2026, 12, 27, 2, 0, 0, TimeSpan.Zero);

    private sealed class Host(Func<Received, HttpResponseMessage> respond) : FakeHost
    {
        protected override HttpResponseMessage Respond(Received request) => respond(request);
    }

    private static RestClient Client(Func<Received, HttpResponseMessage> respond, out Host host)
    {
        host = new Host(respond);
        return new RestClient(host, new FakeTimeProvider(Now));
    }

    private static Task<RestReply> GetAsync(RestClient client, Uri? address = null) =>
        client.SendAsync(HttpMethod.Get, address ?? Address, prepare: null, CancellationToken.None);

    [Fact]
    public async Task Send_ReturnsTheWholeReply()
    {
        using var client = Client(_ => FakeHost.Reply(HttpStatusCode.OK, """{"a":1}""", headers: ("X-Next-Page", "2")), out var host);

        var reply = await client.SendAsync(HttpMethod.Post, Address, r => r.Headers.Add("PRIVATE-TOKEN", "t"), CancellationToken.None, """{"b":2}""");

        Assert.Equal((200, """{"a":1}""", "2"), (reply.Code, reply.Body, reply.Header("x-next-page")));
        var request = Assert.Single(host.Requests);
        Assert.Equal(("POST /api/things", "t", """{"b":2}"""), (request.Line, request.Header("PRIVATE-TOKEN"), request.Body));

        // GitHub 沒有 User-Agent 就拒絕
        Assert.Equal("DeskNotifier", request.Header("User-Agent"));
    }

    [Theory]
    [InlineData(typeof(HttpRequestException))]
    [InlineData(typeof(IOException))]
    [InlineData(typeof(TimeoutException))]
    public async Task Send_ConnectionProblem_IsUnreachable(Type problem)
    {
        using var client = Client(_ => throw (Exception)Activator.CreateInstance(problem, "英文的錯誤")!, out var _);

        var error = await Assert.ThrowsAsync<PluginUnreachableException>(() => GetAsync(client));

        Assert.Equal(Unreachable, error.Message);
    }

    [Fact]
    public async Task Send_BadCertificate_SaysSo()
    {
        using var client = Client(_ => throw new HttpRequestException("ssl", new AuthenticationException("untrusted")), out var _);

        var error = await Assert.ThrowsAsync<PluginUnreachableException>(() => GetAsync(client));

        Assert.Equal("主機的憑證有問題", error.Message);
    }

    [Fact]
    public async Task Send_TimesOut_IsUnreachable()
    {
        using var client = Client(_ => throw new TaskCanceledException("timeout", new TimeoutException()), out var _);

        var error = await Assert.ThrowsAsync<PluginUnreachableException>(() => GetAsync(client));

        Assert.Equal(Unreachable, error.Message);
    }

    [Fact]
    public async Task Send_Cancelled_StaysCancelled()
    {
        using var client = Client(_ => throw new InvalidOperationException("不會走到這裡"), out var host);
        host.IsSilent = true;
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(50));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => client.SendAsync(HttpMethod.Get, Address, null, stop.Token));
    }

    [Fact]
    public async Task Send_ReplyTooLarge_IsMarked_NotThrown()
    {
        using var client = Client(_ => FakeHost.Reply(HttpStatusCode.OK, new string('a', CommonLimits.MaxResponseSize + 1)), out var _);

        var reply = await GetAsync(client);

        Assert.True(reply.IsTooLarge);
        Assert.False(reply.IsOk);
        Assert.Equal("主機回傳的資料太大", Assert.Throws<PluginUnreachableException>(reply.ThrowIfHostProblem).Message);
    }

    [Theory]
    [InlineData(302, "這個網址會轉到別的地方，請改貼瀏覽器最後停在的網址")]
    [InlineData(429, "查詢次數太多，晚一點會自動再試")]
    [InlineData(503, "主機暫時無法使用（HTTP 503）")]
    public async Task HostProblem_IsExplained(int status, string expected)
    {
        using var client = Client(_ => FakeHost.Reply((HttpStatusCode)status, "secret-body"), out var host);

        var reply = await GetAsync(client);

        Assert.Equal(expected, Assert.Throws<PluginUnreachableException>(reply.ThrowIfHostProblem).Message);
        Assert.DoesNotContain("secret-body", reply.ToString());
        Assert.Single(host.Requests);
    }

    // 公司的 proxy 或舊的 IIS 會回 big5 的錯誤網頁。.NET 不認得這個編碼，讀內容時會丟例外
    [Fact]
    public async Task HostProblem_InAnUnknownEncoding_IsStillExplained()
    {
        using var client = Client(_ =>
        {
            var reply = FakeHost.Reply(HttpStatusCode.BadGateway, "<html>");
            reply.Content.Headers.ContentType = new("text/html") { CharSet = "big5" };
            return reply;
        }, out var _);

        Assert.Equal("主機暫時無法使用（HTTP 502）", Assert.Throws<PluginUnreachableException>((await GetAsync(client)).ThrowIfHostProblem).Message);
    }

    // 公司網路的登入畫面，或主機維護中的網頁。過一陣子會好，要能自動重試，不能當成插件壞了
    [Theory, InlineData("<html>請先登入</html>"), InlineData("")]
    public async Task SuccessThatIsNotJson_IsUnreachable(string body)
    {
        using var client = Client(_ => FakeHost.Reply(HttpStatusCode.OK, body, "text/html"), out var _);
        var reply = await GetAsync(client);

        Assert.Null(reply.TryParse());
        Assert.Equal("主機回傳的不是預期的內容，可能是登入畫面或維護中的網頁", Assert.Throws<PluginUnreachableException>(() => reply.Parse()).Message);
    }

    [Theory, InlineData(200), InlineData(404), InlineData(403)]
    public async Task OtherStatus_IsLeftToTheCaller(int status)
    {
        using var client = Client(_ => FakeHost.Reply((HttpStatusCode)status), out var _);

        (await GetAsync(client)).ThrowIfHostProblem();
    }

    [Fact]
    public async Task Send_PlainHttp_IsRejectedBeforeSending()
    {
        using var client = Client(_ => FakeHost.Reply(HttpStatusCode.OK), out var host);

        var error = await Assert.ThrowsAsync<PluginUnreachableException>(() => GetAsync(client, new Uri("http://example.com/")));

        Assert.Equal("只接受 https 網址", error.Message);
        Assert.Empty(host.Requests);
    }

    [Theory]
    [InlineData(8, 8)]
    [InlineData(-8, -8)]
    [InlineData(0, 0)]
    public async Task ServerNow_FollowsTheDateHeader(int minutesAhead, int expected)
    {
        using var client = Client(_ => FakeHost.Reply(HttpStatusCode.OK, headers: ("Date", Now.AddMinutes(minutesAhead).ToString("R"))), out var _);

        await GetAsync(client);

        Assert.Equal(Now.AddMinutes(expected), client.ServerNow);
    }

    [Fact]
    public async Task ServerNow_WithoutADateHeader_IsTheLocalTime()
    {
        using var client = Client(_ => FakeHost.Reply(HttpStatusCode.OK), out var _);

        await GetAsync(client);

        Assert.Equal(Now, client.ServerNow);
    }

    private static HttpResponseMessage File(byte[] bytes, string type = "image/png") =>
        new(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) { Headers = { ContentType = new(type) } } };

    private static async Task<byte[]?> DownloadAsync(RestClient client)
    {
        using var file = new MemoryStream();
        return await client.DownloadAsync(Address, r => r.Headers.Add("PRIVATE-TOKEN", "t"), file, CancellationToken.None) ? file.ToArray() : null;
    }

    [Fact]
    public async Task Download_ReturnsTheFile_WithTheSignIn()
    {
        using var client = Client(_ => File([1, 2, 3]), out var host);

        Assert.Equal([1, 2, 3], await DownloadAsync(client));
        Assert.Equal("t", Assert.Single(host.Requests).Header("PRIVATE-TOKEN"));
    }

    // GitLab 把檔案放在另外的儲存空間時會轉過去，那邊不能收到 token
    [Fact]
    public async Task Download_FollowsOneRedirect_WithoutTheSignIn()
    {
        using var client = Client(r => r.Address.Host == "example.com" ? FakeHost.Reply(HttpStatusCode.Found, headers: ("Location", "https://files.example.net/a?signature=x")) : File([4]), out var host);

        Assert.Equal([4], await DownloadAsync(client));
        Assert.Equal(["example.com", "files.example.net"], host.Requests.Select(r => r.Address.Host));
        Assert.Null(host.Requests[1].Header("PRIVATE-TOKEN"));
    }

    [Theory, InlineData("https://files.example.net/a"), InlineData("http://files.example.net/a"), InlineData("file:///c:/a")]
    public async Task Download_DoesNotFollowFurther_OrToUnsafePlaces(string location)
    {
        using var client = Client(_ => FakeHost.Reply(HttpStatusCode.Found, headers: ("Location", location)), out var host);

        Assert.Null(await DownloadAsync(client));
        Assert.Equal(location.StartsWith("https", StringComparison.Ordinal) ? 2 : 1, host.Requests.Count);
    }

    [Fact]
    public async Task Download_OtherAnswers_AreNull()
    {
        using var missing = Client(_ => FakeHost.Reply(HttpStatusCode.NotFound), out _);
        Assert.Null(await DownloadAsync(missing));

        // 沒有權限時，很多服務回登入畫面，狀態碼是 200
        using var page = Client(_ => FakeHost.Reply(HttpStatusCode.OK, "<html>", "text/html"), out _);
        Assert.Null(await DownloadAsync(page));

        // 使用者上傳的網頁檔也是網頁，但是會標明是附件
        using var file = Client(_ =>
        {
            var reply = FakeHost.Reply(HttpStatusCode.OK, "<html>", "text/html");
            reply.Content.Headers.ContentDisposition = new("attachment");
            return reply;
        }, out _);
        Assert.Equal("<html>"u8.ToArray(), await DownloadAsync(file));
    }

    [Fact]
    public async Task Download_WhenTheHostIsGone_SaysSo()
    {
        using var client = Client(_ => throw new HttpRequestException("secret.example.com"), out _);

        Assert.Equal("請確認網址是否正確、伺服器是否有啟動以及您的網路狀態。", (await Assert.ThrowsAsync<PluginUnreachableException>(() => DownloadAsync(client))).Message);
    }

    private static Task<Uri> FindAsync(RestClient client, string address) => client.FindServerAsync(
        new Uri(address), "api/ping", r => r.IsOk && r.Body == "pong", CancellationToken.None);

    [Fact]
    public async Task FindServer_TriesFromTheLongestPathDown()
    {
        using var client = Client(r => r.Path == "/root/api/ping" ? FakeHost.Reply(HttpStatusCode.OK, "pong") : FakeHost.Reply(HttpStatusCode.Found), out var host);

        Assert.Equal(new Uri("https://example.com/root/"), await FindAsync(client, "https://example.com/root/group/project?tab=1#a"));
        Assert.Equal(["/root/group/project/api/ping", "/root/group/api/ping", "/root/api/ping"], host.Requests.Select(r => r.Path));
        Assert.All(host.Requests, r => Assert.Null(r.Header("Authorization")));
    }

    [Theory]
    [InlineData(404, Unreachable)]
    [InlineData(302, "這個網址會轉到別的地方，請改貼瀏覽器最後停在的網址")]
    [InlineData(503, "主機暫時無法使用（HTTP 503）")]
    public async Task FindServer_NotFound_SaysWhy(int statusOfTheRoot, string expected)
    {
        using var client = Client(r => FakeHost.Reply(r.Path == "/api/ping" ? (HttpStatusCode)statusOfTheRoot : HttpStatusCode.NotFound), out var _);

        var error = await Assert.ThrowsAsync<PluginUnreachableException>(() => FindAsync(client, "https://example.com/a/b"));

        Assert.Equal(expected, error.Message);
    }
}
