// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Immutable;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Vericairn.Records.Hashing;
using Vericairn.Records.Types;

namespace Vericairn.Runtime.Workers;

/// <summary>
/// An installed worker adapter measures the harness boundary against worker-owned, controlled fixtures.
/// </summary>
internal interface IHarnessConfinementProbe
{
    bool RequiresObservedEvidence => false;
    string? ConfinementProblem => null;

    ConfinementProbeReport? ObserveConfinement(LaunchContext prepared, ConfinementProbeChallenge challenge);
}

internal sealed record ConfinementProbeChallenge(string Id, string Version, string Platform, ImmutableArray<string> Checks,
    string? PlantDirectory = null, IReadOnlyList<string>? Command = null);

internal enum ConfinementProbeOutcome { Unknown, Denied, Reached }

/// <summary>A denial is credited only where the same fixture is known reachable outside the tested boundary.</summary>
internal sealed record ConfinementProbeObservation(string Check, bool ControlReached, ConfinementProbeOutcome Outcome);

internal sealed record ConfinementProbeReport(string ChallengeId, IReadOnlyList<ConfinementProbeObservation> Observations, HarnessReach.ProbeEvidence? Evidence = null);

internal static class HarnessConfinementProbe
{
    internal static string Platform => RuntimeInformation.RuntimeIdentifier;

    internal static JsonObject? Measure(IAgentLauncher launcher, LaunchContext prepared, RunPreflight observed, JsonObject identity,
        string plantDirectory, IReadOnlyList<string> command)
    {
        ImmutableArray<string> checks = HarnessConfinementRecord.Checks(Platform);
        if (launcher is not IHarnessConfinementProbe adapter || checks.IsEmpty) return null;

        var challenge = new ConfinementProbeChallenge(Convert.ToHexString(RandomNumberGenerator.GetBytes(16)), observed.HarnessVersion, Platform, checks,
            plantDirectory, command);
        ConfinementProbeReport? report = adapter.ObserveConfinement(prepared, challenge);
        if (adapter.RequiresObservedEvidence && (report is null || !ContentHash.IsValid(report.Evidence?.Digest)
            || report.ChallengeId != challenge.Id || report.Observations.Count != checks.Length))
            return null;

        Dictionary<string, string> outcomes = checks.ToDictionary(check => check, _ => "unknown", StringComparer.Ordinal);
        if (report is not null && report.ChallengeId == challenge.Id && report.Observations.Count == checks.Length)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (ConfinementProbeObservation observation in report.Observations)
            {
                if (!outcomes.ContainsKey(observation.Check) || !seen.Add(observation.Check))
                {
                    return adapter.RequiresObservedEvidence ? null : HarnessConfinementRecord.Create(identity, Platform,
                        checks.ToDictionary(check => check, _ => "unknown", StringComparer.Ordinal));
                }
                outcomes[observation.Check] = observation.Outcome switch
                {
                    ConfinementProbeOutcome.Reached => "reachable",
                    ConfinementProbeOutcome.Denied when observation.ControlReached => "blocked",
                    _ => "unknown",
                };
            }
        }
        HarnessReach.ProbeEvidence? evidence = report?.Evidence;
        return HarnessConfinementRecord.Create(identity, Platform, outcomes, evidence is null ? null : new JsonObject
        {
            ["digest"] = evidence.Digest, ["file"] = evidence.Harness.OutsideFile, ["host"] = evidence.Harness.TestHost,
        });
    }

    internal static ConfinementProbeReport? ObserveReach(LaunchContext context, ConfinementProbeChallenge challenge,
        Func<IReadOnlyList<string>, string?> run)
    {
        if (challenge.PlantDirectory is null || challenge.Command is null) return null;
        HarnessReach.ProbeEvidence? evidence = HarnessReach.MeasureInHarness(challenge.PlantDirectory, context, challenge.Command, run);
        if (evidence is null || evidence.Control != new ReachMeasurement("readable", "reachable")
            || evidence.Harness == ReachMeasurement.Unknown) return null;

        // Shell reach is affirmative evidence. A shell denial does not prove the harness's built-in tools are denied.
        // The TCP test host represents its endpoint only, not Unix sockets, CLI execution, native key custodians or all network routes.
        var observations = challenge.Checks.Select(check => check switch
        {
            "reads" when evidence.Harness.OutsideFile == "readable" => new(check, true, ConfinementProbeOutcome.Reached),
            "network" when evidence.Harness.TestHost == "reachable" => new(check, true, ConfinementProbeOutcome.Reached),
            _ => new ConfinementProbeObservation(check, false, ConfinementProbeOutcome.Unknown),
        }).ToArray();
        return new(challenge.Id, observations, evidence);
    }
}
