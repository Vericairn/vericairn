// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Microsoft.Data.Sqlite;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class RecordContentCacheRefusalTests
{
    [Theory]
    [InlineData("status")]
    [InlineData("progress")]
    [InlineData("attention")]
    public void AProtectedLinkFoundDuringTheViewLeavesNoContentCacheEntry(string view)
    {
        using var estate = new TestEstate(recordFormat: 3);
        using EstateService service = EstateService.Open(estate.Root);
        const string relative = "objects/late-link";
        string link = Path.Combine(estate.Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(link)!);
        int files = EstateLoader.EnumerateRecordFiles(estate.Root).Count;
        service.Session.Loaded = _ =>
        {
            service.Session.Loaded = null;
            EstateLoadBoundaryTests.CreateFileLink(link, Path.Combine(estate.Root, EstateLayout.ManifestPath));
        };

        EstatePathRefusedException refused = Assert.Throws<EstatePathRefusedException>(() => view switch
        {
            "status" => (object)service.Status(),
            "progress" => service.Progress(),
            _ => service.AttentionGet(),
        });
        Assert.Equal(relative, refused.Path);
        Assert.Equal(files, service.Session.ScannedRecordContents);
        Assert.Equal(0, StoredChecks(service));

        File.Delete(link);
        _ = service.Status();
        Assert.Equal(files, StoredChecks(service));
    }

    [Theory]
    [InlineData("status")]
    [InlineData("attention")]
    public void RefusalAfterTheWalkDiscardsTheViewsNewFindings(string name)
    {
        using var estate = new TestEstate(recordFormat: 3);
        using EstateService service = EstateService.Open(estate.Root);
        int files = EstateLoader.EnumerateRecordFiles(estate.Root).Count;

        if (name == "status")
        {
            Assert.Throws<UnauthorizedAccessException>(() => service.Status((phase, _) =>
            {
                if (phase == "repository-and-section-checks") throw new UnauthorizedAccessException("Late refusal.");
            }));
        }
        else
        {
            service.McpPublicAttention = () => throw new UnauthorizedAccessException("Late refusal.");
            Assert.Throws<UnauthorizedAccessException>(() => service.AttentionGet());
            service.McpPublicAttention = null;
        }

        Assert.Equal(files, service.Session.ScannedRecordContents);
        Assert.Equal(0, StoredChecks(service));

        _ = service.Status();
        Assert.Equal(2 * files, service.Session.ScannedRecordContents);
        Assert.Equal(files, StoredChecks(service));
    }

    [Theory]
    [InlineData("status", false)]
    [InlineData("status with history", false)]
    [InlineData("progress", false)]
    [InlineData("attention", false)]
    [InlineData("status", true)]
    [InlineData("progress", true)]
    [InlineData("attention", true)]
    public async Task AnInterruptedAsyncViewLeavesNoCacheEntryWhenItsWorkFinishes(string view, bool cancel)
    {
        using var estate = new TestEstate(recordFormat: 3);
        using EstateService service = EstateService.Open(estate.Root);
        using var stop = new CancellationTokenSource();
        var clock = new ClientClock();
        service.OperationClock = clock;
        var loaded = TestTiming.Signal();
        var resume = TestTiming.Signal();
        service.Session.Loaded = _ =>
        {
            service.Session.Loaded = null;
            loaded.TrySetResult();
            Assert.True(resume.Task.Wait(TestTiming.HangTimeout), "The held view was never released.");
        };
        int files = EstateLoader.EnumerateRecordFiles(estate.Root).Count;

        try
        {
            Task pending = Read((IEstateApi)service, view, stop.Token);
            await loaded.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            if (cancel)
            {
                stop.Cancel();
                await Assert.ThrowsAsync<ClientCancelledException>(() => pending.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken));
            }
            else
            {
                clock.Elapse(ClientOperation.Deadline(nameof(IEstateApi.Status)));
                await Assert.ThrowsAsync<ClientTimeoutException>(() => pending.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken));
            }
        }
        finally
        {
            resume.TrySetResult();
        }

        _ = service.Communication(); // Wait for the earlier view to finish under the gate.
        Assert.Equal(files, service.Session.ScannedRecordContents);
        Assert.Equal(0, StoredChecks(service));

        await Read(service, view, TestContext.Current.CancellationToken);
        Assert.Equal(2 * files, service.Session.ScannedRecordContents);
        Assert.Equal(files, StoredChecks(service));

        static Task Read(IEstateApi api, string name, CancellationToken cancellationToken) => name switch
        {
            "status" => api.StatusAsync(cancellationToken),
            "status with history" => api.StatusAsync(includeRunHistory: true, cancellationToken),
            "progress" => api.ProgressAsync(cancellationToken),
            _ => api.AttentionGetAsync(cancellationToken: cancellationToken),
        };
    }

    [Fact]
    public async Task ACompletedViewDoesNotWaitToFillTheCacheWhileAnotherRequestHoldsTheGate()
    {
        using var estate = new TestEstate(recordFormat: 3);
        using EstateService service = EstateService.Open(estate.Root);
        CancellationToken token = TestContext.Current.CancellationToken;
        var delivered = TestTiming.Signal();
        var entered = TestTiming.Signal();
        var resume = TestTiming.Signal();
        Task<ProgressResponse> result = service.PublishViewAfterAsync(async () =>
        {
            ProgressResponse view = service.Progress();
            await delivered.Task.WaitAsync(TestTiming.HangTimeout, token);
            return view;
        }, token);
        service.Session.Loaded = _ =>
        {
            service.Session.Loaded = null;
            entered.TrySetResult();
            Assert.True(resume.Task.Wait(TestTiming.HangTimeout), "The second request was never released.");
        };
        Task otherRequest = Task.Run(() => service.Communication(), token);
        try
        {
            await entered.Task.WaitAsync(TestTiming.HangTimeout, token);
            delivered.TrySetResult();
            await result.WaitAsync(TestTiming.HangTimeout, token);
        }
        finally
        {
            delivered.TrySetResult();
            resume.TrySetResult();
            await otherRequest.WaitAsync(TestTiming.HangTimeout, token);
        }

        Assert.Equal(0, StoredChecks(service));
        _ = service.Progress();
        Assert.Equal(EstateLoader.EnumerateRecordFiles(estate.Root).Count, StoredChecks(service));
    }

    private static long StoredChecks(EstateService service)
    {
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = service.Session.Live.Path, Mode = SqliteOpenMode.ReadOnly, Pooling = false,
        }.ToString());
        connection.Open();
        using SqliteCommand command = connection.CreateCommand();
        command.CommandText = "SELECT count(*) FROM sqlite_schema WHERE name = 'record_content_checks';";
        if ((long)command.ExecuteScalar()! == 0) return 0;
        command.CommandText = "SELECT count(*) FROM record_content_checks;";
        return (long)command.ExecuteScalar()!;
    }
}
