// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Text.Json;
using Vericairn.Cli;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Sdk;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class RunReconciliationCommandTests
{
    [Fact]
    public void AnEmptyBatchReportsThatIneligibleRunsRemainOpen()
    {
        using var estate = new TestEstate(3);
        IEstateApi api = Api(new(estate.OperatorId, []) { OpenRuns = 2 });
        CliHarness.Outcome result = CliHarness.RunWithApi(api, null, "--estate", estate.Root, "run", "reconcile", "--settled");

        Assert.Equal(0, result.Code);
        Assert.Contains("2 unconfined runs remain open. None is eligible for the batch on this machine.", result.Out, StringComparison.Ordinal);
        Assert.Null(Assert.Single(((ReconciliationApi)api).Requests).Settlements);
    }

    [Fact]
    public void ThePreviewLabelsTheRecordedExitAuthorAndObservedLiveness()
    {
        using var estate = new TestEstate(3);
        RunReconcileItem item = new("run", "observed-success", "settlement", "2026-11-28T00:00:00Z", "The harness exited.")
        {
            ObservedBy = "observer",
            Liveness = "gone",
        };
        IEstateApi api = Api(new(estate.OperatorId, [item]) { OpenRuns = 2 });
        CliHarness.Outcome result = CliHarness.RunWithApi(api, null, "--estate", estate.Root, "run", "reconcile", "--settled", "--check");

        Assert.Equal(0, result.Code);
        Assert.Contains("recorded processes gone", result.Out, StringComparison.Ordinal);
        Assert.Contains("Exit observation by observer", result.Out, StringComparison.Ordinal);
        Assert.Contains("1 other unconfined run remains open.", result.Out, StringComparison.Ordinal);
        Assert.Null(Assert.Single(((ReconciliationApi)api).Requests).Settlements);
    }

    [Fact]
    public void AConnectionIdIsResolvedWithoutFallingBackToTheLocalEstate()
    {
        using var estate = new TestEstate(3);
        IEstateApi api = Api(new(estate.OperatorId, []));
        string missingConnection = Ulid.NewUlid().Value;
        CliHarness.Outcome result = CliHarness.RunWithApi(api, null, "--estate", estate.Root, "run", "reconcile", "--settled", "--connection", missingConnection);

        Assert.Equal(2, result.Code);
        Assert.Contains($"No connection {missingConnection}", result.Err, StringComparison.Ordinal);
        Assert.Empty(((ReconciliationApi)api).Requests);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADeclaredCliConnectionCannotSignABatch(bool hasPresenceDevice)
    {
        string scratch = CliHarness.TempDirectory("reconcile-connection");
        try
        {
            using var home = new CliHarness.IsolatedHome(scratch);
            string id = Ulid.NewUlid().Value;
            string person = Ulid.NewUlid().Value;
            var connection = new RuntimeConnection(id, "localhost:1", Ulid.NewUlid().Value, null, "fixture-runtime",
                "fixture-device", "fixture-public-key", person, null, [], RecordParser.FormatTimestamp(DateTimeOffset.UtcNow))
            {
                PresenceDevice = hasPresenceDevice ? "fixture-presence-device" : null,
            };
            string directory = Path.Combine(VericairnHome.Path(), "connections");
            Directory.CreateDirectory(directory);
            CliHarness.WriteJson(directory, id + ".json", JsonSerializer.Serialize(connection, ProtocolJson.Options));
            IEstateApi api = Api(new(person, []));

            CliHarness.Outcome result = CliHarness.RunWithApi(api, null,
                "--estate", scratch, "run", "reconcile", "--settled", "--connection", id);

            Assert.Equal(2, result.Code);
            Assert.Equal("error: A CLI connection's device has declared presence and cannot sign a reconciliation batch. "
                + "On a Mac running the runtime with the Secure Enclave helper, use vericairn run reconcile --settled with an admitted device that verifies presence, "
                + "created there without pairing using devices create after the runs started and unlisted by every open unconfined run. "
                + "For the SDK, authenticate as a paired request device for the same person and use DeviceSignedRecords.ReconcileRunsWithPresenceAsync "
                + "to sign with that same locally enrolled presence device. "
                + "The SDK also accepts a verified Android presence signature for either form of reconciliation when no open unconfined run lists the device. "
                + "Reconciliation in the Remote app is planned under REMOTE-13. "
                + "On Linux and Windows, devices create cannot create a presence device. "
                + "Reading runs stay open until reconciled.", result.Err.TrimEnd());
            Assert.Empty(((ReconciliationApi)api).Requests);
        }
        finally { Directory.Delete(scratch, recursive: true); }
    }

    [Fact]
    public void LocalReconciliationSendsEveryPreviewPinAndReportsTheWrittenRecord()
    {
        using var estate = new TestEstate(3);
        string[] pins = ["first-settlement", "second-settlement"];
        var preview = new RunReconcileResponse(estate.OperatorId, [.. pins.Select(pin => new RunReconcileItem(pin, "observed-success", pin, null, null))]);
        RecordWritten written = new("fixture-path", "fixture-record", "fixture-hash");
        IEstateApi api = Api(preview);
        var fixedApi = (ReconciliationApi)api;
        fixedApi.Settled = preview with { Written = written };

        CliHarness.Outcome result = CliHarness.RunWithApi(api, null,
            "--estate", estate.Root, "run", "reconcile", "--settled", "--json");

        Assert.Equal(0, result.Code);
        Assert.Collection(fixedApi.Requests,
            request =>
            {
                Assert.Null(request.By);
                Assert.Null(request.Settlements);
                Assert.Null(request.PresenceDevice);
            },
            request =>
            {
                Assert.Equal(preview.By, request.By);
                Assert.Equal(pins, request.Settlements);
                Assert.Null(request.PresenceDevice);
            });
        Assert.Equal(written.Id, result.Json.GetProperty("written").GetProperty("id").GetString());
        Assert.Equal(JsonValueKind.Null, result.Json.GetProperty("prepared").ValueKind);
    }

    private static IEstateApi Api(RunReconcileResponse response)
    {
        IEstateApi api = DispatchProxy.Create<IEstateApi, ReconciliationApi>();
        ((ReconciliationApi)api).Response = response;
        return api;
    }

    [Fact]
    public void ARefusedReconciliationReportsEveryFinding()
    {
        using var estate = new TestEstate(3);
        var preview = new RunReconcileResponse(estate.OperatorId,
            [new("run", "observed-success", "settlement", null, null)]);
        IEstateApi api = Api(preview);
        FindingDto[] findings =
        [
            new("error", "batch.unreadable", "journal/first.json", "The journal cannot be read."),
            new("warning", "batch.review", "journal/second.json", "Inspect the earlier receipt."),
        ];
        ((ReconciliationApi)api).Settled = preview with { Problem = new("reconcile-required", "Reconciliation was refused.", findings) };

        CliHarness.Outcome json = Run("--json");
        Assert.Equal(CommandContext.HasErrors, json.Code);
        Assert.Equal(findings, json.Json.GetProperty("problem").GetProperty("findings").Deserialize<FindingDto[]>(ProtocolJson.Options));
        CliHarness.Outcome text = Run();
        Assert.Equal(json.Code, text.Code);
        Assert.Contains("Reconciliation was refused.", text.Err, StringComparison.Ordinal);
        Assert.All(findings, finding => Assert.Contains(
            $"{finding.Severity.ToUpperInvariant()} {finding.Code} {finding.Location}: {finding.Message}", text.Out, StringComparison.Ordinal));

        CliHarness.Outcome Run(params string[] args) => CliHarness.RunWithApi(api, null,
            ["--estate", estate.Root, "run", "reconcile", "--settled", .. args]);
    }

    public class ReconciliationApi : DispatchProxy
    {
        internal RunReconcileResponse Response { get; set; } = null!;
        internal RunReconcileResponse? Settled { get; set; }
        internal List<RunReconcileRequest> Requests { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name is not (nameof(IEstateApi.RunReconcile) or nameof(IEstateApi.RunReconcileAsync)))
                throw new NotSupportedException();
            RunReconcileRequest request = Assert.IsType<RunReconcileRequest>(args![0]);
            Requests.Add(request);
            RunReconcileResponse result = request.Settlements is null ? Response
                : Settled ?? throw new InvalidOperationException("An unexpected reconciliation was sent.");
            return targetMethod.Name == nameof(IEstateApi.RunReconcileAsync) ? Task.FromResult(result) : result;
        }
    }
}
