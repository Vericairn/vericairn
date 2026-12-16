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
            var (location, recorded) = LocateEnrollment(inventory, path);
            using var pinned = GitPushGuardHooks.PinCheckout(location);
            RepositoryObservation observation = adapter.Inspect(location.Root);
            RecordResponse[] matches = resourceId is null
                ? api.Records("resource").Where(resource => Matches(ProviderRegistry.Current, resource, observation)).ToArray()
                : NamedResource(api, resourceId) is { } named && Matches(ProviderRegistry.Current, named, observation) ? [named] : [];
            if (matches.Length != 1)
                return Failure(json, "guard.remote", matches.Length == 0 ? "The working tree does not match a current repository resource."
                    : "Several repository resources match this working tree. Specify a repository resource ID.");
            string current = matches[0].Id;
            string repository = Original(api, matches[0]);
            RepositoryClones.KnownClone[] verified = VerifiedEnrollmentRows(api, inventory, recorded, repository, observation);
            string? registration = verified.FirstOrDefault(row => row.Registered && row.Repository == current)?.Repository
                ?? verified.FirstOrDefault(row => row.Registered)?.Repository;
            if (registration is not null && registration != current)
            {
                // Only source enrollment can reconcile a superseded reservation and its provenance.
                if (recorded.Any(row => row.PendingEnrollment?.Registration == registration))
                    return Failure(json, "guard.unavailable", "A source enrollment is pending for an earlier resource revision. "
                        + "Run vericairn doctor for the verified recovery command.");
                GitPushGuardHooks.CheckInstall(location, root, repository, keepExisting, registration: current);
            }
            InstallGuard(inventory, root, repository, location, keepExisting, registration, () =>
            {
                if (registration is not null)
                    inventory.Register(registration, location.Root, repository, location.Identity, verified, retainPendingEnrollment: true);
            }, displaced: verified.Where(row => row.DisplacedRegistration).ToArray());
            return Report(json, "installed", repository, location.Root);
        }, readOnly: true);
    });

    internal static (GitPushGuardHooks.Location Location, RepositoryClones.KnownClone[] Recorded) LocateEnrollment(
        RepositoryClones.Inventory inventory, string path, Action? inspectUntracked = null)
    {
        IReadOnlyList<RepositoryClones.KnownClone> known = inventory.Known();
        RepositoryClones.KnownClone[] recorded = RecordedClones(path, known);
        string selected = SystemAliases(recorded.FirstOrDefault()?.Path ?? path);
        GitPushGuardHooks.Location location;
        try
        {
            bool legacy = recorded.Any(row => row.Registered || row.DisplacedRegistration)
                && recorded.All(row => row.Identity is null);
            location = legacy ? GitPushGuardHooks.LocateLegacyRegistration(selected) : GitPushGuardHooks.LocateExact(selected);
        }
        catch (ProviderRefusedException exception)
        {
            if (recorded.Length != 0) throw StaleClone(exception);
            // The source boundary may have a more specific refusal for a new checkout.
            inspectUntracked?.Invoke();
            throw;
        }
        if (location.LegacyRegistration is not null)
            recorded = [.. recorded, .. RecordedClones(location.Root, known)];
        if (recorded.Any(clone => clone.Identity is not null && clone.Identity != location.Identity)) throw StaleClone();
        return (location, recorded);
    }

    internal static RepositoryClones.KnownClone[] VerifiedEnrollmentRows(IEstateApi api, RepositoryClones.Inventory inventory,
        RepositoryClones.KnownClone[] recorded, string repository, RepositoryObservation observation)
    {
        var matching = new List<RepositoryClones.KnownClone>();
        foreach (RepositoryClones.KnownClone clone in recorded)
        {
            bool unbound = clone.DisplacedRegistration
                || (clone.Registered ? inventory.RegistrationIdentity(clone.Repository) : clone.Identity) is null;
            if (unbound && !clone.Registered && !clone.DisplacedRegistration)
                throw new ProviderRefusedException("guard.unavailable: " + MissingDisplacedProvenance);
            if (api.Record(clone.Repository) is not { Type: "resource" } row || Original(api, row) != repository)
            {
                if (unbound)
                    throw new ProviderRefusedException("guard.unavailable: the recorded path has an unverified registration for another repository. Verify that registration before changing its guard.");
                continue;
            }
            if (unbound && !MatchesProvenance(ProviderRegistry.Current, row, observation))
                throw new ProviderRefusedException($"guard.unavailable: the checkout does not match the recorded provenance of resource {row.Id}. "
                    + "Verify the original checkout and its Git administration before changing this registration.");
            if (clone.Registered || clone.DisplacedRegistration) matching.Add(clone);
        }
        return matching.ToArray();
    }

    internal static void InstallGuard(RepositoryClones.Inventory inventory, string root, string repository, GitPushGuardHooks.Location location,
        bool keepExisting, string? registration, Action publish, Action<string>? checkpoint = null,
        IReadOnlyList<RepositoryClones.KnownClone>? displaced = null)
    {
        IReadOnlyList<string> command = CommandLine();
        using var pinned = GitPushGuardHooks.PinCheckout(location);
        RequireNoRemoval(inventory, location, registration);
        if (!inventory.MatchesPendingGuardEnrollment(repository, location.Root, location.Identity, registration, keepExisting))
            throw new ProviderRefusedException("guard.unavailable: a different guard enrollment is pending at the recorded checkout. "
                + "Retry the original enrollment with the same resource and options.");
        GitPushGuardHooks.CheckInstall(location, root, repository, keepExisting, registration: registration);
        inventory.TrackGuard(repository, location.Root, location.Identity, enrollmentPending: true, registration: registration, keepExisting: keepExisting);
        checkpoint?.Invoke("inventory-pending");
        GitPushGuardHooks.Install(location, root, repository, command, keepExisting, () =>
        {
            using var current = GitPushGuardHooks.PinCheckout(location);
            publish();
        }, checkpoint, registration);
        // Preserve the original resource and consent until the hook journal has settled.
        using var migrated = displaced?.Count > 0 ? GitPushGuardHooks.PinCheckout(location) : null;
        inventory.CompleteGuardEnrollment(repository, location.Root, location.Identity, registered: registration is not null, displaced ?? []);
    }

    internal static void RequireNoRemoval(RepositoryClones.Inventory inventory, GitPushGuardHooks.Location location, string? registration)
    {
        try { inventory.RequireNoRemoval(location.Root, location.Identity, registration); }
        catch (InvalidOperationException exception)
        {
            throw new ProviderRefusedException("guard.unavailable: finish the pending guard removal before enrolling this checkout.", exception);
        }
    }

    internal int Remove(string root, string? resourceId, string path, bool json) => Run(json, () => context.WithApi(root, api =>
    {
        string estate = api.Health().Estate;
        using RepositoryClones.Inventory inventory = RepositoryClones.OpenInventory(estate);
        var matches = RecordedClones(path, inventory.RemovalRows())
            .Select(clone => (Clone: clone, Repository: api.Record(clone.Repository) is { Type: "resource" } row ? Original(api, row) : clone.Repository))
            .ToArray();
        string[] repositories = matches.Select(match => match.Repository).Distinct(StringComparer.Ordinal).ToArray();
        string? repository = resourceId is null
            ? repositories.Length == 1 ? repositories[0] : null
            : api.Record(resourceId) is { Type: "resource" } requested ? Original(api, requested) : null;
        if (repository is null || !repositories.Contains(repository, StringComparer.Ordinal))
            return Failure(json, "guard.unavailable", "This clone is not known for that repository. Specify the tracked clone path and repository resource ID.");

        RepositoryClones.KnownClone[] selected = matches.Where(match => match.Repository == repository).Select(match => match.Clone).ToArray();
        string clonePath = RemoveGuard(inventory, root, repository, selected);
        return Report(json, "removed", repository, clonePath);
    }, readOnly: true));

    internal static string RemoveGuard(RepositoryClones.Inventory inventory, string root, string repository,
        IReadOnlyList<RepositoryClones.KnownClone> selected, Action? beforeInventoryWrite = null)
    {
        // Use the recorded spelling after selection. Resolve a live checkout only when the inventory row has been chosen.
        string clonePath = selected[0].Path;
        string checkout = SystemAliases(clonePath);
        if (!RecordedPathExists(checkout))
            throw new ProviderRefusedException($"guard.unavailable: the recorded clone is absent at {clonePath}. "
                + "The clone must be present at that root to verify its checkout and Git administration before removal. Its inventory entry stays tracked for recovery.");
        GitPushGuardHooks.Location location;
        try { location = GitPushGuardHooks.LocateExact(checkout); }
        catch (ProviderRefusedException exception) { throw StaleClone(exception); }
        string[] identities = selected.Select(clone => clone.Identity).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        if (identities.Length != 1 || identities[0] != location.Identity)
            throw StaleClone();
        if (selected.Any(clone => clone.EnrollmentPending))
            throw new ProviderRefusedException("guard.unavailable: guard enrollment is pending. Finish the verified enrollment before removing its guard.");
        string? evidence = inventory.RemovalEvidence(clonePath, selected);
        GitPushGuardHooks.Remove(location, root, repository, evidence,
            intent => inventory.BeginRemoval(clonePath, selected, location.Identity, intent), Finish);
        return clonePath;

        void Finish()
        {
            beforeInventoryWrite?.Invoke();
            GitPushGuardHooks.Location current;
            try { current = GitPushGuardHooks.LocateExact(SystemAliases(clonePath)); }
            catch (ProviderRefusedException exception) { throw StaleClone(exception); }
            if (current.Identity != location.Identity) throw StaleClone();
            using var pinned = GitPushGuardHooks.PinCheckout(current);
            inventory.FinishRemoval(clonePath, selected);
        }
    }

    internal static bool RecordedCloneIsAbsent(string path)
    {
        try { return !RecordedPathExists(SystemAliases(path)); }
        catch (Exception exception) when (exception is ProviderRefusedException or ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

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
        if (AmbiguousSpelling(path))
            throw new ProviderRefusedException("guard.unavailable: the clone path has ambiguous components. Use the recorded path directly.");
        string full = FullPath(path);
        known = known.Where(clone => !AmbiguousSpelling(clone.Path)).ToArray();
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

    private static bool AmbiguousSpelling(string path)
    {
        if (!OperatingSystem.IsWindows()) return path.Split('/').Contains("..", StringComparer.Ordinal);
        if (Path.IsPathRooted(path) && !Path.IsPathFullyQualified(path)) return true;
        string root = Path.GetPathRoot(path) ?? string.Empty;
        return path[root.Length..].Split(['/', '\\']).Any(component =>
            component.Length != 0 && component != "." && component[^1] is '.' or ' ');
    }

    private static string FullPath(string path)
    {
        string full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        return OperatingSystem.IsWindows() && full.Length >= 2 && full[1] == ':'
            ? char.ToUpperInvariant(full[0]) + full[1..] : full;
    }

    internal const string PendingSourceProvenanceRecovery = "Guard enrollment is pending. Verify the original checkout and Git administration, "
        + "and have the resource owner reconcile the current resource in the original lineage with the checkout's recorded provenance before resuming.";

    internal const string MissingDisplacedProvenance = "the unbound guarded row has no recorded registration revision. "
        + "Recover its original registration before changing its guard.";

    internal static string SourceEnrollmentCommand(string resource, bool keepExisting)
        => $"vericairn sources clone <recorded-path> --resource {resource}" + (keepExisting ? " --keep-existing" : string.Empty);

    internal static bool Matches(ProviderRegistry registry, RecordResponse resource, RepositoryObservation observation)
        => resource.Current && MatchesProvenance(registry, resource, observation);

    internal static bool MatchesProvenance(ProviderRegistry registry, RecordResponse resource, RepositoryObservation observation)
        => resource.Type == "resource" && resource.Envelope.ValueKind == JsonValueKind.Object
            && resource.Envelope.TryGetProperty("body", out JsonElement body) && MatchesProvenance(registry, body, observation);

    internal static bool MatchesProvenance(ProviderRegistry registry, JsonElement body, RepositoryObservation observation)
    {
        if (body.ValueKind != JsonValueKind.Object || Text(body, "kind") != "repository"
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
        => api.Record(resourceId) is { Type: "resource" } record ? CurrentResource(api, record) : null;

    internal static RecordResponse? CurrentResource(IEstateApi api, RecordResponse record)
    {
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
