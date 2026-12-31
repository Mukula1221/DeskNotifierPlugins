using System.Diagnostics;
using DeskNotifier.PluginSdk;

namespace DeskNotifier.Plugins.GitLab.Tests.Shared;

public class MediaLinksTests
{
    // 只有 /mine/ 底下的抓得到，網址補成完整的。單獨一行的 /mine/ 是影片
    private static MediaLinks.Source? SourceOf(string address, bool isAlone) =>
        isAlone ? address.StartsWith("https://example.com/mine/", StringComparison.Ordinal) ? new(address, "ref", "", ContentMediaKind.Video) : null
        : address.StartsWith("/mine/", StringComparison.Ordinal) ? new($"https://example.com{address}", $"ref {address}", "a.png", MediaLinks.IsVideo(address) ? ContentMediaKind.Video : ContentMediaKind.Image) : new(address);

    [Theory]
    [InlineData("前面 ![圖](/mine/a.png) 後面", "前面 ![圖](https://example.com/mine/a.png) 後面", 1)]
    [InlineData("![圖](/mine/a.png \"標題\")", "![圖](https://example.com/mine/a.png)", 1)]
    [InlineData("![圖](/mine/a.png){width=900 height=600}", "![圖](https://example.com/mine/a.png)", 1)]
    [InlineData("![圖](/mine/a.png){這不是尺寸}", "![圖](https://example.com/mine/a.png){這不是尺寸}", 1)]
    [InlineData("<img width=\"1365\" height=\"716\" alt=\"image\" src=\"/mine/a.png\" />", "![image](https://example.com/mine/a.png)", 1)]
    [InlineData("<IMG src='/mine/a b(1).png'>", "![](https://example.com/mine/a%20b%281%29.png)", 1)]
    [InlineData("<img alt=\"a [b] &quot;c&quot;\" src=\"/mine/a.png\">", "![a \\[b\\] \"c\"](https://example.com/mine/a.png)", 1)]
    [InlineData("[![圖](/mine/a.png)](https://example.com/big)", "[![圖](https://example.com/mine/a.png)](https://example.com/big)", 1)]
    [InlineData("![一](/mine/a.png) ![二](/mine/a.png)", "![一](https://example.com/mine/a.png) ![二](https://example.com/mine/a.png)", 1)]
    [InlineData("![別的](https://other.example/a.png)", "![別的](https://other.example/a.png)", 0)]
    [InlineData("<img src=\"https://other.example/a.png\">", "![](https://other.example/a.png)", 0)]
    [InlineData("<img alt=\"沒有網址\">", "<img alt=\"沒有網址\">", 0)]
    [InlineData("用 `<img src=\"/mine/a.png\">` 和 `![圖](/mine/a.png)`", "用 `<img src=\"/mine/a.png\">` 和 `![圖](/mine/a.png)`", 0)]
    [InlineData("```html\n<img src=\"/mine/a.png\">\n```\n![圖](/mine/a.png)", "```html\n<img src=\"/mine/a.png\">\n```\n![圖](https://example.com/mine/a.png)", 1)]
    [InlineData("影片：\nhttps://example.com/mine/v\n後面", "影片：\n![](https://example.com/mine/v)\n後面", 1)]
    [InlineData("看 https://example.com/mine/v", "看 https://example.com/mine/v", 0)]
    [InlineData("https://other.example/v", "https://other.example/v", 0)]
    [InlineData("```\nhttps://example.com/mine/v\n```", "```\nhttps://example.com/mine/v\n```", 0)]
    [InlineData("一般的文字 a < b", "一般的文字 a < b", 0)]
    public void Find_RewritesImages_OutsideOfCode(string markdown, string expected, int images)
    {
        var found = MediaLinks.Find(markdown, SourceOf);

        Assert.Equal(expected, found.Markdown);
        Assert.Equal(images, found.Media.Count);
        Assert.All(found.Media, i => Assert.Contains($"]({i.Address})", found.Markdown, StringComparison.Ordinal));
    }

    // 主程式用網址對照，Markdown 會把這幾個字解成別的字，對不起來
    [Theory, InlineData("![圖](/mine/a.png?x=1&amp;y=2)"), InlineData(@"![圖](/mine/a\_b.png)")]
    public void AddressesThatMarkdownChanges_AreNotLoaded(string markdown) => Assert.Empty(MediaLinks.Find(markdown, SourceOf).Media);

    [Theory]
    [InlineData("畫面如下：\n![圖](/mine/a.png){width=9}", "畫面如下：\n[圖片]")]
    [InlineData("<img src=\"/mine/a.png\">", "[圖片]")]
    [InlineData("![操作](/mine/a.MP4)", "[影片]")]
    [InlineData("https://example.com/mine/v", "[影片]")]
    [InlineData("`![圖](/mine/a.png)`", "`![圖](/mine/a.png)`")]
    public void Preview_SaysPicture(string markdown, string expected) => Assert.Equal(expected, MediaLinks.ForPreview(markdown, SourceOf));

    // 內容是別人寫的，不能讓一則特別的留言卡住其他通知
    [Theory, InlineData("!["), InlineData("<img "), InlineData("`"), InlineData("![a]("), InlineData("<img src=\"")]
    public void StrangeText_DoesNotTakeLong(string part)
    {
        var text = string.Concat(Enumerable.Repeat(part, 200_000 / part.Length));
        var watch = Stopwatch.StartNew();

        MediaLinks.Find(text, SourceOf);
        MediaLinks.ForPreview(text, SourceOf);

        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(3), $"花了 {watch.Elapsed}");
    }
}
