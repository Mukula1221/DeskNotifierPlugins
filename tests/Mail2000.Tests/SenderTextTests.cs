using DeskNotifier.Plugins.Mail2000.Rules;

namespace DeskNotifier.Plugins.Mail2000.Tests;

public class SenderTextTests
{
    [Theory]
    [InlineData("王小明", "wang@example.com", "王小明 <wang@example.com>")]
    [InlineData("  王小明 ", " wang@example.com ", "王小明 <wang@example.com>")]
    [InlineData(null, "wang@example.com", "wang@example.com")]
    [InlineData("  ", "wang@example.com", "wang@example.com")]
    [InlineData("Wang@Example.com", "wang@example.com", "wang@example.com")]
    public void ShowsNameAndAddress(string? name, string address, string expected) =>
        Assert.Equal(expected, SenderText.Create(name, address));

    [Theory]
    [InlineData("service@bank.example", "service@bank.example <evil@bad.example>")]
    [InlineData("總經理 <boss@example.com>", "總經理 boss@example.com <evil@bad.example>")]
    [InlineData("<>", "evil@bad.example")]
    public void NameThatLooksLikeAnAddress_OnlyTheRealOneIsInBrackets(string name, string expected) =>
        Assert.Equal(expected, SenderText.Create(name, "evil@bad.example"));

    // 第一個字是俄文字母，畫面上和英文的 a 一模一樣
    [Theory]
    [InlineData("service@аpple.com", "Apple <service@xn--pple-43d.com>")]
    [InlineData("\"boss@example.com\"@аpple.com", "Apple <\"boss@example.com\"@xn--pple-43d.com>")]
    public void LookAlikeDomain_IsShownEncoded(string address, string expected) =>
        Assert.Equal(expected, SenderText.Create("Apple", address));

    [Fact] public void DomainThatCannotBeEncoded_IsShownAsIs()
    {
        var address = "a@" + new string('中', 20) + "..tw";
        Assert.Equal($"T <{address}>", SenderText.Create("T", address));
    }

    [Theory]
    [InlineData("王小明", null, "王小明（沒有 email）")]
    [InlineData(null, "王小明", "王小明（沒有 email）")]
    [InlineData(null, "\"service@bank.example\"", "\"service@bank.example\"（沒有 email）")]
    [InlineData("客服", "service@", "客服（沒有 email）")]
    [InlineData(null, null, "")]
    [InlineData(" ", " ", "")]
    public void NoRealAddress_SaysSo(string? name, string? address, string expected) =>
        Assert.Equal(expected, SenderText.Create(name, address));

    [Fact] public void LongName_IsCut_NeverTheAddress()
    {
        var address = "evil@bad.example";

        Assert.Equal($"{new string('字', 26)}… <{address}>", SenderText.Create(new string('字', 100), address));
        Assert.Equal($"{new string('a', 53)}… <{address}>", SenderText.Create(new string('a', 100), address));
        Assert.Equal($"{new string('字', 27)} <{address}>", SenderText.Create(new string('字', 27), address));
        Assert.EndsWith("…（沒有 email）", SenderText.Create(new string('字', 100), null));
    }

    [Fact] public void LongName_IsNotCutInTheMiddleOfAnEmoji()
    {
        var title = SenderText.Create(string.Concat(Enumerable.Repeat("👨‍👩‍👧", 40)), "evil@bad.example");

        Assert.StartsWith("👨‍👩‍👧", title);
        Assert.EndsWith("👨‍👩‍👧… <evil@bad.example>", title);
    }

    [Fact] public void LongAddress_KeepsTheEndOfTheDomain()
    {
        var address = "service@www.bank.example.com." + new string('x', 60) + ".verify.bad.example";

        var title = SenderText.Create(new string('字', 100), address);

        Assert.Equal($"字字字字… <{address[..19]}…{address[^40..]}>", title);
        Assert.EndsWith(".verify.bad.example>", title);
    }

    // 系統通知的標題最多 100 個字，前面還有「Mail2000：」
    [Theory]
    [InlineData('字')]
    [InlineData('a')]
    public void AnyLength_FitsInTheToastTitle(char letter)
    {
        for (var length = 1; length <= 80; length++)
        {
            var title = SenderText.Create(new string(letter, 200), new string('b', length) + "@bad.example");
            Assert.InRange($"Mail2000 2：{title}".Length, 1, 100);
        }
    }
}
