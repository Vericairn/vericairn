// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Policies;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;
using Vericairn.Runtime.Service;

namespace Vericairn.Workbench.Tests;

public partial class ReleaseJourneyTests
{
    private const string DestinationVersion = "1.0.0";
    private const string AlphaDestination = "Example/alpha";
    private const string BetaDestination = "Example/beta";
    private const string GammaDestination = "Example/gamma";
    private static readonly string[] EditionDecisionEffects = ["Retire version 1 and activate version 2."];
    private static readonly string[] EditionCarrierScope = ["Prepare drafts at both destinations."];
    private static readonly string[] EditionCarrierDeliverables = ["Draft artifacts"];

    [Fact]
    public async Task DestinationRowsShowPublicationOnlyForTheirOwnProductAndDestination()
    {
        (string root, _, _, _) = PrepareDestinationRows(publishAlpha: true);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var shell = new ShellViewModel(r => new ServiceConnection(r), new FakeRuntimeManager(), new Preferences(DestinationTemp("prefs-destinations")));
        await fixture.UiAsync(async () =>
        {
            await shell.OpenEstateAsync(root, cancellationToken);
            ReleaseWorkspace page = Assert.IsType<ReleaseWorkspace>(await shell.OpenReleaseAsync(cancellationToken));
            string[] expected =
            [
                $"{AlphaDestination}: published, observed",
                $"{BetaDestination}: no candidate recorded",
                $"{GammaDestination}: no candidate recorded",
            ];
            string[] actual = page.Destinations.OrderBy(row => row.Repository, StringComparer.Ordinal)
                .Select(row => $"{row.Repository}: {row.Availability}").ToArray();
            Assert.True(expected.SequenceEqual(actual), "Actual destination rows: " + string.Join(" | ", actual));
        });
    }

    [Fact]
    public async Task ARecoveredPublicationRemainsOnItsOwnWorkbenchDestinationRow()
    {
        (string root, string op, string product, FakeReleaseProvider provider) = PrepareDestinationRows(publishAlpha: false);
        using (var setup = new ServiceConnection(root))
        {
            EstateService api = setup.Service!;
            RecordPublicationAsBuilder(api, op, provider);
            JsonObject flow = FlowFixture.Gate();
            flow["subject"]!["fields"] = new JsonArray(
                new JsonObject { ["name"] = "product", ["type"] = "record", ["recordType"] = "product" },
                new JsonObject { ["name"] = "repository", ["type"] = "text" });
            flow["steps"] = new JsonArray(FlowFixture.Step("publish", "operation", "approver", reserved: "publish",
                action: "provider publish --repository {subject.repository}",
                done: new JsonArray(new JsonObject
                {
                    ["type"] = "release", ["subject"] = "{subject.product}",
                    ["fields"] = new JsonObject { ["status"] = "published", ["version"] = DestinationVersion },
                })));
            TemplateDefinition definition = TemplateDefinition.Read(TemplateFixture.Element(flow));
            string path = Path.Combine(root, TemplateFixture.TemplatePath(definition.Id, definition.Version));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, flow.ToJsonString());
            WriteOutcome work = api.NewRecord(new("work-order", op, Seed.Json("""
                {"key":"PUB-1","kind":"ordinary","title":"Record publication","intent":"Record the Alpha publication.","scope":["Observe at Alpha."],"exitQuestion":"Is the Alpha publication recorded?","inputs":[],"deliverables":["Publication record"]}
                """)));
            Assert.True(work.Ok, work.Problem?.Message);
            var goal = new JsonObject
            {
                ["title"] = "Release Widget at Alpha", ["objective"] = "Record the reserved act of publication.",
                ["kind"] = "finite", ["sponsor"] = op, ["budget"] = new JsonObject { ["wallMinutes"] = 30, ["attemptsPerStep"] = 1 },
                ["completion"] = new JsonArray(new JsonObject { ["record"] = FlowFixture.Marker("PUBLISHED") }),
                ["constraints"] = new JsonArray(), ["roles"] = new JsonArray(FlowFixture.Role("approver", op)), ["inputs"] = new JsonArray(),
                ["plan"] = new JsonObject
                {
                    ["policy"] = "given", ["approval"] = "sponsor-approves", ["workOrders"] = new JsonArray(work.Written!.Id),
                    ["flow"] = new JsonObject
                    {
                        ["pin"] = FlowFixture.Pin(definition),
                        ["subject"] = new JsonObject
                        {
                            ["product"] = new JsonObject { ["type"] = "product", ["id"] = product },
                            ["repository"] = AlphaDestination,
                        },
                    },
                },
            };
            WriteOutcome proposed = api.GoalPropose(new(op, TemplateFixture.Element(goal)));
            Assert.True(proposed.Ok, proposed.Problem?.Message);
            WriteOutcome activated = api.GoalActivate(proposed.Written!.Id, new(op));
            Assert.True(activated.Ok, activated.Problem?.Message);
        }

        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var shell = new ShellViewModel(r =>
        {
            var connection = new ServiceConnection(r);
            SetDestinationProvider(connection.Service!, provider);
            return connection;
        }, new FakeRuntimeManager(), new Preferences(DestinationTemp("prefs-recovered-publication"))) { ActingOverride = op };
        await fixture.UiAsync(async () =>
        {
            await shell.OpenEstateAsync(root, cancellationToken);
            ReleaseWorkspace page = Assert.IsType<ReleaseWorkspace>(await shell.OpenReleaseAsync(cancellationToken));
            page.Selected = Assert.Single(page.Destinations, row => row.Repository == AlphaDestination);

            await shell.ObserveReleaseAsync(page, cancellationToken);

            ReleaseResponse recovery = Assert.IsType<ReleaseResponse>(page.LastResponse);
            Assert.True(recovery.Ok, recovery.Message);
            Assert.Contains("observed published again", recovery.Message, StringComparison.Ordinal);
            DestinationRow alpha = Assert.Single(page.Destinations, row => row.Repository == AlphaDestination);
            DestinationRow beta = Assert.Single(page.Destinations, row => row.Repository == BetaDestination);
            Assert.Equal((recovery.ReleaseId, "published, observed"), (alpha.ReleaseId, alpha.Availability));
            Assert.Null(beta.ReleaseId);
            Assert.Equal("no candidate recorded", beta.Availability);
        });
    }

    [Fact]
    public async Task ObservingADestinationWithoutAPublicationCommandClearsThePriorDestinationsCommand()
    {
        (string root, string op, _, FakeReleaseProvider provider) = PrepareDestinationRows(publishAlpha: false);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var shell = new ShellViewModel(r =>
        {
            var connection = new ServiceConnection(r);
            SetDestinationProvider(connection.Service!, provider);
            return connection;
        }, new FakeRuntimeManager(), new Preferences(DestinationTemp("prefs-command")));
        await fixture.UiAsync(async () =>
        {
            await shell.OpenEstateAsync(root, cancellationToken);
            ReleaseWorkspace page = Assert.IsType<ReleaseWorkspace>(await shell.OpenReleaseAsync(cancellationToken));
            page.Selected = page.Destinations.Single(row => row.Repository == AlphaDestination);
            await page.ObserveAsync(shell.Api!, op, cancellationToken);
            Assert.Equal("candidate", page.LastResponse?.Status);
            Assert.Contains(AlphaDestination, page.Publish, StringComparison.Ordinal);

            page.Selected = page.Destinations.Single(row => row.Repository == BetaDestination);
            Assert.Empty(page.Publish);
            await page.ObserveAsync(shell.Api!, op, cancellationToken);
            Assert.Equal("dispatched", page.LastResponse?.Status);
            Assert.Null(page.LastResponse?.Publish);
            Assert.True(page.Publish.Length == 0, $"Beta response has no publication command. Workbench retained: {page.Publish}");
        });
    }

    [Fact]
    public async Task AnOlderFormatThreeRuntimeCannotSupplyOrObserveDestinationEvidence()
    {
        (string root, string op, _, FakeReleaseProvider provider) = PrepareDestinationRows(publishAlpha: true);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var shell = new ShellViewModel(r => new OlderReleaseConnection(r, provider), new FakeRuntimeManager(),
            new Preferences(DestinationTemp("prefs-older-runtime")));
        await fixture.UiAsync(async () =>
        {
            await shell.OpenEstateAsync(root, cancellationToken);
            ReleaseWorkspace page = Assert.IsType<ReleaseWorkspace>(await shell.OpenReleaseAsync(cancellationToken));
            DestinationRow beta = page.Destinations.Single(row => row.Repository == BetaDestination);
            page.Selected = beta;
            Assert.Equal("destination evidence unavailable", beta.Availability);
            Assert.Null(beta.ReleaseId);

            await page.ObserveAsync(shell.Api!, op, cancellationToken);
            Assert.Contains("did not supply the destination evidence", page.Status, StringComparison.Ordinal);
            Assert.Null(page.LastResponse);
            Assert.DoesNotContain(((OlderReleaseApi)shell.Api!).Calls, call => call.Name == "ReleaseObserve");
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AnOlderFormatThreeRuntimeCanObserveAnUnambiguousSingleDestination(bool recordCandidate)
    {
        (string root, string op, string product, FakeReleaseProvider provider) =
            PrepareDestinationRows(publishAlpha: false, singleDestination: true, recordCandidate: recordCandidate);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var shell = new ShellViewModel(r => new OlderReleaseConnection(r, provider), new FakeRuntimeManager(),
            new Preferences(DestinationTemp("prefs-single-destination")));
        await fixture.UiAsync(async () =>
        {
            await shell.OpenEstateAsync(root, cancellationToken);
            ReleaseWorkspace page = Assert.IsType<ReleaseWorkspace>(await shell.OpenReleaseAsync(cancellationToken));
            DestinationRow alpha = Assert.Single(page.Destinations);
            page.Selected = alpha;
            Assert.Null(alpha.Evidence);
            await page.ObserveAsync(shell.Api!, op, cancellationToken);

            var api = (OlderReleaseApi)shell.Api!;
            ReleaseObserveRequest request = Assert.IsType<ReleaseObserveRequest>(api.Observation);
            Assert.Equal(product, request.Product);
            Assert.Equal(DestinationVersion, request.Version);
            Assert.Equal(provider.Provider, request.Provider);
            Assert.Equal(AlphaDestination, request.Repository);
            ReleaseResponse response = Assert.IsType<ReleaseResponse>(page.LastResponse);
            Assert.Equal(recordCandidate ? "candidate" : "observed-success", response.Status);
            Assert.Equal(recordCandidate ? "draft observed; candidate recorded, not published" : "no candidate recorded", alpha.Availability);
            if (recordCandidate)
            {
                Assert.Equal(response.ReleaseId, alpha.ReleaseId);
                Assert.Contains(AlphaDestination, page.Publish, StringComparison.Ordinal);
            }
            else
            {
                Assert.NotNull(response.Candidate);
                Assert.Empty(page.Publish);
            }
        });
    }

    [Theory]
    [InlineData("2.0.0", "")]
    [InlineData("2.0.0-rc.1", "Keep. Then preserve the drafts.")]
    public async Task AnOlderFormatThreeRuntimeCannotAdvanceAnEditionTheRecordsRetire(string successor, string following)
    {
        (string root, string op, string product, FakeReleaseProvider provider) =
            PrepareDestinationRows(publishAlpha: false, singleDestination: true);
        using (var setup = new ServiceConnection(root))
        {
            SetDestinationProvider(setup.Service!, provider);
            RetireEdition(setup.Service!, op, product, successor, following: following);
            string run = SubmitDestination(setup.Service!, provider, product, op, successor, AlphaDestination);
            provider.CompleteRun(AlphaDestination, run, true, successor, ["new-alpha-linux-x64.zip"]);
        }

        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var shell = new ShellViewModel(r => new OlderReleaseConnection(r, provider), new FakeRuntimeManager(),
            new Preferences(DestinationTemp("prefs-retired-older-runtime")));
        await fixture.UiAsync(async () =>
        {
            await shell.OpenEstateAsync(root, cancellationToken);
            var api = (OlderReleaseApi)shell.Api!;
            ReleaseWorkspace page = Assert.IsType<ReleaseWorkspace>(await shell.OpenReleaseAsync(cancellationToken));
            DestinationRow retired = page.Destinations.Single(row => row.Version == DestinationVersion);
            page.Selected = retired;
            await page.ObserveAsync(shell.Api!, op, cancellationToken);
            Assert.Null(api.Observation);
            Assert.Null(page.LastResponse);
            Assert.Empty(page.Publish);
            Assert.False(page.CanAcceptDestination);
            Assert.Equal("destination evidence unavailable", retired.Availability);
            Assert.Contains("did not supply the destination evidence", page.Status, StringComparison.Ordinal);

            // The edition the decision selected is an ordinary single destination.
            page.Selected = page.Destinations.Single(row => row.Version == successor);
            Assert.True(page.CanAcceptDestination);
            await page.ObserveAsync(shell.Api!, op, cancellationToken);
            Assert.Equal(successor, Assert.IsType<ReleaseObserveRequest>(api.Observation).Version);
            Assert.True(page.LastResponse?.Ok, page.Status);
        });
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(true, false)]
    public async Task RetiringAnEditionWithdrawsTheCommandAnOlderFormatThreeRuntimeNamed(bool refresh, bool selected)
    {
        (string root, string op, string product, FakeReleaseProvider provider) =
            PrepareDestinationRows(publishAlpha: false, singleDestination: true);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var shell = new ShellViewModel(r => new OlderReleaseConnection(r, provider), new FakeRuntimeManager(),
            new Preferences(DestinationTemp("prefs-retired-after-observation")));
        await fixture.UiAsync(async () =>
        {
            await shell.OpenEstateAsync(root, cancellationToken);
            var api = (OlderReleaseApi)shell.Api!;
            ReleaseWorkspace page = Assert.IsType<ReleaseWorkspace>(await shell.OpenReleaseAsync(cancellationToken));
            page.Selected = Assert.Single(page.Destinations);
            await page.ObserveAsync(shell.Api!, op, cancellationToken);
            Assert.Contains(AlphaDestination, page.Publish, StringComparison.Ordinal);
            Assert.NotNull(api.Observation);
            api.Observation = null;

            // Without a selected row, the form's product and version name the same release.
            page.Product = page.Products.Single(row => row.Id == product);
            page.Version = DestinationVersion;
            RetireEdition((EstateService)api.Target, op, product, "2.0.0");
            if (refresh)
            {
                await shell.RefreshAsync(cancellationToken: cancellationToken);
                Assert.True(Assert.Single(page.Destinations).EvidenceUnavailable);
                Assert.Empty(page.Publish);
            }

            if (!selected) page.Selected = null;
            await page.ObserveAsync(shell.Api!, op, cancellationToken);
            Assert.Null(api.Observation);
            Assert.Empty(page.Publish);
            Assert.Contains("did not supply the destination evidence", page.Status, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData("timed-out", false)]
    [InlineData("timed-out", true)]
    [InlineData("unavailable", false)]
    [InlineData("unavailable", true)]
    [InlineData("cancelled", false)]
    [InlineData("cancelled", true)]
    public async Task AnObservationWhoseReadingFailsLeavesNoCommandFromAnOlderFormatThreeRuntime(string failure, bool throughShell)
    {
        (string root, string op, string product, FakeReleaseProvider provider) =
            PrepareDestinationRows(publishAlpha: false, singleDestination: true);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var shell = new ShellViewModel(r => new OlderReleaseConnection(r, provider), new FakeRuntimeManager(),
            new Preferences(DestinationTemp("prefs-failed-reading"))) { ActingOverride = op };
        await fixture.UiAsync(async () =>
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            await shell.OpenEstateAsync(root, cancellationToken);
            var api = (OlderReleaseApi)shell.Api!;
            ReleaseWorkspace page = Assert.IsType<ReleaseWorkspace>(await shell.OpenReleaseAsync(cancellationToken));
            page.Selected = Assert.Single(page.Destinations);
            Assert.Null(await ObserveAsync());
            string command = page.Publish;
            Assert.Contains(AlphaDestination, command, StringComparison.Ordinal);
            Assert.Equal(command, page.LastResponse?.Publish);
            RetireEdition((EstateService)api.Target, op, product, "2.0.0");

            api.Observation = null;
            var shownAtReadings = new List<string>();
            api.FailReading = () =>
            {
                shownAtReadings.Add(page.Publish);
                if (failure == "timed-out") return new ClientTimeoutException(false);
                if (failure == "unavailable") return new HttpRequestException(HttpRequestError.ConnectionError, "fixture connection refused");
                request.Cancel();
                return new OperationCanceledException(request.Token);
            };
            ClientFailure? stopped = await ObserveAsync();
            api.FailReading = null;

            Assert.True(page.Publish.Length == 0, $"The observation ended '{stopped?.Code}'. Workbench retained: {page.Publish}");
            Assert.Null(page.LastResponse);
            Assert.DoesNotContain(command, page.Status, StringComparison.Ordinal);
            Assert.Equal(failure, stopped?.Code);
            Assert.Null(api.Observation);
            Assert.NotEmpty(shownAtReadings);
            Assert.All(shownAtReadings, Assert.Empty);

            async Task<ClientFailure?> ObserveAsync()
            {
                if (throughShell)
                {
                    await shell.ObserveReleaseAsync(page, request.Token);
                    return shell.LastFailure;
                }

                Exception? exception = await Record.ExceptionAsync(() => page.ObserveAsync(shell.Api!, op, request.Token));
                return exception is null ? null : ClientFailure.FromException(exception);
            }
        });
    }

    [Fact]
    public async Task AnObservationThroughTheShellWithoutARuntimeLeavesNoEarlierCommand()
    {
        (string root, string op, _, FakeReleaseProvider provider) = PrepareDestinationRows(publishAlpha: false, singleDestination: true);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        OlderReleaseConnection? connection = null;
        using var shell = new ShellViewModel(r => connection = new OlderReleaseConnection(r, provider), new FakeRuntimeManager(),
            new Preferences(DestinationTemp("prefs-no-runtime"))) { ActingOverride = op };
        await fixture.UiAsync(async () =>
        {
            await shell.OpenEstateAsync(root, cancellationToken);
            ReleaseWorkspace page = Assert.IsType<ReleaseWorkspace>(await shell.OpenReleaseAsync(cancellationToken));
            page.Selected = Assert.Single(page.Destinations);
            await shell.ObserveReleaseAsync(page, cancellationToken);
            Assert.Contains(AlphaDestination, page.Publish, StringComparison.Ordinal);

            Assert.IsType<OlderReleaseConnection>(connection).Api = null;
            await shell.ObserveReleaseAsync(page, cancellationToken);
            Assert.True(page.Publish.Length == 0, $"The runtime was gone. Workbench retained: {page.Publish}");
            Assert.Null(page.LastResponse);
            Assert.Equal("unavailable", shell.LastFailure?.Code);
            Assert.Equal("The runtime is unavailable.", page.Status);
        });
    }

    [Fact]
    public async Task AnObservationWhoseReadingFailsLeavesNoCommandInTheStatusOfAnEarlierAnswer()
    {
        (string root, string op, string product, FakeReleaseProvider provider) =
            PrepareDestinationRows(publishAlpha: false, singleDestination: true);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var shell = new ShellViewModel(r => new OlderReleaseConnection(r, provider), new FakeRuntimeManager(),
            new Preferences(DestinationTemp("prefs-status-command")));
        await fixture.UiAsync(async () =>
        {
            await shell.OpenEstateAsync(root, cancellationToken);
            ReleaseWorkspace page = Assert.IsType<ReleaseWorkspace>(await shell.OpenReleaseAsync(cancellationToken));

            // With no destination rows, the operator observes by product and version and the answer's own text names the command.
            page.Selected = null;
            page.Destinations.Clear();
            page.Product = page.Products.Single(row => row.Id == product);
            page.Version = DestinationVersion;
            await page.ObserveAsync(shell.Api!, op, cancellationToken);
            string command = page.Publish;
            Assert.Contains(AlphaDestination, command, StringComparison.Ordinal);
            await shell.RefreshAsync(cancellationToken);
            Assert.NotNull(page.Selected);
            Assert.Contains(command, page.Status, StringComparison.Ordinal);

            var api = (OlderReleaseApi)shell.Api!;
            api.FailReading = () => new ClientTimeoutException(false);
            await Assert.ThrowsAsync<ClientTimeoutException>(() => page.ObserveAsync(shell.Api!, op, cancellationToken));
            api.FailReading = null;
            Assert.DoesNotContain(command, page.Status, StringComparison.Ordinal);
            Assert.Empty(page.Publish);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFreshCommandStaysAfterItsObservationAndTheRefreshThatFollows(bool askAgainMeanwhile)
    {
        (string root, string op, _, FakeReleaseProvider provider) =
            PrepareDestinationRows(publishAlpha: false, singleDestination: true);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var shell = new ShellViewModel(r => new OlderReleaseConnection(r, provider), new FakeRuntimeManager(),
            new Preferences(DestinationTemp("prefs-fresh-command"))) { ActingOverride = op };
        await fixture.UiAsync(async () =>
        {
            await shell.OpenEstateAsync(root, cancellationToken);
            var api = (OlderReleaseApi)shell.Api!;
            ReleaseWorkspace page = Assert.IsType<ReleaseWorkspace>(await shell.OpenReleaseAsync(cancellationToken));
            page.Selected = Assert.Single(page.Destinations);
            string candidate = Assert.IsType<string>(page.Selected.ReleaseId);
            Assert.Empty(page.Publish);

            // Workbench is still finishing the first observation when its command appears, so a second request does not start.
            int askedAgain = 0;
            page.PropertyChanged += (_, change) =>
            {
                if (!askAgainMeanwhile || change.PropertyName != nameof(ReleaseWorkspace.Publish) || page.Publish.Length == 0 || askedAgain++ > 0) return;
                Assert.True(shell.IsBusy);
                _ = shell.ObserveReleaseAsync(page, cancellationToken);
            };
            await shell.ObserveReleaseAsync(page, cancellationToken);

            Assert.Null(shell.LastFailure);
            Assert.Equal(askAgainMeanwhile, askedAgain > 0);
            Assert.Single(api.Calls, call => call.Name == "ReleaseObserve");
            Assert.Equal(candidate, page.LastResponse?.ReleaseId);
            Assert.Equal(candidate, page.Selected?.ReleaseId);
            Assert.Contains(AlphaDestination, page.Publish, StringComparison.Ordinal);
            Assert.Equal(page.LastResponse?.Publish, page.Publish);
        });
    }

    [Theory]
    [InlineData("statuses")]
    [InlineData("carrier")]
    public async Task AnOlderFormatThreeRuntimeHoldsWhenItsEditionRecordsCannotBeRead(string unreadable)
    {
        (string root, string op, string product, FakeReleaseProvider provider) =
            PrepareDestinationRows(publishAlpha: false, singleDestination: true);
        using (var setup = new ServiceConnection(root)) RetireEdition(setup.Service!, op, product, "2.0.0");
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var shell = new ShellViewModel(r => new OlderReleaseConnection(r, provider), new FakeRuntimeManager(),
            new Preferences(DestinationTemp("prefs-unreadable-edition")));
        await fixture.UiAsync(async () =>
        {
            await shell.OpenEstateAsync(root, cancellationToken);
            var api = (OlderReleaseApi)shell.Api!;
            api.Unreadable = unreadable == "statuses" ? "work-status" : "work-order";
            ReleaseWorkspace page = Assert.IsType<ReleaseWorkspace>(await shell.OpenReleaseAsync(cancellationToken));
            page.Selected = Assert.Single(page.Destinations);
            await page.ObserveAsync(shell.Api!, op, cancellationToken);
            Assert.Null(api.Observation);
            Assert.Empty(page.Publish);
            Assert.True(page.Selected.EvidenceUnavailable);
        });
    }

    [Theory]
    [InlineData("ordinary retirement")]
    [InlineData("no successor status")]
    [InlineData("other decision")]
    [InlineData("other successor")]
    [InlineData("other product")]
    public async Task AnOlderFormatThreeRuntimeStillObservesWhenNoEditionIsRetired(string statuses)
    {
        (string root, string op, string product, FakeReleaseProvider provider) =
            PrepareDestinationRows(publishAlpha: false, singleDestination: true);
        using (var setup = new ServiceConnection(root))
        {
            EstateService service = setup.Service!;
            string subject = statuses == "other product" ? service.Records("product").Single(record => record.Id != product).Id : product;
            RetireEdition(service, op, subject, "2.0.0", statuses);
        }

        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var shell = new ShellViewModel(r => new OlderReleaseConnection(r, provider), new FakeRuntimeManager(),
            new Preferences(DestinationTemp("prefs-unretired-edition")));
        await fixture.UiAsync(async () =>
        {
            await shell.OpenEstateAsync(root, cancellationToken);
            var api = (OlderReleaseApi)shell.Api!;
            ReleaseWorkspace page = Assert.IsType<ReleaseWorkspace>(await shell.OpenReleaseAsync(cancellationToken));
            page.Selected = Assert.Single(page.Destinations);
            await page.ObserveAsync(shell.Api!, op, cancellationToken);
            Assert.NotNull(api.Observation);
            Assert.Equal("candidate", page.LastResponse?.Status);
            Assert.Contains(AlphaDestination, page.Publish, StringComparison.Ordinal);
        });
    }

    [Fact]
    public async Task ARetirementStaysInForceForAnOlderFormatThreeRuntimeAfterItsStatusIsSuperseded()
    {
        (string root, string op, string product, FakeReleaseProvider provider) =
            PrepareDestinationRows(publishAlpha: false, singleDestination: true);
        using (var setup = new ServiceConnection(root))
        {
            EstateService service = setup.Service!;
            SetDestinationProvider(service, provider);
            RetireEdition(service, op, product, "2.0.0");
            foreach (RecordResponse status in service.Records("work-status"))
            {
                JsonElement subject = status.Envelope.GetProperty("subject");
                WriteOutcome revised = service.NewRecord(new NewRecordRequest("work-status", op, Seed.Json("""{"status":"active","note":"Correct the note."}"""),
                    $"work-order:{subject.GetProperty("id").GetString()}:{subject.GetProperty("hash").GetString()}", status.Id));
                Assert.True(revised.Ok, revised.Problem?.Message);
            }

            // The Runtime that reads edition authority keeps the retirement, so the fallback keeps it too.
            Assert.Equal("retired", service.ReleaseObserve(new ReleaseObserveRequest(DestinationVersion, AlphaDestination, op,
                Product: product, Provider: provider.Provider)).Status);
        }

        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var shell = new ShellViewModel(r => new OlderReleaseConnection(r, provider), new FakeRuntimeManager(),
            new Preferences(DestinationTemp("prefs-superseded-status")));
        await fixture.UiAsync(async () =>
        {
            await shell.OpenEstateAsync(root, cancellationToken);
            ReleaseWorkspace page = Assert.IsType<ReleaseWorkspace>(await shell.OpenReleaseAsync(cancellationToken));
            page.Selected = Assert.Single(page.Destinations);
            await page.ObserveAsync(shell.Api!, op, cancellationToken);
            Assert.Null(((OlderReleaseApi)shell.Api!).Observation);
            Assert.Empty(page.Publish);
        });
    }

    [Fact]
    public async Task DestinationRowsKeepTheEarlierEditionHistoricalAlongsideTheAuthorizedEdition()
    {
        const string successor = "2.0.0";
        (string root, string op, string product, FakeReleaseProvider provider) = PrepareDestinationRows(publishAlpha: false);
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using var shell = new ShellViewModel(r =>
        {
            var connection = new ServiceConnection(r);
            SetDestinationProvider(connection.Service!, provider);
            return connection;
        }, new FakeRuntimeManager(), new Preferences(DestinationTemp("prefs-retirement")));
        await fixture.UiAsync(async () =>
        {
            await shell.OpenEstateAsync(root, cancellationToken);
            EstateService service = Assert.IsType<EstateService>(shell.Api);
            ReleaseWorkspace page = Assert.IsType<ReleaseWorkspace>(await shell.OpenReleaseAsync(cancellationToken));
            page.Selected = Row(DestinationVersion, AlphaDestination);
            await page.ObserveAsync(service, op, cancellationToken);
            Assert.Contains(AlphaDestination, page.Publish, StringComparison.Ordinal);

            string betaRun = Assert.IsType<string>(Row(DestinationVersion, BetaDestination).Run);
            provider.CompleteRun(BetaDestination, betaRun, true, DestinationVersion, ["old-beta-linux-x64.zip"]);
            Assert.True(Observe(DestinationVersion, BetaDestination).Ok);
            RetireEdition(service, op, product, successor);
            PrepareSuccessor(AlphaDestination, "new-alpha-linux-x64.zip");
            PrepareSuccessor(BetaDestination, "new-beta-linux-x64.zip");
            RecordWritten candidate = Assert.IsType<RecordWritten>(Observe(successor, AlphaDestination).Candidate);
            AcceptDestinationCandidate(service, op, candidate);
            Assert.True(Observe(successor, BetaDestination).Ok);
            provider.Publish(AlphaDestination, "v" + successor);
            Assert.Equal("published", Observe(successor, AlphaDestination).Status);
            await shell.RefreshAsync(cancellationToken: cancellationToken);

            Assert.Same(Row(successor, AlphaDestination), page.Selected);
            Assert.Empty(page.Publish);
            foreach (string destination in new[] { AlphaDestination, BetaDestination })
            {
                DestinationRow historical = Row(DestinationVersion, destination);
                Assert.Contains("historical edition", historical.Heading, StringComparison.Ordinal);
                Assert.Contains("Authorized edition: " + successor, historical.Detail, StringComparison.Ordinal);
                Assert.Contains("Draft release v" + DestinationVersion, historical.Detail, StringComparison.Ordinal);
                Assert.Contains("authorized edition", Row(successor, destination).Heading, StringComparison.Ordinal);
            }
            DestinationRow alpha = Row(successor, AlphaDestination);
            Assert.Equal("published, observed", alpha.Availability);
            Assert.Contains("Last provider observation: Publication observed", alpha.Detail, StringComparison.Ordinal);
            DestinationRow beta = Row(successor, BetaDestination);
            Assert.Equal("no candidate recorded", beta.Availability);
            Assert.Contains("Draft release v" + successor, beta.Detail, StringComparison.Ordinal);
            page.Selected = Row(DestinationVersion, AlphaDestination);
            Assert.Empty(page.Publish);

            DestinationRow Row(string version, string destination) => page.Destinations.Single(row => row.Version == version && row.Repository == destination);
            ReleaseResponse Observe(string version, string destination) =>
                service.ReleaseObserve(new ReleaseObserveRequest(version, destination, op, Product: product, Provider: provider.Provider));
            void PrepareSuccessor(string destination, string artifact)
            {
                string run = SubmitDestination(service, provider, product, op, successor, destination);
                provider.CompleteRun(destination, run, true, successor, [artifact]);
            }
        });
    }

    private static void RetireEdition(EstateService service, string op, string product, string successor, string statuses = "paired", string following = "")
    {
        RecordWritten earlier = Carrier("REL-1", DestinationVersion);
        RecordWritten next = Carrier("REL-2", successor);
        RecordWritten decision = Decide();
        string retired = $"Retired under decision {decision.Id}; successor {successor}.{following}";
        string active = $"Active under decision {decision.Id}; succeeds {DestinationVersion}.{following}";
        switch (statuses)
        {
            case "ordinary retirement":
                retired = active = "Prepare the next edition.";
                break;
            case "other decision":
                active = $"Active under decision {Decide().Id}; succeeds {DestinationVersion}.";
                break;
            case "other successor":
                retired = $"Retired under decision {decision.Id}; successor 2.1.0.";
                break;
        }
        Status(earlier, "retired", retired);
        if (statuses != "no successor status") Status(next, "active", active);

        RecordWritten Decide() => Write(new NewRecordRequest("decision", op, JsonSerializer.SerializeToElement(new
        {
            title = "Select the first public edition",
            statement = "Retire version 1 and select version 2 as the first public edition.",
            summary = "Version 2 is the first public edition.",
            synthesis = "The earlier draft observations stay in history.",
            effects = EditionDecisionEffects,
            affects = new[] { earlier.Id, next.Id },
            decidedBy = op,
            decidedAt = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow),
            stake = "low",
            notAuthorized = Array.Empty<string>(),
        })));

        RecordWritten Carrier(string key, string version)
        {
            JsonElement body = JsonSerializer.SerializeToElement(new
            {
                key, kind = "ordinary", title = "Prepare release " + version, intent = "Prepare an edition for publication.",
                scope = EditionCarrierScope, exitQuestion = "Is the edition ready?",
                deliverables = EditionCarrierDeliverables, inputs = Array.Empty<object>(), releasePlan = new { product, version },
            });
            return Write(new NewRecordRequest("work-order", op, body, Expected: PolicyBasis.Hash(body)));
        }
        void Status(RecordWritten carrier, string status, string note) => Write(new NewRecordRequest("work-status", op,
            JsonSerializer.SerializeToElement(new { status, note }),
            $"work-order:{carrier.Id}:{carrier.Hash}"));
        RecordWritten Write(NewRecordRequest request)
        {
            WriteOutcome outcome = service.NewRecord(request);
            Assert.True(outcome.Ok, outcome.Problem?.Message);
            return Assert.IsType<RecordWritten>(outcome.Written);
        }
    }

    private static (string Root, string Operator, string Product, FakeReleaseProvider Provider) PrepareDestinationRows(
        bool publishAlpha, bool singleDestination = false, bool recordCandidate = true)
    {
        string root = DestinationTemp("estate");
        string scratch = DestinationTemp("estate-inputs");
        string op = Seed.Init(root);
        string widget = Seed.Id(Seed.Cli("--estate", root, "--json", "records", "new", "product", "--by", op, "--body", Seed.Write(scratch, "widget.json", Product)));
        string gadget = Seed.Id(Seed.Cli("--estate", root, "--json", "records", "new", "product", "--by", op, "--body", Seed.Write(scratch, "gadget.json", """
            {"name":"Gadget","slug":"gadget","summary":"A gadget.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"The command line."}]}
            """)));
        string device = Seed.Id(Seed.Cli("--estate", root, "--json", "devices", "create", "--principal", op, "--name", "Release device", "--custody", "file"));
        Seed.Cli("--estate", root, "--json", "devices", "admit", device, "--by", op, "--note", "Admitted for the destination rows.");

        var provider = new FakeReleaseProvider();
        using var setup = new ServiceConnection(root);
        EstateService service = setup.Service!;
        Assert.Equal(3, service.Health().RecordFormat);
        SetDestinationProvider(service, provider);
        string run = SubmitDestination(service, provider, widget, op, DestinationVersion, AlphaDestination);
        if (!singleDestination)
        {
            SubmitDestination(service, provider, widget, op, DestinationVersion, BetaDestination);
            SubmitDestination(service, provider, gadget, op, DestinationVersion, GammaDestination);
        }

        provider.CompleteRun(AlphaDestination, run, true, DestinationVersion, ["old-alpha-linux-x64.zip"]);
        if (!recordCandidate) return (root, op, widget, provider);
        var observation = new ReleaseObserveRequest(DestinationVersion, AlphaDestination, op, Product: widget, Provider: provider.Provider);
        ReleaseResponse prepared = service.ReleaseObserve(observation);
        Assert.True(prepared.Ok, prepared.Message);
        RecordWritten candidate = Assert.IsType<RecordWritten>(prepared.Candidate);
        AcceptDestinationCandidate(service, op, candidate);
        if (publishAlpha)
        {
            provider.Publish(AlphaDestination, "v" + DestinationVersion);
            ReleaseResponse published = service.ReleaseObserve(observation);
            Assert.True(published.Status == "published", published.Message);
        }
        return (root, op, widget, provider);
    }

    // An earlier runtime let a builder with a grant record the publication, which a reserved step cannot count.
    private static void RecordPublicationAsBuilder(EstateService service, string op, FakeReleaseProvider provider)
    {
        string builder = Written(new("principal", op, Seed.Json("""{"kind":"agent","name":"Builder","roles":["builder"],"agent":{"vendor":"Example","product":"Example Agent"}}"""))).Id;
        string decision = Written(new("decision", op, Seed.Json($$"""
            {"title":"Delegate","stake":"low","notAuthorized":[],"statement":"Engineer.","summary":"Delegation.","synthesis":"Standing delegation.","effects":["builder engineers"],"affects":[],"decidedBy":"{{op}}","decidedAt":"2026-10-13T12:00:00Z"}
            """))).Id;
        Written(new("authority", op, Seed.Json($$"""
            {"grantee":"{{builder}}","scope":["local-engineering"],"reserved":["publication"],"conditions":["label self-review"],"basis":"{{decision}}"}
            """)));
        WriteOutcome device = service.DeviceCreate(new(builder, "Release builder", "file"));
        Assert.True(device.Ok, device.Problem?.Message);
        WriteOutcome admitted = service.DeviceAdmit(new(device.Written!.Id, op, "Admitted for the earlier publication."));
        Assert.True(admitted.Ok, admitted.Problem?.Message);

        provider.Publish(AlphaDestination, "v" + DestinationVersion);
        ReleaseObservation live = provider.ObserveRelease(AlphaDestination, "v" + DestinationVersion, new Dictionary<string, string>(StringComparer.Ordinal))!;
        EstateModel model = service.Session.Load();
        RecordEnvelope candidate = Assert.Single(model.Current("release"));
        RecordEnvelope operation = Assert.IsType<RecordEnvelope>(ReleaseDestinationBinding.Resolve(model, Assert.Single(ReleaseDestinationBinding.BuildEvidence(candidate))));
        JsonObject published = ReleaseFlow.PublishedBody(model, candidate, operation, live, out byte[]? observation);
        service.Session.Objects.Put(Assert.IsType<byte[]>(observation));
        Written(new("release", builder, TemplateFixture.Element(published), $"product:{candidate.Subject!.Id}", candidate.Id, Expected: candidate.ComputedHash));

        RecordWritten Written(NewRecordRequest request)
        {
            WriteOutcome outcome = service.NewRecord(request);
            Assert.True(outcome.Ok, outcome.Problem?.Message);
            return Assert.IsType<RecordWritten>(outcome.Written);
        }
    }

    private static string SubmitDestination(EstateService service, FakeReleaseProvider provider, string product, string op, string version, string destination)
    {
        ReleaseGateSource.Prepare(service, destination, provider.HeadSha);
        ReleaseResponse response = service.ReleaseSubmit(new ReleaseSubmitRequest(product, version, destination, op, Provider: provider.Provider,
            Commit: provider.HeadSha, Expected: service.Record(product)!.Hash) { ClientBuild = EstateService.Version });
        Assert.True(response.Status == "dispatched", response.Message);
        return Assert.IsType<string>(response.Run);
    }

    private static void AcceptDestinationCandidate(EstateService service, string op, RecordWritten candidate)
    {
        WriteOutcome accepted = service.NewRecord(new NewRecordRequest("acceptance", op,
            Seed.Json("""{"statement":"Accept the Alpha candidate.","basis":[],"self":true}"""), $"release:{candidate.Id}:{candidate.Hash}"));
        Assert.True(accepted.Ok, accepted.Problem?.Message);
    }

    private static string DestinationTemp(string purpose) => Directory.CreateDirectory(Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "fix201-" + purpose + "-" + Guid.NewGuid().ToString("N"))).FullName;

    private static void SetDestinationProvider(EstateService service, FakeReleaseProvider provider)
    {
        service.Providers = new ProviderRegistry();
        service.Providers.Register(provider);
        Vericairn.Cli.Composition.Register(service.Providers);
    }

    private sealed class OlderReleaseConnection : IEstateConnection
    {
        private readonly ServiceConnection service;

        public OlderReleaseConnection(string root, FakeReleaseProvider provider)
        {
            service = new(root);
            SetDestinationProvider(service.Service!, provider);
            Api = DispatchProxy.Create<IEstateApi, OlderReleaseApi>();
            ((OlderReleaseApi)Api).Target = service.Api!;
        }

        public IEstateApi? Api { get; set; }
        public string Root => service.Root;
        public string Mode => service.Mode;
        public string Where => service.Where;
        public void Refresh() => service.Refresh();
        public void Dispose() => service.Dispose();
    }

    public class OlderReleaseApi : FirstLaunchTests.ApiMeter
    {
        public ReleaseObserveRequest? Observation { get; set; }

        /// <summary>A record type this Runtime fails to read, by its list or by one record.</summary>
        public string? Unreadable { get; set; }

        /// <summary>How this Runtime stops answering, asked at each call; null while it answers.</summary>
        public Func<Exception>? FailReading { get; set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (FailReading is { } fail) throw fail();
            if (targetMethod?.Name == nameof(IEstateApi.RecordsAsync) && args is ["operation", CancellationToken cancellationToken])
                return OperationsWithoutProjection(cancellationToken);
            if (targetMethod?.Name == nameof(IEstateApi.ReleaseObserveAsync) && args is [ReleaseObserveRequest request, _])
                Observation = request;
            if (Unreadable is not null && targetMethod?.Name == nameof(IEstateApi.RecordsAsync) && args?[0] is string type && type == Unreadable)
                return Task.FromException<IReadOnlyList<RecordResponse>>(new IOException("fixture records unavailable"));
            if (Unreadable is not null && targetMethod?.Name == nameof(IEstateApi.RecordAsync) && args is [string id, CancellationToken token])
                return ReadableRecord(id, token);
            return base.Invoke(targetMethod, args);
        }

        private async Task<RecordResponse?> ReadableRecord(string id, CancellationToken cancellationToken)
        {
            RecordResponse? record = await Target.RecordAsync(id, cancellationToken).ConfigureAwait(false);
            return record?.Type == Unreadable ? throw new IOException("fixture record unavailable") : record;
        }

        private async Task<IReadOnlyList<RecordResponse>> OperationsWithoutProjection(CancellationToken cancellationToken)
        {
            IReadOnlyList<RecordResponse> records = await Target.RecordsAsync("operation", cancellationToken).ConfigureAwait(false);
            return records.Select(record => new RecordResponse(record.Path, record.Id, record.Type, record.Hash, record.Current, record.Envelope)).ToArray();
        }
    }
}
