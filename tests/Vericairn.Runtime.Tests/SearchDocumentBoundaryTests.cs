// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Protocol;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

public sealed class SearchDocumentBoundaryTests
{
    [Fact]
    public async Task SearchExcludesAPinnedFifoWithoutWaitingForAWriter()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The fixture requires a POSIX FIFO.");
        using var estate = new SearchEstate();
        using EstateService service = estate.Open();
        var request = new SearchRequest("heron kind:document");
        SearchCandidate original = Assert.Single(service.Search(request).Candidates);
        Assert.Equal("selected", original.State);

        string path = Path.Combine(estate.Root, "design", "search-notes.md");
        File.Delete(path);
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        var start = new ProcessStartInfo("mkfifo") { ArgumentList = { path } };
        ProcessResult made = BoundedProcess.Run(start, TimeSpan.FromSeconds(15), cancellationToken: cancellation);
        Assert.Equal(ProcessOutcome.Exited, made.Outcome);
        Assert.Equal(0, made.ExitCode);

        Task<SearchResponse> pending = Task.Run(() => service.Search(request), cancellation);
        SearchResponse found;
        try
        {
            found = await pending.WaitAsync(TimeSpan.FromSeconds(15), cancellation);
        }
        catch (TimeoutException)
        {
            // Release a blocked reader before disposing the service and its search index.
            string moved = path + ".moved";
            File.Move(path, moved);
            File.OpenHandle(moved, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite).Dispose();
            await pending.WaitAsync(TestTiming.HangTimeout, cancellation);
            throw new TimeoutException("Search waited for a FIFO writer while holding the service lock.");
        }

        Assert.Null(found.Problem);
        SearchCandidate unavailable = Assert.Single(found.Candidates);
        Assert.Equal(original.Source.GetProperty("revision").GetString(), unavailable.Source.GetProperty("revision").GetString());
        Assert.Equal("excluded", unavailable.State);
        Assert.Null(unavailable.Excerpt);
        Assert.NotEmpty(service.Records("document-revision"));
    }
}
