// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Mcp;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public class ReleaseChannelTests
{
    private static readonly string[] Channels = ["stable", "lts", "prerelease", "nightly"];
    private static readonly string[] BackportKeys = ["id", "hash"];

    [Theory]
    [InlineData("stable", "--latest")]
    [InlineData("lts", "--latest=false")]
    [InlineData("prerelease", "--prerelease")]
    [InlineData("nightly", "--prerelease")]
    public void SubmissionKeepsTheChannelAndBackportThroughCandidateAndPublication(string channel, string flags)
    {
        using var f = new Fixture();
        ReleaseSubmitRequest request = f.Request with
        {
            Line = "maintenance", Channel = channel, EndOfSupport = channel == "lts" ? f.EndOfSupport : null,
            BackportOf = new(f.Source.Id, f.Source.ComputedHash),
        };
        ReleaseResponse submitted = f.Api.ReleaseSubmit(request);
        Assert.True(submitted.Ok, submitted.Message);
        DispatchRequest dispatch = Assert.Single(f.Provider.Dispatches);
        Assert.False(dispatch.Settings.ContainsKey("releaseChannel"));
        Assert.Equal("1.1.0", dispatch.Inputs["version"]);
        f.Provider.CompleteRun("Example/widget", submitted.Run!, true, request.Version);
        var observe = new ReleaseObserveRequest(request.Version, "Example/widget", f.Records.Estate.OperatorId);
        ReleaseResponse candidate = f.Api.ReleaseObserve(observe);
        Assert.True(candidate.Ok, candidate.Message);
        string command = $"gh release edit v1.1.0 -R Example/widget --draft=false {flags}";
        Assert.Null(candidate.Publish);
        Assert.Contains("Accept candidate", candidate.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(command, candidate.Message, StringComparison.Ordinal);
        RecordEnvelope recorded = f.Api.Session.Load().ById[candidate.Candidate!.Id];
        Assert.Equal("maintenance", EstateModel.BodyString(recorded, "line"));
        Assert.Equal(channel, EstateModel.BodyString(recorded, "channel"));
        Assert.Equal(f.Source.Id, recorded.Body.GetProperty("backportOf").GetProperty("id").GetString());
        Assert.Equal(f.Source.ComputedHash, recorded.Body.GetProperty("backportOf").GetProperty("hash").GetString());
        Assert.Equal(channel == "lts", recorded.Body.TryGetProperty("endOfSupport", out JsonElement end));
        if (request.EndOfSupport is not null) Assert.Equal(request.EndOfSupport, end.GetString());
        ReleaseResponse unaccepted = f.Api.ReleaseObserve(observe);
        Assert.Null(unaccepted.Publish);
        Assert.Contains("Accept candidate", unaccepted.Message, StringComparison.Ordinal);

        // An observation cannot accept or publish the candidate on any channel.
        Assert.DoesNotContain(f.Api.Session.Load().Current("acceptance"), a => a.Subject?.Id == recorded.Id);
        Assert.True(f.Provider.ObserveRelease("Example/widget", "v1.1.0", dispatch.Settings)!.Draft);
        WriteOutcome accepted = f.Api.NewRecord(new("acceptance", request.By,
            PolicyFixture.Element(new JsonObject { ["statement"] = "Accept the channel fixture.", ["basis"] = new JsonArray(), ["self"] = true }),
            $"release:{recorded.Id}:{recorded.ComputedHash}"));
        Assert.True(accepted.Ok, accepted.Problem?.Message);
        Assert.Equal(command, f.Api.ReleaseObserve(observe).Publish);
        f.Provider.Publish("Example/widget", "v1.1.0");
        ReleaseResponse published = f.Api.ReleaseObserve(observe);
        Assert.True(published.Ok, published.Message);
        EstateModel publishedModel = f.Api.Session.Load();
        RecordEnvelope publication = publishedModel.ById[published.Release!.Id];
        Assert.Equal(recorded.Id, publication.Supersedes);
        string acceptancePath = publishedModel.ById[accepted.Written!.Id].ExpectedPath;
        Assert.DoesNotContain(publishedModel.Findings, finding => finding.Location == acceptancePath
            && finding.Code is "acceptance.unresolved" or "record.subject-stale");
        Assert.Equal(channel, EstateModel.BodyString(publication, "channel"));
        Assert.Equal(0, f.Api.Validate().Errors);
    }

    [Fact]
    public void AReplacedAcceptanceStopsThePublishCommand()
    {
        using var fixture = new Fixture();
        (ReleaseObserveRequest observe, RecordEnvelope candidate) = RecordAcceptedCandidate(fixture);
        Assert.NotNull(fixture.Api.ReleaseObserve(observe).Publish);
        RecordEnvelope acceptance = Assert.Single(fixture.Api.Session.Load().About(candidate.Id, "acceptance"));
        RecordEnvelope other = fixture.Source;
        RunEstate.Ok(fixture.Api.NewRecord(new NewRecordRequest("acceptance", observe.By,
            PolicyFixture.Element(new JsonObject
            {
                ["statement"] = "Accept the other release.",
                ["basis"] = new JsonArray(),
                ["self"] = other.By == observe.By,
            }), $"release:{other.Id}:{other.ComputedHash}", acceptance.Id)));

        ReleaseResponse response = fixture.Api.ReleaseObserve(observe);

        Assert.Null(response.Publish);
        Assert.Contains($"Accept candidate {candidate.Id} at its exact hash", response.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("tag")]
    [InlineData("commit")]
    [InlineData("digest")]
    [InlineData("size")]
    [InlineData("missing")]
    [InlineData("extra")]
    [InlineData("duplicate")]
    [InlineData("unattached checksum entry")]
    public void PublicationRequiresTheAcceptedBuildAndItsExactAssets(string difference)
    {
        using var f = new Fixture();
        (ReleaseObserveRequest observe, RecordEnvelope candidate) = RecordAcceptedCandidate(f);
        f.Provider.Publish(observe.Repository!, "v" + observe.Version);
        f.Api.Providers.Register(new LegacyProvider(f.Provider, release =>
        {
            ReleaseAsset first = release.Assets.First(asset => asset.Hash is not null);
            return difference switch
            {
                "tag" => release with { Tag = "v1.1.1" },
                "commit" => release with { TargetCommit = new string('f', 40) },
                "digest" => release with { Assets = ChangedAsset(first with { Hash = "sha256:" + new string('e', 64) }) },
                "size" => release with { Assets = ChangedAsset(first with { Bytes = first.Bytes + 1 }) },
                "missing" => release with { Assets = [.. release.Assets.Where(asset => asset != first)] },
                "extra" => release with { Assets = [.. release.Assets, first with { Name = "extra.zip", Hash = null }] },
                "duplicate" => release with { Assets = [.. release.Assets, first] },
                "unattached checksum entry" => release with { ChecksumNames = [.. release.ChecksumNames!, "unattached.zip"] },
                _ => throw new ArgumentOutOfRangeException(nameof(difference)),
            };

            List<ReleaseAsset> ChangedAsset(ReleaseAsset changed) => [.. release.Assets.Select(asset => asset == first ? changed : asset)];
        }));

        AssertPublicationRefused(f, observe, candidate);
        f.Api.Providers.Register(f.Provider);
        ReleaseResponse exact = f.Api.ReleaseObserve(observe);
        Assert.True(exact.Ok, exact.Message);
        Assert.Equal("published", exact.Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnotherProviderDestinationCannotPublishTheAcceptedCandidate(bool changeProvider)
    {
        using var f = new Fixture();
        (ReleaseObserveRequest observe, RecordEnvelope candidate) = RecordAcceptedCandidate(f);
        string destination = changeProvider ? observe.Repository! : "Other/widget";
        var other = changeProvider ? new FakeReleaseProvider("other-releases") : f.Provider;
        f.Api.Providers.Register(other);
        f.Records.Estate.SetClock(DateTimeOffset.UtcNow.AddSeconds(1));
        var settings = new Dictionary<string, string>(StringComparer.Ordinal) { ["repository"] = destination, ["ref"] = other.HeadSha };
        JsonObject intentBody = ReleaseFlow.IntentBody(other.Provider, destination, settings, observe.Version, f.Product.Id);
        RecordEnvelope intent = f.Records.Add("operation", intentBody, subject: f.Product.Reference);
        DispatchReceipt receipt = other.Dispatch(new(destination, settings, new Dictionary<string, string>(), other.HeadSha));
        RecordEnvelope dispatched = f.Records.Add("operation", ReleaseFlow.AfterDispatch(intent.Body, receipt with { At = intent.At }), subject: f.Product.Reference, supersedes: intent.Id);
        other.CompleteRun(destination, receipt.RunId!, true, observe.Version);
        string tag = "v" + observe.Version;
        RunObservation run = other.ObserveRun(destination, receipt.RunId!)!;
        ReleaseObservation draft = other.ObserveRelease(destination, tag, settings)!;
        f.Records.Add("operation", ReleaseFlow.AfterObservation(dispatched.Body, run, draft, observe.Version, ReleaseProfile.None, "SHA256SUMS"),
            subject: f.Product.Reference, supersedes: dispatched.Id);
        other.Publish(destination, tag);

        // The version's one release belongs to the first destination. This one reports its own provider state and records nothing.
        int before = f.Api.Session.Load().Records.Count;
        ReleaseResponse unbound = f.Api.ReleaseObserve(observe with { Provider = other.Provider, Repository = destination });
        Assert.True(unbound.Ok, unbound.Message);
        Assert.Contains("no matching release record", unbound.Message, StringComparison.Ordinal);
        Assert.True(unbound is { Release: null, ReleaseId: null, Candidate: null, Publish: null });
        EstateModel model = f.Api.Session.Load();
        Assert.Equal(before, model.Records.Count);
        Assert.Equal(candidate.ComputedHash, model.Latest(candidate).ComputedHash);
    }

    [Fact]
    public void APreviouslyRecordedCandidateCanUseItsSignedOriginalObservation()
    {
        using var f = new Fixture();
        (ReleaseObserveRequest observe, RecordEnvelope candidate) = RecordAcceptedCandidate(f, legacyEvidence: true);
        f.Provider.Publish(observe.Repository!, "v" + observe.Version);
        ReleaseResponse published = f.Api.ReleaseObserve(observe);
        Assert.True(published.Ok, published.Message);
        Assert.Equal(candidate.Id, published.ReleaseId);
        RecordEnvelope publication = f.Api.Session.Load().ById[published.Release!.Id];
        Assert.True(Vericairn.Records.Types.ReleaseType.IsPublicationOf(candidate, publication));
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void PublicationRedirectsAreSignedSeparatelyFromTheExactlyAcceptedRelease(bool requiresPresence, bool declineCompanion)
    {
        using var f = new Fixture();
        (ReleaseObserveRequest observe, RecordEnvelope candidate) = RecordAcceptedCandidate(f);
        using var signer = requiresPresence ? new WritePresenceSigner(f.Records.Estate, f.Api, "desktop", charterPresence: null) : null;
        if (declineCompanion && signer is not null)
        {
            signer.BeforeSign = () =>
            {
                if (signer.Signatures == 1) throw new UnauthorizedAccessException("The test operator declined the companion signature.");
            };
        }
        long cursor = f.Api.PresencePrompts(new()).Cursor;
        f.Provider.Publish(observe.Repository!, "v" + observe.Version);
        f.Api.Providers.Register(new LegacyProvider(f.Provider,
            release => release with { Redirects = [new("https://api.example.invalid", "https://assets.example.invalid", 302)] },
            run => run with { Redirects = [new("https://api.example.invalid", "https://api.example.invalid", 307)] }));

        ReleaseResponse result = f.Api.ReleaseObserve(observe);

        EstateModel model = f.Api.Session.Load();
        if (declineCompanion)
        {
            Assert.False(result.Ok, result.Message);
            Assert.Equal(candidate.Reference, model.Latest(candidate).Reference);
            Assert.DoesNotContain(model.Current("observation"), record => EstateModel.BodyString(record, "kind") == "release");
            Assert.Equal(1, signer!.Signatures);
            Assert.Equal(["release", "observation"], f.Api.PresencePrompts(new(cursor)).Notices
                .Where(notice => notice.Kind == "prompt").Select(prompt => Assert.Single(prompt.Signatures).Type));
            Assert.Single(f.Provider.Dispatches);
            return;
        }

        Assert.True(result.Ok, result.Message);
        RecordEnvelope published = model.ById[result.Release!.Id];
        Assert.True(Vericairn.Records.Types.ReleaseType.IsPublicationOf(candidate, published));
        RecordEnvelope acceptance = Assert.Single(model.Current("acceptance"), record => record.Subject == candidate.Reference);
        Assert.True(SignatureChecks.IsAuthentic(model, acceptance));
        RecordEnvelope companion = Assert.Single(model.Current("observation"), record => record.Subject == published.Reference);
        Assert.Equal(3L, companion.Format);
        Assert.Equal("release", EstateModel.BodyString(companion, "kind"));
        Assert.Equal(observe.By, companion.By);
        Assert.True(SignatureChecks.IsAuthentic(model, companion));
        Assert.Equal(
        [
            "Provider followed HTTP 307 from https://api.example.invalid to https://api.example.invalid.",
            "Provider followed HTTP 302 from https://api.example.invalid to https://assets.example.invalid.",
        ], companion.Body.GetProperty("facts").GetProperty("redirects").EnumerateArray().Select(item => item.GetString()));
        Assert.DoesNotContain("https://assets.example.invalid", published.Body.GetRawText(), StringComparison.Ordinal);
        Assert.Single(f.Provider.Dispatches);
        Assert.Equal(0, f.Api.Validate().Errors);
        if (signer is not null)
        {
            IReadOnlyList<PresenceNotice> notices = f.Api.PresencePrompts(new(cursor)).Notices;
            Assert.Equal(2, signer.Signatures);
            Assert.Collection(notices.Where(notice => notice.Kind == "prompt"),
                prompt => Assert.Equal("release", Assert.Single(prompt.Signatures).Type),
                prompt =>
                {
                    Assert.Equal("observation", Assert.Single(prompt.Signatures).Type);
                    Assert.Contains(notices, notice => notice.Sequence < prompt.Sequence
                        && notice.Kind is "announced" or "added" && notice.Signatures.Contains(prompt.Signatures[0]));
                });
        }
    }

    [Theory]
    [InlineData("deleted", "release.draft-missing", "accepted draft")]
    [InlineData("rebuilt", "release.publication-identity", "commit")]
    [InlineData("tag", "release.publication-identity", "tag")]
    [InlineData("added", "release.publication-assets", "extra.zip")]
    [InlineData("removed", "release.publication-assets", "missing")]
    [InlineData("hash changed", "release.publication-assets", "hash")]
    [InlineData("size changed", "release.publication-assets", "byte size")]
    [InlineData("digest unreadable", "release.publication-assets", "digest")]
    [InlineData("checksum unreadable", "release.publication-assets", "SHA256SUMS")]
    [InlineData("checksum incomplete", "release.publication-assets", "SHA256SUMS")]
    [InlineData("checksum repeated", "release.publication-assets", "SHA256SUMS")]
    [InlineData("run unreadable", "release.draft-proof", "run")]
    [InlineData("listing unreadable", "provider", "listing")]
    public void AnAcceptedCandidateOnlyGivesTheCommandForItsProvenDraft(string difference, string code, string detail)
    {
        using var f = new Fixture();
        (ReleaseObserveRequest observe, RecordEnvelope candidate) = RecordAcceptedCandidate(f);
        string repository = observe.Repository!;
        string tag = "v" + observe.Version;
        EstateModel before = f.Api.Session.Load();
        RecordEnvelope operation = Assert.Single(before.Current("operation"), record => EstateModel.BodyString(record, "status") == "observed-success");
        string run = operation.Body.GetProperty("target").GetProperty("run").GetString()!;
        Assert.NotNull(f.Api.ReleaseObserve(observe).Publish);

        if (difference == "deleted")
            f.Provider.DeleteDraft(repository, tag);
        if (difference == "rebuilt")
        {
            f.Provider.HeadSha = new string('f', 40);
            DispatchReceipt replacement = f.Provider.Dispatch(f.Provider.Dispatches[0]);
            f.Provider.CompleteRun(repository, replacement.RunId!, true, observe.Version);
        }

        f.Api.Providers.Register(new LegacyProvider(f.Provider, ChangeDraft,
            readRun: difference != "run unreadable", readRelease: difference != "listing unreadable", readPresence: () =>
            {
                if (difference == "listing unreadable")
                    throw new ProviderRefusedException("The release listing could not be read.");
            }));
        int dispatches = f.Provider.Dispatches.Count;
        ReleaseResponse refusal = f.Api.ReleaseObserve(observe);
        Assert.Null(refusal.Publish);
        Assert.False(refusal.Ok, refusal.Message);
        Assert.Equal(code, refusal.Problem?.Code);
        Assert.Contains(detail, refusal.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("nothing was published by Vericairn", refusal.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(dispatches, f.Provider.Dispatches.Count);
        AssertSameRecords();

        f.Api.Providers.Register(f.Provider);
        if (difference is "deleted" or "rebuilt")
            f.Provider.CompleteRun(repository, run, true, observe.Version);
        for (int attempt = 0; attempt < 2; attempt++)
        {
            ReleaseResponse restored = f.Api.ReleaseObserve(observe);
            Assert.True(restored.Ok, restored.Message);
            Assert.Equal(f.Provider.ManualPublicationCommand(repository, tag), restored.Publish);
            Assert.Contains(restored.Publish!, restored.Message, StringComparison.Ordinal);
            AssertSameRecords();
        }

        ReleaseObservation ChangeDraft(ReleaseObservation draft)
        {
            ReleaseAsset first = draft.Assets.First(asset => asset.Hash is not null);
            return difference switch
            {
                "tag" => draft with { Tag = "v1.1.1" },
                "added" => draft with { Assets = [.. draft.Assets, first with { Name = "extra.zip" }], ChecksumNames = [.. draft.ChecksumNames!, "extra.zip"] },
                "removed" => draft with { Assets = [.. draft.Assets.Where(asset => asset != first)], ChecksumNames = [.. draft.ChecksumNames!.Where(name => name != first.Name)] },
                "hash changed" => draft with { Assets = ChangeAsset(first with { Hash = "sha256:" + new string('e', 64) }) },
                "size changed" => draft with { Assets = ChangeAsset(first with { Bytes = first.Bytes + 1 }) },
                "digest unreadable" => draft with { Assets = ChangeAsset(first with { Hash = null }) },
                "checksum unreadable" => draft with { ChecksumNames = null },
                "checksum incomplete" => draft with { ChecksumNames = [.. draft.ChecksumNames!.Where(name => name != first.Name)] },
                "checksum repeated" => draft with { ChecksumNames = [.. draft.ChecksumNames!, first.Name] },
                _ => draft,
            };

            ReleaseAsset[] ChangeAsset(ReleaseAsset replacement) => [.. draft.Assets.Select(asset => asset == first ? replacement : asset)];
        }

        void AssertSameRecords()
        {
            EstateModel after = f.Api.Session.Load();
            Assert.Equal(before.Records.Select(record => (record.Id, record.ComputedHash)).Order(), after.Records.Select(record => (record.Id, record.ComputedHash)).Order());
            Assert.Equal(candidate.ComputedHash, after.Latest(candidate).ComputedHash);
            Assert.Equal(operation.ComputedHash, after.Latest(operation).ComputedHash);
        }
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public void AnOrdinaryDraftGetsTheCommandWithABranchTargetOrWithoutChecksumNames(bool branchTarget, bool laterObservation)
    {
        using var f = new Fixture();
        ReleaseSubmitRequest request = f.Request;
        string repository = request.Repository!;
        string tag = "v" + request.Version;
        ReleaseResponse submitted = f.Api.ReleaseSubmit(request);
        Assert.True(submitted.Ok, submitted.Message);
        f.Provider.CompleteRun(repository, submitted.Run!, true, request.Version);
        f.Api.Providers.Register(new LegacyProvider(f.Provider, draft => branchTarget
            ? draft with { TargetCommit = "main" }
            : draft with { ChecksumNames = null }));
        var observe = new ReleaseObserveRequest(request.Version, repository, request.By, Provider: f.Provider.Provider);

        ReleaseResponse admitted = f.Api.ReleaseObserve(observe);
        Assert.True(admitted.Ok, admitted.Message);
        RecordEnvelope candidate = f.Api.Session.Load().ById[Assert.IsType<RecordWritten>(admitted.Candidate).Id];
        Assert.Equal(request.Commit, EstateModel.BodyString(candidate, "commit"));

        Assert.Null(admitted.Publish);
        if (laterObservation) Accept(f, candidate);
        ReleaseResponse observed = f.Api.ReleaseObserve(observe);

        Assert.True(observed.Ok, observed.Message);
        Assert.Equal(laterObservation ? f.Provider.ManualPublicationCommand(repository, tag) : null, observed.Publish);
        if (branchTarget && laterObservation)
        {
            Assert.Contains("does not report the commit it will tag", observed.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("checks the commit after publication", observed.Message, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Single(f.Provider.Dispatches);
    }

    [Theory]
    [InlineData(true, 40)]
    [InlineData(false, 40)]
    [InlineData(false, 64)]
    public void AnOrdinaryDraftWithAnExactTargetMustMatchTheCandidate(bool matchingCommit, int targetLength)
    {
        using var f = new Fixture();
        ReleaseSubmitRequest request = f.Request;
        string repository = request.Repository!;
        ReleaseResponse submitted = f.Api.ReleaseSubmit(request);
        Assert.True(submitted.Ok, submitted.Message);
        f.Provider.CompleteRun(repository, submitted.Run!, true, request.Version);
        string target = matchingCommit ? f.Provider.HeadSha.ToUpperInvariant() : new string('B', targetLength);
        f.Api.Providers.Register(new LegacyProvider(f.Provider, draft => draft with { TargetCommit = target }));
        var observe = new ReleaseObserveRequest(request.Version, repository, request.By, Provider: f.Provider.Provider);

        ReleaseResponse admitted = f.Api.ReleaseObserve(observe);
        Assert.True(admitted.Ok, admitted.Message);
        RecordEnvelope candidate = f.Api.Session.Load().ById[Assert.IsType<RecordWritten>(admitted.Candidate).Id];
        Assert.Null(admitted.Publish);
        Accept(f, candidate);
        ReleaseResponse observed = f.Api.ReleaseObserve(observe);

        string? command = matchingCommit ? f.Provider.ManualPublicationCommand(repository, "v" + request.Version) : null;
        Assert.Equal(command, observed.Publish);
        if (!matchingCommit) Assert.Equal("release.publication-identity", observed.Problem?.Code);
        Assert.Single(f.Provider.Dispatches);
    }

    [Fact]
    public void ADraftReconciledWithoutAReceiptUsesTheRunFromItsSignedObservation()
    {
        using var f = new Fixture();
        f.Provider.NextDispatch = FakeReleaseProvider.DispatchBehavior.Uncertain;
        ReleaseSubmitRequest submit = f.Request;
        ReleaseResponse submitted = f.Api.ReleaseSubmit(submit);
        Assert.Equal("uncertain", submitted.Status);
        Assert.Null(submitted.Run);
        f.Provider.CompleteUnreceiptedDispatch(submit.Repository!, submit.Version, ["widget.zip"]);
        var observe = new ReleaseObserveRequest(submit.Version, submit.Repository, submit.By, Provider: f.Provider.Provider);
        ReleaseResponse admitted = f.Api.ReleaseObserve(observe);
        Assert.True(admitted.Ok, admitted.Message);
        Assert.Null(admitted.Publish);
        Accept(f, f.Api.Session.Load().ById[Assert.IsType<RecordWritten>(admitted.Candidate).Id]);

        EstateModel before = f.Api.Session.Load();
        RecordEnvelope operation = before.ById[Assert.IsType<RecordWritten>(admitted.Operation).Id];
        Assert.False(operation.Body.GetProperty("target").TryGetProperty("run", out _));
        Assert.Equal(admitted.Run, operation.Body.GetProperty("observed").GetProperty("reference").GetString());

        ReleaseResponse observed = f.Api.ReleaseObserve(observe);

        Assert.True(observed.Ok, observed.Message);
        Assert.NotNull(observed.Publish);
        Assert.Equal(before.Records.Select(record => (record.Id, record.ComputedHash)).Order(),
            f.Api.Session.Load().Records.Select(record => (record.Id, record.ComputedHash)).Order());
        Assert.Single(f.Provider.Dispatches);
    }

    private static void Accept(Fixture fixture, RecordEnvelope candidate) =>
        RunEstate.Ok(fixture.Api.NewRecord(new NewRecordRequest("acceptance", fixture.Request.By,
            RunEstate.Json("""{"statement":"Accept the exact fixture candidate.","basis":[],"self":true}"""),
            $"release:{candidate.Id}:{candidate.ComputedHash}")));

    private static (ReleaseObserveRequest Observe, RecordEnvelope Candidate) RecordAcceptedCandidate(Fixture fixture, bool legacyEvidence = false)
    {
        ReleaseSubmitRequest request = fixture.Request;
        ReleaseResponse submitted = fixture.Api.ReleaseSubmit(request);
        Assert.True(submitted.Ok, submitted.Message);
        fixture.Provider.CompleteRun(request.Repository!, submitted.Run!, true, request.Version);
        var observe = new ReleaseObserveRequest(request.Version, request.Repository, request.By, Provider: fixture.Provider.Provider);
        ReleaseResponse result = fixture.Api.ReleaseObserve(observe);
        Assert.True(result.Ok, result.Message);
        RecordEnvelope candidate = fixture.Api.Session.Load().ById[result.Candidate!.Id];
        if (legacyEvidence)
        {
            JsonObject legacy = PolicyFixture.Body(candidate);
            var evidence = legacy["evidence"]!.AsArray();
            foreach (JsonNode? item in evidence.Where(item => item?["location"]?.GetValue<string>() == ReleaseDestinationBinding.EvidenceLocation + result.Operation!.Id).ToList())
                evidence.Remove(item);
            WriteOutcome previous = fixture.Api.NewRecord(new("release", request.By, PolicyFixture.Element(legacy),
                $"product:{fixture.Product.Id}", candidate.Id, Expected: candidate.ComputedHash));
            Assert.True(previous.Ok, previous.Problem?.Message);
            candidate = fixture.Api.Session.Load().ById[previous.Written!.Id];
        }
        WriteOutcome accepted = fixture.Api.NewRecord(new("acceptance", request.By,
            PolicyFixture.Element(new JsonObject { ["statement"] = "Accept the exact build.", ["basis"] = new JsonArray(), ["self"] = true }),
            $"release:{candidate.Id}:{candidate.ComputedHash}"));
        Assert.True(accepted.Ok, accepted.Problem?.Message);
        return (observe, candidate);
    }

    private static void AssertPublicationRefused(Fixture fixture, ReleaseObserveRequest observe, RecordEnvelope candidate)
    {
        int before = fixture.Api.Session.Load().Records.Count;
        ReleaseResponse result = fixture.Api.ReleaseObserve(observe);
        Assert.False(result.Ok, result.Message);
        Assert.Null(result.Release);
        EstateModel model = fixture.Api.Session.Load();
        Assert.Equal(before, model.Records.Count);
        Assert.Equal(candidate.ComputedHash, model.Latest(candidate).ComputedHash);
    }

    [Theory]
    [InlineData("name", "body.pattern")]
    [InlineData("channel", "body.enum")]
    [InlineData("support", "body.missing")]
    [InlineData("backport", "release.backport-hash")]
    [InlineData("line-channel", "release.line-channel")]
    public void InvalidMetadataIsRefusedBeforeAnyIntentOrDispatch(string mutation, string code)
    {
        using var f = new Fixture();
        ReleaseSubmitRequest request = mutation switch
        {
            "name" => f.Request with { Line = "Bad" },
            "channel" => f.Request with { Channel = "preview" },
            "support" => f.Request with { Line = "1.x", Channel = "lts" },
            "backport" => f.Request with { Line = "1.x", BackportOf = new(f.Source.Id, "sha256:" + new string('0', 64)) },
            _ => f.Request with { Channel = "nightly" },
        };
        ReleaseResponse checkedResult = f.Api.ReleaseCheck(request);
        Assert.False(checkedResult.Ok);
        Assert.Contains(checkedResult.Check!.Objections, o => o.Code == code);
        ReleaseResponse submitted = f.Api.ReleaseSubmit(request);
        Assert.False(submitted.Ok);
        Assert.Contains(submitted.Problem!.Findings, o => o.Code == code);
        Assert.Empty(f.Provider.Dispatches);
        Assert.Empty(f.Api.Session.Load().OfType("operation"));
    }

    [Fact]
    public void AProviderWrittenBeforeChannelsSupportsStableAndRefusesOtherChannels()
    {
        IReleaseProvider provider = new LegacyProvider();
        Assert.Equal("Publish the stable fixture.", provider.ManualPublicationCommand("Example/widget", "v1.1.0", "stable"));
        Assert.Throws<NotSupportedException>(() => provider.ManualPublicationCommand("Example/widget", "v1.1.0", "lts"));
        Assert.Throws<NotSupportedException>(() => provider.ManualPublicationCommand("Example/widget", "v1.1.0", "prerelease"));
        Assert.Throws<NotSupportedException>(() => provider.ManualPublicationCommand("Example/widget", "v1.1.0", "nightly"));
    }

    [Theory]
    [InlineData("lts")]
    [InlineData("prerelease")]
    [InlineData("nightly")]
    public void AnOlderProviderLeavesPublicationExplicitlyUnsupported(string channel)
    {
        using var f = new Fixture();
        f.Api.Providers.Register(new LegacyProvider(f.Provider));
        ReleaseSubmitRequest request = f.Request with { Line = "maintenance", Channel = channel, EndOfSupport = channel == "lts" ? f.EndOfSupport : null };
        ReleaseResponse submitted = f.Api.ReleaseSubmit(request);
        Assert.True(submitted.Ok, submitted.Message);
        f.Provider.CompleteRun("Example/widget", submitted.Run!, true, request.Version);
        var observe = new ReleaseObserveRequest(request.Version, "Example/widget", f.Records.Estate.OperatorId);
        ReleaseResponse prepared = f.Api.ReleaseObserve(observe);
        Assert.True(prepared.Ok, prepared.Message);
        Assert.Null(prepared.Publish);
        Accept(f, f.Api.Session.Load().ById[Assert.IsType<RecordWritten>(prepared.Candidate).Id]);
        for (int i = 0; i < 2; i++)
        {
            ReleaseResponse response = f.Api.ReleaseObserve(observe);
            Assert.True(response.Ok, response.Message);
            Assert.Null(response.Publish);
            Assert.Contains($"does not support a publication command for channel '{channel}'", response.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("--latest", response.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void OmittedFieldsStillCheckTheDefaultAgainstTheExistingLine()
    {
        using var f = new Fixture(sourceChannel: "nightly");
        ReleaseResponse result = f.Api.ReleaseCheck(f.Request);
        Assert.False(result.Ok);
        Assert.Contains(result.Check!.Objections, o => o.Code == "release.line-channel");
        Assert.False(f.Api.ReleaseSubmit(f.Request).Ok);
        Assert.Empty(f.Provider.Dispatches);
        Assert.Empty(f.Api.Session.Load().OfType("operation"));
    }

    [Theory]
    [InlineData("releaseLine")]
    [InlineData("releaseChannel")]
    [InlineData("releaseEndOfSupport")]
    [InlineData("releaseBackport")]
    [InlineData("releaseBackportHash")]
    public void ProviderSettingsCannotSupplyReleaseMetadata(string key)
    {
        using var f = new Fixture();
        ReleaseSubmitRequest request = f.Request with { Settings = new Dictionary<string, string>(StringComparer.Ordinal) { [key] = "nightly" } };
        ReleaseResponse result = f.Api.ReleaseCheck(request);
        Assert.False(result.Ok);
        Assert.Contains(result.Check!.Objections, o => o.Code == "release.metadata-setting");
        Assert.False(f.Api.ReleaseSubmit(request).Ok);
        Assert.Empty(f.Provider.Dispatches);
        Assert.Empty(f.Api.Session.Load().OfType("operation"));
    }

    [Fact]
    public async Task ProtocolAndMcpKeepAllFourFieldsOnAReadOnlyCheck()
    {
        using var f = new Fixture();
        ReleaseSubmitRequest request = f.Request with
        {
            Line = "1.x", Channel = "lts", EndOfSupport = f.EndOfSupport, BackportOf = new(f.Source.Id, f.Source.ComputedHash),
        };
        string json = JsonSerializer.Serialize(request, ProtocolJson.Options);
        Assert.Equal(request, JsonSerializer.Deserialize<ReleaseSubmitRequest>(json, ProtocolJson.Options));
        int before = f.Api.Session.Load().Records.Count;
        var registry = new ToolRegistry(f.Api, null);
        ToolCallResult result = await registry.CallAsync("release_submit_check", JsonNode.Parse(json)!.AsObject(), TestContext.Current.CancellationToken);
        Assert.False(result.IsError, result.Text);
        Assert.Equal(before, f.Api.Session.Load().Records.Count);
        Assert.Empty(f.Provider.Dispatches);
        request = request with { Channel = "nightly" };
        result = await registry.CallAsync("release_submit_check", JsonSerializer.SerializeToNode(request, ProtocolJson.Options)!.AsObject(), TestContext.Current.CancellationToken);
        Assert.True(result.IsError);
        Assert.Contains("release.end-of-support", result.Text, StringComparison.Ordinal);
        JsonObject extra = JsonNode.Parse(json)!.AsObject();
        extra["backportOf"]!["type"] = "release";
        result = await registry.CallAsync("release_submit_check", extra, TestContext.Current.CancellationToken);
        Assert.True(result.IsError);
        Assert.Equal(before, f.Api.Session.Load().Records.Count);

        using JsonDocument contract = JsonDocument.Parse(OpenApiDocument.Json);
        JsonElement fields = contract.RootElement.GetProperty("components").GetProperty("schemas").GetProperty("ReleaseSubmitRequest").GetProperty("properties");
        Assert.Equal("^[a-z0-9][a-z0-9.-]{0,39}$", fields.GetProperty("line").GetProperty("pattern").GetString());
        Assert.Equal(Channels, fields.GetProperty("channel").GetProperty("enum").EnumerateArray().Select(v => v.GetString()));
        Assert.Equal("date-time", fields.GetProperty("endOfSupport").GetProperty("format").GetString());
        Assert.Equal(BackportKeys, fields.GetProperty("backportOf").GetProperty("required").EnumerateArray().Select(v => v.GetString()));
        Assert.False(fields.GetProperty("backportOf").GetProperty("additionalProperties").GetBoolean());
    }

    private sealed class LegacyProvider(FakeReleaseProvider? inner = null, Func<ReleaseObservation, ReleaseObservation>? transform = null,
        Func<RunObservation, RunObservation>? transformRun = null, bool readRun = true, bool readRelease = true, Action? readPresence = null) : IReleaseProvider
    {
        public string Provider => inner?.Provider ?? "fixture-releases";
        public ProviderDescriptor Descriptor => inner?.Descriptor ?? new FakeReleaseProvider(Provider).Descriptor;
        public DispatchReceipt Dispatch(DispatchRequest request) => inner?.Dispatch(request) ?? throw new InvalidOperationException("No dispatch expected.");
        public RunObservation? ObserveRun(string destination, string runId)
        {
            RunObservation? run = readRun ? inner?.ObserveRun(destination, runId) : null;
            return run is not null && transformRun is not null ? transformRun(run) : run;
        }
        public ReleaseObservation? ObserveRelease(string destination, string tag, IReadOnlyDictionary<string, string> settings)
        {
            ReleaseObservation? release = readRelease ? inner?.ObserveRelease(destination, tag, settings) : null;
            return release is not null && transform is not null ? transform(release) : release;
        }
        public ReleaseObservation? ObserveReleasePresence(string destination, string tag, IReadOnlyDictionary<string, string> settings)
        {
            readPresence?.Invoke();
            return inner?.ObserveRelease(destination, tag, settings);
        }
        public string ManualPublicationCommand(string destination, string tag) => inner?.ManualPublicationCommand(destination, tag) ?? "Publish the stable fixture.";
        public byte[]? ReadAsset(string destination, string tag, string name) => inner?.ReadAsset(destination, tag, name);
    }

    private sealed class Fixture : IDisposable
    {
        public PolicyFixture Records { get; } = new();
        public FakeReleaseProvider Provider { get; } = new();
        public EstateService Api { get; }
        public RecordEnvelope Product { get; }
        public RecordEnvelope Source { get; }
        public string EndOfSupport { get; } = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow.AddYears(2));
        public ReleaseSubmitRequest Request => new(Product.Id, "1.1.0", "Example/widget", Records.Estate.OperatorId,
            Provider: Provider.Provider, Commit: Provider.HeadSha, Expected: Product.ComputedHash) { ClientBuild = EstateService.Version };

        public Fixture(string? sourceChannel = null)
        {
            Product = Records.Add("product", ReleaseLineFixture.ProductBody());
            JsonObject source = ReleaseLineFixture.Body("2.1.0", channel: sourceChannel);
            source["repository"] = "Example/widget";
            RecordEnvelope candidate = Records.Add("release", source, subject: Product.Reference);
            Records.Add("acceptance", new() { ["statement"] = "Accept the source fixture.", ["basis"] = new JsonArray(), ["self"] = true }, subject: candidate.Reference);
            source["status"] = "published";
            source["publishedAt"] = RecordParser.FormatTimestamp(Records.Estate.Clock.AddSeconds(1));
            source["url"] = "https://example.invalid/releases/2.1.0";
            Source = Records.Add("release", source, subject: Product.Reference, supersedes: candidate.Id);
            Api = EstateService.Open(Records.Estate.Root);
            WriteOutcome device = Api.DeviceCreate(new(Records.Estate.OperatorId, "Channel fixture writer", "file"));
            Assert.True(device.Ok, device.Problem?.Message);
            RecordEnvelope held = Api.Session.Load().ById[device.Written!.Id];
            // Admission may share the device's second; it must not be put ahead of subsequent runtime writes.
            Records.Estate.SetClock(held.AtTime.AddSeconds(-1));
            Records.Add("admission", new() { ["principal"] = Records.Estate.OperatorId, ["status"] = "admitted", ["note"] = "Admit the isolated fixture writer." }, subject: held.Reference);
            Api.Providers = new ProviderRegistry();
            Api.Providers.Register(Provider);
            ReleaseGateSource.Prepare(Api, "Example/widget", Provider.HeadSha);
        }

        public void Dispose() { Api.Dispose(); Records.Dispose(); }
    }
}
