using System.Text;
using System.Text.RegularExpressions;

namespace Mirrly.Models;

internal static partial class SensitiveDataMasker
{
    private static readonly Regex UserProfileRegex = UserProfilePathRegex();
    private static readonly Regex Ipv4WithOptionalPortRegex = Ipv4EndpointRegex();
    private static readonly Regex MdnsServiceRegex = MdnsEndpointRegex();
    private static readonly Regex TokenRegex = SensitiveTokenRegex();

    public static string Mask(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var masked = UserProfileRegex.Replace(value, static match => $"{match.Groups[1].Value}***");
        masked = Ipv4WithOptionalPortRegex.Replace(masked, static match => MaskIpLike(match.Value));
        masked = MdnsServiceRegex.Replace(masked, static match => MaskStructured(match.Value));
        masked = TokenRegex.Replace(masked, static match => ShouldMaskToken(match.Value) ? MaskStructured(match.Value) : match.Value);
        return masked;
    }

    private static bool ShouldMaskToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        if (token.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            token.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) ||
            token.EndsWith(".png", StringComparison.OrdinalIgnoreCase) ||
            token.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        return token.Any(char.IsDigit) || token.Contains("._adb", StringComparison.OrdinalIgnoreCase);
    }

    private static string MaskIpLike(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value)
        {
            builder.Append(char.IsDigit(character) ? '*' : character);
        }

        return builder.ToString();
    }

    private static string MaskStructured(string value)
    {
        var alphaNumericIndexes = value
            .Select((character, index) => (character, index))
            .Where(static item => char.IsLetterOrDigit(item.character))
            .Select(static item => item.index)
            .ToArray();

        if (alphaNumericIndexes.Length == 0)
        {
            return value;
        }

        var visibleHead = Math.Min(2, alphaNumericIndexes.Length);
        var visibleTail = alphaNumericIndexes.Length > 4 ? 2 : 0;
        var builder = new StringBuilder(value.Length);

        for (var index = 0; index < value.Length; index++)
        {
            var character = value[index];
            if (!char.IsLetterOrDigit(character))
            {
                builder.Append(character);
                continue;
            }

            var alphaNumericPosition = Array.IndexOf(alphaNumericIndexes, index);
            var shouldReveal =
                alphaNumericPosition >= 0 &&
                (alphaNumericPosition < visibleHead || alphaNumericPosition >= alphaNumericIndexes.Length - visibleTail);

            builder.Append(shouldReveal ? character : '*');
        }

        return builder.ToString();
    }

    [GeneratedRegex(@"(?i)([A-Z]:\\Users\\)([^\\]+)", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex UserProfilePathRegex();

    [GeneratedRegex(@"\b\d{1,3}(?:\.\d{1,3}){3}(?::\d{1,5})?\b", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex Ipv4EndpointRegex();

    [GeneratedRegex(@"\b[\w.-]+\._adb(?:-tls-(?:pairing|connect))?\._tcp\b", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex MdnsEndpointRegex();

    [GeneratedRegex(@"\b[A-Za-z0-9._:-]{6,}\b", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveTokenRegex();
}
