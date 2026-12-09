// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace Vericairn.Daemon;

internal sealed record McpClientMetadata(string Id, string Name, string[] Redirects, string? ApplicationType)
{
    public bool AllowsRefresh { get; init; } = true;

    private const int MetadataLimit = 16 * 1024;
    private static readonly string[] ReservedResponseParameters = ["code", "state", "iss", "error", "error_description", "error_uri"];
    private static readonly HttpClient Client = new(new SocketsHttpHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ConnectCallback = ConnectAsync,
        ConnectTimeout = TimeSpan.FromSeconds(4),
        PooledConnectionLifetime = TimeSpan.FromMinutes(2),
        MaxResponseHeadersLength = 16,
        SslOptions = new()
        {
            CertificateChainPolicy = new X509ChainPolicy
            {
                DisableCertificateDownloads = true,
                RevocationMode = X509RevocationMode.NoCheck,
            },
        },
    }) { Timeout = TimeSpan.FromSeconds(5), MaxResponseContentBufferSize = MetadataLimit };

    internal static bool IsDocumentId(string id)
    {
        const string Scheme = "https://";
        if (id.Length > 2048 || !id.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase)
            || id.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c == '\\')
            || !Uri.TryCreate(id, UriKind.Absolute, out Uri? uri)
            || uri.HostNameType is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6)
            || uri.Port <= 0 || uri.AbsolutePath == "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0 || uri.UserInfo.Length != 0
            || uri.IsLoopback || IPAddress.TryParse(uri.IdnHost, out IPAddress? address) && !IsPublic(address))
        {
            return false;
        }

        // Uri canonicalizes dot segments; reject them on the original string before fetching a different target.
        int path = id.IndexOf('/', Scheme.Length);
        return path >= 0 && !id[path..].Split('/').Any(segment => Uri.UnescapeDataString(segment) is "." or "..");
    }

    /// <summary>Fetches a bounded document from its HTTPS URL; public addresses are checked at connection time, with no redirects or proxies.</summary>
    internal static async Task<McpClientMetadata?> FetchAsync(string id, CancellationToken cancellationToken)
    {
        if (!IsDocumentId(id)) return null;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, id);
            request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
            using HttpResponseMessage result = await Client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (result.StatusCode != HttpStatusCode.OK || !string.Equals(result.Content.Headers.ContentType?.MediaType, "application/json", StringComparison.OrdinalIgnoreCase)) return null;
            byte[] body = await result.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
            using JsonDocument document = JsonDocument.Parse(body);
            return Parse(document.RootElement, id, dynamic: false);
        }
        catch (Exception exception) when (exception is HttpRequestException or JsonException or IOException
            || exception is OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    internal static McpClientMetadata? Parse(JsonElement document, string id, bool dynamic)
    {
        if (document.ValueKind != JsonValueKind.Object || document.EnumerateObject().Select(p => p.Name).Distinct(StringComparer.Ordinal).Count() != document.EnumerateObject().Count())
        {
            return null;
        }

        string? suppliedId = ReadString(document, "client_id");
        string? name = ReadString(document, "client_name");
        bool hasApplication = document.TryGetProperty("application_type", out JsonElement applicationType);
        string? application = applicationType.ValueKind == JsonValueKind.String ? applicationType.GetString() : null;
        if (dynamic && !hasApplication) application = "web";
        if ((!dynamic && suppliedId != id) || (dynamic && application is not ("web" or "native"))
            || string.IsNullOrWhiteSpace(name) || name.Length > 120 || name.Any(c => char.IsControl(c) || c is '\u061c' or '\u200e' or '\u200f'
                or >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069')
            || !SupportsPublicClient(document, dynamic)
            || !document.TryGetProperty("redirect_uris", out JsonElement redirects) || redirects.ValueKind != JsonValueKind.Array
            || redirects.GetArrayLength() is < 1 or > 12)
        {
            return null;
        }

        bool allowsRefresh = dynamic;
        if (!dynamic)
        {
            if (!TryReadDeclaration(document, "grant_types", out string[]? grants)
                || grants is not null && !grants.Contains("authorization_code", StringComparer.Ordinal)
                || !TryReadDeclaration(document, "response_types", out string[]? responses)
                || responses is not null && !responses.Contains("code", StringComparer.Ordinal))
            {
                return null;
            }

            // RFC 7591 defaults an omitted grant_types declaration to authorization_code alone.
            allowsRefresh = grants?.Contains("refresh_token", StringComparer.Ordinal) == true;
        }

        var validated = new List<string>();
        foreach (JsonElement redirect in redirects.EnumerateArray())
        {
            string? text = redirect.ValueKind == JsonValueKind.String ? redirect.GetString() : null;
            if (text is null || !SafeRedirect(text)) return null;
            validated.Add(text);
        }

        if (!dynamic && !hasApplication && validated.All(redirect => TryGetHttpLoopbackPortRange(redirect, out _, out _)))
            application = "native";
        if (application != "native" && validated.Any(redirect => redirect.StartsWith("http:", StringComparison.OrdinalIgnoreCase)))
            return null;

        return new McpClientMetadata(id, name, [.. validated], application) { AllowsRefresh = allowsRefresh };
    }

    private static bool TryReadDeclaration(JsonElement document, string property, out string[]? values)
    {
        values = null;
        if (!document.TryGetProperty(property, out JsonElement declaration)) return true;
        if (declaration.ValueKind != JsonValueKind.Array) return false;

        var declared = new string[declaration.GetArrayLength()];
        int index = 0;
        foreach (JsonElement entry in declaration.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.String || entry.GetString() is not string value) return false;
            declared[index++] = value;
        }

        values = declared;
        return true;
    }

    internal bool MatchesRedirect(string redirect) => RegisteredRedirect(redirect) is not null;

    internal string? RegisteredRedirect(string redirect)
    {
        // Previously approved dynamic registrations may predate the current redirect rules.
        if (!SafeRedirect(redirect)) return null;
        if (Redirects.Contains(redirect, StringComparer.Ordinal)) return redirect;

        string? loopback = LoopbackWithoutPort(redirect);
        return loopback is null ? null : Redirects.FirstOrDefault(registered => LoopbackWithoutPort(registered) == loopback);
    }

    internal static bool IsLocalConsentRedirect(string redirect)
    {
        // Compare the original host. Uri treats the unreserved name "loopback" as "localhost".
        int authorityStart = redirect.IndexOf("://", StringComparison.Ordinal) + 3;
        ReadOnlySpan<char> authority = redirect.AsSpan(authorityStart, AuthorityEnd(redirect, authorityStart) - authorityStart);
        ReadOnlySpan<char> host = authority[..HostLength(authority)];
        if (IPAddress.TryParse(host, out IPAddress? address)) return IPAddress.IsLoopback(McpEndpoint.Unscoped(address));

        if (!host.IsEmpty && host[^1] == '.') host = host[..^1];
        return Ascii.EqualsIgnoreCase(host, "localhost") || host.EndsWith(".localhost", StringComparison.OrdinalIgnoreCase);
    }

    // The caller has already validated the redirect as an absolute HTTP or HTTPS URI.
    internal static string RedirectOrigin(string redirect) =>
        redirect[..AuthorityEnd(redirect, redirect.IndexOf("://", StringComparison.Ordinal) + 3)];

    // Preserve the original spelling of all parts except the port (RFC 8252 § 8.4).
    private static string? LoopbackWithoutPort(string redirect) =>
        TryGetHttpLoopbackPortRange(redirect, out int hostEnd, out int end) ? redirect.Remove(hostEnd, end - hostEnd) : null;

    private static bool TryGetHttpLoopbackPortRange(string redirect, out int hostEnd, out int authorityEnd)
    {
        const string Scheme = "http://";
        const string Ipv6 = "[::1]";
        hostEnd = authorityEnd = 0;
        if (!redirect.StartsWith(Scheme, StringComparison.OrdinalIgnoreCase)) return false;

        int authorityStart = Scheme.Length;
        authorityEnd = AuthorityEnd(redirect, authorityStart);
        ReadOnlySpan<char> authority = redirect.AsSpan(authorityStart, authorityEnd - authorityStart);
        int hostLength = HostLength(authority);
        hostEnd = authorityStart + hostLength;
        ReadOnlySpan<char> host = authority[..hostLength];
        // Inspect the original authority. Uri canonicalizes aliases and alternate IP spellings.
        // Accept only the RFC 8252 literals and localhost for client compatibility.
        if (host is not ("127.0.0.1" or Ipv6) && !Ascii.EqualsIgnoreCase(host, "localhost")) return false;

        ReadOnlySpan<char> port = authority[hostLength..];
        return port.IsEmpty || (port[0] == ':' && !port[1..].ContainsAnyExceptInRange('0', '9')
            && ushort.TryParse(port[1..], out ushort number) && number != 0);
    }

    private static int HostLength(ReadOnlySpan<char> authority)
    {
        if (!authority.IsEmpty && authority[0] == '[') return authority.IndexOf(']') + 1;
        int colon = authority.IndexOf(':');
        return colon < 0 ? authority.Length : colon;
    }

    private static int AuthorityEnd(string redirect, int start)
    {
        int end = redirect.IndexOfAny(['/', '?', '#'], start);
        return end < 0 ? redirect.Length : end;
    }

    private static bool SupportsPublicClient(JsonElement document, bool dynamic)
    {
        bool hasPreferred = document.TryGetProperty("token_endpoint_auth_method", out JsonElement preferred);
        string? preferredMethod = preferred.ValueKind == JsonValueKind.String ? preferred.GetString() : null;
        if (document.TryGetProperty("client_secret", out _) || document.TryGetProperty("client_secret_expires_at", out _)
            || hasPreferred && (preferredMethod is null || preferredMethod.StartsWith("client_secret", StringComparison.Ordinal)))
        {
            return false;
        }

        // Dynamic registration chooses a single method in the registration response.
        if (dynamic) return !hasPreferred || preferredMethod == "none";

        if (!document.TryGetProperty("token_endpoint_auth_methods_supported", out JsonElement methods)) return preferredMethod == "none";
        if (methods.ValueKind != JsonValueKind.Array) return false;

        bool supportsNone = false;
        bool includesPreferred = !hasPreferred;
        foreach (JsonElement method in methods.EnumerateArray())
        {
            if (method.ValueKind != JsonValueKind.String || method.GetString() is not string value
                || value.StartsWith("client_secret", StringComparison.Ordinal)) return false;
            supportsNone |= value == "none";
            includesPreferred |= value == preferredMethod;
        }

        return supportsNone && includesPreferred;
    }

    private static string? ReadString(JsonElement document, string name) =>
        document.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static bool SafeRedirect(string text)
    {
        // The browser response uses the registered spelling directly as an ASCII Location value.
        if (text.Length > 2048 || !Ascii.IsValid(text) || text.Any(c => char.IsControl(c) || char.IsWhiteSpace(c) || c == '\\')
            || !Uri.TryCreate(text, UriKind.Absolute, out Uri? uri)
            || uri.UserInfo.Length != 0 || uri.Fragment.Length != 0
            || !(text.StartsWith("https://", StringComparison.OrdinalIgnoreCase) && uri.Host.Length > 0
                || TryGetHttpLoopbackPortRange(text, out _, out _)))
        {
            return false;
        }

        int authorityStart = uri.Scheme.Length + 3; // Skip the scheme and "://".
        if (text.AsSpan(authorityStart, AuthorityEnd(text, authorityStart) - authorityStart).Contains('@')) return false;

        int queryStart = text.IndexOf('?');
        return queryStart < 0 || !ReservedResponseParameters.Any(QueryHelpers.ParseQuery(text[queryStart..]).ContainsKey);
    }

    private static ValueTask<Stream> ConnectAsync(SocketsHttpConnectionContext context, CancellationToken cancellationToken) =>
        ConnectAsync(context.DnsEndPoint, Dns.GetHostAddressesAsync, ConnectAddressAsync, cancellationToken);

    internal static async ValueTask<Stream> ConnectAsync(DnsEndPoint endpoint,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve,
        Func<IPEndPoint, CancellationToken, ValueTask<Stream>> connect,
        CancellationToken cancellationToken)
    {
        IPAddress[] addresses = await resolve(endpoint.Host, cancellationToken).ConfigureAwait(false);
        if (addresses.Length == 0 || addresses.Any(address => !IsPublic(address)))
        {
            throw new HttpRequestException("A client metadata host must resolve only to publicly reachable addresses.");
        }

        // Pass only reviewed IP addresses to the TCP connector so a later DNS answer cannot change the destination.
        foreach (IPAddress address in addresses)
        {
            try
            {
                return await connect(new IPEndPoint(address, endpoint.Port), cancellationToken).ConfigureAwait(false);
            }
            catch (SocketException)
            {
                // Try the next validated address.
            }
        }

        throw new HttpRequestException("No client metadata address could be reached.");
    }

    private static async ValueTask<Stream> ConnectAddressAsync(IPEndPoint endpoint, CancellationToken cancellationToken)
    {
        var socket = new Socket(endpoint.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            await socket.ConnectAsync(endpoint, cancellationToken).ConfigureAwait(false);
            return new NetworkStream(socket, ownsSocket: true);
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    internal static bool IsPublic(IPAddress address)
    {
        byte[] b = McpEndpoint.Unscoped(address).GetAddressBytes();
        if (b.Length == 4)
        {
            return b[0] is > 0 and < 224 and not (10 or 127)
                && !(b[0] == 100 && b[1] is >= 64 and <= 127)
                && !(b[0] == 169 && b[1] == 254)
                && !(b[0] == 172 && b[1] is >= 16 and <= 31)
                && !(b[0] == 192 && (b[1] is 0 or 168 || b[1] == 88 && b[2] == 99))
                && !(b[0] == 198 && (b[1] is 18 or 19 || b[1] == 51 && b[2] == 100))
                && !(b[0] == 203 && b[1] == 0 && b[2] == 113);
        }

        return (b[0] & 0xe0) == 0x20
            && !(b[0] == 0x20 && b[1] == 0x02) // 6to4
            && !(b[0] == 0x20 && b[1] == 0x01 && b[2] < 2) // Special-purpose prefixes, including Teredo
            && !(b[0] == 0x20 && b[1] == 0x01 && b[2] == 0x0d && b[3] == 0xb8)
            && !(b[0] == 0x3f && b[1] == 0xff && b[2] < 0x10);
    }
}
