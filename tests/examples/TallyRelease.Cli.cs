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
using static Vericairn.Cli.Tests.ExampleJourneyRunner;

namespace Vericairn.Cli.Tests;

internal sealed class TallyReleaseJourney : IExampleJourneySurface
{
    private static readonly string[] GitOptions = ["-c", "core.autocrlf=false", "-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false"];

    public string Name => "tally-release";

    public CliHarness.Outcome Run(ExampleCommand command, Func<ExampleCommand, CliHarness.Outcome> invoke) => command.Arguments switch
    {
        ["repository", "start"] => Repository(command, "0.1.0", create: true),
        ["repository", "explain"] => Repository(command, "0.1.0", create: false),
        ["repository", "correct"] => Repository(command, "0.2.0", create: false),
        ["repository", "revise", var version] => Repository(command, version, create: false),
        ["body-hash", var path] => BodyHash(path),
        ["choose-roster", var point] => ChooseRoster(command, point, invoke),
        ["goal", "step", ..] => Route(command, invoke),
        ["settle", var assignment, var step] => Settle(command, assignment, step, invoke),
        ["provider", "uncertain"] => Uncertain(command),
        ["provider", "complete", var repository, var version, var commit] => Complete(command, repository, version, commit),
        ["provider", "delete", var repository, var tag] => Delete(command, repository, tag),
        ["provider", "publish", var repository, var tag] => Publish(command, repository, tag),
        ["mcp-read", var reviewer, var record] => ReadCandidate(command, reviewer, record),
        ["deletion-dispatch", var operation] => DeletionDispatch(command, operation),
        _ => throw new InvalidDataException("Unknown tally release fixture action."),
    };

    private static CliHarness.Outcome Repository(ExampleCommand command, string version, bool create)
    {
        string root = Path.Combine(command.Scratch, "tally");
        string guides = Path.Combine(root, "docs");
        string releases = Path.Combine(guides, "releases");
        Directory.CreateDirectory(releases);
        if (create)
        {
            Git(root, "init", "-q", "-b", "main");
            Git(root, "config", "core.autocrlf", "false");
            Git(root, "remote", "add", "origin", "https://github.com/Example/tally.git");
            File.WriteAllText(Path.Combine(releases, "documents.json"), "[\"install.md\"]\n");
        }
        string example = create ? "" : " For example, two plus three is five.";
        string guide = Path.Combine(guides, "install.md");
        File.WriteAllText(guide, $"# Installing tally {version}\n\nTally adds the supplied integers.{example}\n");
        File.WriteAllText(Path.Combine(releases, "notes.md"), $"# Tally {version}\n\nThe guide explains how tally adds inputs.\n");
        File.WriteAllText(Path.Combine(releases, "index.json"), "[\"install.md\",\"notes.md\"]\n");
        Git(root, "add", "--all");
        Git(root, "commit", "-qm", "Guides for tally " + version);
        string commit = Git(root, "rev-parse", "HEAD").Trim();
        Git(root, "update-ref", "refs/remotes/origin/main", commit);
        Git(root, "symbolic-ref", "refs/remotes/origin/HEAD", "refs/remotes/origin/main");
        return Json(new { commit, guideHash = ContentHash.Sha256(File.ReadAllBytes(guide)) });
    }

    private static CliHarness.Outcome BodyHash(string path)
    {
        using JsonDocument document = JsonDocument.Parse(File.ReadAllText(path));
        return Json(new { hash = PolicyBasis.Hash(document.RootElement) });
    }

    private static CliHarness.Outcome ChooseRoster(ExampleCommand command, string point, Func<ExampleCommand, CliHarness.Outcome> invoke)
    {
        bool agent = command.Executable is null && command.Variant == "agents";
        if (agent != (point == "after-docs")) return Json(new { ok = true });
        return invoke(command with { Arguments = ["records", "new", "roster", "--by", command.Captures["operator"],
            "--body", Path.Combine(command.Scratch, "people-roster.json"), "--supersedes", command.Captures["initialRoster"]] });
    }

    private static CliHarness.Outcome Route(ExampleCommand command, Func<ExampleCommand, CliHarness.Outcome> invoke)
    {
        bool preview = command.Arguments.Contains("--check", StringComparer.Ordinal);
        if (command.Executable is not null || command.Variant != "agents")
            return invoke(command);

        using EstateService api = EstateService.Open(command.Estate);
        string events = Path.Combine(command.Scratch, "agent-events");
        Directory.CreateDirectory(events);
        api.EnableEvents(events);
        api.FlowClock = command.Clock;
        api.Providers = command.Providers;
        PresenceLeaseResponse lease = api.PresenceRegister(new(command.Captures["builder"], "The tally example stand-in", ["release-manager"]));
        if (!lease.Ok) throw new InvalidDataException(lease.Message);
        CliHarness.Outcome outcome = CliHarness.RunWithApi(api, null, ["--estate", command.Estate, "--json", .. command.Arguments]);
        if (outcome.Code == 0)
        {
            JsonElement step = outcome.Json.GetProperty("step");
            if (step.GetProperty("route").GetString() != "agent" || step.GetProperty("outcome").GetString() != (preview ? "check" : "session"))
                throw new InvalidDataException("Docs-set did not route to the stand-in agent's session. " + outcome.Out);
        }
        return outcome;
    }

    private static CliHarness.Outcome Settle(ExampleCommand command, string assignment, string step, Func<ExampleCommand, CliHarness.Outcome> invoke)
    {
        using EstateService api = EstateService.Open(command.Estate);
        JsonElement envelope = (api.Record(assignment) ?? throw new InvalidDataException("The routed assignment was not recorded.")).Envelope;
        JsonElement brief = envelope.GetProperty("body").GetProperty("brief");
        string[] paths = [.. brief.GetProperty("permittedChanges").EnumerateArray().Select(path => path.GetString()!)];
        if (!paths.SequenceEqual(["path:docs/**"], StringComparer.Ordinal))
            throw new InvalidDataException("The routed brief did not preserve the typed paths: " + string.Join(", ", paths));
        string principal = envelope.GetProperty("body").GetProperty("contributor").GetString()!;
        string releases = Path.Combine(command.Scratch, "tally", "docs", "releases");
        JsonObject Output(string name, string file, string mediaType) => new()
        {
            ["name"] = name, ["hash"] = ContentHash.Sha256(File.ReadAllBytes(Path.Combine(releases, file))), ["mediaType"] = mediaType,
        };
        var body = new JsonObject
        {
            ["outcome"] = "completed", ["summary"] = "Prepared the exact tally documentation output.",
            ["outputs"] = step == "docs-set" ? new JsonArray(Output("manifest", "documents.json", "application/json"), Output("notes", "notes.md", "text/markdown"))
                : new JsonArray(Output("frozen-index", "index.json", "application/json")),
            ["evidence"] = new JsonArray(), ["checks"] = new JsonArray(), ["limitations"] = new JsonArray(),
            ["unresolvedEffects"] = new JsonArray(), ["nextStep"] = "Hand on the documentation by hash.",
        };
        const string workspace = "The tally product repository";
        const string note = "Prepare the tally documentation outputs.";
        if (principal == command.Captures["builder"])
        {
            var mcp = new ToolRegistry(api, principal);
            string attempt = Call(mcp, "work_attempt", new() { ["assignment"] = assignment, ["workspace"] = workspace, ["note"] = note })
                .GetProperty("written").GetProperty("id").GetString()!;
            JsonElement result = Call(mcp, "work_result", new() { ["attempt"] = attempt, ["body"] = body });
            return Json(new { outcome = "completed", result = result.GetProperty("written"), surface = "mcp" });
        }
        CliHarness.Outcome added = invoke(command with { Arguments = ["work", "attempt", assignment, "--by", principal, "--workspace", workspace, "--note", note] });
        if (added.Code != 0) return added;
        string file = Path.Combine(command.Scratch, step + "-result.json");
        File.WriteAllText(file, body.ToJsonString());
        CliHarness.Outcome recorded = invoke(command with { Arguments = ["work", "result", added.Id, "--by", principal, "--body", file] });
        return recorded.Code == 0 ? Json(new { outcome = "completed", result = recorded.Json, surface = "cli" }) : recorded;
    }

    private static CliHarness.Outcome ReadCandidate(ExampleCommand command, string principal, string candidate)
    {
        using EstateService api = EstateService.Open(command.Estate);
        JsonElement result = Call(new ToolRegistry(api, principal), "record_get", new() { ["id"] = candidate });
        return Json(result.GetProperty("envelope"));
    }

    private static JsonElement Call(ToolRegistry registry, string name, JsonObject arguments)
    {
        ToolCallResult result = registry.Call(name, arguments);
        if (result.IsError) throw new InvalidDataException($"The tally stand-in's MCP call {name} failed: {result.Text}");
        using JsonDocument response = JsonDocument.Parse(result.Text);
        return response.RootElement.Clone();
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

    private static CliHarness.Outcome DeletionDispatch(ExampleCommand command, string id)
    {
        using EstateService api = EstateService.Open(command.Estate);
        JsonElement envelope = (api.Record(id) ?? throw new InvalidDataException("The draft deletion intent is missing.")).Envelope;
        JsonObject body = JsonNode.Parse(envelope.GetProperty("body").GetRawText())!.AsObject();
        body["status"] = "dispatched";
        body["dispatchedAt"] = RecordParser.FormatTimestamp(DateTimeOffset.UtcNow);
        string file = Path.Combine(command.Scratch, "deletion-dispatch.json");
        File.WriteAllText(file, body.ToJsonString());
        return Json(new { file, hash = envelope.GetProperty("hash").GetString() });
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
