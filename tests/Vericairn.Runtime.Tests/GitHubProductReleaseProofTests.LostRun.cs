// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Workers;
using Vericairn.TestSupport;

namespace Vericairn.Runtime.Tests;

public sealed partial class GitHubProductReleaseProofTests
{
    private const string LookAtTheProvider = "look at the provider for a run of commit 0123456789ab. If there is one, finish the release by hand as Vericairn's guide describes under "
        + "\"When checked observation cannot finish a release\". If there is none, use the next version number, for example 1.0.1.";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ALostAnswerUnderTheGeneralProofNamesOnlyWaysThatAreOpen(bool resumed)
    {
        // GitHub took the dispatch, and its answer named no run. No observation can record that build, and nothing proves that there is none.
        using var fixture = new Fixture(receipt: false);
        RecordEnvelope? stop = resumed ? fixture.ResumeAHeldRelease() : null;
        if (!resumed)
        {
            ReleaseResponse sent = fixture.Service.ReleaseSubmit(fixture.Submit);
            Assert.Equal("uncertain", sent.Status);
            Assert.EndsWith(" Nothing here proves that no build was started. Next: " + LookAtTheProvider, sent.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("bserve", sent.Message, StringComparison.Ordinal);
        }

        var before = fixture.RecordPins();

        ReleaseResponse observed = fixture.Service.ReleaseObserve(fixture.Observe);
        ReleaseResponse canceled = fixture.Service.ReleaseObserve(fixture.Observe with { Cancel = "No run was found." });

        Assert.Equal(("held", true), (observed.Status, observed.Ok));
        Assert.EndsWith(" Dispatch remains held. Nothing here proves that no build was started. Next: " + LookAtTheProvider, observed.Message, StringComparison.Ordinal);
        Assert.False(canceled.Ok);
        List<ReleaseResponse> answers = [observed];
        if (stop is not null)
        {
            answers.AddRange(canceled, fixture.Service.ReleaseObserve(fixture.Observe with { Resume = stop.Id }), fixture.Service.ReleaseSubmit(fixture.Submit),
                fixture.Service.ReleaseObserve(fixture.Observe with { PreviewRecovery = true }));
            Assert.All(answers.Skip(1), answer => Assert.EndsWith(" Nothing here proves that no build was started, so the release is neither resumed nor canceled. Next: "
                + LookAtTheProvider, answer.Message, StringComparison.Ordinal));
        }
        else
        {
            answers.AddRange(canceled, fixture.Service.ReleaseSubmit(fixture.Submit), fixture.Service.ReleaseSubmit(fixture.Submit with { Reconciliation = "I saw no run." }));
            RecordEnvelope current = Assert.Single(fixture.Service.Session.Load().Current("operation"), record => EstateModel.BodyString(record, "status") == "uncertain");
            Assert.All(answers.Skip(1), answer =>
            {
                Assert.Contains($"What became of operation {current.Id} is not known here. Nothing here proves that no build was started, so the release is neither submitted again nor canceled. Next: "
                    + LookAtTheProvider, answer.Message, StringComparison.Ordinal);
                Assert.DoesNotContain("bserve", answer.Message, StringComparison.Ordinal);
            });
        }

        Assert.All(answers, answer =>
        {
            Assert.DoesNotContain("--cancel", answer.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("which records its build", answer.Message, StringComparison.Ordinal);
        });
        Assert.Equal(before, fixture.RecordPins());
        Assert.Equal(1, fixture.Dispatches);
    }

    [Fact]
    public void AnAttemptThatAPersonCanceledWithoutItsRunLeadsToTheProviderToo()
    {
        // The answer of the resumption named no run, and a person canceled the attempt by hand. This journal still has its claim.
        using var fixture = new Fixture(receipt: false);
        RecordEnvelope stop = fixture.ResumeAHeldRelease();
        RecordEnvelope attempt = Assert.Single(fixture.Service.Session.Load().Current("operation"), record => EstateModel.BodyString(record, "status") == "uncertain");
        JsonObject body = JsonNode.Parse(attempt.Body.GetRawText())!.AsObject();
        (body["status"], body["reconciliation"]) = ("canceled", "I saw no run.");
        RecordWritten canceled = RunEstate.Ok(fixture.Service.NewRecord(new("operation", fixture.Observe.By, JsonSerializer.SerializeToElement(body),
            $"product:{attempt.Subject!.Id}", attempt.Id, Expected: attempt.ComputedHash)));

        foreach (ReleaseResponse answer in new[] { fixture.Service.ReleaseSubmit(fixture.Submit), fixture.Service.ReleaseObserve(fixture.Observe with { Resume = stop.Id }) })
            Assert.Equal($"What became of operation {canceled.Id} is not known here. Nothing here proves that no build was started, so the release is neither submitted again nor canceled. Next: "
                + LookAtTheProvider, answer.Message);
        Assert.Equal(1, fixture.Dispatches);
    }

    [Fact]
    public void AVerifiedRefusalWithoutItsRecordKeepsItsCancellation()
    {
        // GitHub refused the dispatch, and the process ended before the refusal was recorded. The journal has its entry.
        using var fixture = new Fixture();
        fixture.DispatchRefusal = HttpStatusCode.NotFound;
        int signatures = 0;
        fixture.Service.BeforeSigningRecord = () =>
        {
            if (++signatures == 2) throw new OperationCanceledException("The process ends here.");
        };
        Assert.Throws<OperationCanceledException>(() => fixture.Service.ReleaseSubmit(fixture.Submit));
        fixture.Reopen();

        Assert.Contains("The release journal of this folder proves that nothing was started. Next: use release observe --cancel <reason>, then submit the release again.",
            fixture.Service.ReleaseSubmit(fixture.Submit).Message, StringComparison.Ordinal);
        ReleaseResponse observed = fixture.Service.ReleaseObserve(fixture.Observe);

        Assert.EndsWith(" Dispatch remains held. The release journal of this folder proves that nothing was started. Next: use release observe --cancel <reason>, then submit the release again.",
            observed.Message, StringComparison.Ordinal);
        Assert.True(fixture.Service.ReleaseObserve(fixture.Observe with { Cancel = "GitHub refused it." }).Ok);
        fixture.DispatchRefusal = null;
        Assert.True(fixture.Service.ReleaseSubmit(fixture.Submit with { Reconciliation = "The workflow file is there now." }).Ok);
        Assert.Equal(1, fixture.Dispatches);
    }

    public sealed partial class Fixture
    {
        /// <summary>Holds the release for its notes, approves it as the operator and resumes it once. Returns the stop.</summary>
        public RecordEnvelope ResumeAHeldRelease()
        {
            const string question = "Should the widget keep the old input?";
            byte[] notes = Encoding.UTF8.GetBytes(question + "\n");
            RecordWritten outside = RunEstate.Ok(Service.NewRecord(new("ask", Estate.Estate.BuilderId, RunEstate.Json($$"""
                {"to":"{{Observe.By}}","question":"{{question}}","recommendation":"Review the input.","consequence":"The input waits.","state":"open"}
                """))));
            ReleaseNoteExposure.Remember(Service.Session.Home, Service.Session.Manifest.Estate, notes, [Service.Session.Load().ById[outside.Id].Reference]);
            ReleaseGateSource.Prepare(Service, Repository, Commit, path => path == "docs/releases/1.0.0/release-notes.md" ? notes : null);
            ReleaseResponse held = Service.ReleaseSubmit(Submit);
            Assert.False(held.Ok);
            RecordEnvelope stop = Service.Session.Load().ById[held.Operation!.Id];
            using (var signer = new WritePresenceSigner(Estate.Estate, Service, "desktop", charterPresence: null))
            {
                RecordEnvelope request = Assert.Single(Service.Session.Load().Current("operator-request"), item => item.Subject == stop.Reference);
                Service.RenderedCutReview = (device, _) => device == signer.Device;
                RunEstate.Ok(Service.OperatorRequestDone(request.Id, new(Observe.By, Expected: request.ComputedHash)));
                Service.RenderedCutReview = null;
            }

            ReleaseResponse resumed = Service.ReleaseObserve(Observe with { Resume = stop.Id });
            Assert.Equal(("uncertain", 1), (resumed.Status, Dispatches));
            return stop;
        }
    }
}
