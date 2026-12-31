namespace DeskNotifier.Plugins;

/// <summary>下載通知裡的圖片、影片和附件。</summary>
internal static class Downloads
{
    /// <summary>
    /// 下載一個檔案，邊收邊寫。主機把檔案放在另外的儲存空間時會轉址過去，只跟一次，而且不帶登入資料。
    /// </summary>
    /// <param name="http">要設定不自己跟著轉址。</param>
    /// <param name="prepare">加登入用的標頭，只用在 <paramref name="address"/>。</param>
    /// <param name="destination">寫到這裡，不會關掉。</param>
    /// <returns>寫完是 true。不是 https、沒有權限、不見了，或拿到的是網頁，都是 false。</returns>
    /// <exception cref="HttpRequestException">連不到。</exception>
    public static async Task<bool> SaveAsync(HttpClient http, Uri address, Action<HttpRequestMessage>? prepare, Stream destination, CancellationToken ct)
    {
        for (var isRedirected = false; ; isRedirected = true)
        {
            if (address.Scheme != Uri.UriSchemeHttps) return false;

            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            request.Headers.UserAgent.ParseAdd("DeskNotifier");
            if (!isRedirected) prepare?.Invoke(request);
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and < 400 && !isRedirected && response.Headers.Location is { } next)
            {
                address = next.IsAbsoluteUri ? next : new Uri(address, next);
                continue;
            }

            // 沒有權限時，很多服務回 200 和登入畫面。使用者上傳的網頁檔會標明是附件
            var isPage = response.Content.Headers.ContentType?.MediaType == "text/html" && response.Content.Headers.ContentDisposition?.DispositionType != "attachment";
            if (!response.IsSuccessStatusCode || isPage) return false;
            await response.Content.CopyToAsync(destination, ct).ConfigureAwait(false);
            return true;
        }
    }
}
