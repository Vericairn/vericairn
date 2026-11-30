// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using Vericairn.Protocol;

namespace Vericairn.Sdk;

internal enum EventStreamConnectionState
{
    Connecting,
    Connected,
    Lost,
    Retrying,
    Resumed,
}

public sealed partial class VericairnClient
{
    /// <inheritdoc />
    public EventsResponse Events(string? after = null, EventFilter? filter = null, string? principal = null, int? wait = null) =>
        Get<EventsResponse>(EventsPath(after, filter, principal, wait))!;

    /// <inheritdoc />
    public Task<EventsResponse> EventsAsync(string? after = null, EventFilter? filter = null, string? principal = null, int? wait = null, CancellationToken cancellationToken = default) =>
        RunOperationAsync(nameof(Events), async token => (await GetAsync<EventsResponse>(EventsPath(after, filter, principal, wait), cancellationToken: token).ConfigureAwait(false))!,
            false, OperationTimeout?.Invoke(nameof(Events)), cancellationToken);

    /// <inheritdoc />
    public EventSelectResponse EventsSelect(EventSelectRequest request) => Post<EventSelectRequest, EventSelectResponse>("/v1/events/select", request)!;

    /// <inheritdoc />
    public Task<EventSelectResponse> EventsSelectAsync(EventSelectRequest request, CancellationToken cancellationToken = default) =>
        RunOperationAsync(nameof(EventsSelect), async token => (await PostAsync<EventSelectRequest, EventSelectResponse>("/v1/events/select", request, cancellationToken: token).ConfigureAwait(false))!,
            false, OperationTimeout?.Invoke(nameof(EventsSelect)), cancellationToken);

    /// <inheritdoc />
    public EventEnvelope? EventGet(string key, string? principal = null) => Get<EventEnvelope>(EventPath(key, principal), allowNotFound: true);

    /// <inheritdoc />
    public Task<EventEnvelope?> EventGetAsync(string key, string? principal = null, CancellationToken cancellationToken = default) =>
        RunOperationAsync(nameof(EventGet), token => GetAsync<EventEnvelope>(EventPath(key, principal), allowNotFound: true, cancellationToken: token),
            false, OperationTimeout?.Invoke(nameof(EventGet)), cancellationToken);

    /// <summary>Checks whether the exact notification occurrence is still current for this paired account.</summary>
    public Task<EventEnvelope?> CurrentRemoteNoticeAsync(string key, string occurrence, string principal,
        CancellationToken cancellationToken = default) =>
        RunOperationAsync(nameof(EventGet), token => GetAsync<EventEnvelope>(
            EventPath(key, principal) + "&occurrence=" + Uri.EscapeDataString(occurrence), allowNotFound: true, cancellationToken: token),
            false, OperationTimeout?.Invoke(nameof(EventGet)), cancellationToken);

    /// <summary>
    /// Follows one server-sent event stream from a cursor (the journal's head when null) until the runtime ends it or the caller
    /// cancels: each event, each reset (re-read state, then continue from its cursor), and each cursor-only message, the opening one
    /// included, whose cursor is where to resume. A device-signed stream ends after 60 minutes; <see cref="WatchEventsAsync"/> reconnects.
    /// An event is a hint and never authority: read its subject through the API before acting.
    /// </summary>
    public IAsyncEnumerable<EventStreamItem> StreamEventsAsync(string? after = null, EventFilter? filter = null, string? principal = null,
        CancellationToken cancellationToken = default) => StreamEventsCoreAsync(after, filter, principal, remote: false, opened: null, cancellationToken);

    private async IAsyncEnumerable<EventStreamItem> StreamEventsCoreAsync(string? after, EventFilter? filter, string? principal, bool remote,
        Action? opened, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // The cursor goes in the query, which the request signature covers; Last-Event-ID is for event sources that cannot sign.
        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(EventsPath(after, filter, principal, null, remote), UriKind.Relative));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(EventVocabulary.StreamMediaType));
        using HttpResponseMessage response = await asyncHttp.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
        await EnsureSuccessAsync(response, cancellationToken).ConfigureAwait(false);
        if (remote && (!response.Headers.TryGetValues("Vericairn-Event-Delivery", out IEnumerable<string>? delivery) || !delivery.SequenceEqual(["remote"])))
            throw new NotSupportedException("The runtime did not serve Remote notification delivery.");

        string? notificationPath = null;
        if (remote && response.Headers.TryGetValues(EventVocabulary.RemotePathHeader, out IEnumerable<string>? paths) &&
            paths.Take(2).ToArray() is [string path] && (path is "local-network" or "relay"))
            notificationPath = path;

        Stream body = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (body.ConfigureAwait(false))
        {
            using var reader = new StreamReader(body, Encoding.UTF8);
            opened?.Invoke();
            string? id = null;
            string? name = null;
            var data = new StringBuilder();
            while (await reader.ReadLineAsync(cancellationToken).ConfigureAwait(false) is string line)
            {
                if (line.Length > 0)
                {
                    if (line[0] == ':')
                    {
                        continue;
                    }

                    int colon = line.IndexOf(':', StringComparison.Ordinal);
                    string field = colon < 0 ? line : line[..colon];
                    string value = colon < 0 ? string.Empty : line[(colon + 1)..].TrimStart(' ');
                    switch (field)
                    {
                        case "id":
                            id = value;
                            break;
                        case "event":
                            name = value;
                            break;
                        case "data":
                            data.Append(value).Append('\n');
                            break;
                    }

                    continue;
                }

                EventStreamItem? item = Dispatch(id, name, data, remote);
                name = null;
                data.Clear();
                if (item is not null)
                {
                    yield return notificationPath is null ? item : item with { NotificationPath = notificationPath };
                }
            }
        }
    }

    /// <summary>
    /// Follows the event stream across reconnections, resuming from the newest cursor seen: when the runtime ends a stream (after 60
    /// minutes for a device, or when it stops) and when the connection drops, waiting a little longer after each failure. A refusal (a
    /// device no longer admitted, a principal it may not read for, a malformed filter) ends the watch with its exception. Delivery is at
    /// least once: after a reconnection an event can come again.
    /// </summary>
    public IAsyncEnumerable<EventStreamItem> WatchEventsAsync(string? after = null, EventFilter? filter = null, string? principal = null,
        CancellationToken cancellationToken = default) => WatchEventsCoreAsync(after, filter, principal, remote: false, observe: null, cancellationToken);

    /// <summary>
    /// Follows runtime-selected Remote notifications on a paired client. The runtime applies the device principal's
    /// delivery policy and sends only content-free event envelopes. A reset requires a fresh attention read.
    /// </summary>
    public IAsyncEnumerable<EventStreamItem> WatchRemoteNotificationsAsync(string? after, string principal, IReadOnlyList<string> categories,
        CancellationToken cancellationToken = default) =>
        WatchRemoteNotificationsAsync(after, principal, categories, observe: null, cancellationToken);

    internal IAsyncEnumerable<EventStreamItem> WatchRemoteNotificationsAsync(string? after, string principal, IReadOnlyList<string> categories,
        Action<EventStreamConnectionState, int, string>? observe, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(principal);
        ArgumentNullException.ThrowIfNull(categories);
        if (categories.Count == 0) throw new ArgumentException("Select at least one category.", nameof(categories));
        return WatchEventsCoreAsync(after, new EventFilter(To: [principal], Categories: categories), principal, remote: true, observe, cancellationToken);
    }

    private async IAsyncEnumerable<EventStreamItem> WatchEventsCoreAsync(string? after, EventFilter? filter, string? principal, bool remote,
        Action<EventStreamConnectionState, int, string>? observe, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        string? cursor = after;
        int failures = 0;
        int attempt = 0;
        string reason = "initial";
        while (!cancellationToken.IsCancellationRequested)
        {
            attempt++;
            Report(attempt == 1 ? EventStreamConnectionState.Connecting : EventStreamConnectionState.Retrying);
            IAsyncEnumerator<EventStreamItem> stream = StreamEventsCoreAsync(cursor, filter, principal, remote,
                observe is null ? null : () => Report(attempt == 1 ? EventStreamConnectionState.Connected : EventStreamConnectionState.Resumed), cancellationToken)
                .GetAsyncEnumerator(cancellationToken);
            try
            {
                while (true)
                {
                    bool more;
                    try
                    {
                        more = await stream.MoveNextAsync().ConfigureAwait(false);
                    }
                    catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
                    {
                        reason = ConnectionLossReason(exception);
                        Report(EventStreamConnectionState.Lost);
                        if (!Transient(exception)) throw;
                        failures++;
                        break;
                    }

                    if (!more)
                    {
                        reason = "end-of-stream";
                        Report(EventStreamConnectionState.Lost);
                        failures = 0;
                        break;
                    }

                    failures = 0;
                    cursor = stream.Current.Cursor;
                    yield return stream.Current;
                }
            }
            finally
            {
                await stream.DisposeAsync().ConfigureAwait(false);
            }

            await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, failures == 0 ? 0.2 : Math.Pow(2, Math.Min(failures, 5)))), cancellationToken).ConfigureAwait(false);
        }

        void Report(EventStreamConnectionState state)
        {
            // The caller handles deliberate cancellation as a stopped watch.
            if (!cancellationToken.IsCancellationRequested) observe?.Invoke(state, attempt, reason);
        }
    }

    private static string ConnectionLossReason(Exception exception) => exception switch
    {
        TimeoutException or OperationCanceledException { InnerException: TimeoutException }
            or HttpRequestException { InnerException: TimeoutException } => "timeout",
        ClientRefusedException or HttpRequestException { StatusCode: HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized
            or HttpStatusCode.Forbidden or HttpStatusCode.NotFound } => "refused",
        HttpRequestException { StatusCode: not null } => "runtime-response",
        ClientUnavailableException => "unavailable",
        HttpRequestException or IOException => "transport",
        NotSupportedException => "unsupported",
        JsonException => "invalid-frame",
        _ => "unexpected",
    };

    private static bool Transient(Exception exception) => exception switch
    {
        HttpRequestException { StatusCode: HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden or HttpStatusCode.NotFound } => false,
        HttpRequestException or IOException or ClientUnavailableException or ClientTimeoutException => true,
        _ => false,
    };

    private static EventStreamItem? Dispatch(string? id, string? name, StringBuilder data, bool remote)
    {
        if (remote && name == "remote-delivery")
        {
            return id is not null && bool.TryParse(data.ToString().Trim(), out bool unavailable)
                ? new EventStreamItem(id) { DeliveryUnavailable = unavailable }
                : null;
        }

        if (remote && name == "remote-backlog")
        {
            RemoteNotificationBacklog? backlog = JsonSerializer.Deserialize<RemoteNotificationBacklog>(data.ToString(), ProtocolJson.Options);
            return id is not null && backlog is { Ordinary: >= 0, Breakthrough: >= 0 }
                ? new EventStreamItem(id) { NotificationBacklog = backlog }
                : null;
        }

        if (name == "reset")
        {
            return id is null ? null : new EventStreamItem(id, Reset: true);
        }

        if (data.Length == 0)
        {
            return id is null ? null : new EventStreamItem(id);
        }

        EventEnvelope? envelope = JsonSerializer.Deserialize<EventEnvelope>(data.ToString(0, data.Length - 1), ProtocolJson.Options);
        return envelope is null ? null : new EventStreamItem(envelope.Cursor, envelope);
    }

    private static string EventsPath(string? after, EventFilter? filter, string? principal, int? wait, bool remote = false)
    {
        var query = new List<string>();
        void Add(string name, string? value)
        {
            if (value is not null)
            {
                query.Add(Uri.EscapeDataString(name) + "=" + Uri.EscapeDataString(value));
            }
        }

        Add("after", after);
        Add("principal", principal);
        if (remote) Add("delivery", "remote");
        Add("wait", wait?.ToString(System.Globalization.CultureInfo.InvariantCulture));
        foreach ((string name, IReadOnlyList<string>? values) in new[] { ("kind", filter?.Kinds), ("type", filter?.Types), ("subject", filter?.Subjects), ("to", filter?.To), ("category", filter?.Categories) })
        {
            foreach (string value in values ?? [])
            {
                Add(name, value);
            }
        }

        return "/v1/events" + (query.Count == 0 ? string.Empty : "?" + string.Join('&', query));
    }

    private static string EventPath(string key, string? principal) =>
        "/v1/events/" + Uri.EscapeDataString(key) + (principal is null ? string.Empty : "?principal=" + Uri.EscapeDataString(principal));
}
