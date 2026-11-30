// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Vericairn.Cli;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Tests;
using Vericairn.Runtime.Workers;
using Vericairn.Sdk;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class BoundMcpStdioTests
{
    [Fact]
    public async Task AStdioServerAuthenticatesTheTicketAndServesOnlyTheBoundBrief()
    {
        string scratch = CliHarness.TempDirectory("mcp-run-stdio");
        try
        {
            using var home = new CliHarness.IsolatedHome(scratch);
            using var fixture = new RunMcpTransportFixture();
            CliHarness.Outcome bound = await Serve(fixture, fixture.Run, fixture.TicketPath);
            Assert.True(bound.Code == 0, bound.Err);
            var replies = bound.Out.Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .Select(line => JsonSerializer.Deserialize<JsonElement>(line))
                .OrderBy(reply => reply.GetProperty("id").GetInt32()).ToArray();
            Assert.Equal(2, replies.Length);
            JsonElement tools = replies[0].GetProperty("result").GetProperty("tools");
            Assert.Contains(tools.EnumerateArray(), tool => tool.GetProperty("name").GetString() == "work_brief");
            Assert.DoesNotContain(tools.EnumerateArray(), tool => tool.GetProperty("name").GetString() == "estate_status");
            Assert.DoesNotContain(tools.EnumerateArray(), tool => tool.GetProperty("name").GetString() == "work_review");
            JsonElement attempt = replies[1].GetProperty("result");
            Assert.False(attempt.GetProperty("isError").GetBoolean(), attempt.ToString());
            var written = JsonSerializer.Deserialize<JsonElement>(attempt.GetProperty("content")[0].GetProperty("text").GetString()!);
            string attemptId = written.GetProperty("written").GetProperty("id").GetString()!;
            using var reader = Runtime.Service.EstateService.OpenReadOnly(fixture.Root);
            JsonElement envelope = reader.Record(attemptId)!.Envelope;
            Assert.Equal(fixture.Device, envelope.GetProperty("signatures")[0].GetProperty("device").GetString());

            CliHarness.Outcome mismatch = await Serve(fixture, Ulid.NewUlid().Value, fixture.TicketPath);
            Assert.NotEqual(0, mismatch.Code);
            Assert.Contains("run MCP binding", mismatch.Err, StringComparison.OrdinalIgnoreCase);
            Assert.Empty(mismatch.Out);

            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(fixture.TicketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead);
                CliHarness.Outcome shared = await Serve(fixture, fixture.Run, fixture.TicketPath);
                Assert.NotEqual(0, shared.Code);
                Assert.Contains("ticket could not be read", shared.Err, StringComparison.OrdinalIgnoreCase);
                Assert.Empty(shared.Out);
            }
        }
        finally
        {
            CliHarness.Delete(scratch);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void StdioRefusesWhenTheServingRuntimeDoesNotAuthenticateTheRun(bool namesAnotherRun)
    {
        string scratch = CliHarness.TempDirectory("mcp-run-handshake");
        try
        {
            using var home = new CliHarness.IsolatedHome(scratch);
            using var fixture = new RunMcpTransportFixture();
            using var reader = Runtime.Service.EstateService.OpenReadOnly(fixture.Root);
            HealthResponse health = reader.Health() with { BoundRun = namesAnotherRun ? Ulid.NewUlid().Value : null };
            string ticket = File.ReadAllText(fixture.TicketPath);
            using var daemon = new UnboundHealthTransport(health, ticket);
            using var http = new HttpClient(daemon, disposeHandler: false) { BaseAddress = new Uri("http://fixture.invalid") };
            http.DefaultRequestHeaders.Add(RunMcpBinding.Header, ticket);
            using var client = new VericairnClient(http);
            using var output = new StringWriter();
            using var error = new StringWriter();
            using var input = new StringReader("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");
            var context = new CommandContext(output, error, TestContext.Current.CancellationToken);

            int code = McpServeCommand.Serve(context, client, input, fixture.Root, fixture.Principal, fixture.Run, ticket);

            Assert.Equal(1, daemon.Requests);
            Assert.NotEqual(0, code);
            Assert.Contains("The serving runtime did not authenticate this run's MCP binding.", error.ToString(), StringComparison.Ordinal);
            Assert.Empty(output.ToString());
        }
        finally
        {
            CliHarness.Delete(scratch);
        }
    }

    private sealed class UnboundHealthTransport(HealthResponse health, string ticket) : HttpMessageHandler
    {
        internal int Requests { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests++;
            Assert.Equal("/v1/health", request.RequestUri!.AbsolutePath);
            Assert.Equal(ticket, Assert.Single(request.Headers.GetValues(RunMcpBinding.Header)));
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(health, options: ProtocolJson.Options) });
        }
    }

    private static async Task<CliHarness.Outcome> Serve(RunMcpTransportFixture fixture, string run, string path)
    {
        var info = new ProcessStartInfo(CliHarness.BuiltExecutable)
        {
            UseShellExecute = false, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (string argument in new[] { "--estate", fixture.Root, "mcp", "serve", "--as", fixture.Principal, "--run", run })
            info.ArgumentList.Add(argument);
        info.Environment[VericairnHome.EnvironmentVariable] = VericairnHome.Path();
        info.Environment[RunMcpBinding.TicketVariable] = path;
        CliChildCustody.Isolate(info);
        using Process child = Process.Start(info)!;
        var token = TestContext.Current.CancellationToken;
        Task<string> output = child.StandardOutput.ReadToEndAsync(token);
        Task<string> error = child.StandardError.ReadToEndAsync(token);
        try
        {
            // The input is small enough to buffer even when the child refuses the startup ticket.
            await child.StandardInput.WriteLineAsync("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");
            await child.StandardInput.WriteLineAsync($$$$"""{"jsonrpc":"2.0","id":2,"method":"tools/call","params":{"name":"work_attempt","arguments":{"assignment":"{{{{fixture.Assignment}}}}","workspace":"Fixture","note":"Start the bound run."}}}""");
            child.StandardInput.Close();
            await child.WaitForExitAsync(token).WaitAsync(TestTiming.HangTimeout, token);
            return new(child.ExitCode, await output, await error);
        }
        finally
        {
            if (!child.HasExited) child.Kill(entireProcessTree: true);
        }
    }
}
