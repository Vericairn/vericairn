// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Adapters.Git;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using static Vericairn.Cli.CommandContext;

namespace Vericairn.Cli;

/// <summary>Maintains a machine's hooks and clone inventory without authoring an estate record.</summary>
internal sealed class GuardManagement(CommandContext context)
{
    private static readonly StringComparer Paths = OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

    internal static IReadOnlyList<string> CommandLine() => GitPushGuardShim.CommandLine(typeof(CommandContext).Assembly);

    internal int Install(string root, string? resourceId, string path, bool keepExisting, bool json) => Run(json, () =>
    {
        ISourceAdapter adapter = CommandProviders.Git(context, out _) ?? throw new ProviderRefusedException("guard.unavailable: the Git adapter is unavailable.");
        RepositoryObservation observation = adapter.Inspect(path);
        GitPushGuardHooks.Location location = GitPushGuardHooks.Locate(path);
        return context.WithApi(root, api =>
        {
            RecordResponse[] matches = resourceId is null
                ? api.Records("resource").Where(resource => Matches(resource, observation)).ToArray()
                : NamedResource(api, resourceId) is { } named && Matches(named, observation) ? [named] : [];
            if (matches.Length != 1)
                return Failure(json, "guard.remote", matches.Length == 0 ? "The working tree does not match a current repository resource."
                    : "Several repository resources match this working tree. Specify a repository resource ID.");
            string repository = Original(api, matches[0]);
            string estate = api.Health().Estate;
            GitPushGuardHooks.Install(location, root, repository, CommandLine(), keepExisting);
            RepositoryClones.TrackGuard(estate, repository, location.Root);
            return Report(json, "installed", repository, location.Root);
        }, readOnly: true);
    });

    internal int Remove(string root, string? resourceId, string path, bool json) => Run(json, () => context.WithApi(root, api =>
    {
        string estate = api.Health().Estate;
        IReadOnlyList<RepositoryClones.KnownClone> inventory = RepositoryClones.Known(estate);
        string absolutePath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        string canonicalPath = CanonicalRemovalPath(absolutePath);
        string clonePath = canonicalPath;
        GitPushGuardHooks.Location? location = LocateForRemoval(canonicalPath);
        if (!inventory.Any(clone => Paths.Equals(clone.Path, clonePath)))
            clonePath = inventory.Any(clone => Paths.Equals(clone.Path, absolutePath)) ? absolutePath : location?.Root ?? clonePath;
        string[] known = inventory.Where(clone => Paths.Equals(clone.Path, clonePath))
            .Select(clone => api.Record(clone.Repository) is { Type: "resource" } resource ? Original(api, resource) : clone.Repository)
            .Distinct(StringComparer.Ordinal).ToArray();
        string? repository = resourceId is null
            ? known.Length == 1 ? known[0] : null
            : api.Record(resourceId) is { Type: "resource" } requested ? Original(api, requested) : null;
        if (repository is null || !known.Contains(repository, StringComparer.Ordinal))
            return Failure(json, "guard.unavailable", "This clone is not known for that repository. Specify the tracked clone path and repository resource ID.");
        if (location is not null && (Paths.Equals(location.Root, canonicalPath) || Paths.Equals(location.Root, clonePath)))
            GitPushGuardHooks.Remove(location, root, repository);
        RepositoryClones.ForgetGuard(estate, repository, clonePath);
        return Report(json, "removed", repository, clonePath);
    }, readOnly: true));

    private static GitPushGuardHooks.Location? LocateForRemoval(string path)
    {
        if (!Directory.Exists(path)) return null;
        try { return GitPushGuardHooks.Locate(path); }
        catch (ProviderRefusedException) { return null; }
    }

    private static string CanonicalRemovalPath(string path)
    {
        // Installation records the physical root. A deleted clone's surviving ancestors can still resolve path aliases.
        for (string? ancestor = path; ancestor is not null; ancestor = Path.GetDirectoryName(ancestor))
        {
            if (!Directory.Exists(ancestor)) continue;
            try
            {
                string canonical = Path.GetFullPath(Path.GetRelativePath(ancestor, path), WorkspacePaths.Canonical(ancestor));
                return Path.TrimEndingDirectorySeparator(canonical);
            }
            catch (ProviderRefusedException) { }
        }
        return path;
    }

    internal static bool Matches(RecordResponse resource, RepositoryObservation observation)
    {
        if (resource.Type != "resource" || !resource.Current) return false;
        if (resource.Envelope.ValueKind != JsonValueKind.Object || !resource.Envelope.TryGetProperty("body", out JsonElement body)
            || body.ValueKind != JsonValueKind.Object || Text(body, "kind") != "repository"
            || !body.TryGetProperty("location", out JsonElement location) || location.ValueKind != JsonValueKind.Object) return false;
        string? rootCommit = Text(location, "rootCommit");
        string? github = Text(location, "github");
        if (rootCommit is not null) return rootCommit == observation.RootCommit;
        if (github is not null) return string.Equals(SourceAdoption.GitHubRepository(observation.Remote), github, StringComparison.OrdinalIgnoreCase);
        return observation.Remote is string observed && observed.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            && RepositoryAddress.IsNetwork(observed) && string.Equals(observed, Text(location, "url"), StringComparison.Ordinal);
    }

    private static string? Text(JsonElement body, string name)
        => body.TryGetProperty(name, out JsonElement property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;

    internal static string Original(IEstateApi api, RecordResponse record)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (record.Envelope.TryGetProperty("supersedes", out JsonElement previous) && previous.ValueKind == JsonValueKind.String)
        {
            if (!seen.Add(record.Id) || api.Record(previous.GetString()!) is not { Type: "resource" } earlier)
                throw new ProviderRefusedException("guard.unavailable: the repository resource revision chain could not be read.");
            record = earlier;
        }
        return record.Id;
    }

    private static RecordResponse? NamedResource(IEstateApi api, string resourceId)
    {
        if (api.Record(resourceId) is not { Type: "resource" } record) return null;
        if (record.Current) return record;
        string original = Original(api, record);
        return api.Records("resource").SingleOrDefault(candidate => Original(api, candidate) == original);
    }

    private int Report(bool json, string state, string repository, string path)
    {
        context.Output.WriteLine(json ? JsonSerializer.Serialize(new { state, repository, path }, ProtocolJson.Options)
            : $"Pre-push guard {state} for {repository} at {path}.");
        return Clean;
    }

    private int Run(bool json, Func<int> action)
    {
        try { return action(); }
        catch (ProviderRefusedException exception)
        {
            const string prefix = "guard.unavailable: ";
            string message = exception.Message.StartsWith(prefix, StringComparison.Ordinal) ? exception.Message[prefix.Length..] : exception.Message;
            return Failure(json, "guard.unavailable", message);
        }
        catch (Exception exception) when (exception is IOException or JsonException or ArgumentException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Failure(json, "guard.unavailable", "The hook or its machine inventory could not be changed.");
        }
    }

    private int Failure(bool json, string code, string message)
    {
        string safe = SecretShapes.RedactOutput(message);
        if (json) context.Output.WriteLine(JsonSerializer.Serialize(new { ok = false, problem = new { code, message = safe } }, ProtocolJson.Options));
        return context.Fail(code + ": " + safe);
    }
}
