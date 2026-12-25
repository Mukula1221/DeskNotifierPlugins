using System.Diagnostics;
using DeskNotifier.Plugins.Mattermost.Rules;

namespace DeskNotifier.Plugins.Mattermost.Tests.Rules;

public class PlainTextTests
{
    [Theory]
    [InlineData("**今天 3 點**改到 B", "今天 3 點改到 B")]
    [InlineData("__粗體__和 *斜體* 和 _斜體_ 和 ~~刪掉~~", "粗體和 斜體 和 斜體 和 刪掉")]
    [InlineData("改到 [會議室 B](https://example.com/b) 喔", "改到 會議室 B 喔")]
    [InlineData("看圖 ![架構圖](https://example.com/a.png)", "看圖 架構圖")]
    [InlineData("網址 <https://example.com/x>", "網址 https://example.com/x")]
    [InlineData("跑 `dotnet test` 就好", "跑 dotnet test 就好")]
    [InlineData("`**不是粗體**`", "**不是粗體**")]
    [InlineData(@"價格 \*特價\*", "價格 *特價*")]
    public void Inline_KeepsTheTextDropsTheMarks(string markdown, string plain) => Assert.Equal(plain, PlainText.FromMarkdown(markdown));

    [Theory]
    [InlineData("file_name_v2.txt 和 snake_case", "file_name_v2.txt 和 snake_case")]
    [InlineData("2*3*4 = 24", "2*3*4 = 24")]
    [InlineData("@mukula 請看 ~town-square", "@mukula 請看 ~town-square")]
    public void Inline_LeavesLookAlikesAlone(string markdown, string plain) => Assert.Equal(plain, PlainText.FromMarkdown(markdown));

    [Theory]
    [InlineData(":smile: 好", "😄 好")]
    [InlineData(":+1::skin-tone-2:", "👍🏻")]
    [InlineData(":white_check_mark: 完成", "✅ 完成")]
    [InlineData(":公司自訂: 和 :not_an_emoji:", ":公司自訂: 和 :not_an_emoji:")]
    [InlineData("時間 10:30:45", "時間 10:30:45")]
    public void Emoji_NamesBecomeEmoji_UnknownStay(string markdown, string plain) => Assert.Equal(plain, PlainText.FromMarkdown(markdown));

    [Fact]
    public void Blocks_DropTheMarksAndBlankLines()
    {
        const string markdown = """
            ## 上線通知

            > 引用 **別人** 的話
            >> 再一層

            * 第一項
            1. 第二項
            ---
            ```csharp
            var x = **y**;
            ```
            | 欄位 | 值 |
            |---|:---:|
            | 版本 | 1.2 |
            """;

        Assert.Equal("上線通知\n引用 別人 的話\n再一層\n- 第一項\n1. 第二項\nvar x = **y**;\n欄位 | 值\n版本 | 1.2", PlainText.FromMarkdown(markdown));
    }

    // 轉換時用 U+E000 和 U+E001 夾著編號暫放程式碼。訊息裡自己帶這兩個字的話，會去拿不存在的編號
    [Theory]
    [InlineData("\uE0005\uE001", "5")]
    [InlineData("\uE000999999999999\uE001", "999999999999")]
    [InlineData("\uE000\u0665\uE001", "\u0665")]
    [InlineData("`a` \uE0000\uE001", "a 0")]
    public void HoldMarksInTheMessage_AreDropped(string markdown, string plain) => Assert.Equal(plain, PlainText.FromMarkdown(markdown));

    // 整合程式的卡片可以有 80 萬個字，全部拿去轉的話要好幾分鐘
    [Theory]
    [InlineData(" ")]
    [InlineData("**a ")]
    [InlineData("[a](")]
    public void HugeCards_AreConvertedQuickly(string repeated)
    {
        var watch = Stopwatch.StartNew();

        PlainText.FromMarkdown(string.Concat(Enumerable.Repeat(repeated, 800_000 / repeated.Length)) + "x");

        Assert.InRange(watch.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void LongMessage_KeepsTheStart_WithoutSplittingEmoji()
    {
        Assert.Equal(new string('字', PlainText.MaxInput), PlainText.FromMarkdown(new string('字', PlainText.MaxInput + 1)));
        Assert.Equal(new string('字', PlainText.MaxInput - 1), PlainText.FromMarkdown(new string('字', PlainText.MaxInput - 1) + "😀"));
    }

    [Fact]
    public void Whitespace_IsTrimmedPerLine() => Assert.Equal("開會了\n請看", PlainText.FromMarkdown("  開會了  \r\n\r\n   請看  "));
}
