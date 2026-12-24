// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Vericairn.Runtime;
using Vericairn.Runtime.Providers;

namespace Vericairn.Providers.GitHub;

public sealed partial class GitHubReleaseProvider
{
    internal const string AuthoritiesSetting = IReleaseDispatchRecordFacts.Authorities;
    internal const string ApiHost = "api.github.com";
    internal const string AssetHost = "release-assets.githubusercontent.com";
    internal const string LogHost = "results-receiver.actions.githubusercontent.com";
    private const string JsonMediaType = "application/vnd.github+json";
    private const string AssetMediaType = "application/octet-stream";
    private const int MaximumJsonBytes = 4 * 1024 * 1024;
    private const int MaximumHops = 8;
    private const int MaximumPages = 100;

    private static readonly Uri Api = new($"https://{ApiHost}/");
    // This declaration is an exact finite set. Only this literal expands, and the expansion is pinned by the profile.
    private const string JobLogAuthorities = "productionresultssa{0-19|30-49|100-199}.blob.core.windows.net";
    internal const string DefaultAuthorities = ApiHost + "," + LogHost + "," + AssetHost + "," + JobLogAuthorities;
    private static readonly string[] JobLogHosts = Enumerable.Range(0, 20).Concat(Enumerable.Range(30, 20))
        .Concat(Enumerable.Range(100, 100)).Select(index =>
            "productionresultssa" + index.ToString(CultureInfo.InvariantCulture) + ".blob.core.windows.net").ToArray();
    private static readonly HashSet<string> FirstPartyAuthorities = new(
        new[] { ApiHost, AssetHost, LogHost }.Concat(JobLogHosts), StringComparer.Ordinal);

    private static readonly Regex LinkHeader = new(
        """(?:^|,)\s*<([^<>]+)>\s*;\s*rel="([^"]+)"\s*(?=,|$)""",
        RegexOptions.CultureInvariant);

    private static readonly HttpClient DefaultClient = new(CreateHandler());
    private static readonly HttpClient DispatchClient = new(CreateHandler(allowPoolReuse: false));

    internal static SocketsHttpHandler CreateHandler(bool allowPoolReuse = true) => new()
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        UseProxy = false,
        ActivityHeadersPropagator = null,
        // A dispatch must not benefit from the transport's recovery of a request on a stale pooled connection.
        PooledConnectionLifetime = allowPoolReuse ? Timeout.InfiniteTimeSpan : TimeSpan.Zero,
    };

    private readonly Func<ProcessStartInfo, ProcessResult> login;
    private readonly HttpClient client;
    private readonly HttpClient dispatchClient;
    private readonly bool requireDiagnosticsOff;

    private string ReadLogin()
    {
        var info = new ProcessStartInfo("gh")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
        };
        foreach (string argument in new[] { "auth", "token", "--hostname", Host }) info.ArgumentList.Add(argument);
        // Keep the existing local login and platform/keyring discovery without inheriting an injected token.
        var source = info.Environment;
        string[] names = ["PATH", "HOME", "USER", "USERPROFILE", "HOMEDRIVE", "HOMEPATH", "APPDATA", "LOCALAPPDATA",
            "SystemRoot", "WINDIR", "XDG_CONFIG_HOME", "XDG_DATA_HOME", "XDG_RUNTIME_DIR", "GH_CONFIG_DIR",
            "DBUS_SESSION_BUS_ADDRESS", "TMPDIR", "TEMP", "TMP"];
        var allowed = names.Where(source.ContainsKey).Select(name => KeyValuePair.Create(name, source[name])).ToArray();
        source.Clear();
        foreach ((string name, string? value) in allowed) source[name] = value;
        source["GH_HOST"] = Host;
        source["GH_PROMPT_DISABLED"] = "1";
        source["NO_COLOR"] = "1";
        ProcessResult result = login(info);
        if (result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 })
        {
            string value = result.StandardOutput.Trim();
            if (value.Length > 0 && value.All(character => char.IsAsciiLetterOrDigit(character) || character is '_' or '-'))
                return value;
        }

        string description = result.Outcome == ProcessOutcome.NotStarted ? "could not be started" : result.Outcome == ProcessOutcome.Exited
            ? "could not supply the existing login" : result.Description;
        throw new ProviderRefusedException($"The GitHub CLI {description}; install it on the PATH and run 'gh auth login' yourself.");
    }

    private static ProviderRefusedException Denied(string message) => new(message) { DestinationDenied = true };

    private enum RequestRoute
    {
        Api,
        JobLog,
        ReleaseAsset,
    }

    private static HashSet<string>? ParseAuthorities(string? declared)
    {
        if (declared is null) return null;
        var authorities = new HashSet<string>(declared.Split(','), StringComparer.Ordinal);
        if (authorities.Remove(JobLogAuthorities)) authorities.UnionWith(JobLogHosts);
        return authorities.Contains(ApiHost) && authorities.IsSubsetOf(FirstPartyAuthorities) ? authorities : null;
    }

    private sealed class Requests
    {
        private readonly GitHubReleaseProvider provider;
        private readonly HashSet<string> authorities;
        private readonly List<ProviderRedirect> redirects = [];
        public IReadOnlyList<ProviderRedirect> Redirects => redirects.ToArray();

        public Requests(GitHubReleaseProvider provider, IReadOnlyDictionary<string, string>? settings = null)
        {
            this.provider = provider;
            // The runtime supplies the provider's built-in list only after establishing a legacy receipt.
            authorities = ParseAuthorities(settings?.GetValueOrDefault(AuthoritiesSetting) ?? ApiHost)
                ?? throw Denied($"The signed GitHub release authority must contain {ApiHost} and only exact hosts in the first-party profile.");
        }

        public JsonElement? GetJson(string path) => GetJson(path, out _);

        public JsonElement? GetJson(string path, out int status)
        {
            Hop response = Get(new Uri(Api, path), JsonMediaType, MaximumJsonBytes);
            status = response.Status;
            return response.Bytes is { } value ? ParseEvidence(value, response.Uri) : null;
        }

        public byte[]? GetJobLog(string path)
            => Get(new Uri(Api, path), JsonMediaType, MaximumJsonBytes, RequestRoute.JobLog).Bytes;

        public byte[]? GetAsset(string path, int limit, out bool redirected)
        {
            int before = redirects.Count;
            byte[]? bytes = Get(new Uri(Api, path), AssetMediaType, limit, RequestRoute.ReleaseAsset).Bytes;
            redirected = redirects.Count != before;
            return bytes;
        }

        public List<JsonElement>? Pages(string path)
        {
            var pages = new List<JsonElement>();
            var seen = new HashSet<Uri>();
            Uri? next = new Uri(Api, path);
            while (next is not null)
            {
                RequireAuthority(next);
                if (pages.Count == MaximumPages || !seen.Add(next))
                    throw Denied($"GitHub release pagination for {next.IdnHost} looped or exceeded its page limit.");
                Hop result = Get(next, JsonMediaType, MaximumJsonBytes);
                if (result.Bytes is not { } value) return null;
                pages.Add(ParseEvidence(value, result.Uri));
                next = NextPage(result);
            }
            return pages;
        }

        public byte[]? Dispatch(string repository, string workflow, string commit, string json, Action handedOff)
        {
            Uri uri = new Uri(Api, $"repos/{repository}/actions/workflows/{workflow}/dispatches");
            RequireAuthority(uri);
            Hop hop = Send(uri, HttpMethod.Post, JsonMediaType, MaximumJsonBytes, json, handedOff);
            if (IsRedirect(hop.Status))
            {
                try
                {
                    Uri destination = RedirectTarget(hop);
                    RequireAuthority(destination);
                    throw Denied($"GitHub redirected the dispatch to {destination.IdnHost} after handoff.");
                }
                catch (ProviderRefusedException failure)
                {
                    throw new ProviderUncertainException($"{failure.Message} The workflow request may have been sent; observe and reconcile before any retry.");
                }
            }
            if (hop.Status is 401 or 403 or 404 or 422)
            {
                string runs = $"list of dispatched runs at commit {commit[..12]}";
                (bool read, string? run) = ReadDispatchedRuns(repository, workflow, commit);
                if (read && run is null)
                    throw new ProviderRefusedException($"GitHub refused the dispatch with HTTP {hop.Status}, and its {runs} shows no run of {workflow}.")
                    {
                        VerifiedNonDispatch = true,
                    };
                throw new ProviderUncertainException($"GitHub refused the dispatch with HTTP {hop.Status}, but its {runs} "
                    + (run is null ? "could not be read in full" : $"shows {run} of {workflow}, which can be this release")
                    + "; observe and reconcile before any retry.");
            }
            if (hop.Bytes is not { } result)
                throw new ProviderUncertainException($"The GitHub dispatch at {uri.IdnHost} returned HTTP {hop.Status} after handoff; observe and reconcile before any retry.");
            return result;
        }

        // A run of the release's own workflow at its commit can be this dispatch, whatever ref it names. GitHub answers this list also when
        // the workflow file itself is missing. It counts as read only when every row is here and each one tells its commit and workflow.
        private (bool Read, string? Run) ReadDispatchedRuns(string repository, string workflow, string commit)
        {
            try
            {
                if (GetJson($"repos/{repository}/actions/runs?event=workflow_dispatch&head_sha={commit}&per_page=100", out int status)
                        is not { ValueKind: JsonValueKind.Object } page || status != 200
                    || !page.TryGetProperty("workflow_runs", out JsonElement listed) || listed.ValueKind != JsonValueKind.Array)
                    return (false, null);

                bool read = Number(page, "total_count") == listed.GetArrayLength();
                foreach (JsonElement run in listed.EnumerateArray())
                {
                    // The setting names the workflow by its file or by GitHub's number for it.
                    string? file = Text(run, "path")?.Split('@')[0].Split('/')[^1];
                    string? number = Number(run, "workflow_id")?.ToString(CultureInfo.InvariantCulture);
                    if (string.Equals(file, workflow, StringComparison.OrdinalIgnoreCase) || number == workflow)
                        return (read, Number(run, "id") is { } id ? "run " + id.ToString(CultureInfo.InvariantCulture) : "a run");
                    read &= !string.IsNullOrWhiteSpace(file) && (number is not null || !workflow.All(char.IsAsciiDigit))
                        && (Text(run, "head_sha") ?? commit) == commit;
                }
                return (read, null);
            }
            catch (ProviderRefusedException)
            {
                return (false, null);
            }
        }

        private Hop Get(Uri next, string accept, int limit, RequestRoute route = RequestRoute.Api)
        {
            var seen = new HashSet<Uri>();
            for (int count = 0; ; count++)
            {
                RequireAuthority(next, route);
                seen.Add(next);
                Hop response = Send(next, HttpMethod.Get, accept, limit);
                if (!IsRedirect(response.Status)) return response;

                Uri target = RedirectTarget(response);
                RequireAuthority(target, route);
                if (count == MaximumHops || seen.Contains(target))
                    throw Denied($"GitHub release redirect to {target.IdnHost} looped or exceeded its hop limit.");
                redirects.Add(new(next.GetLeftPart(UriPartial.Authority), target.GetLeftPart(UriPartial.Authority), response.Status));
                next = target;
            }
        }

        private static JsonElement ParseEvidence(byte[] bytes, Uri source)
        {
            try
            {
                return Parse(bytes);
            }
            catch (JsonException)
            {
                throw new ProviderRefusedException($"GitHub returned unreadable release evidence from {source.IdnHost}.");
            }
        }

        private void RequireAuthority(Uri uri, RequestRoute route = RequestRoute.Api)
        {
            if (!uri.IsAbsoluteUri || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort || uri.UserInfo.Length != 0 ||
                !authorities.Contains(uri.IdnHost) || !RouteAllows(uri.IdnHost, route))
                throw Denied($"GitHub release request to {(uri.IsAbsoluteUri ? uri.IdnHost : ApiHost)} was refused. This route requires HTTPS on its signed host and default port with no user information.");
        }

        private static bool RouteAllows(string host, RequestRoute route) => host == ApiHost || (route switch
        {
            RequestRoute.JobLog => host == LogHost || JobLogHosts.Contains(host, StringComparer.Ordinal),
            RequestRoute.ReleaseAsset => host == AssetHost,
            _ => false,
        });

        private static bool IsRedirect(int status) => status is 301 or 302 or 303 or 307 or 308;

        private static Uri RedirectTarget(Hop response) =>
            response.Location is not null && Uri.TryCreate(response.Uri, response.Location, out Uri? next)
                ? next
                : throw Denied($"GitHub returned a redirect with no usable destination from {response.Uri.IdnHost}.");

        private static Uri? NextPage(Hop response)
        {
            Uri? next = null;
            foreach (string header in response.Links)
            {
                int consumed = 0;
                foreach (Match match in LinkHeader.Matches(header))
                {
                    if (match.Index != consumed)
                        throw Denied($"GitHub returned an unreadable pagination link from {response.Uri.IdnHost}.");
                    consumed += match.Length;
                    if (match.Groups[2].Value != "next") continue;
                    if (next is not null || !Uri.TryCreate(response.Uri, match.Groups[1].Value, out next))
                        throw Denied($"GitHub returned an ambiguous pagination destination from {response.Uri.IdnHost}.");
                }
                if (consumed != header.Length)
                    throw Denied($"GitHub returned an unreadable pagination link from {response.Uri.IdnHost}.");
            }
            return next;
        }

        private Hop Send(Uri uri, HttpMethod method, string accept, int limit, string? json = null, Action? handedOff = null)
        {
            if (provider.requireDiagnosticsOff && !DiagnosticStartup.IsDisabledHere)
                throw new ProviderRefusedException(
                    $"GitHub release requests to {uri.IdnHost} require this process to start with .NET diagnostic attachment and startup file tracing off. Set DOTNET_EnableDiagnostics=0 and DOTNET_EnableEventPipe=0 before starting the process.");

            using var request = new HttpRequestMessage(method, uri);
            request.Headers.UserAgent.ParseAdd("Vericairn");
            request.Headers.Accept.ParseAdd(accept);
            if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");

            try
            {
                if (uri.IdnHost == ApiHost)
                {
                    request.Headers.Add("X-GitHub-Api-Version", "2026-03-10");
                    request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", provider.ReadLogin());
                }

                using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(2));
                handedOff?.Invoke();
                return Exchange(request, limit, handedOff is not null, deadline.Token);
            }
            finally
            {
                request.Headers.Authorization = null;
            }
        }

        private Hop Exchange(HttpRequestMessage request, int limit, bool dispatch, CancellationToken deadline)
        {
            Uri uri = request.RequestUri!;
            try
            {
                HttpClient sender = dispatch ? provider.dispatchClient : provider.client;
                using HttpResponseMessage response = sender.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline)
                    .GetAwaiter().GetResult();
                int status = (int)response.StatusCode;
                string[] links = response.Headers.TryGetValues("Link", out IEnumerable<string>? values) ? values.ToArray() : [];
                Uri? location = IsRedirect(status) ? response.Headers.Location : null;
                byte[]? contents = response.IsSuccessStatusCode ? Read(response.Content, limit, deadline).GetAwaiter().GetResult() : null;
                return new(uri, status, location, links, contents);
            }
            catch (Exception failure) when (failure is HttpRequestException or IOException or OperationCanceledException or FormatException)
            {
                // Transport errors can contain signed addresses or reflected headers.
                if (dispatch)
                    throw new ProviderUncertainException($"The GitHub dispatch at {uri.IdnHost} failed after handoff; observe and reconcile before any retry.");
                throw new ProviderRefusedException($"The GitHub release request to {uri.IdnHost} failed or exceeded its read limit.");
            }
        }

        private static async Task<byte[]> Read(HttpContent content, int limit, CancellationToken cancellationToken)
        {
            if (content.Headers.ContentLength > limit) throw new IOException();
            await using Stream stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var bytes = new MemoryStream();
            byte[] buffer = new byte[8192];
            int count;
            while ((count = await stream.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) != 0)
            {
                if (bytes.Length + count > limit) throw new IOException();
                bytes.Write(buffer, 0, count);
            }
            return bytes.ToArray();
        }
    }

    private sealed record Hop(Uri Uri, int Status, Uri? Location, IReadOnlyList<string> Links, byte[]? Bytes);
}
