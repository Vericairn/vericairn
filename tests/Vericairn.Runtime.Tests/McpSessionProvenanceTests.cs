// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class McpSessionProvenanceTests
{
    [Fact]
    public void APersonsMcpWriteCarriesLocalSessionEvidence()
    {
        using var estate = new RunEstate(recordFormat: 3, keepOperatorKey: true);
        RecordWritten written;
        using (estate.Service.ForMcpRequest())
        {
            written = RunEstate.Ok(estate.Service.NewRecord(new("work-order", estate.Estate.OperatorId,
                RunEstate.Json("""{"key":"W-2","kind":"ordinary","title":"A session work order","intent":"Record session provenance.","scope":["work"],"exitQuestion":"Was it marked?","inputs":[],"deliverables":["proof"]}"""))));
        }
        RecordEnvelope record = estate.Estate.Load().ById[written.Id];
        Assert.Equal("observed", estate.Service.Session.Live.Meta(ExposureOrigins.SessionWriteKey(record)));
        Assert.Contains(ExposureWriteReceipts.Read(estate.Service.Session.Home, estate.Service.Session.Manifest.Estate, record)!.Evidence,
            evidence => evidence is { Reads: true, Holds: true, Unknown: true } && evidence.Source.StartsWith("unlaunched session", StringComparison.Ordinal));
        using IDisposable reader = estate.Service.ForMcpRequest();
        Assert.DoesNotContain(estate.Service.Records("work-order"), order => order.Id == written.Id);
    }
}
