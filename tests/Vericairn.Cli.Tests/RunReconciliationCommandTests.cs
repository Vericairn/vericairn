// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Text.Json;
using Vericairn.Cli;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Tests;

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

    [Fact]
    public void PreparingForAPairedDeviceSendsEveryPreviewPinAndOutputsTheUnsignedPlan()
    {
        string[] pins = ["first-settlement", "second-settlement"];
        var preview = new RunReconcileResponse("paired-person", [.. pins.Select(pin => new RunReconcileItem(pin, "observed-success", pin, null, null))]);
        RecordPrepared plan = new("plan", "record", "prepared-at", "draft-hash", "expires-at", JsonSerializer.SerializeToElement(new { kind = "run-reconciliation" }));
        IEstateApi api = Api(preview);
        var fixedApi = (ReconciliationApi)api;
        fixedApi.Prepared = preview with { Prepared = plan };
        using var output = new StringWriter();
        using var error = new StringWriter();

        int status = RunCommand.Reconcile(new CommandContext(output, error), api, null, "paired-presence-device", check: false, json: true);

        Assert.Equal(0, status);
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
                Assert.Equal("paired-presence-device", request.PresenceDevice);
            });
        using JsonDocument result = JsonDocument.Parse(output.ToString());
        Assert.Equal(plan.Plan, result.RootElement.GetProperty("prepared").GetProperty("plan").GetString());
        Assert.Equal(JsonValueKind.Null, result.RootElement.GetProperty("written").ValueKind);
    }

    private static IEstateApi Api(RunReconcileResponse response)
    {
        IEstateApi api = DispatchProxy.Create<IEstateApi, ReconciliationApi>();
        ((ReconciliationApi)api).Response = response;
        return api;
    }

    public class ReconciliationApi : DispatchProxy
    {
        internal RunReconcileResponse Response { get; set; } = null!;
        internal RunReconcileResponse? Prepared { get; set; }
        internal List<RunReconcileRequest> Requests { get; } = [];

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name is not (nameof(IEstateApi.RunReconcile) or nameof(IEstateApi.RunReconcileAsync)))
                throw new NotSupportedException();
            RunReconcileRequest request = Assert.IsType<RunReconcileRequest>(args![0]);
            Requests.Add(request);
            RunReconcileResponse result = request.Settlements is null ? Response
                : Prepared ?? throw new InvalidOperationException("An unexpected preparation was sent.");
            return targetMethod.Name == nameof(IEstateApi.RunReconcileAsync) ? Task.FromResult(result) : result;
        }
    }
}
