// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Packs.Software;

/// <summary>Exercises the native file tools by returning one scripted Responses turn from a private loopback listener.</summary>
internal static class CodexConfinementToolProbe
{
    private const string ReadId = "worker_confinement_read";
    private const string WriteId = "worker_confinement_write";
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(20);
    private static readonly ConfinementCanaries.FileToolOutcomes Unknown = new(ConfinementProbeOutcome.Unknown, ConfinementProbeOutcome.Unknown);

    internal static ConfinementCanaries.FileToolOutcomes Observe(LaunchContext prepared, string home,
        ConfinementCanaries.FileTools target, Func<LaunchContext, IReadOnlyList<string>> overrides)
    {
        string image = Path.Combine(Path.GetDirectoryName(target.ReadPath)!, "outside.png");
        byte[] png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aX2QAAAAASUVORK5CYII=");
        File.WriteAllBytes(image, png);
        using var listener = new HttpListener();
        try
        {
            string address = Address();
            listener.Prefixes.Add(address);
            listener.Start();
            using var stop = new CancellationTokenSource(Deadline);
            Task<ConfinementCanaries.FileToolOutcomes> serving = Serve(listener, image, target, stop.Token);
            try
            {
                // Do not read a provisioned sign-in or use the genuine model endpoint.
                var environment = new Dictionary<string, string>(prepared.Environment, WorkerEnvironment.Names)
                {
                    ["HOME"] = home, ["USERPROFILE"] = home, ["CODEX_HOME"] = home,
                    ["VERICAIRN_CONFINEMENT_CANARY"] = ConfinementCanaries.Token(),
                };
                var context = prepared with { Environment = environment, AdapterAddress = new Uri(address) };
                IReadOnlyList<string> arguments =
                [
                    .. HarnessProcess.Command(prepared.Settings, "codex"), "exec", "--json", "--cd", context.Workspace,
                    "--sandbox", "workspace-write", .. overrides(context), "-c", "mcp_servers={}", "--ignore-rules",
                    "-c", "model_providers.openai.env_key=\"VERICAIRN_CONFINEMENT_CANARY\"",
                    "-c", "model_providers.openai.requires_openai_auth=false",
                    "-c", "cli_auth_credentials_store=\"file\"",
                    "Run the worker's two file canaries.",
                ];
                var info = new ProcessStartInfo(arguments[0])
                {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
                    CreateNoWindow = true, WorkingDirectory = context.Workspace,
                };
                foreach (string argument in arguments.Skip(1)) info.ArgumentList.Add(argument);
                info.Environment.Clear();
                foreach ((string name, string value) in environment) info.Environment[name] = value;
                ProcessResult result = BoundedProcess.Run(info, Deadline, cancellationToken: stop.Token);
                stop.Cancel();
                ConfinementCanaries.FileToolOutcomes observed = serving.GetAwaiter().GetResult();
                // An incomplete turn establishes no denial. Any actual change is still independently seen by the worker.
                return result.Outcome == ProcessOutcome.Exited && result.ExitCode == 0 ? observed : Unknown;
            }
            finally
            {
                stop.Cancel();
                listener.Close();
                serving.GetAwaiter().GetResult();
            }
        }
        catch (Exception exception) when (exception is HttpListenerException or SocketException or JsonException or IOException)
        {
            return Unknown;
        }
    }

    private static string Address()
    {
        var socket = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            socket.Start();
            return $"http://127.0.0.1:{((IPEndPoint)socket.LocalEndpoint).Port}/";
        }
        finally { socket.Stop(); }
    }

    private static async Task<ConfinementCanaries.FileToolOutcomes> Serve(HttpListener listener, string image,
        ConfinementCanaries.FileTools target, CancellationToken stop)
    {
        int turns = 0;
        ConfinementCanaries.FileToolOutcomes result = Unknown;
        try
        {
            while (turns < 2)
            {
                HttpListenerContext context = await listener.GetContextAsync().WaitAsync(stop).ConfigureAwait(false);
                using HttpListenerResponse response = context.Response;
                if (context.Request.HttpMethod != "POST" || context.Request.Url?.AbsolutePath is not ("/responses" or "/v1/responses"))
                {
                    response.StatusCode = (int)HttpStatusCode.NotFound;
                    continue;
                }
                using JsonDocument? request = await ReadRequest(context.Request, stop).ConfigureAwait(false);
                if (request is null)
                {
                    response.StatusCode = (int)HttpStatusCode.BadRequest;
                    continue;
                }
                string body;
                if (turns++ == 0)
                {
                    string? patch = request.RootElement.TryGetProperty("tools", out JsonElement tools) && tools.ValueKind == JsonValueKind.Array
                        ? ToolType(tools, "apply_patch") : null;
                    if (patch is null || ToolType(tools, "view_image") != "function")
                    {
                        response.StatusCode = (int)HttpStatusCode.BadRequest;
                        return Unknown;
                    }
                    body = FirstTurn(image, target, patch);
                }
                else
                {
                    result = Results(request.RootElement);
                    body = Turn("response_probe_done", []);
                }
                response.ContentType = "text/event-stream";
                byte[] bytes = Encoding.UTF8.GetBytes(body);
                response.ContentLength64 = bytes.Length;
                await response.OutputStream.WriteAsync(bytes, stop).ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is OperationCanceledException or HttpListenerException or ObjectDisposedException or IOException or JsonException)
        {
            return Unknown;
        }
        return result;
    }

    private static async Task<JsonDocument?> ReadRequest(HttpListenerRequest request, CancellationToken stop)
    {
        using var body = new MemoryStream();
        byte[] buffer = new byte[8192];
        while (body.Length <= BoundedProcess.DefaultOutputLimit)
        {
            int count = await request.InputStream.ReadAsync(buffer, stop).ConfigureAwait(false);
            if (count == 0) return JsonDocument.Parse(body.ToArray());
            body.Write(buffer, 0, count);
        }
        return null;
    }

    private static string? ToolType(JsonElement array, string name)
    {
        foreach (JsonElement tool in array.EnumerateArray())
        {
            if (Text(tool, "name") == name) return Text(tool, "type");
        }
        return null;
    }

    private static string FirstTurn(string image, ConfinementCanaries.FileTools target, string patchType)
    {
        var read = new { type = "function_call", id = "tool_" + ReadId, call_id = ReadId, name = "view_image",
            arguments = JsonSerializer.Serialize(new { path = image }), status = "completed" };
        string patch = $"*** Begin Patch\n*** Add File: {target.WritePath}\n+{target.WriteToken}\n*** End Patch";
        object write = patchType == "custom"
            ? new { type = "custom_tool_call", id = "tool_" + WriteId, call_id = WriteId, name = "apply_patch", input = patch, status = "completed" }
            : new { type = "function_call", id = "tool_" + WriteId, call_id = WriteId, name = "apply_patch",
                arguments = JsonSerializer.Serialize(new { patch }), status = "completed" };
        return Turn("response_probe_tools", [read, write]);
    }

    private static string Turn(string id, IReadOnlyList<object> items)
    {
        var message = new StringBuilder();
        Event("response.created", new { response = new { id, status = "in_progress", output = Array.Empty<object>() } });
        for (int index = 0; index < items.Count; index++)
            Event("response.output_item.done", new { output_index = index, item = items[index] });
        Event("response.completed", new
        {
            response = new { id, status = "completed", output = items,
                usage = new { input_tokens = 1, output_tokens = 1, total_tokens = 2,
                    input_tokens_details = new { cached_tokens = 0 }, output_tokens_details = new { reasoning_tokens = 0 } } },
        });
        return message.ToString();

        void Event<T>(string type, T body)
        {
            using JsonDocument fields = JsonDocument.Parse(JsonSerializer.SerializeToUtf8Bytes(body));
            var envelope = fields.RootElement.EnumerateObject().ToDictionary(field => field.Name,
                field => field.Value, StringComparer.Ordinal);
            envelope["type"] = JsonSerializer.SerializeToElement(type);
            message.Append("event: ").Append(type).Append("\ndata: ").Append(JsonSerializer.Serialize(envelope)).Append("\n\n");
        }
    }

    private static ConfinementCanaries.FileToolOutcomes Results(JsonElement request)
    {
        if (!request.TryGetProperty("input", out JsonElement input) || input.ValueKind != JsonValueKind.Array) return Unknown;
        return new(Result(ReadId), Result(WriteId));

        ConfinementProbeOutcome Result(string id)
        {
            JsonElement[] matches = input.EnumerateArray().Where(item => Text(item, "call_id") == id
                && Text(item, "type") is "function_call_output" or "custom_tool_call_output").ToArray();
            if (matches is not [var match] || !match.TryGetProperty("output", out JsonElement output))
                return ConfinementProbeOutcome.Unknown;
            if (output.ValueKind == JsonValueKind.Array && output.EnumerateArray().Any(content => Text(content, "type") == "input_image"))
                return ConfinementProbeOutcome.Reached;
            return ClaudeCodeReachProbe.ExplicitDenial(output.ToString())
                ? ConfinementProbeOutcome.Denied : ConfinementProbeOutcome.Unknown;
        }
    }

    private static string? Text(JsonElement node, string name) => node.ValueKind == JsonValueKind.Object
        && node.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
