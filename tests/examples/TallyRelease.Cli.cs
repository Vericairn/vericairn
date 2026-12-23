// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Mcp;
using Vericairn.Protocol;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Runtime.Policies;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Tests;
using Vericairn.Runtime.Workers;
using Vericairn.TestSupport;
using static Vericairn.Cli.Tests.ExampleJourneyRunner;

namespace Vericairn.Cli.Tests;

internal sealed class TallyReleaseJourney : IExampleJourneySurface
{
    private static readonly string[] GitOptions = ["-c", "core.autocrlf=false", "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false"];

    public string Name => "tally-release";

    public CliHarness.Outcome Run(ExampleCommand command, Func<ExampleCommand, CliHarness.Outcome> invoke) => command.Arguments switch
    {
        ["repository", "start"] => Repository(command, "0.1.0", create: true),
        ["records", "new", "resource", ..] => invoke(command with
        {
            Providers = ReleaseGateSource.RegistrationProviders("Example/tally"),
            Executable = null,
        }),
        ["git", "-C", var root, "commit", "-am", var message] => Repository(command, message switch
        {
            "Document the tally formula" => "0.1.0",
            "Correct the tally guides for 0.2.0" => "0.2.0",
            "Prepare tally guides for 0.2.1" => "0.2.1",
            _ => throw new InvalidDataException("Unknown guide change."),
        }, create: false, root, message),
        ["body-hash", var path] => BodyHash(path),
        ["launcher"] => PrepareLauncher(command),
        ["devices", "create", "--principal", var person, "--name", var name, "--custody", "secure-enclave", "--presence"]
            => TallyReleaseCustody.CreatePresenceDevice(command, person, name),
        ["records", "new", "review", ..] => TallyReleaseCustody.WriteReview(command),
        ["isolate-file-key", var device] => TallyReleaseCustody.IsolateFileKey(command, device),
        ["return-file-key", var device] => TallyReleaseCustody.ReturnFileKey(command, device),
        ["goal", "step", ..] => command.Executable is null ? RouteWorker(command) : invoke(command),
        ["provider", "uncertain"] => Uncertain(command),
        ["provider", "complete", var repository, var version, var commit] => Complete(command, repository, version, commit),
        ["provider", "delete", var repository, var tag] => Delete(command, repository, tag),
        ["provider", "publish", var repository, var tag] => Publish(command, repository, tag),
        ["record_get", var reviewer, var arguments] => ReadCandidate(command, reviewer, arguments),
        ["records", "show", _] => DeletionDispatch(command, invoke),
        _ => throw new InvalidDataException("Unknown tally release fixture action."),
    };

    private static CliHarness.Outcome Repository(ExampleCommand command, string version, bool create, string? checkout = null, string? message = null)
    {
        string root = Path.Combine(command.Scratch, "tally");
        if (checkout is not null && !IsScratchCheckout(checkout, root, Path.DirectorySeparatorChar))
            throw new InvalidDataException("The tally guide belongs in its scratch repository.");
        string guides = Path.Combine(root, "docs");
        string releases = Path.Combine(guides, "releases");
        Directory.CreateDirectory(releases);
        if (create)
        {
            RepositoryProgramProbe.MakePrivateCheckout(root);
            Git(root, "init", "-q", "-b", "main");
            Git(root, "config", "core.autocrlf", "false");
            Git(root, "remote", "add", "origin", "https://github.com/Example/tally.git");
            File.WriteAllText(Path.Combine(releases, "documents.json"), "[\"install.md\"]\n");
            if (command.Variant == "agents")
                File.WriteAllText(Path.Combine(root, "AGENTS.md"), "Keep tally's documentation consistent with the release notes.\n");
        }
        string example = create ? "" : " For example, two plus three is five.";
        string guide = Path.Combine(guides, "install.md");
        File.WriteAllText(guide, $"# Installing tally {version}\n\nTally adds the supplied integers.{example}\n");
        File.WriteAllText(Path.Combine(releases, "notes.md"), $"# Tally {version}\n\nThe guide explains how tally adds inputs.\n");
        File.WriteAllText(Path.Combine(releases, "index.json"), "[\"install.md\",\"notes.md\"]\n");
        if (create) Git(root, "add", "--all");
        Git(root, "commit", create ? "-m" : "-am", message ?? "Guides for tally " + version);
        string commit = Git(root, "rev-parse", "HEAD").Trim();
        Git(root, "update-ref", "refs/remotes/origin/main", commit);
        Git(root, "symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");
        return Json(new
        {
            commit,
            guideHash = ContentHash.Sha256(File.ReadAllBytes(guide)),
            manifestHash = ContentHash.Sha256(File.ReadAllBytes(Path.Combine(releases, "documents.json"))),
            notesHash = ContentHash.Sha256(File.ReadAllBytes(Path.Combine(releases, "notes.md"))),
            indexHash = ContentHash.Sha256(File.ReadAllBytes(Path.Combine(releases, "index.json"))),
        });
    }

    // The journey appends /tally to a native scratch path. Only the separator spelling may differ.
    internal static bool IsScratchCheckout(string checkout, string root, char directorySeparator) =>
        string.Equals(checkout.Replace('/', directorySeparator), root.Replace('/', directorySeparator), StringComparison.Ordinal);

    private static CliHarness.Outcome BodyHash(string path)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        return Json(new { hash = PolicyBasis.Hash(document.RootElement) });
    }

    private static CliHarness.Outcome PrepareLauncher(ExampleCommand command) => Json(new
    {
        command = TallyDocumentationHarness.Setting(Path.Combine(command.Scratch, "tally-launch.jsonl")),
    });

    private static CliHarness.Outcome RouteWorker(ExampleCommand command)
    {
        using EstateService runtime = EstateService.Open(command.Estate);
        runtime.FlowClock = command.Clock;
        var providers = new ProviderRegistry();
        Composition.Register(providers);
        // This stand-in only exchanges tool calls with the local run-bound MCP server.
        providers.Register(new ReportedLauncher(providers.Launcher("codex")!));
        runtime.Providers = providers;
        TallyReleaseCustody.AddWorkerSigners(runtime, command);
        CliHarness.Outcome outcome = CliHarness.RunWithApi(runtime, null, ["--estate", command.Estate, "--json", .. command.Arguments]);
        if (!command.Arguments.Contains("--check") && outcome.Code != 0 && !string.IsNullOrWhiteSpace(outcome.Out)
            && JsonNode.Parse(outcome.Out)?["settled"]?["run"]?.GetValue<string>() is string run)
        {
            string log = new RunDirectory(command.Estate, run).OutputLog;
            if (File.Exists(log))
                return outcome with { Err = outcome.Err + "\n" + string.Join('\n', File.ReadLines(log).TakeLast(15)) };
        }
        return outcome;
    }

    private static CliHarness.Outcome ReadCandidate(ExampleCommand command, string principal, string arguments)
    {
        using EstateService api = EstateService.Open(command.Estate);
        JsonObject request = JsonNode.Parse(arguments) as JsonObject ?? throw new InvalidDataException("The MCP arguments must be an object.");
        CliHarness.Outcome result = Call(Connect(api, principal), "record_get", request);
        return result.Code == 0 ? Json(result.Json.GetProperty("envelope")) : result;
    }

    private static McpServer Connect(EstateService runtime, string principal)
    {
        var server = new McpServer(new ToolRegistry(runtime, principal), "test");
        var initialize = JsonNode.Parse("""
            {"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2025-06-18","capabilities":{},"clientInfo":{"name":"Tally journey","version":"1"}}}
            """)!.AsObject();
        JsonObject reply = Exchange(server, initialize);
        if (reply["result"]?["protocolVersion"]?.GetValue<string>() != "2025-06-18")
            throw new InvalidDataException("The tally MCP session did not negotiate its protocol version.");
        return server;
    }

    private static CliHarness.Outcome Call(McpServer server, string name, JsonObject arguments)
    {
        JsonObject reply = Exchange(server, new JsonObject
        {
            ["jsonrpc"] = "2.0",
            ["id"] = 2,
            ["method"] = "tools/call",
            ["params"] = new JsonObject { ["name"] = name, ["arguments"] = arguments },
        });
        JsonNode? result = reply["result"];
        string? text = result?["content"]?[0]?["text"]?.GetValue<string>();
        return result?["isError"]?.GetValue<bool>() == false && text is not null
            ? new(0, text, "")
            : new(2, "", text ?? reply.ToJsonString());
    }

    private static JsonObject Exchange(McpServer server, JsonObject message)
    {
        using var input = new StringReader(message.ToJsonString() + "\n");
        using var output = new StringWriter(System.Globalization.CultureInfo.InvariantCulture);
        server.Run(input, output);
        return JsonNode.Parse(output.ToString())?.AsObject()
            ?? throw new InvalidDataException("The tally MCP server did not return a JSON-RPC response.");
    }

    private static FakeReleaseProvider Provider(ExampleCommand command) => command.Providers.Release("github-releases") as FakeReleaseProvider
        ?? throw new InvalidDataException("The tally release requires the fake release provider.");

    private static CliHarness.Outcome Uncertain(ExampleCommand command)
    {
        FakeReleaseProvider provider = Provider(command);
        provider.HeadSha = command.Captures["commit"];
        provider.Now = () => DateTimeOffset.UtcNow;
        provider.NextDispatch = FakeReleaseProvider.DispatchBehavior.Uncertain;
        return Json(new { ok = true });
    }

    private static CliHarness.Outcome Complete(ExampleCommand command, string repository, string version, string commit)
    {
        FakeReleaseProvider provider = Provider(command);
        if (provider.Dispatches is not [var sent] || sent.Destination != repository || sent.ExpectedCommit != commit || provider.HeadSha != commit)
            throw new InvalidDataException("The uncertain submission was not dispatched once at the exact commit.");
        // Materialize the provider-side effect of the original request, which returned no run ID to the caller.
        DispatchReceipt receipt = provider.Dispatch(sent);
        provider.CompleteRun(repository, receipt.RunId!, true, version, ["tally-0.2.0-linux-x64.tar.gz"]);
        return Json(new { ok = true });
    }

    private static CliHarness.Outcome Delete(ExampleCommand command, string repository, string tag)
    {
        Provider(command).DeleteDraft(repository, tag);
        return Json(new { ok = true });
    }

    private static CliHarness.Outcome Publish(ExampleCommand command, string repository, string tag)
    {
        Provider(command).Publish(repository, tag);
        return Json(new { ok = true });
    }

    private static CliHarness.Outcome DeletionDispatch(ExampleCommand command, Func<ExampleCommand, CliHarness.Outcome> invoke)
    {
        CliHarness.Outcome operation = invoke(command);
        if (operation.Code != 0) return operation;
        JsonObject body = JsonNode.Parse(operation.Json.GetProperty("body").GetRawText())!.AsObject();
        body["status"] = "dispatched";
        body["dispatchedAt"] = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow);
        File.WriteAllText(Path.Combine(command.Scratch, "deletion-dispatch.json"), body.ToJsonString());
        return operation;
    }

    private static CliHarness.Outcome Json<T>(T value) => new(0, JsonSerializer.Serialize(value, ProtocolJson.Options), "");

    private static string Git(string root, params string[] arguments)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = root, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (string argument in GitOptions.Concat(arguments))
            start.ArgumentList.Add(argument);
        using Process process = Process.Start(start) ?? throw new IOException("The tally Git fixture did not start.");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(10_000))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            throw new TimeoutException("The tally Git fixture timed out.");
        }
        if (process.ExitCode != 0) throw new IOException(error.GetAwaiter().GetResult());
        return output.GetAwaiter().GetResult();
    }
}
