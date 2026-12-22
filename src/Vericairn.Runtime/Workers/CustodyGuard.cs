// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Types;

namespace Vericairn.Runtime.Workers;

/// <summary>
/// The custody precondition as a guard on launch (the estate's design/goals.md § 10). Whatever key a store of this machine holds for
/// the worker runs as can be used by that agent too. The worker checks every person's device, regardless of admission or
/// revocation, for a key it can use unattended. A device requiring its owner's presence can stay on the machine. The launch
/// guard also checks the machine's device inventory for keys this estate does not record.
/// </summary>
public static class CustodyGuard
{
    /// <summary>
    /// Why the worker may not launch, one reason per device: each device of the principals named (an operator, or the goal's sponsor)
    /// whose key a store here holds and can sign without its owner's presence. Empty when none can.
    /// </summary>
    public static IReadOnlyList<string> Refusals(EstateModel model, IEnumerable<(string Principal, string Role)> principals, IReadOnlyList<IDeviceKeyStore> stores, string user) =>
        Exposed(model, principals, stores, user).Select(e => e.Reason).ToList();

    /// <summary>
    /// The devices the guard finds exposed here, each by its identity with the reason in words: every device of the principals named
    /// whose key a store here holds and can sign without its owner's presence.
    /// </summary>
    public static IReadOnlyList<(string Device, string Reason)> Exposed(EstateModel model, IEnumerable<(string Principal, string Role)> principals, IReadOnlyList<IDeviceKeyStore> stores, string user)
    {
        ArgumentNullException.ThrowIfNull(stores);
        return Exposed(model, principals,
            (identity, requiresPresence) => stores.FirstOrDefault(store =>
                (!requiresPresence || !DeviceKeyStores.PresenceKinds.Contains(store.Kind)) && store.Has(identity))?.Kind, user);
    }

    internal static IReadOnlyList<(string Device, string Reason)> Exposed(
        EstateModel model, IEnumerable<(string Principal, string Role)> principals, Func<string, bool, string?> unattendedCustody, string user, Func<string, string, IEnumerable<string>>? locations = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(principals);
        var refusals = new List<(string Device, string Reason)>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string principal, string role) in principals)
        {
            if (!seen.Add(principal))
            {
                continue;
            }

            string name = model.CurrentPrincipal(principal) is RecordEnvelope record ? EstateModel.BodyString(record, "name") ?? principal : principal;
            foreach (RecordEnvelope device in model.Current("device").Where(d => EstateModel.BodyString(d, "principal") == principal).OrderBy(d => model.Chain(d)[0], StringComparer.Ordinal))
            {
                string identity = model.Chain(device)[0];
                bool requiresPresence = EstateModel.BodyString(device, "presence") == "required";
                string? kind = unattendedCustody(identity, requiresPresence);
                if (kind is null) continue;

                RecordEnvelope? admission = SignatureChecks.AdmissionOf(model, device);
                string admitted = admission is null ? "not admitted" : EstateModel.BodyString(admission, "status") ?? "admitted";
                string custody = EstateModel.BodyString(device, "presence") == "required"
                    ? $"its record requires its owner's presence, but this machine holds its key in {kind} custody, which cannot enforce it"
                    : $"this machine holds its key in {kind} custody without its owner's presence";
                string[] paths = locations?.Invoke(identity, kind).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray() ?? [];
                string location = paths.Length == 0 ? "" : " at " + string.Join(", ", paths.Select(path => $"'{path}'"));
                refusals.Add((identity, $"Device {identity} ({EstateModel.BodyString(device, "name") ?? "unnamed"}, {admitted}) of {name} ({principal}), {role}: {custody}{location}, so any process of the operating-system user {user}, the user the worker runs as, can sign with it, and the agent the worker would launch could sign as {name}. Rotate the key into custody that requires its owner's presence (vericairn devices rotate {identity} --custody secure-enclave --presence), or run the worker as an operating-system user that cannot read the key."));
            }
        }

        return refusals;
    }

    /// <summary>
    /// From 0.9.4 (ID-16): whether an agent run this machine's worker started is unsettled under this operating-system user, the agent
    /// condition of design/presence-sessions.md § 10 (decision 4): while one is, every exact entry of a presence session's list gets its own
    /// check and only kind entries share one, so an approval the person did not mean gives that run no batch of judgments. The worker runs
    /// an agent as the user it runs as, and keeps each run's observed state under that user's Vericairn home, so the runs found there are
    /// this user's: one counts until its settlement is recorded while its harness, or its worker before the harness starts, may still run.
    /// Anything that cannot be listed or read counts as under way. An agent the runtime did not start is not seen.
    /// </summary>
    public static bool UnsettledAgentRuns(string? home = null)
    {
        // Every read fails closed: an estates or runs directory, a run directory or a state that cannot be listed or read counts as a run
        // under way. Only a directory that is absent counts as no run.
        string estates = Path.Combine(home ?? VericairnHome.Path(), "estates");
        try
        {
            foreach (string estate in Directory.EnumerateDirectories(estates))
            {
                IEnumerable<string> runs;
                try
                {
                    runs = Directory.EnumerateDirectories(Path.Combine(estate, "runs")).ToList();
                }
                catch (DirectoryNotFoundException)
                {
                    continue;
                }

                foreach (string run in runs)
                {
                    if (UnderWay(Path.Combine(run, "state.json"))) return true;
                }
            }
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            return true;
        }

        return false;
    }

    private static bool UnderWay(string path)
    {
        RunObservedState? state;
        try
        {
            state = System.Text.Json.JsonSerializer.Deserialize<RunObservedState>(File.ReadAllBytes(path), Protocol.ProtocolJson.Options);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            // A run directory whose worker has not yet written its state, or one removed meanwhile: nothing runs from it.
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return true;
        }

        if (state is null) return true;
        if (state.Settled is not null) return false;
        if (state.ProcessId is not int harness) return Alive(state.Supervisor);
        bool linux = OperatingSystem.IsLinux();
        if (!DateTimeOffset.TryParse(state.LaunchedAt, System.Globalization.CultureInfo.InvariantCulture,
                System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out DateTimeOffset launched))
            return linux || Alive(state.Supervisor);
        if (!linux) return !RunProcesses.NativeProcessGone(harness, launched) || Alive(state.Supervisor);

        return RunProcesses.Boundary(state, launched) != ProcessJudgment.Gone ||
            RunProcesses.Supervisor(state, launched).Judgment != ProcessJudgment.Gone;
    }

    private static bool Alive(int processId)
    {
        if (processId <= 0) return false;
        try
        {
            using var process = System.Diagnostics.Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>Every person's devices count, regardless of the roles they hold.</summary>
    internal static IReadOnlyList<(string Principal, string Role)> GuardedPeople(EstateModel model, string agent) =>
        model.Current("principal").Where(principal => EstateModel.BodyString(principal, "kind") == "human")
            .Select(principal => model.Chain(principal)[0]).Where(identity => identity != agent).Order(StringComparer.Ordinal)
            .Select(identity => (identity, "a person of this estate")).ToArray();

    /// <summary>
    /// The principals whose devices the guard checks for a run of a goal: every operator, and the goal's sponsor; never the agent the
    /// run launches, whose own key its MCP server signs with.
    /// </summary>
    public static IReadOnlyList<(string Principal, string Role)> Guarded(EstateModel model, RecordEnvelope goal, string agent)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(goal);
        var guarded = new List<(string Principal, string Role)>();
        foreach (RecordEnvelope principal in model.Current("principal").Where(p => model.HasRole(model.Chain(p)[0], Roles.Operator)).OrderBy(p => model.Chain(p)[0], StringComparer.Ordinal))
        {
            guarded.Add((model.Chain(principal)[0], "an operator"));
        }

        if (EstateModel.BodyString(goal, "sponsor") is string sponsor)
        {
            guarded.Add((sponsor, "the sponsor of the goal the run is charged to"));
        }

        return guarded.Where(g => g.Principal != agent).ToList();
    }
}
