using System.Security.Cryptography;

namespace Sunder.Tunnel;

internal static class RelayProtocol
{
    internal const string Protocol = "sunder-relay-v1";
    internal const string Listen = "listen";
    internal const string Connect = "connect";
    internal const int CredentialBytes = 32;
    internal const int BlockBytes = 16 * 1024;
    // One waiting registration, up to 64 sessions and eight pending handshakes.
    internal const int MaxRegistrationsPerRoute = 1 + 64 + 8;
    internal const byte Ready = 1;
    internal const byte Joined = 2;

    internal static bool ValidRoute(string? route)
        => route is { Length: 32 } && route.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

    internal static string Route(ReadOnlySpan<byte> credential)
    {
        if (credential.Length != CredentialBytes) throw new InvalidDataException("Invalid registration credential.");
        return Convert.ToHexStringLower(SHA256.HashData(credential).AsSpan(0, 16));
    }

    internal static string RequireOrigin(string value)
    {
        // Match the canonical Origin used by the Browser and the invitation size limit.
        if (value is not { Length: > 8 and <= 115 }
            || !value.StartsWith("https://", StringComparison.Ordinal)
            || !Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || uri.HostNameType != UriHostNameType.Dns || uri.Port == 0
            || value != "https://" + uri.Authority || uri.UserInfo.Length != 0
            || !char.IsAsciiLetter(uri.Host[(uri.Host.LastIndexOf('.') + 1)..].FirstOrDefault())
            || uri.Host.Split('.').Any(label => label.Length is 0 or > 63 || label[0] == '-' || label[^1] == '-'
                || label.Any(c => !char.IsAsciiLetterLower(c) && !char.IsAsciiDigit(c) && c != '-')))
            throw new InvalidDataException("Expected a canonical HTTPS companion origin.");
        return value;
    }
}
