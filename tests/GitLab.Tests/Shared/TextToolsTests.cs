namespace DeskNotifier.Plugins.GitLab.Tests.Shared;

public class TextToolsTests
{
    [Fact] public void Preview_IsOneLine() => Assert.Equal("第一行 第二行", TextTools.Preview("  第一行\r\n\r\n第二行\t"));

    [Fact]
    public void Preview_IsCutWithoutSplittingEmoji()
    {
        var text = TextTools.Preview(new string('字', 99) + "😀" + "後面");

        Assert.Equal(new string('字', 99) + "😀…", text);
    }

    [Fact] public void Preview_HugeText_IsQuick() => Assert.Equal(101, TextTools.Preview(new string('a', 5_000_000)).Length);

    [Theory]
    [InlineData("1 * 2_3 [a](b) `c` <d> # e", @"1 \* 2\_3 \[a\]\(b\) \`c\` \<d\> \# e")]
    [InlineData("第一行\n第二行", "第一行 第二行")]
    public void EscapeMarkdown_ShowsTheTextAsIs(string text, string expected) => Assert.Equal(expected, TextTools.EscapeMarkdown(text));

    [Fact] public void EscapeMarkdownLines_KeepsTheLines() => Assert.Equal("1 \\* 2  \n  \n3", TextTools.EscapeMarkdownLines("1 * 2\r\n\r\n3"));

    [Theory]
    [InlineData("@ming 看一下")]
    [InlineData("請@ming看一下")]
    [InlineData("cc @Ming.")]
    [InlineData("(@ming)")]
    [InlineData("第一行\n@ming")]
    public void Mentions_Me(string text) => Assert.True(TextTools.Mentions(text, "ming"));

    [Theory]
    [InlineData("沒有提到")]
    [InlineData("@ming.lee 看一下")]
    [InlineData("@ming-lee 看一下")]
    [InlineData("@ming2 看一下")]
    [InlineData("寄到 someone@ming 那邊")]
    [InlineData("https://example.com/@ming")]
    [InlineData("用 `@ming` 這個寫法")]
    [InlineData("```\n@ming\n```")]
    public void Mentions_SomeoneElse_OrInCode_DoNotCount(string text) => Assert.False(TextTools.Mentions(text, "ming"));

    [Fact] public void Mentions_EmptyAccount_IsFalse() => Assert.False(TextTools.Mentions("@ ", ""));
}
