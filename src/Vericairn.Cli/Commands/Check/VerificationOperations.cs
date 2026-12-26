// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Json = System.Text.Json.Nodes;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Providers.GitHub;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;
using static Vericairn.Cli.CommandContext;

namespace Vericairn.Cli;

internal sealed class VerificationOperations(CommandContext context)
{
    public int CheckRun(string root, string resourceId, string by, string path, string role, string? summary, int timeoutSeconds, string[] command, bool json)
    {
        return context.WithApi(root, api =>
        {
            if (api.Record(resourceId) is not { Type: "resource", Current: true })
            {
                return RefuseResource(resourceId);
            }

            RepositoryObservation observation;
            RepositoryObservation? after = null;
            CheckRun run;
            try
            {
                ISourceAdapter git = CommandProviders.Git(context, out _)
                    ?? throw new ProviderRefusedException("No git adapter is available in this distribution; repositories cannot be observed here.");
                observation = git.Inspect(path);
                run = Checks.Run(path, command, TimeSpan.FromSeconds(timeoutSeconds));
                if (observation.Clean && run.Outcome == "passed")
                {
                    after = InspectAfter(git, path);
                }
            }
            catch (ProviderRefusedException exception)
            {
                return context.Fail(exception.Message);
            }

            DateTimeOffset observedAt = DateTimeOffset.UtcNow;
            // The resource can be revised while the command runs.
            if (api.Record(resourceId) is not { Type: "resource", Current: true } resource)
            {
                return RefuseResource(resourceId);
            }

            var evidence = new List<Checks.Evidence>();
            if (run.Output.Length > 0)
            {
                (ObjectStored? stored, _) = api.ObjectPut(run.Output);
                evidence.Add(stored is null ? new Checks.Evidence($"Command output ({run.Output.Length:N0} bytes, above the object limit, not stored): {run.OutputTail()}") : new Checks.Evidence("Command output", stored.Hash));
            }

            var limitations = new List<string> { "A check that passed here establishes the result for this commit on this platform only." };
            if (!observation.Clean)
            {
                limitations.Add($"The working tree had {observation.Modified} modified and {observation.Untracked} untracked files; the result may not reproduce from the commit alone.");
            }

            IReadOnlyDictionary<string, string>? source = LocalSource(resource, observation, after, command);
            if (run.Outcome == "passed" && source is null)
            {
                limitations.Add("The check did not establish an unchanged, clean checkout of the named repository from its root.");
            }

            string text = summary ?? run.Summary;
            Json.JsonObject body = Checks.VerificationBody("command", observation.Commit, run.Command, Checks.LocalEnvironment(source), role, run.Outcome, text, run.ExitCode, run.DurationMs, run.StartedAt, run.FinishedAt, evidence, limitations);
            HealthResponse health = api.Health();
            if (health.RecordFormat >= 2)
            {
                // The command ran here and was seen to finish: an observation by a tool.
                body["evidenceClass"] = "observation";
                body["observer"] = "automation";
            }

            if (health.RecordFormat >= 3 && source is not null && command.Length <= 64 && command.All(argument => argument.Length > 0))
            {
                body[VerificationType.CommandArguments] = JsonSerializer.SerializeToNode(command);
            }

            JsonElement evidenceBody = CommandJson.Element(body);
            WriteOutcome outcome = api.NewRecord(new NewRecordRequest("verification", by, evidenceBody, $"resource:{resource.Id}:{resource.Hash}"));
            if (!outcome.Ok)
            {
                return context.ReportOutcome(outcome, json);
            }

            if (run.Outcome == "passed" && body.ContainsKey(VerificationType.CommandArguments))
            {
                Remember(health, outcome.Written!, resource, observedAt, evidenceBody);
            }

            if (json)
            {
                context.Output.WriteLine(JsonSerializer.Serialize(new { verification = outcome.Written, run.Outcome, run.ExitCode, run.DurationMs, commit = observation.Commit }, ProtocolJson.Options));
            }
            else
            {
                context.Output.WriteLine($"{outcome.Written!.Path}  {outcome.Written.Id}  {outcome.Written.Hash}");
                context.Output.WriteLine($"{run.Outcome}: {text} (commit {observation.Commit[..12]})");
            }

            return Clean;
        });
    }

    private int RefuseResource(string resourceId) =>
        context.Fail($"No current resource has id {resourceId}. Use the current repository resource record ID with --resource.");

    private static RepositoryObservation? InspectAfter(ISourceAdapter git, string path)
    {
        // A command declared by argument vector runs from the working-tree root.
        string marker = Path.Combine(path, ".git");
        if (!File.Exists(marker) && !Directory.Exists(marker)) return null;
        try { return git.Inspect(path); }
        catch (ProviderRefusedException) { return null; }
    }

    private static Dictionary<string, string>? LocalSource(RecordResponse resource, RepositoryObservation before, RepositoryObservation? after, string[] command)
    {
        if (after is not { Clean: true } || before.Commit != after.Commit || before.RootCommit != after.RootCommit
            || before.Remote != after.Remote
            || RecordParser.Parse(Encoding.UTF8.GetBytes(resource.Envelope.GetRawText()), resource.Path, new FindingList(), checkFormatting: false) is not { } record
            || SoftwareVerificationSource.Repository(record) is not string declared
            || (RepositoryReviewRange.RootOf(record) is string root && before.RootCommit != root)) return null;

        string? observed = RepositoryReviewRange.NormalizeRemote(before.Remote);
        if (observed is null && !SourceAdoption.IsNetworkRemote(before.Remote))
        {
            observed = SoftwareVerificationSource.LocalRepository(before.RootCommit);
        }
        return observed != declared ? null : new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["repository"] = declared,
            ["checkSource"] = SoftwareVerificationSource.Command(JsonSerializer.SerializeToElement(command)),
        };
    }

    public int CheckObserve(string root, string resourceId, string? repository, string? providerId, string runId, string workflow, string by, bool json)
    {
        return context.WithApi(root, api =>
        {
            if (api.Record(resourceId) is not { Type: "resource", Current: true } resource)
            {
                return RefuseResource(resourceId);
            }

            // The provider is the one named, else the one serving the resource's recorded location; the destination likewise.
            ProviderRegistry providers = (context.BorrowedApi as EstateService)?.Providers ?? ProviderRegistry.Current;
            Composition.Register(providers);
            JsonElement location = resource.Envelope.GetProperty("body").TryGetProperty("location", out JsonElement l) && l.ValueKind == JsonValueKind.Object ? l : default;
            IReleaseProvider? provider = null;
            string? destination = repository;
            if (!string.IsNullOrWhiteSpace(providerId))
            {
                provider = providers.Release(providerId);
                if (provider is null)
                {
                    return context.Fail($"The provider '{providerId}' has no implementation here; nothing selected another.");
                }
            }

            if (location.ValueKind == JsonValueKind.Object)
            {
                foreach (JsonProperty key in location.EnumerateObject().Where(p => p.Value.ValueKind == JsonValueKind.String))
                {
                    IReleaseProvider? serving = providers.ReleaseForLocation(key.Name);
                    if (serving is not null && (provider is null || ReferenceEquals(serving, provider)))
                    {
                        provider ??= serving;
                        destination ??= key.Value.GetString();
                        break;
                    }
                }
            }

            if (provider is null || string.IsNullOrWhiteSpace(destination))
            {
                return context.Fail($"No provider here serves resource {resourceId}'s recorded location; name the provider and the repository.");
            }

            RunObservation? run;
            try
            {
                run = provider is GitHubReleaseProvider github
                    ? github.ObserveVerificationRun(destination, runId)
                    : provider.ObserveRun(destination, runId);
            }
            catch (Exception exception) when (exception is ProviderRefusedException or ProviderUncertainException)
            {
                return context.Fail(exception.Message);
            }

            if (run is null)
            {
                return context.Fail($"No run {runId} is observable in {ObservationAddress(destination, resourceId)}.");
            }

            DateTimeOffset observedAt = DateTimeOffset.UtcNow;
            Json.JsonObject observed = Checks.VerificationOfRun(run, workflow);
            HealthResponse health = api.Health();
            if (health.RecordFormat >= 2)
            {
                // A workflow run's conclusion is the host's report of it, not an observation made here.
                observed["evidenceClass"] = "report";
                observed["observer"] = "provider";
            }

            if (health.RecordFormat >= 3)
            {
                observed["environment"]!["runProvider"] = provider.Provider;
            }

            JsonElement evidenceBody = CommandJson.Element(observed);
            WriteOutcome outcome = api.NewRecord(new NewRecordRequest("verification", by, evidenceBody, $"resource:{resource.Id}:{resource.Hash}"));
            if (!outcome.Ok)
            {
                return context.ReportOutcome(outcome, json);
            }

            // Keep the local observation for inspection. The release flow confirms its run with the provider.
            if (health.RecordFormat >= 3 && provider is GitHubReleaseProvider
                && observed["outcome"]?.GetValue<string>() == "passed"
                && run.Environment?.ContainsKey("runWorkflowHash") == true)
            {
                Remember(health, outcome.Written!, resource, observedAt, evidenceBody);
            }

            if (json)
            {
                context.Output.WriteLine(JsonSerializer.Serialize(new { verification = outcome.Written, run.Status, run.Conclusion, commit = run.HeadSha }, ProtocolJson.Options));
            }
            else
            {
                context.Output.WriteLine($"{outcome.Written!.Path}  {outcome.Written.Id}  {outcome.Written.Hash}");
                context.Output.WriteLine($"run {run.RunId}: {run.Status}{(run.Conclusion is null ? string.Empty : ", " + run.Conclusion)} at {run.HeadSha[..12]}");
            }

            return Clean;
        });
    }

    private static string ObservationAddress(string destination, string resourceId)
    {
        int loginEnd = destination.IndexOf('@');
        if (loginEnd < 0) return destination;

        // Interpret the address only for display. An ambiguous login keeps the whole address out of the message.
        if (loginEnd == destination.LastIndexOf('@'))
        {
            int schemeEnd = destination.IndexOf("://", StringComparison.Ordinal);
            if (schemeEnd >= 0 && HasReadableLogin(destination))
                return destination[..(schemeEnd + 3)] + destination[(loginEnd + 1)..];

            int pathStart = destination.IndexOf(':', loginEnd + 1);
            if (schemeEnd < 0 && pathStart > loginEnd + 1
                && HasReadableLogin($"ssh://{destination[..pathStart]}/{destination[(pathStart + 1)..]}"))
                return destination[(loginEnd + 1)..];
        }

        return $"resource {resourceId}";
    }

    private static bool HasReadableLogin(string address) =>
        Uri.TryCreate(address, UriKind.Absolute, out Uri? parsed)
        && parsed.IsWellFormedOriginalString() && parsed.Host.Length > 0 && parsed.UserInfo.Length > 0;

    private void Remember(HealthResponse health, RecordWritten written, RecordResponse resource, DateTimeOffset observedAt, JsonElement body)
    {
        var receipts = new ObservationReceipts(health.Root, health.Estate, health.Profile, VericairnHome.Path());
        try
        {
            receipts.Remember(new RecordReference("verification", written.Id, written.Hash),
                new RecordReference("resource", resource.Id, resource.Hash), observedAt, body);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            context.Error.WriteLine($"Verification {written.Id} was recorded. The observing runtime could not keep its local receipt. {exception.Message}");
        }
    }
}
