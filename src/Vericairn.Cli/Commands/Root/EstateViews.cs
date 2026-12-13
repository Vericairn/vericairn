// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Sdk;
using static Vericairn.Cli.CommandContext;

namespace Vericairn.Cli;

internal sealed class EstateViews(CommandContext context)
{
    private bool ThroughDaemon => context.UsingDaemon || context.BorrowedApi is VericairnClient;

    public int Status(string root, bool json, bool observe = false, string? by = null, CommunicationSelection? presentation = null, bool includeRunHistory = false) =>
        context.WithPinnedRoot(root, () => ReadStatus(root, json, observe, by, presentation, includeRunHistory));

    private int ReadStatus(string root, bool json, bool observe, string? by, CommunicationSelection? presentation, bool includeRunHistory)
    {
        if (observe || by is not null)
        {
            if (!observe || string.IsNullOrWhiteSpace(by))
            {
                return context.Fail("Recording an observation requires both --observe and --by with a human principal id.");
            }

            return context.WithApi(root, api =>
            {
                WriteOutcome written = api.ObserveEstate(new EstateObserveRequest(by));
                if (!written.Ok)
                {
                    return context.ReportOutcome(written, json);
                }

                return ShowStatus(api, json, presentation, includeRunHistory);
            }, deferViewCache: true, presentsStatusAttention: !json);
        }

        if (!IsEstate(root))
        {
            return context.WithFiles(root, model =>
            {
                FindingList checks = EstateChecks.Run(model, CommandProviders.SourceAdapter?.IgnoredEstateEntries(model.Root));
                context.Output.Write(json ? EstateStatus.RenderJson(model, checks) : EstateStatus.Render(model, checks));
                return model.Findings.HasErrors || checks.HasErrors ? HasErrors : Clean;
            });
        }

        return context.WithApi(root, api => ShowStatus(api, json, presentation, includeRunHistory), deferViewCache: true, presentsStatusAttention: !json);
    }

    private int ShowStatus(IEstateApi api, bool json, CommunicationSelection? presentation, bool includeRunHistory)
    {
        // With a daemon these are separate requests. Finish presentation reads before status can publish advisory findings.
        bool throughDaemon = !json && ThroughDaemon;
        IReadOnlyList<ObserverRow>? observers = throughDaemon ? Observers(api) : null;
        CommunicationProfile? profile = throughDaemon ? CommandPresentation.Profile(api, "status", presentation) : null;
        string? attention = throughDaemon ? CommandPresentation.Attention(api, presentation?.Recipient) : null;
        StatusResponse status = includeRunHistory ? api.Status(true) : api.Status();
        if (!json) profile ??= CommandPresentation.Profile(api, "status", presentation);
        attention ??= json ? string.Empty : CommandPresentation.Attention(api, presentation?.Recipient);
        context.ReleaseNoticePin = status.Json.TryGetProperty("vericairn", out JsonElement pin) ? pin.Clone() : default(JsonElement);
        WriteStatus(status, profile, attention, () => throughDaemon ? observers : Observers(api));
        return status.HasErrors ? HasErrors : Clean;
    }

    /// <summary>
    /// Status as the runtime derived it. When a daemon served it, human status ends with that daemon's release against the estate's
    /// pin and any mismatch (OPS-05), labelled as this machine's; JSON prints the status document, with a release mismatch on stderr.
    /// </summary>
    private void WriteStatus(StatusResponse status, CommunicationProfile? profile, string attention, Func<IReadOnlyList<ObserverRow>?> observers)
    {
        ServingRuntime? serving = context.Serving();
        if (profile is null)
        {
            context.Output.Write(CanonicalJson.SerializePretty(status.Json));
            if (serving?.Mismatch() is { } mismatch) context.Error.WriteLine("warning: " + mismatch);
            return;
        }

        string text = CommunicationPresentation.Status(status, profile) + attention;
        context.Output.Write(text);
        if (status.ExposureRefusals is { Count: > 0 } refusals)
        {
            context.Output.Write(text.Length == 0 || text.EndsWith('\n') ? "\n" : "\n\n");
            RunConsole.PrintRefusals(context, refusals);
            text = "\n";
        }

        // From 0.9.4 (OPS-20): the observers declared on this machine, each with its latest report, labelled as this machine's.
        if (observers() is { Count: > 0 } rows)
        {
            context.Output.Write(text.Length == 0 || text.EndsWith('\n') ? "\n" : "\n\n");
            context.Output.WriteLine("Observers (this machine):");
            foreach (ObserverRow row in rows) context.Output.WriteLine("  " + ObserversCommand.Line(row));
            text = "\n";
        }

        if (serving is null) return;
        context.Output.Write(text.Length == 0 || text.EndsWith('\n') ? "\n" : "\n\n");
        context.Output.WriteLine($"Serving runtime (this machine): {serving.Describe()}.");
        if (serving.Mismatch() is { } line) context.Output.WriteLine("Mismatch: " + line);
    }

    // A runtime older than 0.9.4 has no observers, and refuses the read; an unreadable declaration shows in the operator's attention, not here.
    // Status never fails for want of this machine's observers: only cancellation and exhaustion pass.
    private static IReadOnlyList<ObserverRow>? Observers(IEstateApi api)
    {
        try
        {
            ObserversResponse? observers = api.Observers();
            return observers is { Ok: true } ? observers.Observers : null;
        }
        catch (Exception exception) when (exception is not (OperationCanceledException or OutOfMemoryException))
        {
            return null;
        }
    }

    /// <summary>Recorded progress with labelled local claims and worker observations, through the API; exit 1 when the check it shows found errors, as status does.</summary>
    public int Progress(string root, bool json, CommunicationSelection? presentation, string? release, IReadOnlyList<string> sections, string? format) => context.WithApi(root, api =>
    {
        bool export = json || format is not null || release is not null || sections.Count > 0;
        // A separate request can refuse before progress, which can populate the machine-local findings cache.
        CommunicationProfile? profile = !export && ThroughDaemon ? CommandPresentation.Profile(api, "status", presentation) : null;
        string? recipient = presentation?.Recipient;
        IReadOnlyList<CommunicationAttention>? recipientAttention = profile is not null && recipient is not null
            ? CommunicationPresentation.RecipientAttention(api, recipient) : null;
        ProgressResponse progress = api.Progress();
        if (export)
        {
            JsonElement document = progress.Json;
            if (release is not null)
            {
                IEnumerable<(string, JsonElement)> orders = api.Records("work-order").Select(r => (r.Id, r.Envelope.GetProperty("body")));
                document = ProgressExport.FilterRelease(document, release, orders, api.Releases().Select(r => r.Version),
                    id => api.Observe(id)?.Json.GetProperty("workOrder").GetProperty("id").GetString());
            }

            context.Output.Write(ProgressExport.Render(document, sections, format ?? "json"));
        }
        else
        {
            context.Output.Write(CommandPresentation.Protected(profile ?? CommandPresentation.Profile(api, "status", presentation), "status", "estate progress", progress.Text)
                + CommunicationPresentation.RenderAttention(CommunicationPresentation.Attention(api, recipient, () => progress, recipientAttention)));
        }

        return progress.HasErrors ? HasErrors : Clean;
    }, deferViewCache: true);

    /// <summary>What waits on a principal, or on every principal, through the API: at most three asks in one delivery to each, the recommendation first.</summary>
    public int Ask(string root, string? to, bool json) => context.WithApi(root, api =>
    {
        if (to is not null && !Records.Identity.Ulid.IsValid(to))
        {
            return context.Fail($"--to names a principal by its ULID, not '{to}'.");
        }

        AsksResponse asks = api.Asks(to);
        context.Output.Write(json ? CanonicalJson.SerializePretty(asks.Json) : asks.Text);
        return Clean;
    });

    public int Decisions(string root, string? id, bool json, CommunicationSelection? presentation = null) => context.WithApi(root, api =>
    {
        if (id is null)
        {
            DecisionsResponse decisions = api.Decisions();
            context.Output.Write(json ? CanonicalJson.SerializePretty(decisions.Json) : CommandPresentation.Protected(api, "decision", "decision index", decisions.Text, presentation));
            return Clean;
        }

        DecisionResponse? decision = api.Decision(id);
        if (decision is null)
        {
            return context.Fail($"No decision has id {id}.");
        }

        context.Output.Write(json ? CanonicalJson.SerializePretty(decision.Body) : CommandPresentation.Protected(api, "decision", id, decision.Text, presentation));
        return Clean;
    });
}
