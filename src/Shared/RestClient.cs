using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using DeskNotifier.PluginSdk;
using TlsException = System.Security.Authentication.AuthenticationException;

namespace DeskNotifier.Plugins;

/// <summary>主機的回應，已經整份讀進來。</summary>
/// <param name="IsTooLarge">內容超過 <see cref="CommonLimits.MaxResponseSize"/>，所以沒有讀，其他欄位都是空的。</param>
internal sealed record RestReply(HttpStatusCode Status, string? ContentType, string Body, IReadOnlyDictionary<string, string> Headers, bool IsTooLarge = false)
{
    public static readonly RestReply TooLarge = new(0, null, "", new Dictionary<string, string>(), IsTooLarge: true);

    public int Code => (int)Status;

    public bool IsOk => Code is >= 200 and < 300;

    public string? Header(string name) => Headers.GetValueOrDefault(name);

    /// <exception cref="PluginUnreachableException">內容不是 JSON。過一陣子會好，所以算連不到，主程式才會一直重試。</exception>
    public JsonDocument Parse() => TryParse() ?? throw new PluginUnreachableException("主機回傳的不是預期的內容，可能是登入畫面或維護中的網頁");

    /// <summary>內容不是 JSON 時回傳 null。用在不確定對方是什麼主機的時候。</summary>
    public JsonDocument? TryParse()
    {
        try
        {
            return JsonDocument.Parse(Body);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>轉址、太忙、壞了、內容太大時，丟出使用者看得懂的原因。其他狀態碼每個服務意思不同，由呼叫端判斷。</summary>
    public void ThrowIfHostProblem()
    {
        var reason = this switch
        {
            { IsTooLarge: true } => "主機回傳的資料太大",
            { Code: >= 300 and < 400 } => "這個網址會轉到別的地方，請改貼瀏覽器最後停在的網址",
            { Code: 429 } => "查詢次數太多，晚一點會自動再試",
            { Code: >= 500 } => $"主機暫時無法使用（HTTP {Code}）",
            _ => null,
        };
        if (reason is not null) throw new PluginUnreachableException(reason);
    }

    /// <summary>只有狀態碼。內容可能有留言，壞掉的主機也可能把 token 原樣寫回來。</summary>
    public override string ToString() => $"RestReply（HTTP {Code}）";
}

/// <summary>送要求給一台主機，把連線的錯誤翻成使用者看得懂的原因。一次執行用一個，用完要 Dispose。</summary>
internal sealed class RestClient(HttpMessageHandler handler, TimeProvider time) : IDisposable
{
    // Date 標頭只到秒，回應在路上也要時間，差一點點的不算
    private static readonly TimeSpan SameTime = TimeSpan.FromSeconds(5);

    private readonly HttpClient _http = new(handler) { Timeout = CommonLimits.RequestTimeout, MaxResponseContentBufferSize = CommonLimits.MaxResponseSize };
    private TimeSpan _clockOffset;

    /// <summary>主機那邊現在幾點。這台電腦的時鐘可能不準，拿本機時間和主機給的時間比會漏掉東西。</summary>
    public DateTimeOffset ServerNow => time.GetUtcNow() + _clockOffset;

    /// <summary>正式執行用的。不跟著轉址，token 才不會送到別的主機。不留 cookie，兩組連線才不會共用登入狀態。</summary>
    public static HttpMessageHandler CreateHandler() => new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, AutomaticDecompression = DecompressionMethods.All,
    };

    /// <param name="prepare">加登入用的標頭。不需要登入時是 null。</param>
    /// <exception cref="PluginUnreachableException">連不到、太久沒回應或憑證有問題。</exception>
    public async Task<RestReply> SendAsync(HttpMethod method, Uri address, Action<HttpRequestMessage>? prepare, CancellationToken ct, string? json = null)
    {
        if (address.Scheme != Uri.UriSchemeHttps) throw new PluginUnreachableException("只接受 https 網址");

        using var request = new HttpRequestMessage(method, address);
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.UserAgent.ParseAdd("DeskNotifier");
        if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        prepare?.Invoke(request);

        try
        {
            using var response = await _http.SendAsync(request, ct).ConfigureAwait(false);

            // 三家的 JSON 都是 UTF-8。不照對方說的編碼讀，公司 proxy 的 big5 錯誤網頁 .NET 不認得，會丟例外
            var body = Encoding.UTF8.GetString(await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false));
            if (response.Headers.Date is { } date)
            {
                var offset = date - time.GetUtcNow();
                _clockOffset = offset.Duration() < SameTime ? TimeSpan.Zero : offset;
            }

            return new RestReply(
                response.StatusCode, response.Content.Headers.ContentType?.MediaType, body,
                response.Headers.ToDictionary(h => h.Key, h => string.Join(",", h.Value), StringComparer.OrdinalIgnoreCase));
        }
        catch (HttpRequestException e) when (e.HttpRequestError == HttpRequestError.ConfigurationLimitExceeded)
        {
            return RestReply.TooLarge;
        }
        catch (Exception e) when (!ct.IsCancellationRequested && Describe(e) is { } reason)
        {
            throw new PluginUnreachableException(reason, e);
        }
    }

    /// <summary>下載通知裡的檔案，規則看 <see cref="Downloads"/>。</summary>
    /// <exception cref="PluginUnreachableException">連不到、太久沒回應或憑證有問題。</exception>
    public async Task<bool> DownloadAsync(Uri address, Action<HttpRequestMessage>? prepare, Stream destination, CancellationToken ct)
    {
        try
        {
            return await Downloads.SaveAsync(_http, address, prepare, destination, ct).ConfigureAwait(false);
        }
        catch (Exception e) when (!ct.IsCancellationRequested && Describe(e) is { } reason)
        {
            throw new PluginUnreachableException(reason, e);
        }
    }

    /// <summary>
    /// 使用者常貼瀏覽器的網址，後面帶專案或單號，所以從最長的路徑往回試，找到服務的那一層。不帶登入資料。
    /// </summary>
    /// <param name="probe">接在每一層後面的路徑。</param>
    /// <param name="isMatch">這個回應是不是要找的服務。</param>
    public async Task<Uri> FindServerAsync(Uri address, string probe, Func<RestReply, bool> isMatch, CancellationToken ct)
    {
        var root = address.GetLeftPart(UriPartial.Authority);
        var segments = address.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (var count = segments.Length; ; count--)
        {
            var candidate = new Uri($"{root}/{string.Concat(segments.Take(count).Select(s => s + "/"))}");
            var reply = await SendAsync(HttpMethod.Get, new Uri(candidate, probe), null, ct).ConfigureAwait(false);
            if (isMatch(reply)) return candidate;
            if (count > 0) continue;

            // 只看最上層：路徑不對時，很多服務會轉到登入畫面
            reply.ThrowIfHostProblem();
            throw new PluginUnreachableException(Reasons.CannotConnect);
        }
    }

    public void Dispose() => _http.Dispose();

    // 不認得的例外回傳 null，照原樣往外丟，才不會把程式的 bug 當成連線問題
    private static string? Describe(Exception error) => error switch
    {
        TlsException or HttpRequestException { InnerException: TlsException } => "主機的憑證有問題",
        SocketException or IOException or TimeoutException or HttpRequestException
            or TaskCanceledException { InnerException: TimeoutException }
            => Reasons.CannotConnect,
        _ => null,
    };
}
