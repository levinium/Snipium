using Snipium.Ai;
using Snipium.Core.Ai;
using Snipium.Core.Imaging;

namespace Snipium.Tests.Ai;

public class SensitiveTextTests
{
    private static readonly PixelRect LineBox = new(100, 50, 600, 20);

    private static IReadOnlyList<SensitiveMatch> Find(string text, params string[] kinds) =>
        AiServices.MatchSensitive([new TextLine(text, LineBox, 0.99f)], kinds.Length == 0 ? SensitiveKinds.All : kinds);

    private static void AssertFinds(string text, string kind, string expected)
    {
        var matches = Find(text, kind);
        Assert.Contains(matches, m => m.Kind == kind && m.Text == expected);
    }

    private static void AssertNone(string text, params string[] kinds)
    {
        var matches = Find(text, kinds);
        Assert.True(matches.Count == 0, $"Expected nothing in \"{text}\", found: {string.Join(", ", matches.Select(m => $"{m.Kind} \"{m.Text}\""))}");
    }

    [Theory]
    [InlineData("Contact: jane.doe@example.com today", "jane.doe@example.com")]
    [InlineData("bob+tag@mail.co.uk", "bob+tag@mail.co.uk")]
    [InlineData("From: alice_99@sub.domain.io.", "alice_99@sub.domain.io")]
    [InlineData("ocr spaced jane @ example.com", "jane @ example.com")]
    public void Emails(string text, string expected) => AssertFinds(text, SensitiveKinds.Email, expected);

    [Theory]
    [InlineData("not an email: user@localhost")]
    [InlineData("handle @someone on social")]
    [InlineData("price 5@10.00")]
    public void NotEmails(string text) => AssertNone(text, SensitiveKinds.Email);

    [Theory]
    [InlineData("Call +44 20 7946 0958 now", "+44 20 7946 0958")]
    [InlineData("+1 (555) 123-4567", "+1 (555) 123-4567")]
    [InlineData("Tel: (555) 123-4567", "(555) 123-4567")]
    [InlineData("555-123-4567", "555-123-4567")]
    [InlineData("555.123.4567", "555.123.4567")]
    [InlineData("1-800-555-0199", "1-800-555-0199")]
    [InlineData("Mobile +491701234567", "+491701234567")]
    [InlineData("Ring 020 7946 0958", "020 7946 0958")]
    [InlineData("06 12 34 56 78", "06 12 34 56 78")]
    [InlineData("ext 555-1234", "555-1234")]
    public void Phones(string text, string expected) => AssertFinds(text, SensitiveKinds.Phone, expected);

    [Theory]
    [InlineData("Released 2026-12-20")]
    [InlineData("12:30:45")]
    [InlineData("at 12:30 on 20/12/2026")]
    [InlineData("v1.2.3")]
    [InlineData("Version 10.0.26300.1742")]
    [InlineData("20.12.2026")]
    [InlineData("Total: $1,234,567.89")]
    [InlineData("192.168.1.100")]
    [InlineData("Build 20261220")]
    [InlineData("Page 1 of 3")]
    [InlineData("+1")]
    [InlineData("2026-12-20T12:30:45Z")]
    public void NotPhones(string text) => AssertNone(text, SensitiveKinds.Phone);

    [Theory]
    [InlineData("Visa 4111 1111 1111 1111 exp 12/29", "4111 1111 1111 1111")]
    [InlineData("4111-1111-1111-1111", "4111-1111-1111-1111")]
    [InlineData("card 5500005555555559", "5500005555555559")]
    [InlineData("Amex 3782 822463 10005", "3782 822463 10005")]
    public void Cards(string text, string expected) => AssertFinds(text, SensitiveKinds.CardNumber, expected);

    [Theory]
    [InlineData("4111 1111 1111 1112")] // fails Luhn
    [InlineData("1234 5678 9012 3456")] // fails Luhn
    [InlineData("0000 0000 0000 0000")] // passes Luhn, obviously not a card
    [InlineData("Order 12345678")]
    public void NotCards(string text) => AssertNone(text, SensitiveKinds.CardNumber);

    [Fact]
    public void CardWinsOverPhoneWhenBothAsked()
    {
        var matches = Find("pay with 4111 1111 1111 1111", SensitiveKinds.CardNumber, SensitiveKinds.Phone);
        var match = Assert.Single(matches);
        Assert.Equal(SensitiveKinds.CardNumber, match.Kind);
    }

    [Theory]
    [InlineData("Server 192.168.1.100 is down", "192.168.1.100")]
    [InlineData("listen 10.0.0.1:8080", "10.0.0.1:8080")]
    [InlineData("subnet 172.16.0.0/12", "172.16.0.0/12")]
    [InlineData("8.8.8.8", "8.8.8.8")]
    [InlineData("addr 2001:db8:85a3::8a2e:370:7334 up", "2001:db8:85a3::8a2e:370:7334")]
    [InlineData("fe80::1", "fe80::1")]
    [InlineData("2001:0db8:0000:0000:0000:ff00:0042:8329", "2001:0db8:0000:0000:0000:ff00:0042:8329")]
    public void IpAddresses(string text, string expected) => AssertFinds(text, SensitiveKinds.IpAddress, expected);

    [Theory]
    [InlineData("999.1.1.1")]
    [InlineData("v1.2.3.4")]
    [InlineData("version 1.2.3.4")]
    [InlineData("1.2.3")]
    [InlineData("12:30:45")]
    [InlineData("10:15")]
    [InlineData("ratio 16:9:4")]
    [InlineData("1.2.3.4.5")]
    public void NotIpAddresses(string text) => AssertNone(text, SensitiveKinds.IpAddress);

    [Theory]
    [InlineData("OPENAI_API_KEY=sk-proj-abcDEF1234567890ghijKLMN", "sk-proj-abcDEF1234567890ghijKLMN")]
    [InlineData("key sk-ant-api03-AbCdEf0123456789xyzXYZ", "sk-ant-api03-AbCdEf0123456789xyzXYZ")]
    [InlineData("token ghp_1234567890abcdefghijABCDEFGHIJ123456", "ghp_1234567890abcdefghijABCDEFGHIJ123456")]
    [InlineData("gho_abcdefghijklmnopqrstuvwxyz0123", "gho_abcdefghijklmnopqrstuvwxyz0123")]
    [InlineData("github_pat_11ABCDEFG0123456789_abcdefghijklmnop", "github_pat_11ABCDEFG0123456789_abcdefghijklmnop")]
    [InlineData("slack xoxb-1234567890-0987654321-AbCdEfGh", "xoxb-1234567890-0987654321-AbCdEfGh")]
    [InlineData("aws AKIAIOSFODNN7EXAMPLE", "AKIAIOSFODNN7EXAMPLE")]
    [InlineData("google AIzaSyA1234567890abcdefghijklmnopqrstuv", "AIzaSyA1234567890abcdefghijklmnopqrstuv")]
    [InlineData("jwt eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U", "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U")]
    [InlineData("password: hunter2", "hunter2")]
    [InlineData("Password = \"c0rrect-horse\"", "c0rrect-horse")]
    [InlineData("DB_PASSWD=s3cr3t!", "s3cr3t!")]
    [InlineData("pwd: abc123", "abc123")]
    [InlineData("client_secret: 8f3b2a", "8f3b2a")]
    [InlineData("api-key=abcd1234", "abcd1234")]
    [InlineData("Authorization: Bearer abcdefghijklmnopqrstuvwxyz012345", "abcdefghijklmnopqrstuvwxyz012345")]
    [InlineData("sha 9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08", "9f86d081884c7d659a2feaa0c55ad015a3bf4f1b2b0b822cd15d6c15b0f00a08")]
    [InlineData("secret blob Zm9vYmFyMTIzNDU2Nzg5MGFiY2RlZmdoaWprbG1ub3A=", "Zm9vYmFyMTIzNDU2Nzg5MGFiY2RlZmdoaWprbG1ub3A=")]
    public void Secrets(string text, string expected) => AssertFinds(text, SensitiveKinds.Secret, expected);

    [Theory]
    [InlineData("Forgot your password?")]
    [InlineData("Enter a password to continue")]
    [InlineData("internationalization-and-localization-guidelines")]
    [InlineData("/usr/local/share/applications/something/long")]
    [InlineData("Supercalifragilisticexpialidocious and antidisestablishmentarianism")]
    [InlineData("Token expired")]
    [InlineData("v1.2.3")]
    [InlineData("2026-12-20")]
    public void NotSecrets(string text) => AssertNone(text, SensitiveKinds.Secret);

    [Fact]
    public void LabelledSecretCoversOnlyTheValue()
    {
        var match = Assert.Single(Find("password: hunter2", SensitiveKinds.Secret));
        Assert.Equal("hunter2", match.Text);
        // "password: " is 10 of 17 characters: the box starts well past the line's left edge.
        Assert.True(match.Bounds.X > LineBox.X + LineBox.Width / 3, $"Box {match.Bounds} should start after the label.");
        Assert.True(match.Bounds.Right >= LineBox.Right - 5, $"Box {match.Bounds} should reach the end of the line.");
    }

    [Theory]
    [InlineData("See https://example.com/path?q=1.", "https://example.com/path?q=1")]
    [InlineData("(http://intranet.local/wiki)", "http://intranet.local/wiki")]
    [InlineData("go to www.example.org/docs now", "www.example.org/docs")]
    [InlineData("docs at github.com/levinium/snipium", "github.com/levinium/snipium")]
    [InlineData("https://en.wikipedia.org/wiki/Foo_(bar)", "https://en.wikipedia.org/wiki/Foo_(bar)")]
    [InlineData("api.example.io:8443/v1", "api.example.io:8443/v1")]
    public void Urls(string text, string expected) => AssertFinds(text, SensitiveKinds.Url, expected);

    [Theory]
    [InlineData("open report.pdf and notes.txt")]
    [InlineData("Snipium.Core.Ai")]
    [InlineData("v1.2.3")]
    [InlineData("jane@example.com")]
    [InlineData("e.g. this")]
    public void NotUrls(string text) => AssertNone(text, SensitiveKinds.Url);

    [Fact]
    public void OnlyAskedKindsAreFound()
    {
        const string text = "jane@example.com 192.168.0.1 +44 20 7946 0958";
        Assert.All(Find(text, SensitiveKinds.Email), m => Assert.Equal(SensitiveKinds.Email, m.Kind));
        Assert.Empty(AiServices.MatchSensitive([new TextLine(text, LineBox, 1)], []));
        Assert.Empty(AiServices.MatchSensitive([new TextLine(text, LineBox, 1)], [SensitiveKinds.Name]));
    }

    [Fact]
    public void FindsEachKindInAMixedLine()
    {
        var matches = Find("Mail jane@example.com, call +1 555 123 4567, host 10.1.2.3, token=abc123xyz, https://x.io/a");
        Assert.Equal(
            [SensitiveKinds.Email, SensitiveKinds.Phone, SensitiveKinds.IpAddress, SensitiveKinds.Secret, SensitiveKinds.Url],
            matches.Select(m => m.Kind));
    }

    [Fact]
    public void BoundsFollowTheMatchAcrossTheLine()
    {
        // Monospaced-ish text: three equal parts.
        var line = new TextLine("aaaa jane@ex.com bbbb", new PixelRect(0, 0, 210, 20), 1);
        var match = Assert.Single(AiServices.MatchSensitive([line], [SensitiveKinds.Email]));
        Assert.InRange(match.Bounds.X, 25, 60);
        Assert.InRange(match.Bounds.Right, 150, 190);
        Assert.True(match.Bounds.Y <= 0 && match.Bounds.Bottom >= 20, "The box should cover the line's full height.");
    }

    [Fact]
    public void BoundsStayNearTheLine()
    {
        var line = new TextLine("jane@example.com", new PixelRect(3, 10, 160, 18), 1);
        var match = Assert.Single(AiServices.MatchSensitive([line], [SensitiveKinds.Email]));
        Assert.True(match.Bounds.X >= 0);
        Assert.True(match.Bounds.X <= 3 && match.Bounds.Right >= 163);
        Assert.True(match.Bounds.Right <= 175);
    }

    [Fact]
    public void LuhnChecks()
    {
        Assert.True(SensitiveText.Luhn("4111111111111111"));
        Assert.True(SensitiveText.Luhn("79927398713"));
        Assert.False(SensitiveText.Luhn("79927398710"));
    }
}

