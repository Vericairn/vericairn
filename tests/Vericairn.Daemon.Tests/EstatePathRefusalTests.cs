// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Vericairn.Protocol;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Daemon.Tests;

[Collection("daemon")]
public sealed class EstatePathRefusalTests
{
    [Fact]
    public async Task StatusReportsOnlyTheProtectedLinkAfterAnEarlierDocumentLink()
    {
        DaemonTestHome.Ensure();
        using var estate = new TestEstate();
        estate.WriteFile("docs/source.md", "# Fixture document\n");
        using var service = EstateService.Open(estate.Root);

        string documentLink = Path.Combine(estate.Root, "docs", "linked.md");
        string protectedLink = Path.Combine(estate.Root, "estate", "linked.md");
        DirectoryInfo outside = Directory.CreateTempSubdirectory("vericairn-daemon-link-");
        try
        {
            string externalDocument = Path.Combine(outside.FullName, "external.md");
            File.WriteAllText(externalDocument, "# External fixture document\n");
            try
            {
                File.CreateSymbolicLink(documentLink, "source.md");
                File.CreateSymbolicLink(protectedLink, externalDocument);
            }
            catch (Exception error) when (OperatingSystem.IsWindows()
                && (error is UnauthorizedAccessException || (error.HResult & 0xffff) == 1314))
            {
                Assert.Skip("Creating a file symlink needs Windows Developer Mode or the symbolic-link privilege.");
            }

            var context = new DefaultHttpContext { RequestAborted = TestContext.Current.CancellationToken };
            context.Request.Method = "GET";
            context.Request.Path = "/v1/status";
            using var body = new MemoryStream();
            context.Response.Body = body;
            await DaemonHost.HandleRequestBoundaryAsync(context,
                request => request.Response.WriteAsJsonAsync(service.Status(), ProtocolJson.Options, request.RequestAborted),
                networkMcp: false, TimeProvider.System);

            Assert.Equal(StatusCodes.Status409Conflict, context.Response.StatusCode);
            Assert.Equal("close", context.Response.Headers.Connection.ToString());
            body.Position = 0;
            Problem? refused = await JsonSerializer.DeserializeAsync<Problem>(body, ProtocolJson.Options, context.RequestAborted);
            Assert.NotNull(refused);
            Assert.Equal("refused", refused.Code);
            Assert.Equal("Refusing estate path \"estate/linked.md\": symbolic links and reparse points are not permitted.", refused.Message);
            Assert.Empty(refused.Findings);
        }
        finally
        {
            File.Delete(documentLink);
            File.Delete(protectedLink);
            outside.Delete(recursive: true);
        }
    }
}
