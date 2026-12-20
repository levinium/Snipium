using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using Snipium.Core.Ai;
using Snipium.Core.Imaging;

namespace Snipium.Ai;

/// <summary>
/// Finds sensitive pieces of OCR'd text (AI Redact): e-mail addresses, phone numbers, card
/// numbers, IP addresses, secrets and URLs. Pure pattern matching on each line, then a box
/// for the matching part estimated from where in the line it sits.
/// </summary>
/// <remarks>
/// The patterns lean towards finding too much rather than too little, since a missed secret is
/// worse than an extra black bar, but they take care not to flag the numbers screenshots are
/// full of: dates, times, version numbers, prices.
/// </remarks>
internal static partial class SensitiveText
{
    private readonly record struct Hit(string Kind, int Start, int Length);

    public static IReadOnlyList<SensitiveMatch> Match(IReadOnlyList<TextLine> lines, IReadOnlyCollection<string> kinds)
    {
        var result = new List<SensitiveMatch>();
        if (kinds.Count == 0)
        {
            return result;
        }

        foreach (var line in lines)
        {
            if (string.IsNullOrWhiteSpace(line.Text))
            {
                continue;
            }

            foreach (var hit in FindInLine(line.Text, kinds))
            {
                var found = line.Text.Substring(hit.Start, hit.Length);
                // OCR can read "name @example.com"; the address itself has no spaces.
                if (hit.Kind == SensitiveKinds.Email) found = found.Replace(" ", "", StringComparison.Ordinal);
                result.Add(new SensitiveMatch(hit.Kind, found, EstimateBounds(line, hit.Start, hit.Length)));
            }
        }

        return result;
    }

    /// <summary>All non-overlapping hits in one line, left to right. Where two overlap the
    /// longer wins (a URL holding an e-mail address, a card number that also looks like a
    /// phone number), which keeps one tidy box per thing.</summary>
    private static List<Hit> FindInLine(string text, IReadOnlyCollection<string> kinds)
    {
        var hits = new List<Hit>();
        if (kinds.Contains(SensitiveKinds.Email)) AddEmails(text, hits);
        if (kinds.Contains(SensitiveKinds.Url)) AddUrls(text, hits);
        if (kinds.Contains(SensitiveKinds.CardNumber)) AddCards(text, hits);
        if (kinds.Contains(SensitiveKinds.Phone)) AddPhones(text, hits);
        if (kinds.Contains(SensitiveKinds.IpAddress)) AddIps(text, hits);
        if (kinds.Contains(SensitiveKinds.Secret)) AddSecrets(text, hits);

        var kept = new List<Hit>();
        foreach (var hit in hits.OrderByDescending(h => h.Length).ThenBy(h => h.Start))
        {
            if (!kept.Any(k => hit.Start < k.Start + k.Length && k.Start < hit.Start + hit.Length))
            {
                kept.Add(hit);
            }
        }

        kept.Sort((a, b) => a.Start.CompareTo(b.Start));
        return kept;
    }

    // ---- E-mail -------------------------------------------------------------------------

    /// <remarks>OCR sometimes puts a space either side of the @; allowed.</remarks>
    [GeneratedRegex(@"(?<![\w.%+-])[A-Za-z0-9._%+-]+ ?@ ?[A-Za-z0-9-]+(?:\.[A-Za-z0-9-]+)*\.[A-Za-z]{2,24}(?![\w-])")]
    private static partial Regex EmailPattern();

    private static void AddEmails(string text, List<Hit> hits)
    {
        foreach (Match m in EmailPattern().Matches(text))
        {
            hits.Add(new Hit(SensitiveKinds.Email, m.Index, m.Length));
        }
    }

    // ---- URL ----------------------------------------------------------------------------

    /// <remarks>
    /// With a scheme or "www.", anything up to a space; without, a host name ending in a
    /// common top-level domain written in lower case (so "report.pdf", "file.txt" and code
    /// such as "System.IO" or "Snipium.Core.Ai" don't count), with an optional path. Never the
    /// domain part of an e-mail address.
    /// </remarks>
    [GeneratedRegex(@"(?<![\w@.-])(?:(?i:(?:https?|ftp|ssh|wss?)://|www\.)[^\s<>""'`]+|(?:[A-Za-z0-9](?:[A-Za-z0-9-]{0,61}[A-Za-z0-9])?\.)+(?:com|org|net|io|dev|app|ai|co|gov|edu|info|biz|me|tv|us|uk|de|fr|nl|eu|ca|au|jp|cn|ru|ch|se|no|es|it|pl|be|at|dk|fi|in|br|xyz|cloud|site|online|tech|page|link|ly|gg|sh)(?![\w-])(?::\d{1,5})?(?:/[^\s<>""'`]*)?)")]
    private static partial Regex UrlPattern();

    private static void AddUrls(string text, List<Hit> hits)
    {
        foreach (Match m in UrlPattern().Matches(text))
        {
            var length = m.Length;
            // Sentence punctuation after a link isn't part of it; a closing bracket only is if
            // the link opened one.
            while (length > 0)
            {
                var c = text[m.Index + length - 1];
                if (".,;:!?'\"".Contains(c) || (c == ')' && !text.AsSpan(m.Index, length).Contains('(')) || c == ']' || c == '}' || c == '>')
                {
                    length--;
                }
                else
                {
                    break;
                }
            }

            if (length > 3)
            {
                hits.Add(new Hit(SensitiveKinds.Url, m.Index, length));
            }
        }
    }

    // ---- Card numbers -------------------------------------------------------------------

    [GeneratedRegex(@"(?<![\d.,-])\d(?:[ -]?\d){12,18}(?![\d])")]
    private static partial Regex CardPattern();

    private static void AddCards(string text, List<Hit> hits)
    {
        foreach (Match m in CardPattern().Matches(text))
        {
            var digits = Digits(m.Value);
            if (digits.Length is >= 13 and <= 19 && Luhn(digits) && !IsAllSame(digits))
            {
                hits.Add(new Hit(SensitiveKinds.CardNumber, m.Index, m.Length));
            }
        }
    }

    internal static bool Luhn(string digits)
    {
        var sum = 0;
        var doubleIt = false;
        for (var i = digits.Length - 1; i >= 0; i--)
        {
            var d = digits[i] - '0';
            if (doubleIt)
            {
                d *= 2;
                if (d > 9) d -= 9;
            }

            sum += d;
            doubleIt = !doubleIt;
        }

        return sum % 10 == 0;
    }

    private static bool IsAllSame(string digits) => digits.All(c => c == digits[0]);

    // ---- Phone numbers ------------------------------------------------------------------

    /// <remarks>
    /// Accepted shapes, each then checked for 7–15 digits:
    /// international "+44 20 7946 0958", "+1 (555) 123-4567", "+491701234567";
    /// North American "(555) 123-4567", "555-123-4567", "555.123.4567", "1-800-555-0199";
    /// national numbers starting with 0 in groups, "020 7946 0958", "06 12 34 56 78";
    /// and local "555-1234".
    /// Not accepted: dates (2026-12-20 starts with a year, not a 0 or an area code shape),
    /// times (colons), versions (dots in other shapes), IP addresses.
    /// </remarks>
    [GeneratedRegex(@"(?<![\w.+/:-])(?:\+\d{1,3}(?:[ .-]?\(?\d{1,5}\)?){1,6}|(?:1[ .-]?)?(?:\(\d{3}\) ?|\d{3}([ .-]))\d{3}\1?\d{4}|(?:1[ .-]?)?\(\d{3}\) ?\d{3}[ .-]?\d{4}|0\d{1,4}(?:[ -]\d{2,8}){1,4}|\d{3}-\d{4})(?![\w+]|[.:/-]\d)")]
    private static partial Regex PhonePattern();

    private static void AddPhones(string text, List<Hit> hits)
    {
        foreach (Match m in PhonePattern().Matches(text))
        {
            var value = m.Value.TrimEnd(')', ' ', '-', '.');
            if (value.Count(c => c == '(') != value.Count(c => c == ')'))
            {
                value = m.Value.TrimEnd(' ', '-', '.');
            }

            var digits = Digits(value);
            var international = value.StartsWith('+');
            if (digits.Length < (international ? 8 : 7) || digits.Length > 15 || IsAllSame(digits))
            {
                continue;
            }

            hits.Add(new Hit(SensitiveKinds.Phone, m.Index, value.Length));
        }
    }

    // ---- IP addresses -------------------------------------------------------------------

    /// <remarks>An optional ":port" or "/prefix" belongs to the address. Not after "v" or a
    /// version keyword: "v1.2.3.4" is a version.</remarks>
    [GeneratedRegex(@"(?<![\w.]|\bv|version ?)(?:(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)\.){3}(?:25[0-5]|2[0-4]\d|1\d\d|[1-9]?\d)(?:/(?:3[0-2]|[12]?\d)|:\d{1,5})?(?![\w]|\.\d)", RegexOptions.IgnoreCase)]
    private static partial Regex Ipv4Pattern();

    /// <remarks>Candidates are anything made of hex groups and colons; IPAddress decides,
    /// which also rules out times like 12:30:45.</remarks>
    [GeneratedRegex(@"(?<![\w:])(?:[0-9A-Fa-f]{0,4}:){2,7}(?:[0-9A-Fa-f]{1,4}|(?:\d{1,3}\.){3}\d{1,3})?(?:%\w+)?(?![\w:])")]
    private static partial Regex Ipv6Pattern();

    private static void AddIps(string text, List<Hit> hits)
    {
        foreach (Match m in Ipv4Pattern().Matches(text))
        {
            hits.Add(new Hit(SensitiveKinds.IpAddress, m.Index, m.Length));
        }

        foreach (Match m in Ipv6Pattern().Matches(text))
        {
            var value = m.Value;
            if (value.Count(char.IsAsciiHexDigit) < 2)
            {
                continue;
            }

            // A full address has 7 colons; fewer only with "::" standing in for zeros.
            var colons = value.Count(c => c == ':');
            if ((colons == 7 || value.Contains("::", StringComparison.Ordinal))
                && IPAddress.TryParse(value, out var address) && address.AddressFamily == AddressFamily.InterNetworkV6)
            {
                hits.Add(new Hit(SensitiveKinds.IpAddress, m.Index, m.Length));
            }
        }
    }

    // ---- Secrets ------------------------------------------------------------------------

    /// <summary>Tokens recognisable by their prefix.</summary>
    [GeneratedRegex(@"(?<![\w-])(?:sk-(?:proj-|ant-(?:api\d\d-)?|live-|test-)?[A-Za-z0-9_-]{16,}|(?:sk|pk|rk)_(?:live|test)_[A-Za-z0-9]{16,}|gh[pousr]_[A-Za-z0-9]{20,}|github_pat_[A-Za-z0-9_]{20,}|glpat-[A-Za-z0-9_-]{20,}|xox[abposr]-[A-Za-z0-9-]{10,}|(?:AKIA|ASIA)[0-9A-Z]{16}|AIza[0-9A-Za-z_-]{35}|npm_[A-Za-z0-9]{36}|hf_[A-Za-z0-9]{30,}|eyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]*)")]
    private static partial Regex PrefixedSecretPattern();

    /// <summary>"password: hunter2", "API_KEY=abc", "Authorization: Bearer xyz": only the
    /// value is a secret; the label stays readable so the screenshot still makes sense.</summary>
    [GeneratedRegex(@"(?:\b[\w-]*(?:password|passwd|passphrase|pwd|secret|token|api[_-]?key|access[_-]?key|private[_-]?key|auth)[\w-]*|\bbearer)[""']?\s*(?:[:=]|=>|\s(?=\S{16,}))\s*(?:bearer\s+)?[""']?(?<value>[^\s""',;]{3,})", RegexOptions.IgnoreCase)]
    private static partial Regex LabelledSecretPattern();

    /// <summary>Long runs of hex or base64-ish characters; then checked for randomness.</summary>
    [GeneratedRegex(@"(?<![\w+/=-])[A-Za-z0-9+/_-]{32,}={0,2}(?![\w+/=-])")]
    private static partial Regex LongTokenPattern();

    private static void AddSecrets(string text, List<Hit> hits)
    {
        foreach (Match m in PrefixedSecretPattern().Matches(text))
        {
            hits.Add(new Hit(SensitiveKinds.Secret, m.Index, m.Length));
        }

        foreach (Match m in LabelledSecretPattern().Matches(text))
        {
            // Even an already-masked value ("password: ********") gets a box: its length shows.
            var value = m.Groups["value"];
            hits.Add(new Hit(SensitiveKinds.Secret, value.Index, value.Length));
        }

        foreach (Match m in LongTokenPattern().Matches(text))
        {
            if (LooksRandom(m.Value))
            {
                hits.Add(new Hit(SensitiveKinds.Secret, m.Index, m.Length));
            }
        }
    }

    /// <summary>
    /// Random keys mix letters and digits and have high per-character entropy; long words,
    /// paths and slugs ("this-is-a-long-article-title") don't.
    /// </summary>
    internal static bool LooksRandom(string token)
    {
        var core = token.TrimEnd('=');
        var digits = core.Count(char.IsAsciiDigit);
        var letters = core.Count(char.IsAsciiLetter);
        if (digits < 2 || letters < 2)
        {
            return false;
        }

        var isHex = core.All(char.IsAsciiHexDigit);
        var separators = core.Count(c => c is '-' or '_' or '/');
        if (!isHex && separators > core.Length / 8)
        {
            return false;
        }

        var entropy = core.GroupBy(c => c).Sum(g =>
        {
            var p = (double)g.Count() / core.Length;
            return -p * Math.Log2(p);
        });
        return entropy >= (isHex ? 3.0 : 3.6);
    }

    private static string Digits(string s) => new(s.Where(char.IsAsciiDigit).ToArray());

    // ---- Where in the line --------------------------------------------------------------

    /// <summary>
    /// The box for characters [start, start + length) of the line. OCR gives one box per line,
    /// so the part is placed by its share of the line's estimated width, with narrow characters
    /// (i, l, 1, punctuation, spaces) counted as narrower and wide ones (m, w, capitals) wider.
    /// Padded by about half a character, so a slightly-off estimate still covers the text.
    /// </summary>
    internal static PixelRect EstimateBounds(TextLine line, int start, int length)
    {
        var text = line.Text;
        double total = 0, before = 0, inside = 0;
        for (var i = 0; i < text.Length; i++)
        {
            var w = CharWidth(text[i]);
            total += w;
            if (i < start) before += w;
            else if (i < start + length) inside += w;
        }

        var b = line.Bounds;
        if (total <= 0)
        {
            return b;
        }

        var perUnit = b.Width / total;
        var pad = Math.Max(2, perUnit * 0.5);
        var left = (int)Math.Floor(b.X + before * perUnit - pad);
        var right = (int)Math.Ceiling(b.X + (before + inside) * perUnit + pad);
        left = Math.Max(Math.Max(0, b.X - (int)pad), left);
        right = Math.Min(b.Right + (int)Math.Ceiling(pad), right);
        var vpad = Math.Max(1, b.Height / 10);
        var top = Math.Max(0, b.Y - vpad);
        return new PixelRect(left, top, Math.Max(1, right - left), b.Bottom + vpad - top);
    }

    private static double CharWidth(char c) => c switch
    {
        'i' or 'l' or 'j' or 'I' or '1' or '|' or '!' or '.' or ',' or ':' or ';' or '\'' or '`' => 0.45,
        ' ' or 'f' or 't' or 'r' or '(' or ')' or '[' or ']' or '-' or '/' or '\\' => 0.65,
        'm' or 'w' or 'M' or 'W' or '@' or '%' => 1.4,
        >= 'A' and <= 'Z' => 1.15,
        _ => 1.0,
    };
}
