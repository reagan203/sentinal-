using System.Text.RegularExpressions;

namespace Sentinel.Infrastructure.Telemetry.Redaction;

/// <summary>Masks secrets in free text (NFR-S3). Used on ingested telemetry, and later on prompts and logs (PL-19).</summary>
public interface ISecretRedactor
{
    /// <summary>Returns <paramref name="text"/> with every recognised secret replaced by a short prefix plus "***".</summary>
    string Redact(string text);
}

/// <summary>
/// Regex-based redactor. Patterns are compiled with a timeout; on a timeout the whole value is masked, because
/// failing open would leak the secret we could not parse.
/// </summary>
public sealed partial class SecretRedactor : ISecretRedactor
{
    public const string Mask = "***";
    private const int TimeoutMs = 100;

    public string Redact(string text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return text;
        }

        try
        {
            var result = PrivateKey().Replace(text, "-----BEGIN PRIVATE KEY----- *** -----END PRIVATE KEY-----");
            result = AuthorizationHeader().Replace(result, m => $"{m.Groups["name"].Value}{m.Groups["sep"].Value}{m.Groups["scheme"].Value}{Mask}");
            result = Bearer().Replace(result, m => $"{m.Groups["scheme"].Value} {Mask}");
            result = GitHubToken().Replace(result, m => $"{m.Groups["prefix"].Value}{Mask}");
            result = Jwt().Replace(result, "eyJ" + Mask);
            result = PasswordPair().Replace(result, m => $"{m.Groups["key"].Value}{m.Groups["sep"].Value}{Mask}");
            result = CardNumber().Replace(result, m => Luhn(m.Value) ? CardMask(m.Value) : m.Value);
            return result;
        }
        catch (RegexMatchTimeoutException)
        {
            return "[redacted: value could not be scanned]";
        }
    }

    private static string CardMask(string digits)
    {
        var plain = new string(digits.Where(char.IsDigit).ToArray());
        return $"{Mask}{plain[^4..]}";
    }

    /// <summary>True when the digits (separators ignored) pass the Luhn checksum.</summary>
    internal static bool Luhn(string value)
    {
        var digits = value.Where(char.IsDigit).Select(c => c - '0').ToArray();
        if (digits.Length is < 13 or > 19)
        {
            return false;
        }

        var sum = 0;
        for (var i = 0; i < digits.Length; i++)
        {
            var d = digits[digits.Length - 1 - i];
            if (i % 2 == 1)
            {
                d *= 2;
                if (d > 9)
                {
                    d -= 9;
                }
            }

            sum += d;
        }

        return sum % 10 == 0;
    }

    [GeneratedRegex(@"-----BEGIN (?:[A-Z]+ )*PRIVATE KEY-----[\s\S]*?-----END (?:[A-Z]+ )*PRIVATE KEY-----", RegexOptions.None, TimeoutMs)]
    private static partial Regex PrivateKey();

    // Authorization: Basic xxx / Authorization: Token xxx / "authorization":"xxx"
    [GeneratedRegex(@"(?<name>(?:proxy-)?authorization""?)(?<sep>\s*[:=]\s*""?)(?<scheme>(?:Basic|Bearer|Token|Digest)\s+)?(?!\*\*\*)[^\s"",;]+", RegexOptions.IgnoreCase, TimeoutMs)]
    private static partial Regex AuthorizationHeader();

    [GeneratedRegex(@"(?<scheme>\bBearer)\s+(?!\*\*\*)[A-Za-z0-9\-._~+/]+=*", RegexOptions.IgnoreCase, TimeoutMs)]
    private static partial Regex Bearer();

    [GeneratedRegex(@"\b(?<prefix>gh[pousr]_|github_pat_)[A-Za-z0-9_]{16,255}\b", RegexOptions.None, TimeoutMs)]
    private static partial Regex GitHubToken();

    [GeneratedRegex(@"\beyJ[A-Za-z0-9_-]{5,}\.[A-Za-z0-9_-]{5,}\.[A-Za-z0-9_-]{5,}", RegexOptions.None, TimeoutMs)]
    private static partial Regex Jwt();

    // password=..., pwd=..., Password: ... (connection strings, query strings, key/value logs)
    [GeneratedRegex(@"(?<key>\b(?:password|passwd|pwd|secret|api[_-]?key|access[_-]?token|client[_-]?secret)""?)(?<sep>\s*[=:]\s*""?)(?!\*\*\*)[^;&\s""',]+", RegexOptions.IgnoreCase, TimeoutMs)]
    private static partial Regex PasswordPair();

    // 13-19 digits, optionally separated by single spaces or dashes; Luhn-checked before masking.
    [GeneratedRegex(@"(?<![\d.])\d(?:[ -]?\d){12,18}(?![\d.])", RegexOptions.None, TimeoutMs)]
    private static partial Regex CardNumber();
}
