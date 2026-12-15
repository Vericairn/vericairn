// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Adapters.Git;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Processes;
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
        GitPushGuardHooks.Location location = GitPushGuardHooks.Locate(path);
        RepositoryObservation observation = adapter.Inspect(location.Root);
        return context.WithApi(root, api =>
        {
            RecordResponse[] matches = resourceId is null
                ? api.Records("resource").Where(resource => Matches(resource, observation)).ToArray()
                : NamedResource(api, resourceId) is { } named && Matches(named, observation) ? [named] : [];
            if (matches.Length != 1)
                return Failure(json, "guard.remote", matches.Length == 0 ? "The working tree does not match a current repository resource."
                    : "Several repository resources match this working tree. Specify a repository resource ID.");
            string current = matches[0].Id;
            string repository = Original(api, matches[0]);
            InstallGuard(api.Health().Estate, root, repository, path, location, keepExisting, inventory =>
            {
                if (inventory.Known().Any(clone => clone.Registered && clone.Repository == current && Paths.Equals(clone.Path, location.Root)))
                    inventory.Register(current, location.Root, repository, location.Identity);
            });
            return Report(json, "installed", repository, location.Root);
        }, readOnly: true);
    });

    internal static void InstallGuard(string estate, string root, string repository, string path, GitPushGuardHooks.Location location,
        bool keepExisting, Action<RepositoryClones.Inventory>? publish = null)
    {
        using RepositoryClones.Inventory inventory = RepositoryClones.OpenInventory(estate);
        string requested = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (inventory.Known().Any(clone => (Paths.Equals(clone.Path, requested) || Paths.Equals(clone.Path, location.Root))
            && clone.Identity is not null && clone.Identity != location.Identity))
            throw StaleClone();

        IReadOnlyList<string> command = CommandLine();
        GitPushGuardHooks.CheckInstall(location, root, repository, keepExisting);
        inventory.TrackGuard(repository, location.Root, location.Identity);
        GitPushGuardHooks.Install(location, root, repository, command, keepExisting, publish is null ? null : () => publish(inventory));
    }

    internal int Remove(string root, string? resourceId, string path, bool json) => Run(json, () => context.WithApi(root, api =>
    {
        string estate = api.Health().Estate;
        using RepositoryClones.Inventory inventory = RepositoryClones.OpenInventory(estate);
        IReadOnlyList<RepositoryClones.KnownClone> known = inventory.Known();
        string clonePath = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!known.Any(clone => Paths.Equals(clone.Path, clonePath)))
        {
            clonePath = CanonicalRemovalPath(clonePath);
            if (!known.Any(clone => Paths.Equals(clone.Path, clonePath)))
                clonePath = GitPushGuardHooks.Locate(clonePath).Root;
        }

        var matches = known.Where(clone => Paths.Equals(clone.Path, clonePath))
            .Select(clone => (Clone: clone, Repository: api.Record(clone.Repository) is { Type: "resource" } row ? Original(api, row) : clone.Repository))
            .ToArray();
        string[] repositories = matches.Select(match => match.Repository).Distinct(StringComparer.Ordinal).ToArray();
        string? repository = resourceId is null
            ? repositories.Length == 1 ? repositories[0] : null
            : api.Record(resourceId) is { Type: "resource" } requested ? Original(api, requested) : null;
        if (repository is null || !repositories.Contains(repository, StringComparer.Ordinal))
            return Failure(json, "guard.unavailable", "This clone is not known for that repository. Specify the tracked clone path and repository resource ID.");

        // Use the recorded spelling after selection. Resolve a live checkout only when the inventory row has been chosen.
        RepositoryClones.KnownClone[] selected = matches.Where(match => match.Repository == repository).Select(match => match.Clone).ToArray();
        clonePath = selected[0].Path;
        if (RecordedPathExists(clonePath))
        {
            GitPushGuardHooks.Location location;
            try { location = GitPushGuardHooks.Locate(clonePath); }
            catch (ProviderRefusedException exception) { throw StaleClone(exception); }
            string[] identities = selected.Select(clone => clone.Identity).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
            if (identities.Length != 1 || identities[0] != location.Identity || !Paths.Equals(location.Root, clonePath))
                throw StaleClone();
            GitPushGuardHooks.Remove(location, root, repository);
        }
        else if (selected.Any(clone => clone.Registered))
        {
            throw StaleClone();
        }

        inventory.ForgetGuard(repository, clonePath);
        return Report(json, "removed", repository, clonePath);
    }, readOnly: true));

    private static bool RecordedPathExists(string path)
    {
        try
        {
            using var checkout = RegularFileHandle.OpenUnredirectedRoot(path, windowsRelativeEntries: OperatingSystem.IsWindows());
            return true;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            if (Path.Exists(path)) throw StaleClone(exception);
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { throw StaleClone(exception); }
    }

    private static ProviderRefusedException StaleClone(Exception? cause = null)
    {
        const string detail = "guard.unavailable: the recorded clone entry is stale or unreadable. Verify the original checkout and its Git administration before changing its guard.";
        return cause is null ? new(detail) : new(detail, cause);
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
