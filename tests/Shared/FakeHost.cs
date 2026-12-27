using System.Net;
using System.Text;
using System.Text.Json;

namespace DeskNotifier.Plugins;

/// <summary>假主機收到的一個要求。</summary>
internal sealed record Received(string Method, Uri Address, IReadOnlyDictionary<string, string> Headers, string Body)
{
    public string Path => Address.AbsolutePath;

    /// <summary>「GET /api/v4/todos」這種寫法，測試比對用。</summary>
    public string Line => $"{Method} {Path}";

    public string? Header(string name) => Headers.GetValueOrDefault(name);

    public string? Query(string name)
    {
        foreach (var pair in Address.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var parts = pair.Split('=', 2);
            if (parts[0] == name) return Uri.UnescapeDataString(parts.ElementAtOrDefault(1)?.Replace('+', ' ') ?? "");
        }

        return null;
    }
}

/// <summary>不連網的主機。各服務的假主機繼承它，照自己的狀態回應。每個收到的要求都記下來。</summary>
internal abstract class FakeHost : HttpMessageHandler
{
    private readonly List<Received> _requests = [];

    /// <summary>收到的要求。每次讀都是新的一份。</summary>
    public IReadOnlyList<Received> Requests
    {
        get
        {
            lock (_requests) return [.. _requests];
        }
    }

    /// <summary>一直不回應，直到對方取消。</summary>
    public bool IsSilent { get; set; }

    /// <summary>先問這裡，回傳 null 才照平常的回應。測試用它插入錯誤。</summary>
    public Func<Received, HttpResponseMessage?>? Intercept { get; set; }

    public void ForgetRequests()
    {
        lock (_requests) _requests.Clear();
    }

    public static HttpResponseMessage Reply(HttpStatusCode status, string body = "", string contentType = "application/json", params (string Name, string Value)[] headers)
    {
        var response = new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, contentType) };
        foreach (var (name, value) in headers) response.Headers.TryAddWithoutValidation(name, value);
        return response;
    }

    public static HttpResponseMessage Json(object body, params (string Name, string Value)[] headers) =>
        Reply(HttpStatusCode.OK, JsonSerializer.Serialize(body), headers: headers);

    protected abstract HttpResponseMessage Respond(Received request);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var headers = request.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase);
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken);
        var received = new Received(request.Method.Method, request.RequestUri!, headers, body);
        lock (_requests) _requests.Add(received);
        if (IsSilent) await Task.Delay(Timeout.Infinite, cancellationToken);
        return Intercept?.Invoke(received) ?? Respond(received);
    }
}
