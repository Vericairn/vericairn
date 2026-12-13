// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Providers;

/// <summary>A destination that receives a complete machine-readable snapshot on refresh.</summary>
internal abstract class ProgressSnapshotTarget : IProgressTargetAdapter
{
    public abstract string Adapter { get; }
    public abstract ProviderDescriptor Descriptor { get; }
    internal abstract bool SupportsPrivate { get; }
    internal abstract string? DestinationProblem(IReadOnlyDictionary<string, string> settings);

    public abstract ProgressTargetDestination Locate(ProgressTargetSpec target);
    public abstract ProgressTargetPlace Create(ProgressTargetSpec target, string body);
    public abstract ProgressTargetPlace Replace(ProgressTargetSpec target, ProgressTargetPlace place, string body);

    public string Comment(ProgressTargetSpec target, ProgressTargetPlace place, string body) =>
        throw new ProviderRefusedException("A progress snapshot destination only takes refreshes.");

    protected static ProviderDescriptor Describe(string adapter, ProviderSetting destination, bool supportsPrivate) => new(adapter,
        IProgressTargetAdapter.Contract, "implemented", ["locate", "create", "replace"], ["Refreshes only."],
        [destination,
            new("sections", "Comma-separated progress sections to export.", Required: true),
            new("format", "json or csv. CSV takes one section.", Required: false, Default: "json"),
            new("release", "Exact release version.", Required: false),
            .. supportsPrivate ? new ProviderSetting[]
            {
                new("from", "Inclusive UTC start of the metrics window (private JSON).", Required: false),
                new("to", "Exclusive UTC end of the metrics window (private JSON).", Required: false),
            } : []],
        Destination: destination.Name);
}

internal sealed class ProgressFileTarget : ProgressSnapshotTarget
{
    private static readonly Encoding Utf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);

    public override string Adapter => "file";
    internal override bool SupportsPrivate => true;
    public override ProviderDescriptor Descriptor { get; } = Describe("file", new("path", "Absolute path of the output file.", Required: true), supportsPrivate: true);

    internal override string? DestinationProblem(IReadOnlyDictionary<string, string> settings)
    {
        try
        {
            string path = settings["path"];
            if (Path.IsPathFullyQualified(path) && Path.GetFileName(Path.GetFullPath(path)).Length > 0
                && (!OperatingSystem.IsWindows() || !path.StartsWith(@"\\", StringComparison.Ordinal))) return null;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
        }
        return "The file progress target needs an absolute local file path.";
    }

    public override ProgressTargetDestination Locate(ProgressTargetSpec target)
    {
        string path = Path.GetFullPath(target.Settings["path"]);
        try
        {
            if (!Directory.Exists(Path.GetDirectoryName(path)))
                throw new ProviderRefusedException("The progress file's parent directory must already exist.");
            if (OwnerOnlyState.IsRegularFile(path) == false)
                throw new ProviderRefusedException("The progress destination must be a regular file, without a symbolic link at its name.");
            if (!File.Exists(path)) return new ProgressTargetDestination(Private: true, Place: null);
            if (!WorkerConfigurationStore.HasOwnerOnlyPermissions(path, isDirectory: false))
                return new ProgressTargetDestination(Private: true, Place(path, body: null));
            string? current;
            try { current = Utf8.GetString(File.ReadAllBytes(path)); }
            catch (DecoderFallbackException) { current = null; }
            return new ProgressTargetDestination(Private: true, Place(path, current));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new ProviderRefusedException("The progress file could not be read.", exception);
        }
    }

    public override ProgressTargetPlace Create(ProgressTargetSpec target, string body) => Write(target, body, overwrite: false);
    public override ProgressTargetPlace Replace(ProgressTargetSpec target, ProgressTargetPlace place, string body) => Write(target, body, overwrite: true);

    private static ProgressTargetPlace Write(ProgressTargetSpec target, string body, bool overwrite)
    {
        string path = Path.GetFullPath(target.Settings["path"]);
        string temporary = Path.Combine(Path.GetDirectoryName(path)!, $".vericairn-progress-{Guid.NewGuid():N}.tmp");
        try
        {
            // The replacement gets its permissions before any bytes are written; an existing file can have wider permissions.
            using (FileStream stream = WorkerConfigurationStore.CreateOwnerFile(temporary))
            {
                stream.Write(Utf8.GetBytes(body));
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite);
            return Place(path, body);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ProviderRefusedException)
        {
            throw new ProviderRefusedException("The progress file could not be placed as an owner-only file.", exception);
        }
        finally
        {
            try { File.Delete(temporary); }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
    }

    private static ProgressTargetPlace Place(string path, string? body) => new(path, new Uri(path).AbsoluteUri, body);
}

internal sealed class ProgressWebhookTarget(HttpClient? client = null) : ProgressSnapshotTarget
{
    private static readonly HttpClient DefaultClient = new(new HttpClientHandler
    {
        AllowAutoRedirect = false, UseCookies = false, UseProxy = false, UseDefaultCredentials = false,
    }) { Timeout = TimeSpan.FromSeconds(15) };

    public override string Adapter => "webhook";
    internal override bool SupportsPrivate => false;
    public override ProviderDescriptor Descriptor { get; } = Describe("webhook", new("url", "Credential-free HTTPS endpoint.", Required: true), supportsPrivate: false);

    internal override string? DestinationProblem(IReadOnlyDictionary<string, string> settings) => Destination(settings) is null
        ? "The webhook progress target needs an absolute HTTPS URL without credentials, a query, or a fragment."
        : null;

    public override ProgressTargetDestination Locate(ProgressTargetSpec target) => new(Private: false, Place(Endpoint(target)));
    public override ProgressTargetPlace Create(ProgressTargetSpec target, string body) => Post(target, body);
    public override ProgressTargetPlace Replace(ProgressTargetSpec target, ProgressTargetPlace place, string body) => Post(target, body);

    private ProgressTargetPlace Post(ProgressTargetSpec target, string body)
    {
        Uri endpoint = Endpoint(target);
        string mediaType = target.Settings.GetValueOrDefault("format") == "csv" ? "text/csv" : "application/json";
        using var request = new HttpRequestMessage(HttpMethod.Post, endpoint) { Content = new StringContent(body, Encoding.UTF8, mediaType) };
        try
        {
            using HttpResponseMessage response = (client ?? DefaultClient).SendAsync(request, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
                throw new ProviderUncertainException($"The progress webhook returned HTTP {(int)response.StatusCode} without confirming the snapshot.");
        }
        catch (HttpRequestException exception) when (exception is
            { HttpRequestError: HttpRequestError.ConnectionError, InnerException: SocketException { SocketErrorCode: SocketError.ConnectionRefused } })
        {
            throw new ProviderRefusedException("The progress webhook connection was refused. No snapshot was sent.", exception);
        }
        catch (HttpRequestException exception) when (exception.HttpRequestError == HttpRequestError.SecureConnectionError)
        {
            throw new ProviderRefusedException("The progress webhook TLS handshake failed. No snapshot was sent.", exception);
        }
        catch (Exception exception) when (exception is HttpRequestException or OperationCanceledException)
        {
            throw new ProviderUncertainException("The progress webhook did not confirm the snapshot.", exception);
        }
        return Place(endpoint);
    }

    private static Uri Endpoint(ProgressTargetSpec target) => Destination(target.Settings)
        ?? throw new ProviderRefusedException("The progress webhook URL is invalid.");

    internal static string SnapshotHash(ProgressTargetSpec target, string body) =>
        ContentHash.Sha256(Encoding.UTF8.GetBytes(Endpoint(target).AbsoluteUri + "\n" + body));

    internal static string? DisplayUrl(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) && uri.Scheme == Uri.UriSchemeHttps && uri.Host.Length > 0
            ? DisplayUrl(uri) : null;

    private static string DisplayUrl(Uri endpoint) => endpoint.Scheme + "://" + endpoint.Host;

    private static Uri? Destination(IReadOnlyDictionary<string, string> settings) =>
        settings.TryGetValue("url", out string? url) && Uri.TryCreate(url, UriKind.Absolute, out Uri? uri)
        && uri.Scheme == Uri.UriSchemeHttps && uri.Host.Length > 0 && uri.UserInfo.Length == 0 && uri.Query.Length == 0 && uri.Fragment.Length == 0
        && !SecretShapes.Secret().IsMatch(Uri.UnescapeDataString(uri.AbsoluteUri)) ? uri : null;

    private static ProgressTargetPlace Place(Uri endpoint)
    {
        string address = DisplayUrl(endpoint);
        return new(address, address);
    }
}
