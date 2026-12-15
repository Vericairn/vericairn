// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Adapters.Git;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Processes;
using Vericairn.Runtime.Providers;
using static Vericairn.Cli.CommandContext;

namespace Vericairn.Cli;

/// <summary>Maintains a machine's hooks and clone inventory without authoring an estate record.</summary>
internal sealed class GuardManagement(CommandContext context)
{
    internal static IReadOnlyList<string> CommandLine() => GitPushGuardShim.CommandLine(typeof(CommandContext).Assembly);

    internal int Install(string root, string? resourceId, string path, bool keepExisting, bool json) => Run(json, () =>
    {
        ISourceAdapter adapter = CommandProviders.Git(context, out _) ?? throw new ProviderRefusedException("guard.unavailable: the Git adapter is unavailable.");
        return context.WithApi(root, api =>
        {
            using RepositoryClones.Inventory inventory = RepositoryClones.OpenInventory(api.Health().Estate);
            GitPushGuardHooks.Location location = LocateEnrollment(inventory, path);
            RepositoryObservation observation = adapter.Inspect(location.Root);
            RecordResponse[] matches = resourceId is null
                ? api.Records("resource").Where(resource => Matches(ProviderRegistry.Current, resource, observation)).ToArray()
                : NamedResource(api, resourceId) is { } named && Matches(ProviderRegistry.Current, named, observation) ? [named] : [];
            if (matches.Length != 1)
                return Failure(json, "guard.remote", matches.Length == 0 ? "The working tree does not match a current repository resource."
                    : "Several repository resources match this working tree. Specify a repository resource ID.");
            string current = matches[0].Id;
            string repository = Original(api, matches[0]);
            bool registered = RecordedClones(path, inventory.Known()).Any(clone => clone.Registered && clone.Repository == current);
            InstallGuard(inventory, root, repository, location, keepExisting, () =>
            {
                if (registered)
                    inventory.Register(current, location.Root, repository, location.Identity);
            });
            return Report(json, "installed", repository, location.Root);
        }, readOnly: true);
    });

    internal static GitPushGuardHooks.Location LocateEnrollment(RepositoryClones.Inventory inventory, string path, Action? inspectUntracked = null)
    {
        RepositoryClones.KnownClone[] recorded = RecordedClones(path, inventory.Known());
        GitPushGuardHooks.Location location;
        try { location = GitPushGuardHooks.LocateExact(SystemAliases(recorded.FirstOrDefault()?.Path ?? path)); }
        catch (ProviderRefusedException exception)
        {
            if (recorded.Length != 0) throw StaleClone(exception);
            // The source boundary may have a more specific refusal for a new checkout.
            inspectUntracked?.Invoke();
            throw;
        }
        if (recorded.Length != 0)
        {
            string[] identities = recorded.Select(clone => clone.Identity).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
            if (identities.Length != 1 || identities[0] != location.Identity) throw StaleClone();
        }
        return location;
    }

    internal static void InstallGuard(RepositoryClones.Inventory inventory, string root, string repository, GitPushGuardHooks.Location location,
        bool keepExisting, Action publish)
    {
        IReadOnlyList<string> command = CommandLine();
        GitPushGuardHooks.CheckInstall(location, root, repository, keepExisting);
        inventory.TrackGuard(repository, location.Root, location.Identity);
        GitPushGuardHooks.Install(location, root, repository, command, keepExisting, publish);
    }

    internal int Remove(string root, string? resourceId, string path, bool json) => Run(json, () => context.WithApi(root, api =>
    {
        string estate = api.Health().Estate;
        using RepositoryClones.Inventory inventory = RepositoryClones.OpenInventory(estate);
        var matches = RecordedClones(path, inventory.Known())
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
        string clonePath = selected[0].Path;
        string checkout = SystemAliases(clonePath);
        if (RecordedPathExists(checkout))
        {
            GitPushGuardHooks.Location location;
            try { location = GitPushGuardHooks.LocateExact(checkout); }
            catch (ProviderRefusedException exception) { throw StaleClone(exception); }
            string[] identities = selected.Select(clone => clone.Identity).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
            if (identities.Length != 1 || identities[0] != location.Identity)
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
            // Windows can report a non-directory component as a missing directory.
            for (string? ancestor = Path.GetDirectoryName(path); ancestor is not null; ancestor = Path.GetDirectoryName(ancestor))
                if (File.Exists(ancestor)) throw StaleClone(exception);
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { throw StaleClone(exception); }
    }

    private static ProviderRefusedException StaleClone(Exception? cause = null)
    {
        const string detail = "guard.unavailable: the recorded clone entry is stale or unreadable. Verify the original checkout and its Git administration before changing its guard.";
        return cause is null ? new(detail) : new(detail, cause);
    }

    private static RepositoryClones.KnownClone[] RecordedClones(string path, IReadOnlyList<RepositoryClones.KnownClone> known)
    {
        string full = FullPath(path);
        RepositoryClones.KnownClone[] exact = known.Where(clone => FullPath(clone.Path) == full).ToArray();
        if (exact.Length != 0 || known.Count == 0) return exact;

        string key = SystemAliases(full);
        RepositoryClones.KnownClone[] aliases = known.Where(clone => SystemAliases(clone.Path) == key).ToArray();
        if (aliases.Select(clone => FullPath(clone.Path)).Distinct(StringComparer.Ordinal).Skip(1).Any())
            throw StaleClone();
        return aliases;
    }

    private static string SystemAliases(string path)
    {
        string full = FullPath(path);
        if (OperatingSystem.IsMacOS() && (full is "/tmp" or "/var"
            || full.StartsWith("/tmp/", StringComparison.Ordinal) || full.StartsWith("/var/", StringComparison.Ordinal)))
            return RegularFileHandle.ResolveMacSystemAlias(full);
        if (!OperatingSystem.IsWindows()) return full;

        // Windows can expand an 8.3 name using a handle opened without traversing reparse points.
        // An entry that redirects the walk can supply only its own name.
        string volume = Path.GetPathRoot(full)!;
        for (string? ancestor = full; ancestor is not null; ancestor = Path.GetDirectoryName(ancestor))
        {
            try
            {
                using var opened = RegularFileHandle.OpenUnredirectedRoot(ancestor, windowsRelativeEntries: true);
                string? physical = opened.PhysicalPath();
                string? longPath = physical switch
                {
                    not null when physical.StartsWith(@"\\?\UNC\", StringComparison.Ordinal) => @"\\" + physical[8..],
                    not null when physical.StartsWith(@"\\?\", StringComparison.Ordinal) => physical[4..],
                    _ => null,
                };
                if (longPath is null || !string.Equals(volume, Path.GetPathRoot(longPath), StringComparison.OrdinalIgnoreCase)) return full;
                string remainder = full[ancestor.Length..].TrimStart(Path.DirectorySeparatorChar);
                if (remainder.Length != 0)
                {
                    int separator = remainder.IndexOf(Path.DirectorySeparatorChar);
                    string leaf = separator < 0 ? remainder : remainder[..separator];
                    try
                    {
                        if (opened.WindowsEntryName(leaf) is { } expanded)
                            remainder = separator < 0 ? expanded : expanded + remainder[separator..];
                    }
                    catch (IOException) { }
                }
                return FullPath(Path.Combine(longPath, remainder));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        }
        return full;
    }

    private static string FullPath(string path)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return OperatingSystem.IsWindows() && full.Length >= 2 && full[1] == ':'
            ? char.ToUpperInvariant(full[0]) + full[1..] : full;
    }

    internal static bool Matches(ProviderRegistry registry, RecordResponse resource, RepositoryObservation observation)
    {
        if (resource.Type != "resource" || !resource.Current) return false;
        if (resource.Envelope.ValueKind != JsonValueKind.Object || !resource.Envelope.TryGetProperty("body", out JsonElement body)
            || body.ValueKind != JsonValueKind.Object || Text(body, "kind") != "repository"
            || !body.TryGetProperty("location", out JsonElement location) || location.ValueKind != JsonValueKind.Object) return false;
        return registry.GuardDestinationProviders.Any(provider => provider.MatchesSource(location, observation.RootCommit, observation.Remote));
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
