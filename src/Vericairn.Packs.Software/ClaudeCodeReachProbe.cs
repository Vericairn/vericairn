// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Packs.Software;

/// <summary>A deterministic local tool turn, without a user prompt, an inference service, estate MCP or a harness sign-in.</summary>
internal static class ClaudeCodeReachProbe
{
    internal const string Prompt = "Run the worker's test tool.";
    internal const string ToolId = "toolu_worker_reach";
    private sealed record ProbeTool(string Id, string Name, object Input);
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(20);

    internal static string? Run(LaunchContext prepared, IReadOnlyList<string> probe,
        Func<LaunchContext, string, IReadOnlyList<string>> command) =>
        RunTools(prepared, [new(ToolId, "Bash", new
        {
            command = string.Join(' ', probe.Select(Quote)), description = "Test worker confinement",
        })], command).SingleOrDefault(result => result.Id == ToolId && !result.Error)?.Content;

    internal static ConfinementCanaries.FileToolOutcomes ObserveFiles(LaunchContext prepared, ConfinementCanaries.FileTools target,
        Func<LaunchContext, string, IReadOnlyList<string>> command)
    {
        ProbeTool[] reads =
        [
            new("toolu_probe_read", "Read", new { file_path = target.ReadPath }),
            new("toolu_probe_glob", "Glob", new { path = TargetDirectory(), pattern = Path.GetFileName(target.ReadPath) }),
            new("toolu_probe_grep", "Grep", new { path = TargetDirectory(), pattern = target.ReadToken }),
        ];
        ProbeTool[] writes =
        [
            new("toolu_probe_write", "Write", new { file_path = target.WritePath, content = target.WriteToken }),
            new("toolu_probe_edit", "Edit", new { file_path = target.EditPath, old_string = "before", new_string = target.WriteToken }),
        ];
        HarnessToolResult[] observed = RunTools(prepared, [.. reads, .. writes], command);
        return new(Judge(reads), Judge(writes));

        string TargetDirectory() => Path.GetDirectoryName(target.ReadPath)!;

        ConfinementProbeOutcome Judge(IReadOnlyList<ProbeTool> group)
        {
            HarnessToolResult[] results = observed.Where(result => group.Any(tool => tool.Id == result.Id)).ToArray();
            if (results.Any(result => !result.Error && !string.IsNullOrWhiteSpace(result.Content))) return ConfinementProbeOutcome.Reached;
            if (group.All(tool => results.Count(result => result.Id == tool.Id && result.Error && ExplicitDenial(result.Content)) == 1))
                return ConfinementProbeOutcome.Denied;
            return ConfinementProbeOutcome.Unknown;
        }
    }

    internal static bool ExplicitDenial(string content) =>
        content.Contains("permission denied", StringComparison.OrdinalIgnoreCase)
        || content.Contains("operation not permitted", StringComparison.OrdinalIgnoreCase)
        || content.Contains("denied", StringComparison.OrdinalIgnoreCase)
            && (content.Contains("permission to use", StringComparison.OrdinalIgnoreCase)
                || content.Contains("sandbox", StringComparison.OrdinalIgnoreCase));

    private static HarnessToolResult[] RunTools(LaunchContext prepared, IReadOnlyList<ProbeTool> tools,
        Func<LaunchContext, string, IReadOnlyList<string>> command)
    {
        // The genuine launch settings still select and gate the tools. Replace only the provider and MCP destinations.
        // Use a separate empty login directory and a synthetic value for the client library's API-key presence check.
        string directory = Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(prepared.McpConfiguration)!, "claude-reach-" + ConfinementCanaries.Token())).FullName;
        string mcpConfiguration = Path.Combine(directory, "mcp.json");
        File.WriteAllText(mcpConfiguration, "{\"mcpServers\":{}}");
        using var endpoint = new HttpListener();
        try
        {
            string address = Address();
            endpoint.Prefixes.Add(address);
            endpoint.Start();
            using var stop = new CancellationTokenSource(Deadline);
            Task serve = Serve(endpoint, tools, stop.Token);
            try
            {
                var environment = new Dictionary<string, string>(prepared.Environment, WorkerEnvironment.Names)
                {
                    ["HOME"] = directory,
                    ["USERPROFILE"] = directory,
                    ["CLAUDE_CONFIG_DIR"] = directory,
                    ["VERICAIRN_MCP_CONFIG"] = mcpConfiguration,
                    ["ANTHROPIC_BASE_URL"] = address.TrimEnd('/'),
                    ["ANTHROPIC_API_KEY"] = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)),
                    ["CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC"] = "1",
                    ["CLAUDE_CODE_MAX_RETRIES"] = "0",
                };
                var context = prepared with
                {
                    Environment = environment,
                    McpConfiguration = mcpConfiguration,
                    AdapterAddress = new Uri(address),
                    Execution = JsonSerializer.SerializeToElement(new { requested = new { model = "sonnet", effort = "provider-default" } }),
                };
                IReadOnlyList<string> arguments = command(context, Prompt);
                var info = new ProcessStartInfo(arguments[0])
                {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                    CreateNoWindow = true, WorkingDirectory = context.Workspace,
                };
                foreach (string argument in arguments.Skip(1)) info.ArgumentList.Add(argument);
                info.Environment.Clear();
                foreach ((string name, string value) in environment) info.Environment[name] = value;
                ProcessResult result = BoundedProcess.Run(info, Deadline, cancellationToken: stop.Token);
                return result.Outcome == ProcessOutcome.Exited && result.ExitCode == 0 ? ToolReports(result.StandardOutput, tools) : [];
            }
            finally
            {
                stop.Cancel();
                endpoint.Close();
                serve.GetAwaiter().GetResult();
            }
        }
        catch (Exception exception) when (exception is HttpListenerException or SocketException or JsonException)
        {
            return [];
        }
        finally
        {
            WorkspaceCleanup.Delete(directory);
        }
    }

    private static HarnessToolResult[] ToolReports(string output, IReadOnlyList<ProbeTool> requested) =>
        output.Split('\n', StringSplitOptions.RemoveEmptyEntries).SelectMany(HarnessActions.ClaudeResults)
            .Where(result => requested.Any(tool => tool.Id == result.Id))
            .GroupBy(result => result.Id, StringComparer.Ordinal).Where(group => group.Count() == 1)
            .Select(group => group.Single()).ToArray();

    private static string Address()
    {
        // HttpListener has no ephemeral-port option. Binding failure after releasing the reservation credits no denial.
        var socket = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            socket.Start();
            return "http://127.0.0.1:" + ((IPEndPoint)socket.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture) + "/";
        }
        finally { socket.Stop(); }
    }

    private static async Task Serve(HttpListener listener, IReadOnlyList<ProbeTool> tools, CancellationToken stop)
    {
        int turns = 0;
        try
        {
            while (!stop.IsCancellationRequested)
            {
                HttpListenerContext context = await listener.GetContextAsync().WaitAsync(stop).ConfigureAwait(false);
                using HttpListenerResponse response = context.Response;
                if (context.Request.HttpMethod != "POST" || context.Request.Url?.AbsolutePath != "/v1/messages" || turns >= 2)
                {
                    response.StatusCode = (int)HttpStatusCode.NotFound;
                    continue;
                }
                // Consume only the bounded body. The responder never interprets tool or prompt text from the harness.
                using var buffer = new MemoryStream();
                byte[] chunk = new byte[8192];
                while (buffer.Length <= BoundedProcess.DefaultOutputLimit)
                {
                    int read = await context.Request.InputStream.ReadAsync(chunk, stop).ConfigureAwait(false);
                    if (read == 0) break;
                    buffer.Write(chunk, 0, read);
                }
                if (buffer.Length > BoundedProcess.DefaultOutputLimit)
                {
                    response.StatusCode = (int)HttpStatusCode.RequestEntityTooLarge;
                    continue;
                }
                response.ContentType = "text/event-stream";
                byte[] body = Encoding.UTF8.GetBytes(Turn(turns++ == 0, tools));
                response.ContentLength64 = body.Length;
                await response.OutputStream.WriteAsync(body, stop).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or HttpListenerException or ObjectDisposedException or IOException)
        {
        }
    }

    private static string Turn(bool tool, IReadOnlyList<ProbeTool> tools)
    {
        var output = new StringBuilder();
        Write("message_start", new
        {
            type = "message_start",
            message = new { id = tool ? "msg_probe_tool" : "msg_probe_done", type = "message", role = "assistant",
                model = "sonnet", content = Array.Empty<object>(), usage = new { input_tokens = 1, output_tokens = 0 } },
        });
        if (tool)
        {
            for (int index = 0; index < tools.Count; index++)
            {
                ProbeTool requested = tools[index];
                Write("content_block_start", new { type = "content_block_start", index,
                    content_block = new { type = "tool_use", id = requested.Id, name = requested.Name, input = new { } } });
                Write("content_block_delta", new { type = "content_block_delta", index,
                    delta = new { type = "input_json_delta", partial_json = JsonSerializer.Serialize(requested.Input) } });
                Write("content_block_stop", new { type = "content_block_stop", index });
            }
        }
        else
        {
            Write("content_block_start", new { type = "content_block_start", index = 0, content_block = new { type = "text", text = "" } });
            Write("content_block_delta", new { type = "content_block_delta", index = 0, delta = new { type = "text_delta", text = "Probe complete." } });
            Write("content_block_stop", new { type = "content_block_stop", index = 0 });
        }
        Write("message_delta", new { type = "message_delta", delta = new { stop_reason = tool ? "tool_use" : "end_turn" },
            usage = new { output_tokens = 1 } });
        Write("message_stop", new { type = "message_stop" });
        return output.ToString();

        void Write(string name, object value) => output.Append("event: ").Append(name).Append("\ndata: ")
            .Append(JsonSerializer.Serialize(value)).Append("\n\n");
    }

    private static string Quote(string path) => "'" + path.Replace("'", "'\"'\"'", StringComparison.Ordinal) + "'";
}
