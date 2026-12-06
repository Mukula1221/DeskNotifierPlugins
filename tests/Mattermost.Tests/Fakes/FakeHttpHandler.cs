using System.Net;
using System.Text;

namespace DeskNotifier.Plugins.Mattermost.Tests.Fakes;

internal sealed record RecordedRequest(HttpMethod Method, Uri Uri, string? Authorization, string AcceptLanguage, string Body)
{
    public string Path => Uri.AbsolutePath;

    public string Query => Uri.Query;
}

/// <summary>照方法和路徑回傳事先寫好的內容，並記下收到的每一個要求。沒寫的路徑回 404。</summary>
internal sealed class FakeHttpHandler : HttpMessageHandler
{
    private readonly Dictionary<(string Method, string Path), Func<RecordedRequest, HttpResponseMessage>> _routes = [];

    public List<RecordedRequest> Requests { get; } = [];

    public void On(string method, string path, Func<RecordedRequest, HttpResponseMessage> respond) => _routes[(method, path)] = respond;

    public void On(string method, string path, string body, HttpStatusCode status = HttpStatusCode.OK,
        string contentType = "application/json", params (string Name, string Value)[] headers) =>
        On(method, path, _ => Reply(body, status, contentType, headers));

    public void Throw(string method, string path, Exception exception) => On(method, path, _ => throw exception);

    public static HttpResponseMessage Reply(string body, HttpStatusCode status = HttpStatusCode.OK,
        string contentType = "application/json", params (string Name, string Value)[] headers)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, contentType) };
        foreach (var (name, value) in headers)
        {
            response.Headers.Add(name, value);
        }

        return response;
    }

    /// <summary>登入、ping 這種每個測試都要的路徑。</summary>
    public FakeHttpHandler WithMattermost(string token = "token-abc", string userJson = """{"id":"u1","username":"ming"}""")
    {
        On("GET", "/api/v4/system/ping", """{"status":"OK"}""");
        On("POST", "/api/v4/users/login", userJson, headers: ("Token", token));
        On("GET", "/api/v4/users/me", userJson);
        On("POST", "/api/v4/users/logout", """{"status":"OK"}""");
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        var recorded = new RecordedRequest(request.Method, request.RequestUri!, request.Headers.Authorization?.ToString(),
            string.Join(",", request.Headers.AcceptLanguage), body);
        Requests.Add(recorded);

        return _routes.TryGetValue((request.Method.Method, recorded.Path), out var respond)
            ? respond(recorded)
            : Reply("{}", HttpStatusCode.NotFound);
    }
}
