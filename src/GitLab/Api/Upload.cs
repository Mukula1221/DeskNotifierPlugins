using System.Globalization;

namespace DeskNotifier.Plugins.GitLab.Api;

/// <summary>上傳到 GitLab 的一個檔案。</summary>
/// <param name="Name">檔名，沒有轉成網址的寫法。</param>
internal sealed record Upload(long ProjectId, string Secret, string Name)
{
    /// <summary>交給主程式存著的代號，下載時用 <see cref="Parse"/> 讀回來。</summary>
    public string Reference => string.Create(CultureInfo.InvariantCulture, $"{ProjectId}|{Secret}|{Name}");

    /// <returns>不是這個插件寫的代號是 null。</returns>
    public static Upload? Parse(string reference) =>
        reference.Split('|', 3) is [var project, { Length: > 0 } secret, { Length: > 0 } name] && long.TryParse(project, NumberStyles.None, CultureInfo.InvariantCulture, out var id)
            ? new Upload(id, secret, name) : null;
}
