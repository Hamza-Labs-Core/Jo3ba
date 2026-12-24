using FluentAssertions;
using MakeItOffline.Avalonia.Models;
using MakeItOffline.Avalonia.Services;
using Xunit;

namespace MakeItOffline.Tests.Models;

/// <summary>The proxy list of Settings → Network: reading it, checking it and hiding its passwords.</summary>
public class ProxyListTests
{
    [Fact]
    public void Parse_KeepsUsableProxiesInOrder_AndSkipsBlankCommentWrongAndRepeatedLines()
    {
        var text = "socks5://a.example:1080\n\n# a note\r\nhttp://user:pass@b.example:8080\nnot a proxy\nSOCKS5://a.example:1080\nhttps://[2001:db8::1]:443";

        ProxyList.Parse(text).Should().Equal(
            "socks5://a.example:1080",
            "http://user:pass@b.example:8080",
            "https://[2001:db8::1]:443");
    }

    [Theory]
    [InlineData("socks5://host:1080")]
    [InlineData("socks5h://host:1080")]
    [InlineData("socks4://10.0.0.1:1080")]
    [InlineData("http://user:p%40ss@host:3128")]
    [InlineData("https://host:443/")]
    public void DescribeProblem_AcceptsProxyAddresses(string line)
    {
        ProxyList.DescribeProblem(line).Should().BeNull();
    }

    [Theory]
    [InlineData("host:1080", "full address")]
    [InlineData("ftp://host:21", "not a proxy kind")]
    [InlineData("http://host", "add the port")]
    [InlineData("socks5://host:0", "between 1 and 65535")]
    [InlineData("http://host:8080/path", "remove the path")]
    [InlineData("http://host:99999", "not a valid address")]
    public void DescribeProblem_SaysWhatIsWrong(string line, string expected)
    {
        ProxyList.DescribeProblem(line).Should().Contain(expected);
    }

    [Fact]
    public void Validate_NeedsAtLeastOneProxy()
    {
        ProxyList.Validate("  \n# only a note\n").Should().Be("Add at least one proxy, one per line.");
    }

    [Fact]
    public void Validate_NamesTheFirstWrongLine_AndCountsTheOthers()
    {
        var problem = ProxyList.Validate("socks5://ok:1080\nbad\nftp://x:1\nhttp://host");

        problem.Should().StartWith("Line 2: write it as a full address");
        problem.Should().EndWith("2 more lines have a problem too.");
    }

    [Fact]
    public void Validate_AcceptsAGoodList()
    {
        ProxyList.Validate("socks5://a:1080\nhttp://b:8080").Should().BeNull();
    }

    [Theory]
    [InlineData("socks5://user:secret@host:1080", "socks5://***@host:1080")]
    [InlineData("http://token@host:8080", "http://***@host:8080")]
    [InlineData("http://user:p@s3cret@host:8080", "http://***@host:8080")]
    [InlineData("http://host:8080", "http://host:8080")]
    public void Redact_HidesTheUserNameAndPassword(string proxy, string expected)
    {
        ProxyList.Redact(proxy).Should().Be(expected);
    }

    [Fact]
    public void RedactAll_HidesEveryAddressInText_AndLeavesOtherLinksAlone()
    {
        var text = "ERROR: Unable to connect to proxy http://me:pw@one.example:8001 for https://www.youtube.com/@channel/videos";

        var redacted = ProxyList.RedactAll(text);

        redacted.Should().NotContain("pw").And.NotContain("me:");
        redacted.Should().Contain("http://***@one.example:8001").And.Contain("https://www.youtube.com/@channel/videos");
    }

    [Fact]
    public void LoginRedact_AlsoHidesProxyPasswords()
    {
        LoginConfigFiles.Redact("via socks5://u:hidden@h:1 with sitepass", "sitepass")
            .Should().Be("via socks5://***@h:1 with ***");
    }
}
