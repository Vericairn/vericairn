// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Vericairn.Records.Hashing;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Tests;

namespace Vericairn.Cli.Tests;

/// <summary>The release manager's stand-in, started by the worker with the same brief and MCP configuration as a coding harness.</summary>
internal static class TallyDocumentationHarness
{
    private const string Marker = "--example-tally-documentation";

    internal static string Setting(string report) => JsonSerializer.Serialize(FakeHarness.Command("codex", report).Append(Marker));

    internal static int? Run(string[] arguments)
    {
        int marker = Array.IndexOf(arguments, Marker);
        if (marker < 0 || arguments.Skip(marker + 1).FirstOrDefault() != "exec") return null;

        try
        {
            PrepareDocumentation();
            Console.WriteLine("""{"type":"thread.started","thread_id":"tally-release-manager"}""");
            Console.WriteLine("""{"type":"turn.completed","usage":{"input_tokens":300,"cached_input_tokens":0,"output_tokens":100}}""");
            return 0;
        }
        catch (Exception exception) when (exception is IOException or InvalidDataException or JsonException or InvalidOperationException
            or TimeoutException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Console.Error.WriteLine("Tally release manager stand-in: " + exception.Message);
            return 1;
        }
    }

    private static void PrepareDocumentation()
    {
        string run = WorkerVariable("VERICAIRN_RUN");
        JsonNode server = JsonNode.Parse(File.ReadAllText(WorkerVariable("VERICAIRN_MCP_CONFIG")))!["mcpServers"]!["vericairn"]!;
        string[] serverArguments = server["args"]!.AsArray().Select(argument => argument!.GetValue<string>()).ToArray();
        int mcp = Array.IndexOf(serverArguments, "mcp");
        int asOption = Array.IndexOf(serverArguments, "--as");
        int runOption = Array.IndexOf(serverArguments, "--run");
        if (mcp < 0 || asOption < 0 || runOption < 0 || serverArguments[runOption + 1] != run)
            throw new InvalidDataException("The worker did not bind its MCP server to the release manager's run.");

        string builder = serverArguments[asOption + 1];
        string brief = File.ReadAllText(WorkerVariable("VERICAIRN_BRIEF"));
        string assignment = Regex.Matches(brief, @"^## Assignment (?<id>[0-9A-Z]{26}) to .* \((?<holder>[0-9A-Z]{26})\)$", RegexOptions.Multiline)
            .Where(heading => heading.Groups["holder"].Value == builder).Select(heading => heading.Groups["id"].Value).LastOrDefault()
            ?? throw new InvalidDataException("The worker's brief contains no assignment held by this release manager.");

        var mcpStart = new ProcessStartInfo(server["command"]!.GetValue<string>())
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (string argument in serverArguments) mcpStart.ArgumentList.Add(argument);
        JsonObject serverEnvironment = server["env"]!.AsObject();
        if (serverEnvironment[VericairnHome.EnvironmentVariable]?.GetValue<string>() != WorkerVariable(VericairnHome.EnvironmentVariable))
            throw new InvalidDataException("The worker's MCP server must use the journey's own Vericairn home.");
        foreach ((string name, JsonNode? value) in serverEnvironment) mcpStart.Environment[name] = value!.GetValue<string>();
        // The in-process worker starts the CLI built beside the tests, with its configured run binding and scratch keys.
        CliChildCustody.Isolate(mcpStart);
        mcpStart.Environment["DOTNET_EnableDiagnostics"] = "0";

        using Process process = Process.Start(mcpStart) ?? throw new IOException("The worker's MCP server did not start.");
        Task<string> serverError = process.StandardError.ReadToEndAsync();
        bool completed = false;
        try
        {
            int id = 0;
            JsonNode Send(string method, object parameters)
            {
                process.StandardInput.WriteLine(JsonSerializer.Serialize(new { jsonrpc = "2.0", id = ++id, method, @params = parameters }));
                process.StandardInput.Flush();
                string reply = process.StandardOutput.ReadLineAsync().WaitAsync(TestTiming.HangTimeout).GetAwaiter().GetResult()
                    ?? throw new IOException($"The MCP server closed its output while answering {method}.");
                return JsonNode.Parse(reply)?["result"] ?? throw new InvalidDataException(reply);
            }

            JsonNode Call(string name, object parameters)
            {
                JsonNode response = Send("tools/call", new { name, arguments = parameters });
                string content = response["content"]?[0]?["text"]?.GetValue<string>() ?? response.ToJsonString();
                if (response["isError"]?.GetValue<bool>() != false) throw new InvalidDataException(name + ": " + content);
                return JsonNode.Parse(content)!;
            }

            JsonNode initialized = Send("initialize", new { protocolVersion = "2025-06-18", capabilities = new JsonObject(), clientInfo = new { name = "Tally release manager stand-in", version = "1" } });
            if (initialized["protocolVersion"]?.GetValue<string>() != "2025-06-18")
                throw new InvalidDataException("The tally MCP server did not negotiate the requested protocol version.");

            var tools = Send("tools/list", new JsonObject())["tools"]!.AsArray()
                .Select(tool => tool!["name"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
            if (!tools.IsSupersetOf(["record_get", "work_attempt", "work_result"]))
                throw new InvalidDataException("The worker's MCP server did not offer the release manager's record, attempt and result tools.");

            JsonNode assignmentRecord = Call("record_get", new { id = assignment });
            string step = assignmentRecord["envelope"]!["body"]!["step"]!["key"]!.GetValue<string>();
            string attempt = Call("work_attempt", new { assignment, workspace = "The tally product repository", note = "Prepare the tally documentation outputs." })
                ["written"]!["id"]!.GetValue<string>();
            object Output(string name, string file, string mediaType) => new
            {
                name,
                hash = ContentHash.Sha256(File.ReadAllBytes(Path.Combine("docs", "releases", file))),
                mediaType,
            };
            object[] outputs = step switch
            {
                "docs-set" => [Output("manifest", "documents.json", "application/json"), Output("notes", "notes.md", "text/markdown")],
                "release-commit" => [Output("frozen-index", "index.json", "application/json")],
                _ => throw new InvalidDataException("The worker routed an unexpected flow step: " + step),
            };

            Call("work_result", new
            {
                attempt,
                body = new
                {
                    outcome = "completed", summary = step == "docs-set" ? "Prepared the exact tally documentation set." : "Handed on the frozen release index.",
                    outputs,
                    evidence = Array.Empty<object>(), checks = Array.Empty<object>(), limitations = Array.Empty<object>(), unresolvedEffects = Array.Empty<object>(),
                    nextStep = "Hand on the exact documentation outputs.",
                },
            });
            completed = true;
        }
        finally
        {
            try { process.StandardInput.Close(); }
            catch (IOException) { } // A server that already exited can leave a broken input pipe.
            if (!process.WaitForExit(TestTiming.HangTimeoutMilliseconds))
            {
                process.Kill(entireProcessTree: true);
                process.WaitForExit();
            }
            string diagnostics = serverError.GetAwaiter().GetResult();
            if (!completed || process.ExitCode != 0) Console.Error.Write(diagnostics);
        }
        if (process.ExitCode != 0) throw new IOException($"The worker's MCP server exited with code {process.ExitCode}.");
    }

    private static string WorkerVariable(string name) => Environment.GetEnvironmentVariable(name)
        ?? throw new InvalidDataException($"The worker did not supply {name}.");
}
