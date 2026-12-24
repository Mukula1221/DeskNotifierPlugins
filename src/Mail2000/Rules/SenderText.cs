using System.Globalization;

namespace DeskNotifier.Plugins.Mail2000.Rules;

/// <summary>
/// 通知標題裡的寄件人，例如「王小明 &lt;wang@example.com&gt;」。使用者靠 email 認釣魚信，
/// 所以不管對方把名稱取成什麼，email 都要留著，網域也要看得出真假。
/// </summary>
internal static class SenderText
{
    // Windows 通知的標題最多兩行，扣掉主程式加的「Mail2000：」大約剩這麼寬。單位是半形字，中文字算兩個
    private const int MaxWidth = 70;
    private const int MinNameWidth = 10;

    private const int MaxAddressLength = 60;
    private const int AddressTailLength = 40;

    /// <summary>名稱和 email 都沒有時是空字串。</summary>
    public static string Create(string? name, string? address)
    {
        // 名稱可以取成「總經理 <boss@example.com>」，拿掉 <> 之後，用 <> 包起來的只會是真正的 email
        var shownName = (name ?? "").Replace("<", "").Replace(">", "").Trim();
        var realAddress = (address ?? "").Trim();

        if (!HasDomain(realAddress))
        {
            var text = shownName.Length > 0 ? shownName : realAddress;
            return text.Length == 0 ? "" : $"{Cut(text, MaxWidth)}（沒有 email）";
        }

        var shownAddress = Shorten(EncodeDomain(realAddress));
        if (shownName.Length == 0 || shownName.Equals(realAddress, StringComparison.OrdinalIgnoreCase)) return shownAddress;
        return $"{Cut(shownName, Math.Max(MaxWidth - WidthOf(shownAddress), MinNameWidth))} <{shownAddress}>";
    }

    // 寄件者只寫 "service@bank.example" 這種有引號的文字時，MimeKit 會把整串當成地址，其實沒有網域
    private static bool HasDomain(string address)
    {
        var at = address.LastIndexOf('@');
        return at > address.LastIndexOf('"') && at < address.Length - 1;
    }

    // 俄文的 а 和英文的 a 看起來一樣，轉成 xn-- 開頭的寫法才看得出來。不用 MimeKit 的 EncodeAddrspec：有兩個 @ 時會漏掉真正的網域
    private static string EncodeDomain(string address)
    {
        var start = address.LastIndexOf('@') + 1;
        var domain = address[start..];
        if (domain.All(char.IsAscii)) return address;

        try
        {
            return address[..start] + new IdnMapping().GetAscii(domain);
        }
        catch (ArgumentException)
        {
            // 不合規定的網域轉不了，照原樣顯示，不能讓一封信擋住整輪
            return address;
        }
    }

    // 網域要看最後面才知道是誰的，所以省略中間
    private static string Shorten(string address) => address.Length <= MaxAddressLength
        ? address
        : $"{address[..(MaxAddressLength - AddressTailLength - 1)]}…{address[^AddressTailLength..]}";

    private static string Cut(string text, int maxWidth)
    {
        if (WidthOf(text) <= maxWidth) return text;

        var kept = 0;
        var width = 1; // 留給「…」
        while (StringInfo.GetNextTextElementLength(text.AsSpan(kept)) is var next && width + WidthOf(text.AsSpan(kept, next)) is var wider && wider <= maxWidth)
        {
            kept += next;
            width = wider;
        }

        return text[..kept] + "…";
    }

    private static int WidthOf(ReadOnlySpan<char> text)
    {
        var width = 0;
        foreach (var rune in text.EnumerateRunes()) width += rune.Value < 0x1100 ? 1 : 2;
        return width;
    }
}
