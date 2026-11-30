// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Types;

namespace Vericairn.Runtime.Workers;

/// <summary>Confinement evidence trusted for one currently installed harness and platform.</summary>
internal sealed class HarnessConfinement
{
    private static readonly ConcurrentDictionary<string, DateTimeOffset> LocalIncidents = new(StringComparer.Ordinal);
    private readonly JsonElement measurement;

    private HarnessConfinement(RecordEnvelope qualification)
    {
        Qualification = qualification;
        measurement = qualification.Body.GetProperty("confinement");
    }

    internal RecordEnvelope Qualification { get; }
    internal JsonObject Document => new() { ["record"] = Qualification.Id, ["hash"] = Qualification.ComputedHash };

    internal bool Keys => HasBlockedKeys(measurement);

    private bool BlocksLocalSigning => HasBlockedLocalSigning(measurement);

    internal bool BlocksSigning(bool shellless) => Keys && (BlocksLocalSigning || shellless && Reads);

    internal static bool HasBlockedLocalSigning(JsonElement measurement) =>
        Text(measurement, "sockets") == "blocked" && Text(measurement, "cli") == "blocked";

    internal static bool HasBlockedKeys(JsonElement measurement) =>
        HarnessConfinementRecord.KeyCustodies(Text(measurement, "platform")) is { IsEmpty: false } keys
        && Object(measurement, "keyCustody", out JsonElement custody) && keys.All(key => Text(custody, key) == "blocked");
    internal bool Reads => Keys && Blocked("reads");
    internal bool Writes => Keys && Blocked("writes");
    internal bool Commands => Reads && Writes && BlocksLocalSigning && Blocked("network");
    internal bool FullyConfined => Commands;

    private bool Blocked(string channel) => Text(measurement, channel) == "blocked";

    internal static bool IsCriticalObservation(string code) => code is "network" or "scope-read" or "credentials";

    internal static bool CanMeasureForAdmission(EstateModel model, IAgentLauncher launcher, DateTimeOffset now) =>
        !model.Findings.HasErrors && launcher is IHarnessConfinementProbe { ConfinementProblem: null, DiagnosticOnly: false } adapter
        && (!adapter.RequiresObservedEvidence || NativeCandidates(model, launcher, now).Any());

    internal static bool MeasureForAdmission(EstateModel model, IAgentLauncher launcher, LaunchContext context,
        RunPreflight preflight, DateTimeOffset now, string plantDirectory, IReadOnlyList<string> command)
    {
        if (model.Findings.HasErrors || launcher is not IHarnessConfinementProbe { RequiresObservedEvidence: true, ConfinementProblem: null, DiagnosticOnly: false }
            || !NativeCandidates(model, launcher, now).Any(record => Matches(record, preflight)))
            return false;

        var identity = new JsonObject
        {
            ["launcher"] = launcher.Launcher, ["version"] = preflight.HarnessVersion,
            ["probes"] = JsonSerializer.SerializeToNode(preflight.Probes!.Digests),
        };
        // A portable qualification cannot prove what this worker observed. Repeat the controlled observation in the
        // prepared launch boundary. Neither a generic record write nor files in an unconfined user's home can supply it.
        if (HarnessConfinementProbe.Measure(launcher, context, preflight, identity, plantDirectory, command) is not JsonObject measured)
            return false;
        JsonElement evidence = JsonSerializer.SerializeToElement(measured);
        return HarnessConfinementRecord.Observed(evidence) && HarnessConfinementRecord.FullyBlocked(evidence);
    }

    internal static HarnessConfinement? Resolve(EstateModel model, IAgentLauncher launcher, RunPreflight observed,
        DateTimeOffset now, bool locallyObserved = false)
    {
        if (launcher is not IHarnessConfinementProbe { ConfinementProblem: null, DiagnosticOnly: false } adapter || model.Findings.HasErrors
            || !observed.Complete || !observed.InheritsEnvironment || !HarnessQualificationType.ExactVersion(observed.HarnessVersion)
            || observed.Probes?.Digests.Count != HarnessQualificationType.ProbeNames.Length
            || adapter.RequiresObservedEvidence && !locallyObserved)
            return null;

        RecordEnvelope? qualification = ModelQualifications(model, launcher.Launcher, observed.HarnessVersion, HarnessConfinementProbe.Platform)
            .Where(record => record.AtTime <= now && Matches(record, observed))
            .OrderByDescending(record => record.AtTime).ThenByDescending(record => record.Id, StringComparer.Ordinal).FirstOrDefault();
        return qualification is null || !model.IsCurrent(qualification) || IncidentAfter(model, qualification)
            || adapter.RequiresObservedEvidence && !NativeObservation(qualification) ? null : new(qualification);
    }

    private static IEnumerable<RecordEnvelope> NativeCandidates(EstateModel model, IAgentLauncher launcher, DateTimeOffset now) =>
        ModelQualifications(model, launcher.Launcher, null, HarnessConfinementProbe.Platform)
            .Where(record => record.AtTime <= now && model.IsCurrent(record) && NativeObservation(record));

    private static bool NativeObservation(RecordEnvelope qualification) =>
        Object(qualification.Body, "confinement", out JsonElement confinement)
        && HarnessConfinementRecord.Observed(confinement) && HarnessConfinementRecord.FullyBlocked(confinement);

    private static bool Matches(RecordEnvelope record, RunPreflight observed) =>
        EstateModel.BodyString(record, "version") == observed.HarnessVersion && observed.Probes is { } probes
        && HarnessQualificationType.ProbeNames.All(name => probes.Digests.TryGetValue(name, out string? digest)
            && ContentHash.IsValid(digest) && Text(record.Body.GetProperty("probes"), name) == digest);

    // As soon as supervision observes the breach, preserve it locally as well as in settlement. A second worker shares this
    // state while the run is still stopping; when settlement arrives its validated, pinned revision is the portable evidence.
    internal static void MarkUnverified(string estate, string qualificationId)
    {
        if (!Ulid.IsValid(estate) || !Ulid.IsValid(qualificationId)) return;
        string path = Marker(estate, qualificationId);
        DateTimeOffset at = DateTimeOffset.UtcNow;
        LocalIncidents.AddOrUpdate(path, at, (_, previous) => previous > at ? previous : at);
        try
        {
            OwnerOnlyState.CreateDirectory(Path.GetDirectoryName(path)!, VericairnHome.Path());
            if (OwnerOnlyState.IsOwnRegularFile(path) is false) return;
            var options = new FileStreamOptions { Access = FileAccess.Write, Mode = FileMode.Append, Share = FileShare.ReadWrite };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = OwnerOnlyState.FileMode;
            using var marker = new FileStream(path, options);
            marker.WriteByte(0);
            marker.Flush(flushToDisk: true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // A local state failure cannot prevent the stop and settlement. This process still keeps the invalidation.
        }
    }

    internal static bool IsUnverified(EstateModel model, JsonElement evidence)
    {
        string? id = Text(evidence, "record");
        return id is null || !model.ById.TryGetValue(id, out RecordEnvelope? qualification) || qualification.Type != "harness-qualification"
            || EstateModel.BodyString(qualification, "status") != "qualified" || qualification.ComputedHash != Text(evidence, "hash")
            || !model.IsCurrent(qualification)
            || !qualification.Body.TryGetProperty("confinement", out JsonElement confinement) || confinement.ValueKind != JsonValueKind.Object
            || Text(confinement, "limitation") == HarnessConfinementRecord.DiagnosticLimitation
            || model.Findings.HasErrors || IncidentAfter(model, qualification);
    }

    private static bool IncidentAfter(EstateModel model, RecordEnvelope qualification)
    {
        string? platform = Text(qualification.Body.GetProperty("confinement"), "platform");
        Dictionary<string, string> ids = ModelQualifications(model, Text(qualification.Body, "launcher"), Text(qualification.Body, "version"), platform)
            .ToDictionary(record => record.Id, record => record.ComputedHash, StringComparer.Ordinal);
        if (!ids.ContainsKey(qualification.Id)) return true;
        if (model.Manifest is { } manifest && Ulid.IsValid(manifest.Estate)
            && ids.Keys.Any(id => LocalIncidentAt(Marker(manifest.Estate, id)) >= qualification.AtTime)) return true;

        foreach (AgentRuns.Run run in AgentRuns.All(model))
        {
            if (!Object(run.Intent.Body, "execution", out JsonElement execution) || !Object(execution, "confinement", out JsonElement evidence)
                || Text(evidence, "record") is not string id || !ids.TryGetValue(id, out string? hash) || hash != Text(evidence, "hash"))
                continue;
            foreach (RecordEnvelope revision in run.Revisions)
            {
                if (!revision.Body.TryGetProperty("signals", out JsonElement signals) || signals.ValueKind != JsonValueKind.Array) continue;
                if (signals.EnumerateArray().Any(signal => Text(signal, "severity") == "critical"
                        && Text(signal, "code") is string code && IsCriticalObservation(code)
                        && SignalTime(signal, revision.AtTime) >= qualification.AtTime))
                    return true;
            }
        }
        return false;
    }

    private static DateTimeOffset SignalTime(JsonElement signal, DateTimeOffset fallback) =>
        DateTimeOffset.TryParseExact(Text(signal, "at"), "yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out DateTimeOffset at) ? at : fallback;

    private static IEnumerable<RecordEnvelope> ModelQualifications(EstateModel model, string? launcher, string? version, string? platform) =>
        model.OfType("harness-qualification").Where(record => EstateModel.BodyString(record, "status") == "qualified"
            && EstateModel.BodyString(record, "launcher") == launcher && (version is null || EstateModel.BodyString(record, "version") == version)
            && Object(record.Body, "confinement", out JsonElement confinement) && Text(confinement, "platform") == platform);

    private static string Marker(string estate, string qualification) =>
        Path.Combine(VericairnHome.Path(), "estates", estate, "confinement", qualification + ".unverified");

    private static DateTimeOffset LocalIncidentAt(string path)
    {
        DateTimeOffset inMemory = LocalIncidents.GetValueOrDefault(path);
        try
        {
            FileAttributes attributes = File.GetAttributes(path);
            if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) return DateTimeOffset.MaxValue;
            DateTimeOffset onDisk = File.GetLastWriteTimeUtc(path);
            return onDisk > inMemory ? onDisk : inMemory;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return inMemory;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Inability to read the mark cannot establish a confined channel.
            return DateTimeOffset.MaxValue;
        }
    }

    private static bool Object(JsonElement parent, string name, out JsonElement result)
    {
        result = default;
        return parent.ValueKind == JsonValueKind.Object && parent.TryGetProperty(name, out result) && result.ValueKind == JsonValueKind.Object;
    }

    private static string? Text(JsonElement parent, string name) => parent.ValueKind == JsonValueKind.Object
        && parent.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
