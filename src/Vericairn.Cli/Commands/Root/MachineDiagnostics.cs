// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using Vericairn.Adapters.Git;
using Vericairn.Daemon;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Processes;
using Vericairn.Records.Signing;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;
using Vericairn.Sdk;
using static Vericairn.Cli.CommandContext;

namespace Vericairn.Cli;

internal sealed class MachineDiagnostics(CommandContext context)
{
    /// <summary>One probe's finding: its state (present, missing, unavailable or not-applicable), its value and the rest of its report line.</summary>
    internal sealed record Probe(string State, string? Value, string? Detail);

    internal sealed record GuardProbe(string? Repository, string? Path, bool Registered, string State, string Detail);

    public int Doctor(string root, bool json, IReadOnlyDictionary<string, string> launcherSettings, bool repairGuard = false)
    {
        string version = CommandContext.VersionText();
        string? git = Tool("git", "--version");
        string? dotnet = Tool("dotnet", "--version");
        bool estate = IsEstate(root);
        string full = Path.GetFullPath(root);
        EstateManifest? manifest = estate ? EstateManifest.Load(root, new FindingList()) : null;
        long? format = manifest?.RecordFormat;
        List<GuardProbe> guards = manifest is null ? [] : Guard(root, manifest.Estate, repairGuard);
        string custodyWithoutEnclave = DeviceKeyStores.Default(enclave: false).Kind;
        string platformCustody = custodyWithoutEnclave;
        Probe enclave = new("not-applicable", null, null);
        Probe helper = new("not-applicable", null, null);
        if (OperatingSystem.IsMacOS())
        {
            string? path = SecureEnclaveCustody.HelperPath();
            bool? available = SecureEnclaveKeyStore.Probe(path);
            if (available is not false) platformCustody = SecureEnclaveCustody.Kind;
            enclave = Enclave(available, path is not null);
            EnclaveHelperReport? report = available is null ? EnclaveHelperReport.FailedAvailability
                : path is null ? null : EnclaveHelperCheck.Ask(path);
            helper = Helper(report, EnclaveHelperCheck.CommandLineVersion);
        }

        string custody = format is < 2 ? custodyWithoutEnclave : platformCustody;
        bool custodyUnavailable = custody == SecureEnclaveCustody.Kind && helper.State == "unavailable";
        string custodyDetail = format is < 2
            ? $"the default for this estate, at record format {format}, which cannot name the Secure Enclave; {platformCustody} once it is at format 2"
            : custodyUnavailable
                ? $"default custody unavailable until the {SecureEnclaveCustody.HelperName} from this command line's release archive is beside it"
                : "default on this platform";
        Probe presence = Presence(root, estate);
        Probe claudeCode = ClaudeVersion(root, estate, launcherSettings);
        string records = string.Join(", ", RecordFormats.Reads);
        string writes = $"writes an estate's own format, at most {RecordFormats.Current}";
        (string? sqlite, string? searchProblem) = Vericairn.Runtime.Search.SearchEngine.Probe();
        string search = $"keyword index {Records.Search.SearchSelections.KeywordMethod} on SQLite {sqlite} with FTS5";
        List<string> state = StateProblems(root).ToList();
        DaemonEndpoint? endpoint = estate ? DaemonHost.Discover(root) : null;
        bool serving = endpoint is not null && context.IsAlive(endpoint);
        string? daemonDetail = serving
            ? $"serves this estate since {endpoint!.StartedAt} ({endpoint.Kind}{(endpoint.Loopback is null ? string.Empty : ", loopback " + endpoint.Loopback.Port)})"
            : null;

        if (json)
        {
            // The same facts as the report, under stable names; a release notice still goes to standard error.
            var result = new SortedDictionary<string, object>(StringComparer.Ordinal)
            {
                ["version"] = new Probe("present", version, null),
                ["runtime"] = new Probe("present", $".NET {Environment.Version}", $"{RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})"),
                ["git"] = git is null ? new Probe("missing", null, "not found on PATH") : new Probe("present", git, null),
                ["dotnet"] = dotnet is null ? new Probe("missing", null, "not found on PATH (needed only to build from source)") : new Probe("present", dotnet, null),
                ["estate"] = estate ? new Probe("present", full, "manifest present") : new Probe("missing", full, $"not an estate root (no {EstateLayout.ManifestPath})"),
                ["custody"] = new Probe(custodyUnavailable ? "unavailable" : "present", custodyUnavailable ? null : custody, $"{custodyDetail}; per-user state at {VericairnHome.Path()}"),
                ["enclave"] = enclave,
                ["helper"] = helper,
                ["presence"] = presence,
                ["claudeCode"] = claudeCode,
                ["records"] = new Probe("present", records, writes),
                ["search"] = searchProblem is null ? new Probe("present", search, null) : new Probe("unavailable", null, searchProblem),
                ["daemon"] = !estate ? new Probe("not-applicable", null, null)
                    : serving ? new Probe("present", endpoint!.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture), daemonDetail)
                    : new Probe("missing", null, "commands run the embedded runtime"),
                ["guard"] = guards,
                ["stateWarnings"] = state,
            };
            context.Output.WriteLine(JsonSerializer.Serialize(result, ProtocolJson.Options));
            return Clean;
        }

        context.Output.WriteLine($"vericairn {version}");
        context.Output.WriteLine($"runtime   .NET {Environment.Version} on {RuntimeInformation.OSDescription} ({RuntimeInformation.OSArchitecture})");
        context.Output.WriteLine($"git       {git ?? "not found on PATH"}");
        context.Output.WriteLine($"dotnet    {dotnet ?? "not found on PATH (needed only to build from source)"}");
        context.Output.WriteLine(estate ? $"estate    {full} (manifest present)" : $"estate    {full} is not an estate root (no {EstateLayout.ManifestPath})");
        context.Output.WriteLine($"custody   {custody} ({custodyDetail}); per-user state at {VericairnHome.Path()}");
        if (OperatingSystem.IsMacOS())
        {
            context.Output.WriteLine(EnclaveLine(enclave));
            context.Output.WriteLine("helper    " + helper.Detail);
            context.Output.WriteLine("presence  " + presence.Detail);
        }
        context.Output.WriteLine($"records   reads record formats {records}; {writes}");
        context.Output.WriteLine(searchProblem is null ? $"search    {search}" : $"search    keyword index unavailable: {searchProblem}");
        foreach (string problem in state)
        {
            context.Output.WriteLine($"state     {problem}");
        }

        if (estate)
        {
            context.Output.WriteLine(serving ? $"daemon    process {endpoint!.ProcessId} {daemonDetail}" : "daemon    none; commands run the embedded runtime");
        }

        foreach (GuardProbe guard in guards)
            context.Output.WriteLine($"guard     {(guard.State == "present" ? guard.State : "warning " + guard.State)} {guard.Path} {guard.Repository} ({guard.Detail})");

        if (claudeCode.State != "not-applicable")
            context.Output.WriteLine("claude    " + claudeCode.Detail);
        return Clean;
    }

    private static List<GuardProbe> Guard(string root, string estate, bool repair)
    {
        IReadOnlyList<RepositoryClones.KnownClone> known;
        try { known = RepositoryClones.Known(estate); }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            return [new(null, null, false, "unavailable", "the machine's clone inventory could not be read")];
        }
        if (known.Count == 0) return [];

        EstateModel? model = null;
        try
        {
            using EstateService reader = EstateService.OpenReadOnly(root);
            model = reader.Session.Load();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException
            or ArgumentException or ProviderRefusedException or System.Data.Common.DbException)
        {
            // A missing estate view must still leave every known clone visible in the report.
        }

        IReadOnlyList<string>? command = null;
        try { command = GuardManagement.CommandLine(); }
        catch (ProviderRefusedException) { }

        string Original(string repository) => model is not null && model.ById.TryGetValue(repository, out RecordEnvelope? resource)
            ? model.Chain(resource)[0] : repository;
        var currentResources = model?.Current("resource").ToLookup(resource => Original(resource.Id), StringComparer.Ordinal);
        var declarations = model?.Current("product").SelectMany(product => ProductChanges.Read(product.Body) ?? [])
            .ToLookup(declaration => Original(declaration.Repository), StringComparer.Ordinal);
        using RepositoryClones.Inventory? inventory = repair && model is not null ? TryOpenInventory(estate) : null;
        var guards = new List<GuardProbe>();
        foreach (var clone in (inventory?.Known() ?? known).GroupBy(clone => (Repository: Original(clone.Repository), clone.Path)))
        {
            string repository = clone.Key.Repository;
            string path = clone.Key.Path;
            string[] identities = clone.Select(row => row.Identity).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
            bool registered = clone.Any(row => row.Registered);
            RecordEnvelope? currentResource = currentResources?[repository].SingleOrDefault();
            string resource = currentResource?.Id ?? repository;
            RepositoryClones.KnownClone[] pending = clone.Where(row => row.EnrollmentPending).ToArray();
            GitPushGuardHooks.Finding finding = GuardManagement.RecordedCloneIsAbsent(path)
                ? new("unavailable", pending.Length == 0 ? "the recorded clone is absent"
                    : "the recorded clone is absent. Restore the original checkout and Git administration at this path before resuming enrollment.")
                : clone.Any(row => row.RemovalPending)
                    ? new("missing", "guard removal is pending. Retry vericairn changes guard --remove at the recorded path.")
                : pending.Length > 1 ? new("unavailable", "the clone inventory has conflicting pending enrollments")
                : pending.Length == 1 ? PendingGuard(root, repository, pending[0], model, currentResource)
                : command is null ? new("unavailable", "the current command line's launch path is unknown")
                : identities.Length != 1 ? UnboundGuard(path, resource, registered, clone.Any(row => row.DisplacedRegistration), identities.Length)
                : GitPushGuardHooks.Probe(path, root, repository, command, inventory is not null, identities[0]);
            string? off = declarations?[repository].Select(GuardOffReason).OfType<string>().FirstOrDefault();
            string detail = off is null ? finding.Detail
                : $"guard.state is declared off ({SecretShapes.RedactOutput(off)}). The hook is {finding.State} ({finding.Detail}). The declaration takes effect with CODE-99.";
            if (repair && model is not null && inventory is null && finding.State != "present")
                detail += " Repair could not acquire the clone inventory lock.";
            guards.Add(new(repository, path, registered, off is null ? finding.State : "off", detail));
        }
        return guards;
    }

    private static GitPushGuardHooks.Finding PendingGuard(string root, string repository,
        RepositoryClones.KnownClone clone, EstateModel? model, RecordEnvelope? current)
    {
        if (clone.PendingEnrollment is not { Registration: { } registration } pending)
            return new("missing", "guard enrollment is pending. Rerun the same verified enrollment at the recorded path.");
        if (current is null || model is null || !model.Chain(current).Contains(registration, StringComparer.Ordinal)
            || !model.ById.TryGetValue(registration, out RecordEnvelope? original) || original.Type != "resource")
            return new("missing", GuardManagement.PendingSourceProvenanceRecovery);

        try
        {
            GitPushGuardHooks.Location location = GitPushGuardHooks.LocateExact(clone.Path);
            using var pinned = GitPushGuardHooks.PinCheckout(location);
            if (location.Identity != clone.Identity || CommandProviders.SourceAdapter is not { } adapter)
                return new("unavailable", GuardManagement.PendingSourceProvenanceRecovery);
            RepositoryObservation observation = adapter.Inspect(location.Root);
            var registry = ProviderRegistry.Current;
            if (!GuardManagement.MatchesProvenance(registry, original.Body, observation)
                || !GuardManagement.MatchesProvenance(registry, current.Body, observation))
                return new("missing", GuardManagement.PendingSourceProvenanceRecovery);
            _ = GuardManagement.CommandLine();
            GitPushGuardHooks.CheckInstall(location, root, repository, pending.KeepExisting, registration);
            return new("missing", "Guard enrollment is pending. Resume with "
                + GuardManagement.SourceEnrollmentCommand(current.Id, pending.KeepExisting) + ".");
        }
        catch (ProviderRefusedException exception)
        {
            return new("missing", "Guard enrollment is pending. Resolve the checkout or hook verification failure before resuming. "
                + SecretShapes.RedactOutput(exception.Message));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            return new("unavailable", GuardManagement.PendingSourceProvenanceRecovery);
        }
    }

    private static RepositoryClones.Inventory? TryOpenInventory(string estate)
    {
        try { return RepositoryClones.OpenInventory(estate); }
        catch (Exception exception) when (exception is IOException or JsonException or UnauthorizedAccessException or InvalidOperationException)
        {
            return null;
        }
    }

    private static GitPushGuardHooks.Finding UnboundGuard(string path, string resource, bool registered, bool displaced, int identities)
    {
        if (identities > 1) return new("unavailable", "the clone inventory has conflicting checkout identities");
        if (!registered && !displaced) return new("unavailable", GuardManagement.MissingDisplacedProvenance);
        string recovery = registered
            ? GuardManagement.SourceEnrollmentCommand(resource, keepExisting: false)
                + ". If the recorded path is inside the checkout, use that path to verify and register its containing root."
            : $"vericairn changes guard --install <recorded-path> --repository {resource}."
                + " Use the recorded path, including an inside-tree path, to verify the checkout against its original registration.";
        return new(Directory.Exists(path) ? "missing" : "unavailable",
            "the clone inventory has no verified checkout identity. Re-enroll the recorded path with " + recovery);
    }

    private static string? GuardOffReason(ProductChangeDeclaration declaration)
    {
        if (!declaration.Entry.TryGetProperty("settings", out JsonElement settings)
            || !settings.TryGetProperty("guard", out JsonElement guard)
            || !guard.TryGetProperty("state", out JsonElement state) || state.GetString() != "off"
            || !declaration.Entry.TryGetProperty("relaxations", out JsonElement relaxations)) return null;
        foreach (JsonElement relaxation in relaxations.EnumerateArray())
            if (relaxation.GetProperty("setting").GetString() == "guard.state")
                return relaxation.GetProperty("reason").GetString();
        return null;
    }

    private static Probe ClaudeVersion(string root, bool estate, IReadOnlyDictionary<string, string> settings)
    {
        const string name = "claude-code";
        IAgentLauncher? launcher = ProviderRegistry.Current.Launcher(name);
        if (launcher is null) return new("not-applicable", null, null);
        try
        {
            var worker = new WorkerConfigurationStore();
            if (settings.Count == 0 && worker.Read(launcher) is null && !worker.HasClaudeSetupToken())
                return new("not-applicable", null, "Claude Code worker is unconfigured");
            var environment = WorkerEnvironment.Build(WorkerEnvironment.Current(), launcher.EnvironmentNames);
            if (launcher.ProbeVersion(settings, environment) is not { } observation)
                return new("unavailable", null, "the Claude Code version could not be established");

            using EstateService? reader = estate ? EstateService.OpenReadOnly(root) : null;
            HarnessVersionComparison version = reader is null
                ? HarnessAdmission.CompareVersions(null, name, observation.InstalledVersion, observation.ShippedVersion)
                : reader.CompareHarnessVersion(name, observation);
            string detail = $"installed version {version.Installed}, qualified version {version.Qualified}";
            if (!version.Matches)
            {
                detail += ". Run " + WorkerQualifyCommand.RecordCommand(name);
                if (settings.ContainsKey("command")) detail += " with the same --setting command override.";
            }
            return new(version.Matches ? "present" : "unavailable", version.Installed, detail);
        }
        catch (Exception exception) when (exception is ProviderRefusedException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return new("unavailable", null, "the Claude Code version check could not be completed");
        }
    }

    /// <summary>
    /// The enclave probe on a Mac: present when the helper reports a Secure Enclave available to this process; otherwise unavailable,
    /// because the helper is not beside the command line or because it reports no Secure Enclave available to this process, which
    /// describes the context the probe ran in, not the machine. The enrollment troubleshooting guide quotes each line (DOCS-45). From
    /// 0.9.5 <paramref name="available"/> is null for a helper that failed its availability check, which is reported without its path.
    /// </summary>
    internal static Probe Enclave(bool? available, bool helper) => available switch
    {
        true => new("present", "secure-enclave", "Secure Enclave custody available (record format 2): a person's device asks for Touch ID or the login password at every signature unless it is created with --presence false; an agent's never asks"),
        null => new("unavailable", null, $"the {SecureEnclaveCustody.HelperName} helper beside the command line {EnclaveHelperReport.FailedAvailability.Description}"),
        false => new("unavailable", null, helper ? "no Secure Enclave available to this process" : $"no {SecureEnclaveCustody.HelperName} helper beside the command line"),
    };

    /// <summary>
    /// From 0.9.5 (FIX-169): the helper probe on a Mac, from what the helper beside the command line answered when asked its version: its
    /// version beside the command line's, present when the command line signs through it, unavailable when it is refused, and a mismatch
    /// flagged when it is older, newer or does not serve a command the command line calls; missing without a helper.
    /// </summary>
    internal static Probe Helper(EnclaveHelperReport? report, string commandLine) => report switch
    {
        null => new("missing", null, $"no {SecureEnclaveCustody.HelperName} helper beside the command line"),
        { Refused: true } => new("unavailable", report.Version, report.Doctor(commandLine)),
        _ => new("present", report.Version, report.Doctor(commandLine)),
    };

    /// <summary>The report's enclave line for a probe on a Mac.</summary>
    internal static string EnclaveLine(Probe enclave) =>
        enclave.State == "present" ? "enclave   " + enclave.Detail : $"enclave   Secure Enclave custody unavailable ({enclave.Detail})";

    /// <summary>
    /// From 0.9.4 (ID-16): whether presence sessions may open here, and why not (design/presence-sessions.md §§ 10 and 11): present with
    /// "sessions" when this release build's signed helper may open them on this macOS version, unavailable with "per-signature" and the
    /// reason otherwise; the estate's charter policy, the owners' settings file and, in a release build, this process's .NET diagnostics
    /// channel follow. Not applicable off macOS, where every signature with a presence key keeps its own check.
    /// </summary>
    private static Probe Presence(string root, bool estate)
    {
        if (!OperatingSystem.IsMacOS()) return new("not-applicable", null, null);
        string? off = Vericairn.Runtime.Service.EstateService.PresenceSessionsOff();
        var notes = new List<string>();
        if (estate)
        {
            try
            {
                using var reader = Vericairn.Runtime.Service.EstateService.OpenReadOnly(root);
                notes.Add(reader.EstatePresencePolicy() switch
                {
                    null => "the estate's charter states no presence policy (per-action)",
                    "per-action" => "the estate's charter asks per-action presence",
                    "per-signature" => "the estate's charter asks per-signature presence, so every signature asks its own check",
                    _ => "the estate's charter states a presence policy that is neither per-signature nor per-action, so every signature asks its own check",
                });
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
            {
                notes.Add("the estate's charter could not be read");
            }
        }

        if (File.Exists(PresenceSettings.PathOf())) notes.Add($"device owners' settings in {PresenceSettings.FileName} may ask one check per signature");
        PresenceSessionBuild build = PresenceSessionBuild.Current;
        if (build.Release) notes.Add(PresenceSessionBuild.DiagnosticsHere.Describe());
        string tail = notes.Count == 0 ? string.Empty : "; " + string.Join("; ", notes);
        return off is null
            ? new("present", "sessions", $"presence sessions on: one check for an action's announced list, at most 300 s, at most 16 judgments to a check{tail}")
            : new("unavailable", "per-signature", $"presence sessions off because {off}; every signature with a presence key asks its own check{tail}");
    }

    // The per-user state, the estate's live store directory and its database, when they exist: one that cannot be made owner-only is
    // named, once for its filesystem. Nothing is said when they are owner-only.
    private static IEnumerable<string> StateProblems(string root)
    {
        var paths = new List<string> { VericairnHome.Path() };
        if (IsEstate(root) && EstateManifest.Load(root, new FindingList()) is { } manifest)
        {
            string database = EstateLocations.LiveStorePath(Path.GetFullPath(root), manifest.Estate, manifest.Profile);
            paths.Add(Path.GetDirectoryName(database)!);
            paths.Add(database);
        }

        var named = new List<string>();
        foreach (string path in paths.Where(p => Directory.Exists(p) || File.Exists(p)))
        {
            if (OwnerOnlyState.Restriction(path) is not (string subject, string problem)
                || named.Any(known => subject == known || subject.StartsWith(known + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
            {
                continue;
            }

            named.Add(subject);
            yield return problem;
        }
    }

    private static string? Tool(string tool, string argument)
    {
        try
        {
            using var process = ProgramPath.Start(new ProcessStartInfo(tool) { ArgumentList = { argument }, RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false });
            if (process is null)
            {
                return null;
            }

            string output = process.StandardOutput.ReadToEnd().Trim();
            process.WaitForExit(10_000);
            return process.ExitCode == 0 ? output.Split('\n')[0] : null;
        }
        catch (Exception exception) when (exception is System.ComponentModel.Win32Exception or IOException or InvalidOperationException)
        {
            return null;
        }
    }
}
