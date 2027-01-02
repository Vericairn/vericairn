// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;
using Vericairn.Runtime.Store;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    // Inspection never recovers or closes a journal. A prior generated batch must be reconciled before submission.
    private List<Finding> ReleaseBatchFindings()
    {
        BatchJournal.ReadResult batches = BatchJournal.All(session);
        List<Finding> findings = [.. UnreadableBatches(batches).Select(f => f with { Severity = Severity.Error })];
        foreach (BatchJournal journal in batches.Journals.Where(j => j.HasOutputs))
            findings.Add(new(Severity.Error, "batch.outputs-incomplete", "batch-journal:" + journal.Id,
                "A generated batch requires reconciliation. Recover its original records and outputs before submitting."));
        return findings;
    }

    // The identity of the author's admitted device whose key this machine holds, which would sign the draft, found without invoking
    // Sign or presence (FIX-130); under device signing nothing on this machine signs. Release evidence is written only when one would.
    // A held key is found by its presence in the key store, so a key that is held but fails to sign is not detected here.
    private (string? Device, string? Refusal) HeldSigner(RecordDraft draft, EstateModel model)
    {
        if (requestDevice.Value is { Closed: false, Signing: not null })
            return (null, "A device-signed request is signed by its own device only; nothing on the runtime's machine signs its record.");
        string? refusal = ResolveSigner(model, draft, out IRecordSigner? signer);
        return (refusal is null ? signer?.DeviceId : null, refusal);
    }

    // The two facts that fence what a provider reads after a dispatch, by their names in the operation's target. An installed provider that
    // declares them needs both in a first record. A revision never takes away one that an earlier record of its chain signed, whichever
    // provider is installed now; every other setting can change with a retry. This rule judges new writes only, never stored records.
    private string? ReleaseDispatchWriteRefusal(RecordDraft draft, EstateModel model)
    {
        if (draft.Type != "operation" || PolicyRecords.Text(draft.Body, "action") != ReleaseFlow.DispatchAction
            || PolicyRecords.Text(draft.Body, "provider") is not { } provider)
            return null;

        // Only the runtime's own last check writes a failure in these words, and the release can then be resumed.
        if (!draft.Submitted && ReleaseCoordinationService.SaysRefusedByLastCheck(draft.Body))
            return $"This record of a release carries the words \"{ReleaseFlow.RefusedBeforeDispatch}{ReleaseCoordinationService.NoProviderCalled.TrimEnd()}\", which only the runtime's own last check writes. "
                + "It would be read as that check's refusal, and the release could be resumed although its build may run. Say in your own words what you found out.";

        RecordEnvelope? predecessor = draft.Supersedes is { } id ? model.ById.GetValueOrDefault(id) : null;
        bool first = predecessor?.Type != "operation"
            || EstateModel.BodyString(predecessor, "provider") != provider
            || EstateModel.BodyString(predecessor, "action") != ReleaseFlow.DispatchAction
            || EstateModel.BodyString(predecessor, "identity") != PolicyRecords.Text(draft.Body, "identity");
        // The stop that a revision names tells the runtime's own records apart: a cancellation that names one anew ended its approval, and a
        // revision that names it no longer reads as if nobody had resumed it. The release then goes on. By hand, neither is written.
        if (!draft.Submitted && !first && ReleaseCoordinationService.NamedStop(draft.Body) is var named && ReleaseCoordinationService.NamedStop(predecessor!.Body) is var kept && named != kept)
        {
            if (kept is not null)
                return "This revision leaves out or changes releaseStop and releaseStopHash, by which the record before it names an approved stop of the release. "
                    + "It would be read as if nobody had resumed that stop, and the release could be resumed although its build may run. Keep both facts in the revision's target.";
            if (PolicyRecords.Text(draft.Body, "status") == "canceled")
                return "This cancellation of a release names an approved stop that the record before it does not name. Only the runtime itself writes that, when it ends an approval, "
                    + "and the release then goes on with a fresh one. To cancel the release, use release observe --cancel <reason>, or cancel the stop's own record by hand and leave releaseStop, "
                    + "releaseStopHash, releaseApproval and releaseApprovalHash out of its target.";
        }

        var facts = Providers.Release(provider) as IReleaseDispatchRecordFacts;
        JsonElement target = PolicyRecords.Property(draft.Body, "target");
        JsonElement[] earlier = first ? []
            : [.. model.Chain(predecessor!).Select(record => PolicyRecords.Property(model.ById[record].Body, "target"))];
        string[] missing = [.. new[] { IReleaseDispatchRecordFacts.Commit, IReleaseDispatchRecordFacts.Authorities }
            .Where(name => (first ? facts is not null : earlier.Any(previous => PolicyRecords.Property(previous, name).ValueKind != JsonValueKind.Undefined))
                && !States(name))];
        // Only release submit signs this line, and without the two facts it marks a release that an earlier version submitted. A record by
        // hand that copies it from an older record would be read as one.
        string? copied = first && !draft.Submitted && ReleaseCoordinationService.CarriesAdmissionBasis(draft.Body)
            && !(States(IReleaseDispatchRecordFacts.Commit) && States(IReleaseDispatchRecordFacts.Authorities))
            ? "This first record of a release carries the evidence line \"Release admission basis ...\", which only release submit writes. Without the signed "
                + $"{IReleaseDispatchRecordFacts.Commit} and {IReleaseDispatchRecordFacts.Authorities} it would be read as a release that an earlier version of Vericairn submitted. "
                + "Leave that line out of the record's evidence." : null;
        if (missing.Length == 0) return copied;

        string names = string.Join(" and ", missing);
        return first
            ? $"A release dispatch through '{provider}' needs its signed {names}. Use release submit to prepare and record it." + (copied is null ? "" : " " + copied)
            : $"This revision does not state {names}, which an earlier record of this release signed. Keep every signed fact in the revision's target.";

        // Without the provider that declared a fact, only its presence can be judged.
        bool States(string name) => PolicyRecords.Text(target, name) is { } value && !string.IsNullOrWhiteSpace(value)
            && (facts is null || (name == IReleaseDispatchRecordFacts.Commit ? facts.ValidCommit(value) : facts.ValidAuthorities(value)));
    }

    // The proposal exists only in memory. Signature availability is checked without invoking Sign or presence.
    // Actual writes still run AuthorLocked and the complete signed-record validation under the same gate.
    private List<FindingDto> CheckReleaseRecord(RecordDraft draft, EstateModel model)
    {
        List<FindingDto> objections = [];
        if (ReleaseDispatchWriteRefusal(draft, model) is string dispatchRefusal) objections.Add(new("error", "release.dispatch-facts", "release", dispatchRefusal));
        if (CommunicationWriteRefusal(draft, model) is { } communication) objections.Add(new("error", "release.author", "release", communication));
        string? refusal = ResolveSigner(model, draft, out IRecordSigner? signer);
        if (refusal is not null || model.Manifest?.RecordFormat >= 3 && signer is null)
            objections.Add(new("error", "release.signature", "release", refusal ?? "A format-3 release intent needs the acting principal's admitted signing device."));
        draft = draft with { Format = Math.Min(model.Manifest?.RecordFormat ?? session.Manifest.RecordFormat, RecordFormats.Current) };
        if (draft.Supersedes is { } previous && model.ById.TryGetValue(previous, out RecordEnvelope? predecessor) && draft.At < predecessor.AtTime)
            draft = draft with { At = predecessor.AtTime };
        try
        {
            AuthoredRecord proposal = RecordAuthor.Create(draft);
            if (signer is not null && model.ById.TryGetValue(signer.DeviceId, out RecordEnvelope? device))
            {
                if (SignatureChecks.Recovers(model, signer.DeviceId))
                    objections.Add(new("error", "signature.recovery-scope", "release-intent", "The selected device is a recovery device, which cannot sign a release intent."));
                string? signatureCode = SignatureChecks.AdmissionStateAt(model, device, proposal.Envelope.At) switch
                {
                    SignatureChecks.AdmissionState.Admitted => null,
                    SignatureChecks.AdmissionState.NotYetAdmitted => "signature.before-admission",
                    SignatureChecks.AdmissionState.Revoked => "signature.revoked",
                    _ => "signature.unadmitted",
                };
                if (signatureCode is not null)
                    objections.Add(new("error", signatureCode, "release-intent", "The selected signing device is not admitted at the proposed intent's authoring time."));
                // A P-256 signature's encoding has a fixed length. Measure that envelope without accessing a key;
                // these sizing bytes are never parsed as a record, retained, or passed to the authoring boundary.
                JsonObject sizing = JsonNode.Parse(proposal.Bytes)!.AsObject();
                sizing["signatures"] = new JsonArray(new JsonObject
                {
                    ["algorithm"] = RecordSigning.Algorithm, ["device"] = signer.DeviceId,
                    ["signature"] = new string('A', (RecordSigning.SignatureBytes * 8 + 5) / 6),
                });
                long signedBytes = CanonicalJson.SerializePrettyUtf8(JsonSerializer.SerializeToElement(sizing)).LongLength;
                if (proposal.Bytes.LongLength <= EstateLayout.MaxFileBytes && signedBytes > EstateLayout.MaxFileBytes)
                    objections.Add(new("error", "layout.size", "release-intent", $"The signed intent would be {signedBytes:N0} bytes, exceeding the {EstateLayout.MaxFileBytes:N0}-byte record limit."));
            }
            EstateModel proposed = session.LoadFiles(session.ReadFiles().Append(new RecordFile(proposal.RelativePath, proposal.Bytes)).ToArray());
            // The dry run judges the whole proposal, then applies the same visibility to findings and companion generation as its input view.
            if (mcpRequest.Value is { Closed: false } mcp && ReferenceEquals(mcp.ReadView, model))
                proposed = McpReadView(proposed);
            // Only this unsigned in-memory proposal's missing signature is accounted for by the availability check above.
            // Signature findings on every existing record remain objections. No unsigned proposal can reach WriteLocked.
            objections.AddRange(Invalid(proposed, [proposal]).Where(f => !(f.Code == "signature.required" && f.Location == proposal.RelativePath))
                .Select(f => new FindingDto("error", f.Code, f.Location.Replace(proposal.RelativePath, "release-intent", StringComparison.Ordinal), f.Message)));
            if (JudgePolicySources([proposal], proposed) is { } policy) objections.AddRange(policy.Findings);
            DocumentChangePlan generated = DocumentRecordChanges.Prepare(model, proposed, [proposal.Envelope]);
            if (generated.Status != DocumentGenerationStatus.Success)
                objections.AddRange(generated.Problems.Select(p => new FindingDto("error", "release.companions", "release", p)));
            else GeneratedOutputStore.Validate(session.Root, generated.Changes);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            objections.Add(new("error", "release.proposal", "release", "The proposed intent or its generated companions could not be validated. Restore readable inputs and check again."));
        }
        return objections;
    }
}
