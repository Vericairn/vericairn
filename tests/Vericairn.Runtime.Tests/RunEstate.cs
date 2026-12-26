// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text.Json;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// An estate ready for an agent run: at record format 2, an operator whose device admitted itself and was then taken off this machine,
/// the builder agent with an admitted device held here, a goal the operator sponsors and activated, a work order of the goal assigned
/// to the builder, and a repository adopted as a resource with its clone registered here. The service has the shipped launchers and
/// workspaces, a quick heartbeat and a short grace period; every harness is the stand-in.
/// </summary>
internal sealed class RunEstate : IDisposable
{
    public const string Brief = """{"outcome":"A widget.","sources":[],"permittedChanges":["path:widget/"],"prohibitedEffects":["no publication"],"workspace":["widget repository, a work branch"],"limits":[],"expectedOutputs":["widget"],"reviewCriteria":["the tests pass"],"recovery":"Record a result."}""";

    private static readonly string[] GitIdentity = ["-c", "user.name=Test", "-c", "user.email=test@example.invalid", "-c", "commit.gpgsign=false"];
    private readonly FileKeyStore keys;
    private readonly FileStream standInOwner;
    private Task? cleanup;

    public RunEstate(string budget = """{"wallMinutes":60,"attemptsPerStep":3}""", bool keepOperatorKey = false, WorkerOptions? options = null, string? brief = null, long recordFormat = 2, string workspaceVisibility = "private")
    {
        TestPrerequisites.RequireGit();
        keys = new FileKeyStore(VericairnHome.Path());
        Estate = new TestEstate(recordFormat);
        Scratch = Path.Combine(Path.GetTempPath(), "vericairn-run-" + Ulid.NewUlid().Value);
        Directory.CreateDirectory(Scratch);
        string temporary = Path.Combine(Scratch, "harness-temporary");
        Directory.CreateDirectory(temporary);
        Service = EstateService.Open(Estate.Root);
        var registry = new ProviderRegistry();
        registry.Register(new ReportedLauncher(new ClaudeCodeLauncher()));
        registry.Register(new ReportedLauncher(new CodexLauncher()));
        registry.Register(new ReportedLauncher(new GenericLauncher()));
        registry.Register(new GitWorktreeWorkspaces(FakeHarness.ScopeCommand()));
        Service.Providers = registry;
        Service.WorkerOptions = (options ?? new WorkerOptions { Heartbeat = TimeSpan.FromMilliseconds(100), Grace = TimeSpan.FromSeconds(1) }) with
        {
            Environment = options?.Environment ?? new Dictionary<string, string>(WorkerEnvironment.Current(), WorkerEnvironment.Names)
            {
                ["CODEX_HOME"] = Path.Combine(Scratch, "stand-in-login"),
                // Outside-workspace fixtures must also be outside the harness's explicitly supplied temporary boundary.
                ["TMPDIR"] = temporary, ["TEMP"] = temporary, ["TMP"] = temporary,
            },
        };

        OperatorDevice = Ok(Service.DeviceCreate(new DeviceCreateRequest(Estate.OperatorId, "Operator's laptop", "file"))).Id;
        Ok(Service.DeviceAdmit(new AdmitRequest(OperatorDevice, Estate.OperatorId, "The first authority.")));
        BuilderDevice = Ok(Service.DeviceCreate(new DeviceCreateRequest(Estate.BuilderId, "Builder's device", "file"))).Id;
        Ok(Service.DeviceAdmit(new AdmitRequest(BuilderDevice, Estate.OperatorId, "The builder signs its attempts and results.")));
        if (!keepOperatorKey)
        {
            keys.Remove(OperatorDevice);
        }

        Goal = Ok(Service.GoalPropose(new GoalProposeRequest(Estate.OperatorId, Json($$$"""{"title":"Build the widget","objective":"Ship the widget.","completion":[{"record":{"type":"work-order","fields":{"key":"W-1"},"state":"accepted"}}],"constraints":["no change outside the widget"],"kind":"finite","sponsor":"{{{Estate.OperatorId}}}","budget":{{{budget}}},"plan":{"policy":"proposed-by-planner","approval":"sponsor-approves"},"inputs":[]}""")))).Id;
        Ok(Service.GoalActivate(Goal, new GoalActionRequest(Estate.OperatorId)));
        Ok(Service.NewRecord(new NewRecordRequest("work-order", Estate.OperatorId, Json($$"""{"key":"W-1","kind":"ordinary","title":"Build the widget","intent":"Build the widget.","scope":["widget"],"exitQuestion":"Does the widget build and pass its tests?","inputs":[{"type":"goal","id":"{{Goal}}"}],"deliverables":["widget"]}"""))));
        Clone = Path.Combine(Scratch, "widget");
        Directory.CreateDirectory(Clone);
        Git(Clone, "init", "-q", "-b", "main");
        Git(Clone, "config", "core.autocrlf", "false");
        File.WriteAllText(Path.Combine(Clone, "README.md"), "widget\n");
        Git(Clone, "add", "README.md");
        Git(Clone, "commit", "-q", "-m", "The first commit");
        string root = Git(Clone, "rev-parse", "HEAD");
        Resource = RegisterRepository("widget", "The widget's source.", root, workspaceVisibility);
        RepositoryClones.Register(Service.Session.Manifest.Estate, Resource, Clone);
        // From 0.9.4 (CODE-73) a format-3 brief with a path pattern names the repository its runs work in.
        Assignment = Ok(Service.Assign(new AssignRequest("W-1", Estate.BuilderId, Estate.OperatorId, Json(brief ?? Brief)) { Repository = Resource })).Id;
        standInOwner = FakeHarness.OwnStandIns(Scratch);
    }

    internal string RegisterRepository(string name, string role, string root, string visibility)
    {
        if (visibility == "public")
        {
            SoftwareRepositoryPublication.Register(Service.Providers);
            var host = Service.Providers.PullRequests(FixtureRepositoryHost.Id) as FixtureRepositoryHost;
            if (host is null)
            {
                host = new FixtureRepositoryHost();
                Service.Providers.Register((IPullRequestProvider)host);
                Service.Providers.RegisterIfAbsent((IGuardDestinationProvider)host);
            }
            host.PublicRoots.Add(root);
        }
        JsonElement body = JsonSerializer.SerializeToElement(new { kind = "repository", name, role, location = new { rootCommit = root }, visibility });
        return Ok(Service.NewRecord(new("resource", Estate.OperatorId, body))).Id;
    }

    private sealed class FixtureRepositoryHost : IPullRequestProvider, IGuardDestinationProvider
    {
        internal const string Id = "fixture-run-repository";
        internal HashSet<string> PublicRoots { get; } = new(StringComparer.Ordinal);
        public string Provider => Id;
        public ProviderDescriptor Descriptor { get; } =
            new(Id, IPullRequestProvider.Contract, "implemented", ["observe-visibility"], [], Locations: ["rootCommit"]);

        public GuardDestination? Resolve(JsonElement location) =>
            Root(location) is { } root && PublicRoots.Contains(root) ? new(PushRemote(root), root) : null;

        public bool LocationsMatch(JsonElement first, JsonElement second) => Root(first) is { } root && root == Root(second);
        public bool MatchesSource(JsonElement location, string identity, string? address) => Root(location) == identity;
        public string? MatchGuardAddress(string expectedAddress, string suppliedAddress) => expectedAddress == suppliedAddress ? expectedAddress : null;

        public RepositoryVisibility ObserveRepositoryVisibility(string destination, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return PublicRoots.Contains(destination) ? RepositoryVisibility.Public : RepositoryVisibility.Unavailable;
        }

        public string PushRemote(string destination) => "https://example.invalid/" + destination;
        public ChangeReceipt Open(string destination, string branch, string target, string head, string title, string body) => throw new NotSupportedException();
        public PullRequestObservation? Observe(string destination, string numberOrBranch) => throw new NotSupportedException();
        public ChangeReceipt Merge(string destination, string number, string head) => throw new NotSupportedException();
        public TargetObservation ObserveTarget(string destination, string branch, string commit) => throw new NotSupportedException();

        private static string? Root(JsonElement location) => location.ValueKind == JsonValueKind.Object
            && location.TryGetProperty("rootCommit", out JsonElement root) && root.ValueKind == JsonValueKind.String ? root.GetString() : null;
    }

    public TestEstate Estate { get; }

    public EstateService Service { get; private set; }

    public string Scratch { get; }

    public string OperatorDevice { get; }

    public string BuilderDevice { get; }

    public string Goal { get; }

    public string Assignment { get; }

    public string Clone { get; }

    public string Resource { get; }

    /// <summary>A report file for the stand-in.</summary>
    public string Report(string name) => Path.Combine(Scratch, name + ".jsonl");

    /// <summary>Simulates removing test keys from this machine and returns an idempotent restore action.</summary>
    public static Action WithholdFixtureKeys(params string[] ids)
    {
        string directory = Path.Combine(VericairnHome.Path(), "keys");
        (string Device, string Stashed)[] held = ids.Select(id =>
        {
            string device = Path.Combine(directory, id + ".p8");
            return (device, device + ".withheld");
        }).ToArray();
        foreach (var (device, stash) in held) File.Move(device, stash);
        return () =>
        {
            foreach (var (device, stash) in held)
                if (File.Exists(stash)) File.Move(stash, device);
        };
    }

    /// <summary>Runs a fixture action while the given keys are absent from the worker's home.</summary>
    public static T WithFixtureKeysOffWorker<T>(Func<T> run, params string[] ids)
    {
        Action restore = WithholdFixtureKeys(ids);
        try { return run(); }
        finally { restore(); }
    }

    /// <summary>Starts a run through a launcher with the stand-in in a scenario.</summary>
    public RunResponse Start(string launcher, string scenario, string report, long? wallMinutes = null, IReadOnlyDictionary<string, string>? settings = null, string? by = null, string? branch = null)
    {
        var all = new Dictionary<string, string>(settings ?? new Dictionary<string, string>(StringComparer.Ordinal), StringComparer.Ordinal) { ["command"] = FakeHarness.Setting(scenario, report) };
        return Service.RunStart(new RunStartRequest(Assignment, launcher, Estate.BuilderId, by ?? Estate.OperatorId, Resource, Branch: branch, WallMinutes: wallMinutes, Settings: all));
    }

    /// <summary>Waits until a run is no longer in flight, and returns its row.</summary>
    public RunRow Settled(string run)
    {
        RunRow? row = null;
        WaitUntil(() => (row = Row(run)).Status is "observed-success" or "known-failure" or "canceled", $"run {run} to settle");
        return row!;
    }

    public void WaitUntil(Func<bool> condition, string because = "the worker's expected state", TimeProvider? clock = null)
    {
        // The run directory is fixture-owned and watched recursively. Discovering children from a run listing
        // would acquire the service lock before the bounded wait and miss runs created during it.
        string runs = Directory.CreateDirectory(RunDirectory.RunsDirectory(Service.Session.Manifest.Estate)).FullName;
        using var changed = new FileSignal(Estate.Root, Scratch, runs);
        changed.UntilAsync(condition, because, TestTiming.ParallelHangTimeout, clock ?? TimeProvider.System, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
    }

    public RunRow Row(string run) => Assert.Single(Service.Runs().Runs, r => r.Run == run);

    /// <summary>Opens the estate again, as another process would after this one's supervision ended.</summary>
    public void Reopen()
    {
        ProviderRegistry providers = Service.Providers;
        WorkerOptions options = Service.WorkerOptions;
        Service.Dispose();
        Service = EstateService.Open(Estate.Root);
        Service.Providers = providers;
        Service.WorkerOptions = options;
    }

    /// <summary>Opens the estate again with these worker options from its start, so that its startup recovery uses them.</summary>
    public void Restart(WorkerOptions options)
    {
        ProviderRegistry providers = Service.Providers;
        Service.Dispose();
        Service = EstateService.Open(Estate.Root, options);
        Service.Providers = providers;
    }

    public static RecordWritten Ok(WriteOutcome outcome)
    {
        Assert.True(outcome.Ok, outcome.Problem is null ? "no problem reported" : outcome.Problem.Message + "\n" + string.Join('\n', outcome.Problem.Findings.Select(f => $"{f.Severity} {f.Code} {f.Location}: {f.Message}")));
        return outcome.Written!;
    }

    public static JsonElement Json(string text)
    {
        using JsonDocument document = JsonDocument.Parse(text);
        return document.RootElement.Clone();
    }

    public static string Git(string directory, params string[] arguments)
    {
        TestPrerequisites.RequireGit();
        var info = new ProcessStartInfo("git") { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = directory };
        RepositoryProgramProbe.Allowlist(info);
        foreach (string argument in GitIdentity.Concat(arguments))
        {
            info.ArgumentList.Add(argument);
        }

        using Process process = Process.Start(info)!;
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        Task<string> output = process.StandardOutput.ReadToEndAsync(cancellation);
        Task<string> error = process.StandardError.ReadToEndAsync(cancellation);
        try
        {
            Task.WhenAll(process.WaitForExitAsync(cancellation), output, error)
                .WaitAsync(TestTiming.ParallelHangTimeout, cancellation).GetAwaiter().GetResult();
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        Assert.True(process.ExitCode == 0, $"git {string.Join(' ', arguments)}: {error.GetAwaiter().GetResult()}");
        return output.GetAwaiter().GetResult().Trim();
    }

    public void Dispose() => DisposeAsync().GetAwaiter().GetResult();

    internal Task DisposeAsync(TimeProvider? clock = null) =>
        TestTiming.WaitForCleanupAsync(cleanup ??= Task.Run(DisposeResources), clock);

    private void DisposeResources()
    {
        standInOwner.Dispose();
        // A status read abandoned at its deadline may still hold the live store's connection monitor.
        // Keep the estate and its original key store until the service closes, even if the ambient home changes.
        Service.Dispose();
        try
        {
            EstateModel model = Estate.Load();
            foreach (RecordEnvelope device in model.Current("device"))
                keys.Remove(model.Chain(device)[0]);
        }
        finally
        {
            Estate.Dispose();
        }
        try
        {
            WorkspaceCleanup.Delete(Scratch);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Best effort.
        }
    }
}
