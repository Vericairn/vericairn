// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text.Json;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Store;

namespace Vericairn.Runtime.Tests;

/// <summary>Opening an estate stays within a budget as it grows; the live store makes a second open cheaper than the first.</summary>
// The wall-clock budgets need the test host to itself. Concurrent fixture setup contends for CPU and disk I/O during the load.
[Collection(TestHome.SerialCollection)]
public class PerformanceBudgetTests
{
    private const int Records = 22_400;

    [Fact]
    public void FirstPartySizedEstateOpensWithinBudgetAndWarmSyncDoesNotReopenRecords()
    {
        using var estate = new TestEstate();
        RecordEnvelope order = estate.Add("work-order", estate.BuilderId, """{"key":"PERF","kind":"ordinary","title":"Budget","intent":"Measure.","scope":["x"],"exitQuestion":"?","inputs":[],"deliverables":["y"]}""");
        DateTimeOffset at = estate.Clock;
        using (JsonDocument body = JsonDocument.Parse("""{"status":"active","note":"Generated for the performance budget."}"""))
        {
            for (int i = 0; i < Records; i++)
            {
                at = at.AddSeconds(1);
                AuthoredRecord record = RecordAuthor.Create(new RecordDraft("work-status", estate.BuilderId, body.RootElement, new RecordReference("work-order", order.Id, null), null, at));
                RecordAuthor.Write(estate.Root, record);
            }
        }

        string orderPath = Path.Combine(estate.Root, order.ExpectedPath);
        DateTime written = new DateTime(2026, 12, 14, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(125);
        File.SetLastWriteTimeUtc(orderPath, written);
        using EstateSession session = EstateSession.Open(estate.Root);
        var first = Stopwatch.StartNew();
        EstateModel model = session.Load();
        first.Stop();
        Assert.False(model.Findings.HasErrors, string.Join("\n", model.Findings.Take(5)));
        Assert.Equal(Records + 4, model.Records.Count);
        long opened = session.Live.RecordFilesOpened;
        Assert.Equal(Records + 4L, opened);
        Assert.True(first.Elapsed < TimeSpan.FromSeconds(90), $"First open of {Records:N0} records took {first.Elapsed}.");

        int reread = session.Live.SyncFromDirectory(estate.Root);
        Assert.Equal(0, reread);
        var second = Stopwatch.StartNew();
        model = session.Load();
        second.Stop();
        Assert.Equal(Records + 4, model.Records.Count);
        Assert.Equal(opened, session.Live.RecordFilesOpened);
        Assert.True(second.Elapsed < TimeSpan.FromSeconds(60), $"Second open took {second.Elapsed}.");

        // The same metadata walk must still find a changed same-size file, including its subsecond modification time.
        File.SetLastWriteTimeUtc(orderPath, written.AddMilliseconds(500));
        Assert.Equal(1, session.Live.SyncFromDirectory(estate.Root));
        Assert.Equal(opened + 1, session.Live.RecordFilesOpened);
    }
}
