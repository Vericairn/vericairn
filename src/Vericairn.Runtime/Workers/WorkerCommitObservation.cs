// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Types;

namespace Vericairn.Runtime.Workers;

/// <summary>Binds a commit this worker created to the exact locally settled run. An audited range alone establishes no clean-run coverage.</summary>
internal static class WorkerCommitObservation
{
    internal static bool Eligible(EstateModel model, RecordEnvelope intent)
    {
        JsonElement execution = RunExposure.Child(intent.Body, "execution");
        JsonElement qualification = RunExposure.Child(execution, "confinement");
        JsonElement exposure = RunExposure.Child(execution, "exposure");
        JsonElement facts = RunExposure.Child(exposure, "facts");
        if (intent.Format < 3 || RunExposure.Text(execution, "toolSet") != "edit" || facts.ValueKind != JsonValueKind.Array
            || qualification.ValueKind != JsonValueKind.Object || HarnessConfinement.IsUnverified(model, qualification)
            || RunExposure.Text(qualification, "record") is not string id || !model.ById.TryGetValue(id, out RecordEnvelope? qualifying)
            || !model.IsCurrent(qualifying) || qualifying.AtTime > intent.AtTime
            || EstateModel.BodyString(qualifying, "launcher") != EstateModel.BodyString(intent, "provider")
            || EstateModel.BodyString(qualifying, "version") != RunExposure.Text(execution, "harnessVersion")
            || !QualifiedEdits(qualifying)
            || RunExposure.Items(RunExposure.Child(intent.Body, "evidence")).Any(item =>
                RunExposure.Text(item, "summary")?.StartsWith("A workspace setup command configured on the machine ", StringComparison.Ordinal) == true))
            return false;
        return RunExposure.Items(facts).Any(fact => RunExposure.Text(fact, "kind") == "holds"
                && RunExposure.Text(fact, "name") == "same-user file reach" && RunExposure.Text(fact, "state") == "absent"
                && RunExposure.Text(fact, "source") == qualifying.Reference.ToString())
            && RunExposure.Items(facts).Any(fact => RunExposure.Text(fact, "kind") == "reads")
            && RunExposure.Items(facts).Any(fact => RunExposure.Text(fact, "kind") == "sends")
            && RunExposure.Items(facts).All(fact => RunExposure.Text(fact, "kind") is not ("reads" or "sends")
                || RunExposure.Text(fact, "state") == "absent");
    }

    private static bool QualifiedEdits(RecordEnvelope qualification)
    {
        JsonElement confinement = RunExposure.Child(qualification.Body, "confinement");
        JsonElement custody = RunExposure.Child(confinement, "keyCustody");
        return RunExposure.Text(confinement, "platform") == HarnessConfinementProbe.Platform
            && RunExposure.Text(confinement, "reads") == "blocked" && RunExposure.Text(confinement, "writes") == "blocked"
            && HarnessConfinementRecord.KeyCustodies(HarnessConfinementProbe.Platform) is { IsEmpty: false } keys
            && keys.All(key => RunExposure.Text(custody, key) == "blocked");
    }

    private sealed record Receipt(string Run, string Settlement, string Hash);

    internal static void Remember(string estate, string run, RecordWritten settlement, string commit)
    {
        if (!Ulid.IsValid(estate) || !Ulid.IsValid(run) || !Ulid.IsValid(settlement.Id)
            || !Patterns.GitObjectId.IsMatch(commit) || !ContentHash.IsValid(settlement.Hash)) return;
        string path = PathFor(estate, commit);
        try
        {
            OwnerOnlyState.CreateDirectory(Path.GetDirectoryName(path)!, VericairnHome.Path());
            string temporary = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                OwnerOnlyState.WriteAllBytes(temporary, JsonSerializer.SerializeToUtf8Bytes(new Receipt(run, settlement.Id, settlement.Hash)));
                File.Move(temporary, path);
            }
            finally
            {
                File.Delete(temporary);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Without a complete receipt, the commit remains uncovered.
        }
    }

    internal static RecordEnvelope? Find(EstateModel model, IReadOnlySet<string> lineage, WorkspaceHistory history, string commit)
    {
        if (model.Manifest is not { } manifest || !Ulid.IsValid(manifest.Estate) || !Patterns.GitObjectId.IsMatch(commit)
            || !history.Parents.TryGetValue(commit, out IReadOnlyList<string>? parents) || parents.Count != 1)
            return null;
        string path = PathFor(manifest.Estate, commit);
        try
        {
            var file = new FileInfo(path);
            if (!file.Exists || file.Length > 1024 || OwnerOnlyState.IsOwnRegularFile(path) == false
                || file.Directory?.LinkTarget is not null)
                return null;
            if (JsonSerializer.Deserialize<Receipt>(File.ReadAllBytes(path)) is not { } receipt
                || !Ulid.IsValid(receipt.Run) || !Ulid.IsValid(receipt.Settlement) || !ContentHash.IsValid(receipt.Hash)
                || AgentRuns.Find(model, receipt.Run) is not { Dispatched: true, Status: "observed-success" } run
                || run.Target("repository") is not string repository || !lineage.Contains(repository)
                || run.Latest.Id != receipt.Settlement || run.Latest.ComputedHash != receipt.Hash
                || !Eligible(model, run.Intent))
                return null;
            JsonElement commits = RunExposure.Child(run.Latest.Body, "commits");
            return RunExposure.Text(commits, "base") == parents[0] && RunExposure.Text(commits, "head") == commit ? run.Latest : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            return null;
        }
    }

    internal static bool Available(string? estate) => Ulid.IsValid(estate) && Directory.Exists(PathFor(estate!, string.Empty));

    private static string PathFor(string estate, string commit) =>
        Path.Combine(VericairnHome.Path(), "estates", estate, "worker-commit-observations", commit);
}
