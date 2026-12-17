using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;

namespace Mirrly.Models;

internal static partial class SensitiveDataMasker
{
    private const string MaskReplacement = "***";

    private static readonly HashSet<string> SafeExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".png", ".jpg", ".jpeg", ".webp", ".json", ".ini", ".log", ".txt",
        ".cs", ".xaml", ".xml", ".zip", ".pdb", ".ps1", ".md", ".ico", ".svg", ".jar", ".apk", ".so", ".h", ".cpp", ".c"
    };

    private static readonly HashSet<string> SafeTechnicalWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "server", "debug", "debugging", "disconnect", "connect", "pair", "pairing",
        "start", "start-server", "kill-server", "stop", "ready", "forward", "reverse",
        "transport", "shell", "devices", "mdns", "port", "hub", "host", "mode",
        "profile", "error", "status", "audio", "video", "screen", "client", "daemon",
        "tcp", "tls", "wifi", "usb", "adb", "cable", "endpoint", "serial",
        "none", "null", "unknown", "default", "auto", "true", "false",
        "нет", "отключено", "готов", "готово"
    };

    private static readonly HashSet<string> SafeKvPlaceholders = new(StringComparer.OrdinalIgnoreCase)
    {
        "<any>", "none", "null", "unknown", "default", "auto", "true", "false", "n/a", "-"
    };

    public static string Mask(string? value) =>
        Mask(value, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    internal static string Mask(string? value, string? currentUserProfilePath)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var masked = MaskCurrentUserProfilePrefix(value, currentUserProfilePath);
        masked = WifiQrPayloadRegex().Replace(masked, MaskWifiQrPayload);
        masked = AdbPairCommandRegex().Replace(masked, MaskAdbPairCommand);
        masked = MaskFileSystemAndNetworkPaths(masked);
        masked = BracketedIpv6Regex().Replace(masked, MaskBracketedIpv6Match);
        masked = UnbracketedIpv6Regex().Replace(masked, MaskUnbracketedIpv6Match);
        masked = MacAddressRegex().Replace(masked, static match => MaskHexAndDigits(match.Value));
        masked = Ipv4EndpointRegex().Replace(masked, MaskIpv4Match);
        masked = MdnsEndpointRegex().Replace(masked, MaskMdnsMatch);
        masked = LocalHostnameRegex().Replace(masked, MaskLocalHostnameMatch);
        masked = UuidRegex().Replace(masked, static match => MaskHexAndDigits(match.Value));
        masked = EmailRegex().Replace(masked, "***@***.***");
        masked = GetPropLineRegex().Replace(masked, MaskGetPropMatch);
        masked = MirrlyIdentityPrefixRegex().Replace(masked, MaskMirrlyIdentityPrefixMatch);
        masked = MirrlyColonLabelRegex().Replace(masked, MaskMirrlyLabelMatch);
        masked = MirrlySpaceLabelRegex().Replace(masked, MaskMirrlySpaceLabelMatch);
        masked = BearerTokenRegex().Replace(masked, static match => $"{match.Groups[1].Value}{MaskReplacement}");
        masked = JsonSensitiveFieldRegex().Replace(masked, MaskJsonSensitiveFieldMatch);
        masked = KeyValueSensitiveRegex().Replace(masked, MaskKeyValueSensitiveMatch);
        masked = StandaloneAdbOrEmulatorIdRegex().Replace(masked, MaskStandaloneAdbOrEmulatorMatch);
        masked = StandaloneNumericIdRegex().Replace(masked, MaskReplacement);
        masked = StandaloneHexIdRegex().Replace(masked, MaskStandaloneHexMatch);
        masked = SensitiveTokenRegex().Replace(masked, match =>
            ShouldMaskToken(masked, match) ? MaskStructured(match.Value) : match.Value);

        return masked;
    }

    public static string? MaskOrNull(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : Mask(value);

    private static string MaskCurrentUserProfilePrefix(string value, string? currentUserProfilePath)
    {
        if (string.IsNullOrWhiteSpace(currentUserProfilePath))
        {
            return value;
        }

        var trimmed = currentUserProfilePath.Trim().TrimEnd('\\', '/');
        if (trimmed.Length < 3)
        {
            return value;
        }

        var backslashForm = trimmed.Replace('/', '\\');
        var slashForm = trimmed.Replace('\\', '/');

        var result = ReplaceProfilePrefixVariant(value, backslashForm, '\\');
        if (!string.Equals(slashForm, backslashForm, StringComparison.Ordinal))
        {
            result = ReplaceProfilePrefixVariant(result, slashForm, '/');
        }

        return result;
    }

    private static string ReplaceProfilePrefixVariant(string input, string prefix, char separator)
    {
        var replacement = BuildProfilePrefixReplacement(prefix, separator);
        var comparison = StringComparison.OrdinalIgnoreCase;
        var index = 0;
        StringBuilder? builder = null;

        while (index < input.Length)
        {
            var found = input.IndexOf(prefix, index, comparison);
            if (found < 0)
            {
                break;
            }

            var end = found + prefix.Length;
            var leftBoundaryOk = found == 0 || !IsPathTokenChar(input[found - 1]);
            var rightBoundaryOk = end == input.Length || !IsPathContinuationChar(input[end]);

            if (!leftBoundaryOk || !rightBoundaryOk)
            {
                builder?.Append(input, index, found - index + 1);
                index = found + 1;
                continue;
            }

            builder ??= new StringBuilder(input.Length);
            builder.Append(input, index, found - index);
            builder.Append(replacement);
            index = end;
        }

        if (builder is null)
        {
            return input;
        }

        builder.Append(input, index, input.Length - index);
        return builder.ToString();
    }

    private static string BuildProfilePrefixReplacement(string prefix, char separator)
    {
        if (prefix.Length >= 3 && char.IsLetter(prefix[0]) && prefix[1] == ':' && prefix[2] == separator)
        {
            var afterDrive = prefix[3..];
            var firstSep = afterDrive.IndexOf(separator);
            if (firstSep > 0)
            {
                var firstSegment = afterDrive[..firstSep];
                if (firstSegment.Equals("Users", StringComparison.OrdinalIgnoreCase))
                {
                    return $"{prefix[..2]}{separator}{firstSegment}{separator}{MaskReplacement}";
                }
            }

            return $"{prefix[..2]}{separator}{MaskReplacement}";
        }

        return MaskReplacement;
    }

    private static bool IsPathTokenChar(char ch) =>
        char.IsLetterOrDigit(ch) || ch is '_' or '-';

    private static bool IsPathContinuationChar(char ch) =>
        char.IsLetterOrDigit(ch) || ch is '_' or '-' or '.';

    private static string MaskWifiQrPayload(Match match)
    {
        var body = match.Value;
        var builder = new StringBuilder(body.Length);
        var i = 0;

        if (body.StartsWith("WIFI:", StringComparison.OrdinalIgnoreCase))
        {
            builder.Append(body, 0, 5);
            i = 5;
        }

        while (i < body.Length)
        {
            if (body[i] == ';')
            {
                builder.Append(';');
                i++;
                continue;
            }

            var colonIndex = FindUnescapedChar(body, ':', i);
            var semiIndex = FindUnescapedChar(body, ';', i);
            if (colonIndex < 0 || (semiIndex >= 0 && semiIndex < colonIndex))
            {
                var nextEnd = semiIndex >= 0 ? semiIndex : body.Length;
                builder.Append(body, i, nextEnd - i);
                i = nextEnd;
                continue;
            }

            var key = body[i..colonIndex];
            var valueStart = colonIndex + 1;
            var valueEnd = FindUnescapedChar(body, ';', valueStart);
            if (valueEnd < 0)
            {
                valueEnd = body.Length;
            }

            builder.Append(key).Append(':');
            if (key.Equals("S", StringComparison.OrdinalIgnoreCase) ||
                key.Equals("P", StringComparison.OrdinalIgnoreCase))
            {
                if (valueEnd > valueStart)
                {
                    builder.Append(MaskReplacement);
                }
            }
            else
            {
                builder.Append(body, valueStart, valueEnd - valueStart);
            }

            i = valueEnd;
        }

        return builder.ToString();
    }

    private static int FindUnescapedChar(string text, char target, int startIndex)
    {
        var escaped = false;
        for (var i = startIndex; i < text.Length; i++)
        {
            var ch = text[i];
            if (escaped)
            {
                escaped = false;
                continue;
            }

            if (ch == '\\')
            {
                escaped = true;
                continue;
            }

            if (ch == target)
            {
                return i;
            }
        }

        return -1;
    }

    private static string MaskAdbPairCommand(Match match)
    {
        var prefix = match.Groups[1].Value;
        var endpoint = match.Groups[2].Value;
        var separator = match.Groups[3].Value;
        var code = match.Groups[4].Value;

        if (!LooksLikeEndpoint(endpoint) || IsAlreadyMaskedValue(code))
        {
            return match.Value;
        }

        return string.Concat(prefix, endpoint, separator, MaskReplacement);
    }

    private static bool LooksLikeEndpoint(string value) =>
        value.Contains(':') || value.Contains('.') || value.Contains('[') || value.Contains('*');

    private static string MaskFileSystemAndNetworkPaths(string value)
    {
        var masked = ExtendedUncPathRegex().Replace(value, MaskExtendedUncPathMatch);
        masked = UncPathRegex().Replace(masked, MaskUncPathMatch);
        masked = SlashUncPathRegex().Replace(masked, MaskSlashUncPathMatch);
        masked = WindowsDrivePathRegex().Replace(masked, MaskWindowsDrivePathMatch);
        masked = PosixSensitivePathRegex().Replace(masked, MaskPosixPathMatch);
        return masked;
    }

    private static string MaskExtendedUncPathMatch(Match match)
    {
        var prefix = match.Groups[1].Value;
        var tail = match.Groups[4].Value;
        return FormatMaskedTail($"{prefix}{MaskReplacement}\\{MaskReplacement}", tail, '\\');
    }

    private static string MaskUncPathMatch(Match match)
    {
        var tail = match.Groups[4].Value;
        return FormatMaskedTail($"\\\\{MaskReplacement}\\{MaskReplacement}", tail, '\\');
    }

    private static string MaskSlashUncPathMatch(Match match)
    {
        var tail = match.Groups[4].Value;
        return FormatMaskedTail($"//{MaskReplacement}/{MaskReplacement}", tail, '/');
    }

    private static string MaskWindowsDrivePathMatch(Match match)
    {
        var prefix = match.Groups[1].Value;
        var drive = match.Groups[2].Value;
        var sep = match.Groups[3].Value[0];
        var rest = match.Groups[4].Value;

        var segments = rest.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return $"{prefix}{drive}:{sep}{MaskReplacement}";
        }

        string rootPrefix;
        int startIndex;
        if (segments[0].Equals("Users", StringComparison.OrdinalIgnoreCase))
        {
            rootPrefix = $"{prefix}{drive}:{sep}{segments[0]}{sep}{MaskReplacement}";
            startIndex = segments.Length >= 2 ? 2 : 1;
        }
        else if (segments[0].Equals("Documents and Settings", StringComparison.OrdinalIgnoreCase))
        {
            rootPrefix = $"{prefix}{drive}:{sep}{MaskReplacement}";
            startIndex = segments.Length >= 2 ? 2 : 1;
        }
        else
        {
            rootPrefix = $"{prefix}{drive}:{sep}{MaskReplacement}";
            startIndex = 1;
        }

        var remaining = segments.Skip(startIndex).ToArray();
        var runtimeIndex = Array.FindIndex(remaining, static seg =>
            seg.Equals("MirrlyRuntime", StringComparison.OrdinalIgnoreCase));
        if (runtimeIndex >= 0)
        {
            var runtimeTail = string.Join(sep, remaining.Skip(runtimeIndex));
            return $"{rootPrefix}{sep}{runtimeTail}";
        }

        var trailingSep = rest.EndsWith('\\') || rest.EndsWith('/') ? sep.ToString() : string.Empty;
        if (remaining.Length > 0 && string.IsNullOrEmpty(trailingSep))
        {
            var leaf = remaining[^1];
            if (IsSafePathLeaf(leaf))
            {
                return $"{rootPrefix}{sep}{leaf}";
            }
        }
        else if (segments.Length == 1 && IsSafePathLeaf(segments[0]) && !segments[0].Equals(MaskReplacement, StringComparison.Ordinal))
        {
            return $"{prefix}{drive}:{sep}{MaskReplacement}{sep}{segments[0]}";
        }

        return string.IsNullOrEmpty(trailingSep) ? rootPrefix : $"{rootPrefix}{trailingSep}";
    }

    private static string MaskPosixPathMatch(Match match)
    {
        var anchor = match.Groups[1].Value;
        var rest = match.Groups[2].Value;
        var normalizedAnchor = anchor.TrimEnd('/');
        var baseMasked = $"{normalizedAnchor}/{MaskReplacement}";

        if (string.IsNullOrEmpty(rest))
        {
            return baseMasked;
        }

        var segments = rest.Split('/', StringSplitOptions.RemoveEmptyEntries);
        var runtimeIndex = Array.FindIndex(segments, static seg =>
            seg.Equals("MirrlyRuntime", StringComparison.OrdinalIgnoreCase));
        if (runtimeIndex >= 0)
        {
            return $"{baseMasked}/{string.Join('/', segments.Skip(runtimeIndex))}";
        }

        if (!rest.EndsWith('/') && segments.Length > 0 && IsSafePathLeaf(segments[^1]))
        {
            return $"{baseMasked}/{segments[^1]}";
        }

        return baseMasked;
    }

    private static string FormatMaskedTail(string rootPrefix, string rawTail, char separator)
    {
        if (string.IsNullOrEmpty(rawTail))
        {
            return rootPrefix;
        }

        var segments = rawTail.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length == 0)
        {
            return rootPrefix;
        }

        var runtimeIndex = Array.FindIndex(segments, static seg =>
            seg.Equals("MirrlyRuntime", StringComparison.OrdinalIgnoreCase));
        if (runtimeIndex >= 0)
        {
            return $"{rootPrefix}{separator}{string.Join(separator, segments.Skip(runtimeIndex))}";
        }

        if (!rawTail.EndsWith('\\') && !rawTail.EndsWith('/') && IsSafePathLeaf(segments[^1]))
        {
            return $"{rootPrefix}{separator}{segments[^1]}";
        }

        return rootPrefix;
    }

    private static bool IsSafePathLeaf(string leaf)
    {
        if (string.IsNullOrWhiteSpace(leaf) || IsAlreadyMaskedValue(leaf))
        {
            return false;
        }

        var checkTarget = leaf;
        var lineMarkerIndex = leaf.IndexOf(":line ", StringComparison.OrdinalIgnoreCase);
        if (lineMarkerIndex > 0)
        {
            checkTarget = leaf[..lineMarkerIndex];
        }

        var extension = Path.GetExtension(checkTarget);
        return !string.IsNullOrEmpty(extension) && SafeExtensions.Contains(extension);
    }

    private static string MaskBracketedIpv6Match(Match match)
    {
        var inner = match.Groups[1].Value;
        var port = match.Groups[2].Value;
        var cidr = match.Groups[3].Value;

        if (!IsValidIpv6WithOptionalZone(inner) ||
            !IsValidOptionalPort(port) ||
            !IsValidOptionalCidr(cidr, 128))
        {
            return match.Value;
        }

        return MaskAlphaNumericCharacters(match.Value);
    }

    private static string MaskUnbracketedIpv6Match(Match match)
    {
        var candidate = match.Value;
        var addrAndZone = candidate;
        var cidr = string.Empty;

        var slashIndex = candidate.IndexOf('/');
        if (slashIndex >= 0)
        {
            addrAndZone = candidate[..slashIndex];
            cidr = candidate[(slashIndex + 1)..];
        }

        if (IsValidIpv6WithOptionalZone(addrAndZone) && IsValidOptionalCidr(cidr, 128))
        {
            return MaskAlphaNumericCharacters(candidate);
        }

        // Handle unbracketed IPv4-mapped IPv6 with trailing :port (e.g. ::ffff:192.168.1.10:5555).
        var lastColon = addrAndZone.LastIndexOf(':');
        if (lastColon > 0 && addrAndZone[..lastColon].Contains('.'))
        {
            var baseAddr = addrAndZone[..lastColon];
            var port = addrAndZone[(lastColon + 1)..];
            if (IsValidIpv6WithOptionalZone(baseAddr) &&
                IsValidOptionalPort(port) &&
                IsValidOptionalCidr(cidr, 128))
            {
                return MaskAlphaNumericCharacters(candidate);
            }
        }

        return candidate;
    }

    private static bool IsValidIpv6WithOptionalZone(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var percentIndex = value.IndexOf('%');
        var addrPart = percentIndex >= 0 ? value[..percentIndex] : value;
        if (percentIndex >= 0 && percentIndex == value.Length - 1)
        {
            return false;
        }

        return addrPart.Contains(':') &&
               IPAddress.TryParse(addrPart, out var address) &&
               address.AddressFamily == AddressFamily.InterNetworkV6;
    }

    private static string MaskIpv4Match(Match match)
    {
        var ipPart = match.Groups[1].Value;
        var port = match.Groups[2].Value;
        var cidr = match.Groups[3].Value;

        if (!IPAddress.TryParse(ipPart, out var address) ||
            address.AddressFamily != AddressFamily.InterNetwork ||
            !IsValidOptionalPort(port) ||
            !IsValidOptionalCidr(cidr, 32))
        {
            return match.Value;
        }

        return MaskIpLike(match.Value);
    }

    private static bool IsValidOptionalPort(string port)
    {
        if (string.IsNullOrEmpty(port))
        {
            return true;
        }

        return int.TryParse(port, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) &&
               parsed is >= 0 and <= 65535;
    }

    private static bool IsValidOptionalCidr(string cidr, int maxPrefix)
    {
        if (string.IsNullOrEmpty(cidr))
        {
            return true;
        }

        return int.TryParse(cidr, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) &&
               parsed >= 0 &&
               parsed <= maxPrefix;
    }

    private static string MaskMdnsMatch(Match match)
    {
        var prefix = match.Groups[1].Value;
        var serviceType = match.Groups[2].Value;
        var port = match.Groups[3].Value;

        if (IsAlreadyMaskedValue(prefix) && (string.IsNullOrEmpty(port) || IsAlreadyMaskedValue(port)))
        {
            return match.Value;
        }

        var portSuffix = string.IsNullOrEmpty(port) ? string.Empty : $":{MaskDigits(port)}";
        return $"{MaskReplacement}{serviceType}{portSuffix}";
    }

    private static string MaskLocalHostnameMatch(Match match)
    {
        var host = match.Groups[1].Value;
        var domain = match.Groups[2].Value;
        var port = match.Groups[3].Value;

        if (IsAlreadyMaskedValue(host) && (string.IsNullOrEmpty(port) || IsAlreadyMaskedValue(port)))
        {
            return match.Value;
        }

        var portSuffix = string.IsNullOrEmpty(port) ? string.Empty : $":{MaskDigits(port)}";
        return $"{MaskReplacement}{domain}{portSuffix}";
    }

    private static string MaskGetPropMatch(Match match)
    {
        var key = match.Groups[1].Value;
        var rawValue = match.Groups[2].Value;
        if (string.IsNullOrWhiteSpace(rawValue) || IsAlreadyMaskedValue(rawValue.Trim()))
        {
            return match.Value;
        }

        return $"[{key}]: [{MaskReplacement}]";
    }

    private static string MaskMirrlyIdentityPrefixMatch(Match match)
    {
        var prefix = match.Groups[1].Value;
        var rawValue = match.Groups[2].Value;
        if (IsAlreadyMaskedValue(rawValue))
        {
            return match.Value;
        }

        return $"{prefix}:{MaskReplacement}";
    }

    private static string MaskMirrlyLabelMatch(Match match)
    {
        var label = match.Groups[1].Value;
        var separator = match.Groups[2].Value;
        var rawValue = match.Groups[3].Value;

        if (IsAlreadyMaskedValue(rawValue) || SafeTechnicalWords.Contains(rawValue))
        {
            return match.Value;
        }

        return $"{label}{separator}{MaskReplacement}";
    }

    private static string MaskMirrlySpaceLabelMatch(Match match)
    {
        var label = match.Groups[1].Value;
        var separator = match.Groups[2].Value;
        var rawValue = match.Groups[3].Value;

        if (IsAlreadyMaskedValue(rawValue) ||
            SafeTechnicalWords.Contains(rawValue) ||
            rawValue is "2.0" or "3.0" or "3.1" or "3.2")
        {
            return match.Value;
        }

        return $"{label}{separator}{MaskReplacement}";
    }

    private static string MaskJsonSensitiveFieldMatch(Match match)
    {
        var prefix = match.Groups[1].Value;
        var rawValue = match.Groups[2].Value;
        var suffix = match.Groups[3].Value;

        if (string.IsNullOrWhiteSpace(rawValue) ||
            SafeKvPlaceholders.Contains(rawValue) ||
            IsAlreadyMaskedValue(rawValue) ||
            IsMaskedHostnameValue(rawValue))
        {
            return match.Value;
        }

        return $"{prefix}{MaskReplacement}{suffix}";
    }

    private static string MaskKeyValueSensitiveMatch(Match match)
    {
        var key = match.Groups[1].Value;
        var separator = match.Groups[2].Value;
        var rawValue = match.Groups[3].Value;

        if (string.IsNullOrWhiteSpace(rawValue) ||
            SafeKvPlaceholders.Contains(rawValue) ||
            IsAlreadyMaskedValue(rawValue) ||
            IsMaskedHostnameValue(rawValue))
        {
            return match.Value;
        }

        if (key.Equals("service", StringComparison.OrdinalIgnoreCase) &&
            rawValue.Contains("._adb", StringComparison.OrdinalIgnoreCase))
        {
            return match.Value;
        }

        if (key.Equals("port", StringComparison.OrdinalIgnoreCase) &&
            !rawValue.All(char.IsDigit))
        {
            return match.Value;
        }

        return $"{key}{separator}{MaskReplacement}";
    }

    private static string MaskStandaloneAdbOrEmulatorMatch(Match match)
    {
        var token = match.Value;
        if (token.StartsWith("emulator-", StringComparison.OrdinalIgnoreCase))
        {
            return MaskReplacement;
        }

        return token.Any(char.IsDigit) ? MaskReplacement : token;
    }

    private static string MaskStandaloneHexMatch(Match match)
    {
        var token = match.Value;
        return token.Any(char.IsDigit) ? MaskReplacement : token;
    }

    private static bool IsMaskedHostnameValue(string value) =>
        value.StartsWith($"{MaskReplacement}.", StringComparison.Ordinal) &&
        (value.EndsWith(".local", StringComparison.OrdinalIgnoreCase) ||
         value.EndsWith(".lan", StringComparison.OrdinalIgnoreCase) ||
         value.EndsWith(".home.arpa", StringComparison.OrdinalIgnoreCase));

    private static bool ShouldMaskToken(string input, Match match)
    {
        var token = match.Value;
        if (string.IsNullOrWhiteSpace(token) ||
            token.Contains("**", StringComparison.Ordinal) ||
            IsAlreadyMaskedValue(token))
        {
            return false;
        }

        var extension = Path.GetExtension(token);
        if (!string.IsNullOrEmpty(extension) && SafeExtensions.Contains(extension))
        {
            return false;
        }

        if (IsInsideHttpUrl(input, match.Index))
        {
            return false;
        }

        if (token.Contains("._adb", StringComparison.OrdinalIgnoreCase) ||
            SafeDateOrTimeTokenRegex().IsMatch(token) ||
            ResolutionTokenRegex().IsMatch(token) ||
            DottedVersionTokenRegex().IsMatch(token) ||
            SafeRuntimeOrCodecTokenRegex().IsMatch(token))
        {
            return false;
        }

        return token.Any(char.IsDigit);
    }

    private static bool IsInsideHttpUrl(string input, int tokenStart)
    {
        var segmentStart = tokenStart;
        while (segmentStart > 0 && !char.IsWhiteSpace(input[segmentStart - 1]) && input[segmentStart - 1] is not ('"' or '\'' or '(' or '[' or '<'))
        {
            segmentStart--;
        }

        var prefix = input.AsSpan(segmentStart, tokenStart - segmentStart);
        return prefix.Contains("https://", StringComparison.OrdinalIgnoreCase) ||
               prefix.Contains("http://", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsAlreadyMaskedValue(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var hasAsterisk = false;
        foreach (var ch in value)
        {
            if (ch == '*')
            {
                hasAsterisk = true;
                continue;
            }

            if (ch is '.' or ':' or '/' or '\\' or '[' or ']' or '%' or '-' or '@')
            {
                continue;
            }

            return false;
        }

        return hasAsterisk;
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

    private static string MaskDigits(string value) => MaskIpLike(value);

    private static string MaskHexAndDigits(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            var isHex = (ch is >= '0' and <= '9') ||
                        (ch is >= 'a' and <= 'f') ||
                        (ch is >= 'A' and <= 'F');
            builder.Append(isHex ? '*' : ch);
        }

        return builder.ToString();
    }

    private static string MaskAlphaNumericCharacters(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var ch in value)
        {
            builder.Append(char.IsLetterOrDigit(ch) ? '*' : ch);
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

    [GeneratedRegex(@"WIFI:(?:[^;\\]|\\.)*(?:;(?:[^;\\]|\\.)*)+;;?", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex WifiQrPayloadRegex();

    [GeneratedRegex(@"(?i)\b(adb(?:\.exe)?\s+pair\s+)(\S+)(\s+)([A-Za-z0-9!@#$%^&*_-]{4,})\b", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex AdbPairCommandRegex();

    [GeneratedRegex(@"(?i)(\\\\\?\\UNC\\)([^\\/:?""<>|\s]+)\\([^\\/:?""<>|\s]+)((?:\\(?:[^\\/:?""<>|\r\n]+\\)*[^\s\\/:?""<>|;,'""\)\]]*(?::line\s+\d+)?|\\)?)?", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex ExtendedUncPathRegex();

    [GeneratedRegex(@"(?<!\\)(\\\\)([^\\/:?""<>|\s]+)\\([^\\/:?""<>|\s]+)((?:\\(?:[^\\/:?""<>|\r\n]+\\)*[^\s\\/:?""<>|;,'""\)\]]*(?::line\s+\d+)?|\\)?)?", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex UncPathRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9+.:/-])(//)([^\\/:?""<>|\s]+)/([^\\/:?""<>|\s]+)((?:/(?:[^\\/:?""<>|\r\n]+/)*[^\s\\/:?""<>|;,'""\)\]]*(?::line\s+\d+)?|/)?)?", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex SlashUncPathRegex();

    [GeneratedRegex(@"(?i)(?<![A-Za-z0-9_])(\\\\\?\\)?([A-Z]):([\\/])((?:[^\\/:?""<>|\r\n]+[\\/])*[^\s\\/:?""<>|;,'""\)\]]+(?::line\s+\d+)?|(?:[^\\/:?""<>|\r\n]+[\\/])+)", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex WindowsDrivePathRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9_:/.-])(/(?:Users|home|Volumes|storage|sdcard|data|mnt/[A-Za-z]|[A-Za-z]/Users))(/[^\s\\:?""<>|;,'""\)\]]*)?", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex PosixSensitivePathRegex();

    [GeneratedRegex(@"\[([A-Za-z0-9:._%-]+)\](?::(\d{1,5}))?(?:/(\d{1,3}))?", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex BracketedIpv6Regex();

    [GeneratedRegex(@"(?<!::)(?<![A-Za-z0-9_])(?:[A-Fa-f0-9]{0,4}:){2,7}[A-Fa-f0-9]{0,4}(?:\.\d{1,3}){0,3}(?:(?<=\.\d{1,3}):\d{1,5})?(?:%[A-Za-z0-9._-]+)?(?:/\d{1,3})?(?![A-Za-z0-9_])", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex UnbracketedIpv6Regex();

    [GeneratedRegex(@"(?<![A-Fa-f0-9:-])(?:(?:[A-Fa-f0-9]{2}:){5}[A-Fa-f0-9]{2}(?::[A-Fa-f0-9]{2}:[A-Fa-f0-9]{2})?|(?:[A-Fa-f0-9]{2}-){5}[A-Fa-f0-9]{2}(?:-[A-Fa-f0-9]{2}-[A-Fa-f0-9]{2})?|(?:[A-Fa-f0-9]{4}\.){2}[A-Fa-f0-9]{4})(?![A-Fa-f0-9:-])", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex MacAddressRegex();

    [GeneratedRegex(@"(?<![0-9.])(\d{1,3}(?:\.\d{1,3}){3})(?::(\d{1,5}))?(?:/(\d{1,2}))?(?![0-9.])", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex Ipv4EndpointRegex();

    [GeneratedRegex(@"(?i)(?<![A-Za-z0-9_.-])([\w.*-]+)(\._adb(?:-tls-(?:pairing|connect))?\._tcp(?:\.local)?)(?::(\d{1,5}))?(?![A-Za-z0-9_.-])", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex MdnsEndpointRegex();

    [GeneratedRegex(@"(?i)(?<![A-Za-z0-9_.-])([A-Za-z0-9*][A-Za-z0-9*-]{0,62})(\.(?:local|lan|home\.arpa))(?::(\d{1,5}))?(?![A-Za-z0-9_.-])", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex LocalHostnameRegex();

    [GeneratedRegex(@"(?i)\b[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}\b", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex UuidRegex();

    [GeneratedRegex(@"\b[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,}\b", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex EmailRegex();

    [GeneratedRegex(@"(?im)\[(ro\.(?:boot\.)?(?:product\.vendor\.)?serialno|ro\.serial|ro\.ril\.miui\.imei\d*|net\.hostname|persist\.sys\.usb\.config|gsm\.sim\.operator\.numeric)\]:\s*\[([^\]]*)\]", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex GetPropLineRegex();

    [GeneratedRegex(@"(?i)\b(hardware|usb|network|serial|device):([^\s,;'"")\]}]+)", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex MirrlyIdentityPrefixRegex();

    [GeneratedRegex(@"(?i)\b(USB|Wi-Fi|ADB)(:\s+)([^\s,;'"")\]}]+)", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex MirrlyColonLabelRegex();

    [GeneratedRegex(@"(?i)\b(HW|USB|Wi-Fi|ID)(\s+)([A-Za-z0-9._:/\[\]%*-]{3,})", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex MirrlySpaceLabelRegex();

    [GeneratedRegex(@"(?i)\b(Bearer\s+)([A-Za-z0-9._~+/=-]{8,})", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex BearerTokenRegex();

    [GeneratedRegex(@"(?i)(""(?:password|passwd|pass|pwd|pairing_code|pair_code|passcode|pin|secret|token|api_key|access_token|refresh_token|authorization|cookie|guid|udid|imei|imsi|iccid|meid|android_id|serialno|serial|hardwareSerial|usbSerial|networkSerial|physicalDeviceId|stableIdentity|device_id|preferredName|preferredHost|host|endpoint|ssid|bssid|mac|hwaddr|bt_address)""\s*:\s*"")([^""]*)("")", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex JsonSensitiveFieldRegex();

    [GeneratedRegex(@"(?i)\b(password|passwd|pass|pwd|pairing_code|pair_code|passcode|pin|secret|token|api_key|access_token|refresh_token|authorization|cookie|guid|udid|imei|imsi|iccid|meid|android_id|ro\.serialno|ro\.boot\.serialno|serialno|serial|hardwareSerial|usbSerial|networkSerial|physicalDeviceId|stableIdentity|device_id|preferredName|preferredHost|host|endpoint|service|ssid|bssid|mac|hwaddr|bt_address|port)(\s*=\s*|:\s+)([^\s,;'"")\]}]+)", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex KeyValueSensitiveRegex();

    [GeneratedRegex(@"(?i)\b(?:adb-[A-Za-z0-9_-]{8,}|emulator-\d{4,5})\b", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex StandaloneAdbOrEmulatorIdRegex();

    [GeneratedRegex(@"(?<![0-9.-])\d{14,20}(?![0-9.-])", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex StandaloneNumericIdRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9_.-])[0-9a-fA-F]{16,}(?![A-Za-z0-9_.-])", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex StandaloneHexIdRegex();

    [GeneratedRegex(@"\b[A-Za-z0-9._:-]{6,}\b", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveTokenRegex();

    [GeneratedRegex(@"^(?:\d{4}-\d{2}-\d{2}(?:[T ]\d{2}:\d{2}:\d{2}(?:\.\d+)?)?|\d{2}\.\d{2}\.\d{4}|\d{2}:\d{2}:\d{2}(?:\.\d{1,7})?|[+-]?\d{2}:\d{2})$", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex SafeDateOrTimeTokenRegex();

    [GeneratedRegex(@"^\d{3,5}x\d{3,5}$", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ResolutionTokenRegex();

    [GeneratedRegex(@"^\d+(?:\.\d+){1,3}$", RegexOptions.Compiled | RegexOptions.CultureInvariant)]
    private static partial Regex DottedVersionTokenRegex();

    [GeneratedRegex(@"^(?:net\d+\.\d+(?:-windows\d+(?:\.\d+)*)?|win-(?:x64|x86|arm64)|c2\.[A-Za-z0-9._-]+|OMX\.[A-Za-z0-9._-]+|\d+(?:fps|hz|kbps|mbps|ms|px|dp))$", RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SafeRuntimeOrCodecTokenRegex();
}
