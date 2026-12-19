// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Daemon;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Processes;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;
using Vericairn.Sdk;

namespace Vericairn.Cli;

/// <summary>
/// The options, output and API lifetime shared by a command tree. An estate operation uses its daemon when available,
/// otherwise the embedded runtime; both are disposed after the handler returns.
/// </summary>
internal sealed class CommandContext(TextWriter? output = null, TextWriter? error = null, CancellationToken cancellationToken = default)
{
    private ClientBoundary? boundary;
    private readonly HashSet<string> daemonWarnings = new(StringComparer.Ordinal);
    internal IEstateApi? BorrowedApi { get; init; }
    internal Func<byte[]>? OperatorStandardInput { get; init; }
    internal JsonElement? ReleaseNoticePin { get; set; }

    public bool UsingDaemon { get; private set; }

    internal bool UseEmbedded { get; set; }

    // The daemon this invocation's estate operation used and the health it answered; null when the operation ran embedded.
    private (string Root, DaemonEndpoint Endpoint, HealthResponse Health)? served;

    /// <summary>The daemon this invocation's estate operation used, against the estate's pin; null when it ran embedded (OPS-05).</summary>
    internal ServingRuntime? Serving() => served is { } used ? ServingRuntime.Of(used.Root, used.Endpoint, used.Health) : null;

    // The health the last liveness read answered, so a command can name the serving release without asking again.
    private HealthResponse? lastHealth;

    public CancellationToken CancellationToken => boundary?.Token ?? cancellationToken;

    public int Invoke(Func<int> action) => Invoke(action, json: false);

    /// <summary>
    /// Runs one invocation; from 0.9.6 (FIX-204) with --json, an unknown outcome also prints its JSON result on standard output, and a stop
    /// names <paramref name="command"/>, the command's words after vericairn.
    /// </summary>
    public int Invoke(Func<int> action, bool json, string? command = null)
    {
        daemonWarnings.Clear();
        served = null;
        using var invocation = new ClientBoundary(Error, cancellationToken);
        boundary = invocation;
        try { return invocation.Invoke(action, json, Output, command); }
        catch (IOException exception) when (exception is EstatePathRefusedException or RegularFileHandle.RootOpenException)
        {
            return Fail(exception.Message);
        }
        finally { boundary = null; }
    }

    public IDisposable HandleInterrupt(Action action) =>
        (boundary ?? throw new InvalidOperationException("No command is running.")).HandleInterrupt(action);

    internal void PreserveFollowedRunProblem(Problem? problem)
    {
        if (boundary is not null) boundary.FollowedRunProblem = problem;
    }

    /// <summary>From 0.9.7 (FIX-220): keeps what a command has gathered for its JSON result with any later failure's result.</summary>
    internal void PreservePartialResult(System.Text.Json.Nodes.JsonObject? partial)
    {
        if (boundary is not null) boundary.PartialResult = partial;
    }

    public bool IsAlive(DaemonEndpoint endpoint)
    {
        using var client = new VericairnClient(endpoint);
        return IsAlive(client);
    }

    /// <summary>Whether the daemon at an endpoint answers this API, with the health it answered when it does.</summary>
    public bool IsAlive(DaemonEndpoint endpoint, out HealthResponse? health)
    {
        lastHealth = null;
        bool alive = IsAlive(endpoint);
        health = alive ? lastHealth : null;
        return alive;
    }

    private bool IsAlive(VericairnClient client)
    {
        try
        {
            HealthResponse health = client.HealthAsync(CancellationToken).GetAwaiter().GetResult();
            lastHealth = health;
            if (client.DaemonVersionWarning is { } warning && daemonWarnings.Add(warning))
                Error.WriteLine("warning: " + warning);
            return health.Api == ApiVersion.Current;
        }
        // An unreachable or unanswering daemon is not alive, as before the client boundary wrapped transport failures: the command
        // falls back to the embedded runtime. A person's cancellation still propagates.
        catch (Exception exception) when (exception is HttpRequestException or IOException or System.Net.Sockets.SocketException or JsonException or UnauthorizedAccessException
            or ClientUnavailableException or ClientTimeoutException)
        {
            return false;
        }
    }

    internal const int Clean = 0;
    internal const int HasErrors = 1;
    internal const int Failed = 2;

    public Option<string> EstateOption { get; } = new("--estate", "-e")
    {
        Description = "Path to the estate repository root.",
        DefaultValueFactory = _ => Directory.GetCurrentDirectory(),
        Recursive = true,
    };

    public Option<bool> EmbeddedOption { get; } = new("--embedded")
    {
        Description = "Run the operation in this command, for interactive review and signing on the runtime's Mac.",
        Recursive = true,
    };

    public Option<bool> JsonOption { get; } = new("--json")
    {
        Description = "Machine-readable output.",
        Recursive = true,
    };

    // Registry clients supply the server's inputs before its positional command arguments.
    // Share this option with mcp serve; it is not a global acting identity for other commands.
    public Option<string> McpPrincipalOption { get; } = new("--as")
    {
        Description = "Principal id for mcp serve; its admitted device on this machine signs the writes. Without it only the read-only tools are listed.",
    };

    public PresentationOptions Presentation { get; } = new();

    // Resolve the console writers at execution time, including when a caller captures output after building the tree.
    public TextWriter Output => output ?? Console.Out;
    public TextWriter Error => error ?? Console.Error;

    /// <summary>
    /// Runs an operation against the estate's API, retaining the existing ownership and failure boundary. An operation that may write
    /// shows the presence prompts it asks for unless <paramref name="presence"/> is false, as for a server that runs for a session.
    /// </summary>
    public int WithApi(string root, Func<IEstateApi, int> operation, bool readOnly = false, bool upgrade = false, bool presence = true, bool deferViewCache = false, bool presentsStatusAttention = false) =>
        WithApi(root, operation, readOnly, upgrade, presence, longLived: false, deferViewCache: deferViewCache,
            presentsStatusAttention: presentsStatusAttention);

    /// <summary>
    /// Runs an operation as <see cref="WithApi(string, Func{IEstateApi, int}, bool, bool, bool, bool, bool)"/> does. From 0.9.4 (FIX-148) a runtime
    /// this command hosts itself is one-shot, judging the estate once for the command, unless <paramref name="longLived"/> says the
    /// command serves calls until it is stopped (mcp serve, a worker run in the foreground), whose runtime judges at every call.
    /// </summary>
    public int WithApi(string root, Func<IEstateApi, int> operation, bool readOnly, bool upgrade, bool presence, bool longLived,
        string? runMcpTicket = null, bool mcpServing = false, string? mcpPrincipal = null, bool deferViewCache = false,
        bool presentsStatusAttention = false)
    {
        try
        {
            if (!IsEstate(root))
            {
                return Fail(NotAnEstate(root));
            }

            // In-process journeys supply an isolated service with explicit time and fixture providers.
            // Its owner retains its lifetime; ordinary invocations still discover their runtime below.
            if (BorrowedApi is not null)
            {
                if (BorrowedApi is VericairnClient borrowedClient) _ = IsAlive(borrowedClient);
                using IDisposable? borrowedBinding = runMcpTicket is not null
                    ? (BorrowedApi as EstateService)?.ForRunMcp(runMcpTicket) ?? throw new UnauthorizedAccessException("The run MCP binding could not be validated.")
                    : mcpServing ? (BorrowedApi as EstateService)?.ForMcpRequest(principal: mcpPrincipal) : null;
                return RunCommand(BorrowedApi);
            }

            served = null;
            DaemonEndpoint? endpoint = UseEmbedded ? null : DiscoverLocalDaemon(root);
            if (endpoint is not null)
            {
                using var client = new VericairnClient(endpoint);
                if (IsAlive(client))
                {
                    if (mcpServing && runMcpTicket is null) client.EnableMcpScope(mcpPrincipal);
                    UsingDaemon = true;
                    served = (root, endpoint, lastHealth!);
                    if (runMcpTicket is not null) client.SetRunMcpBinding(Runtime.Workers.RunMcpBinding.Header, runMcpTicket);
                    return Showing(new CancellationBoundApi(client, CancellationToken), operation, readOnly || !presence);
                }
            }

            using EstateService service = readOnly ? EstateService.OpenReadOnly(root) : upgrade ? EstateService.OpenForUpgrade(root)
                : longLived ? EstateService.Open(root) : EstateService.OpenOneShot(root);
            // The command line hosts this runtime in its own process: the embedded profile, one of the two a presence session opens on.
            service.HostsEmbedded = true;
            if (!readOnly && presence && !mcpServing && runMcpTicket is null && !Console.IsInputRedirected && !Console.IsErrorRedirected)
                service.RenderedCutReview = ShowRenderedCut;
            UsingDaemon = false;
            // From 0.9.4 (FIX-152) the command's calls share one derivation of the repository checks, policy sections and progress.
            using IDisposable? binding = runMcpTicket is not null
                ? service.ForRunMcp(runMcpTicket) ?? throw new UnauthorizedAccessException("The run MCP binding could not be validated.")
                : mcpServing ? service.ForMcpRequest(principal: mcpPrincipal) : null;
            return RunCommand(service);

            int RunCommand(IEstateApi api)
            {
                var embedded = api as EstateService;
                // From 0.9.6 (FIX-212) a command's calls also read each pinned commit once, until the runtime starts supervising a run in
                // the foreground, which ends the shared reads; mcp serve's calls read their own.
                using IDisposable? command = embedded?.Command(reads: !longLived, deferViewCache, presentsStatusAttention);
                int result = Showing(new CancellationBoundApi(api, CancellationToken), operation, readOnly || !presence);
                if (deferViewCache && result is Clean or HasErrors) embedded?.CompleteViewCommand();
                return result;
            }
        }
        catch (Exception exception) when (IsLocalApiFailure(exception))
        {
            // The follow's finally has now collected the stop problem. Keep both through the shared failure renderer.
            if (boundary?.FollowedRunProblem is not null || boundary?.PartialResult is not null) throw;
            return Fail(exception.Message);
        }
    }

    internal static bool IsLocalApiFailure(Exception exception) =>
        (exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or HttpRequestException or JsonException)
        && exception is not IClientOperationFailure;

    /// <summary>
    /// Runs an operation, showing on standard error, for one that may write, the presence prompts its operator action asks for on the
    /// runtime's machine: the announcement before the first and "Signature k of n" at each (FIX-124). A read-only operation shows none.
    /// </summary>
    private int Showing(IEstateApi api, Func<IEstateApi, int> operation, bool quiet)
    {
        if (quiet) return operation(api);
        using PresenceDisplay display = PresenceDisplay.Start(api, Error);
        return operation(api);
    }

    internal bool ShowRenderedCut(string device, string rendering)
    {
        using JsonDocument document = JsonDocument.Parse(rendering);
        Error.WriteLine("Review the exact material for signing device " + device + ".");
        Error.Write(CutRenderingJson.Serialize(document.RootElement, pretty: true));
        Error.WriteLine("Enter yes to continue to the presence prompt, or press Return to cancel.");
        Error.Flush();
        return string.Equals(Console.ReadLine(), "yes", StringComparison.Ordinal);
    }

    /// <summary>Runs an operation that only a running daemon serves, such as pairing; refused, with the way on, when none answers.</summary>
    public int WithDaemon(string root, string purpose, Func<VericairnClient, int> operation, bool localOnly = false)
    {
        try
        {
            if (!IsEstate(root))
            {
                return Fail(NotAnEstate(root));
            }

            DaemonEndpoint? endpoint = localOnly ? DiscoverLocalDaemon(root) : DaemonHost.Discover(root);
            using var client = endpoint is null ? null : new VericairnClient(endpoint);
            if (client is null || !IsAlive(client))
            {
                return Fail(localOnly ? $"No local daemon is serving this estate. Start it with 'vericairn runtime start' for {purpose}."
                    : $"No daemon is serving this estate, and {purpose} needs one: configure the local-network profile with 'vericairn runtime configure --local-network <address:port>' and start the runtime with 'vericairn runtime start'.");
            }

            return operation(client);
        }
        catch (Exception exception) when ((exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or HttpRequestException or JsonException) && exception is not IClientOperationFailure)
        {
            return Fail(exception.Message);
        }
    }

    private static DaemonEndpoint? DiscoverLocalDaemon(string root) =>
        DaemonHost.Discover(root) is { Kind: "unix" or "pipe" } endpoint ? endpoint : null;

    /// <summary>A bare records directory without a manifest is still validated from its files; no live state is involved.</summary>
    // Pin across startup, the operation and its reads of the response for check, status and export.
    public int WithPinnedRoot(string root, Func<int> operation)
    {
        try
        {
            using IDisposable pin = EstateFiles.Pin(root);
            return operation();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            return Fail(exception.Message);
        }
    }

    public int WithFiles(string root, Func<EstateModel, int> operation)
    {
        try
        {
            return operation(EstateLoader.Load(root));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            return Fail(exception.Message);
        }
    }

    public int WithBody(string bodyPath, Func<JsonElement, int> operation)
    {
        try
        {
            using JsonDocument body = ReadBody(bodyPath);
            return operation(body.RootElement.Clone());
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or CanonicalJsonException)
        {
            return Fail(exception.Message);
        }
    }

    internal static JsonDocument ReadBody(string path, Func<byte[]>? standardInput = null) =>
        CanonicalJson.Parse(path == "-" ? (standardInput ?? ReadStandardInput)() : File.ReadAllBytes(path));

    public int ReportOutcome(WriteOutcome outcome, bool json) => ReportOutcome(outcome, json, runtimeProblem: false);

    /// <summary>
    /// Reports a write's outcome as <see cref="ReportOutcome(WriteOutcome, bool)"/> does; from 0.9.4 (CODE-80), for a presence-related
    /// command, <paramref name="runtimeProblem"/> shows the runtime's problem as its own words, marked and escaped, with the same exit code.
    /// </summary>
    public int ReportOutcome(WriteOutcome outcome, bool json, bool runtimeProblem)
    {
        if (outcome.Written is RecordWritten written)
        {
            Problem? interrupted = outcome.Problem;
            if (json && (outcome.RevocationReach is not null || outcome.RunStops is not null || outcome.RetirementProblem is not null || interrupted is { Findings.Count: > 0 }))
            {
                var result = new JsonObject { ["path"] = written.Path, ["id"] = written.Id, ["hash"] = written.Hash };
                if (outcome.Checkpoint is { } checkpoint) result["checkpoint"] = JsonSerializer.SerializeToNode(checkpoint, ProtocolJson.Options);
                if (outcome.RevocationReach is { } revocationReach) result["revocationReach"] = JsonSerializer.SerializeToNode(revocationReach, ProtocolJson.Options);
                if (outcome.RunStops is { } stops) result["runStops"] = JsonSerializer.SerializeToNode(stops, ProtocolJson.Options);
                if (outcome.RetirementProblem is { } retirement) result["retirementProblem"] = JsonSerializer.SerializeToNode(retirement, ProtocolJson.Options);
                if (interrupted is { Findings.Count: > 0 }) result["problem"] = JsonSerializer.SerializeToNode(interrupted, ProtocolJson.Options);
                Output.WriteLine(result.ToJsonString(ProtocolJson.Options));
            }
            else if (json && outcome.Checkpoint is { } triggered)
                Output.WriteLine(JsonSerializer.Serialize(new { path = written.Path, id = written.Id, hash = written.Hash, checkpoint = triggered }, ProtocolJson.Options));
            else
                Output.WriteLine(json ? JsonSerializer.Serialize(new { path = written.Path, id = written.Id, hash = written.Hash }) : $"{written.Path}  {written.Id}  {written.Hash}");
            if (!json)
            {
                ReportCheckpoint(outcome.Checkpoint);
                foreach (RevocationObserver observation in outcome.RevocationReach ?? [])
                    Output.WriteLine($"  {observation.Kind} {observation.Identity}  {observation.Evidence}  {observation.At}");
            }
            else if (outcome.Checkpoint?.Skipped is { } skipped) Error.WriteLine("warning: " + skipped);
            // From 0.9.4 (CODE-73): the overlaps a recorded assignment has and the write boundary's warnings, beside the record, never in its output.
            foreach (string notice in outcome.Notices ?? []) Error.WriteLine(notice);
            if (!json)
            {
                ReportRuntimeFindings(outcome.RetirementProblem);
                ReportRunStopFindings(outcome.RunStops);
                ReportRuntimeFindings(interrupted);
            }
            if (interrupted is not null) return runtimeProblem ? Runtime(interrupted.Message) : Fail(interrupted.Message);
            return Clean;
        }

        Problem problem = outcome.Problem ?? new Problem("refused", "refused", []);
        // A closing stored without its act (OPS-07) is a record written all the same: it is shown before the failure.
        TriggeredCheckpoint? stored = outcome.Checkpoint is { Written: not null } checkpointReceipt ? checkpointReceipt : null;
        if (stored is not null)
        {
            if (!json) ReportCheckpoint(stored);
            else if (problem.Findings.Count > 0) Output.WriteLine(JsonSerializer.Serialize(new { code = problem.Code, checkpoint = stored, problem }, ProtocolJson.Options));
            else Output.WriteLine(JsonSerializer.Serialize(new { code = problem.Code, checkpoint = stored }, ProtocolJson.Options));
        }

        if (problem.Code == "rejected")
        {
            if (runtimeProblem) WriteRuntime(Error, problem.Message);
            else Error.WriteLine(problem.Message);
            int errors = problem.Findings.Count(f => f.Severity == "error");
            if (json && stored is not null) return errors > 0 ? HasErrors : Clean;
            return ReportFindings(new FindingsResponse("rejected", errors, problem.Findings.Count(f => f.Severity == "warning"), problem.Findings), json);
        }

        if (!json) ReportRuntimeFindings(problem);
        else if (stored is null && (problem.Code == "presence-required" || problem.Findings.Count > 0))
            Output.WriteLine(JsonSerializer.Serialize(new { ok = false, problem }, ProtocolJson.Options));

        return runtimeProblem ? Runtime(problem.Message) : Fail(problem.Message);

        int Runtime(string message)
        {
            WriteRuntime(Error, message);
            return Failed;
        }
    }

    /// <summary>
    /// The history checkpoint a trigger wrote with an act (0.9.2): its path, id and hash with its trigger, or, as a warning, why none was
    /// written; nothing when no trigger applied.
    /// </summary>
    public void ReportCheckpoint(TriggeredCheckpoint? checkpoint)
    {
        if (checkpoint is null) return;
        if (checkpoint.Written is { } written) Output.WriteLine($"{written.Path}  {written.Id}  {written.Hash}  (history checkpoint, trigger {checkpoint.Trigger})");
        else if (checkpoint.Skipped is { } skipped) Error.WriteLine("warning: " + skipped);
        ReportRuntimeFindings(checkpoint.Problem);
    }

    public int ReportFindings(FindingsResponse findings, bool json)
    {
        if (json)
        {
            Output.WriteLine(JsonSerializer.Serialize(new
            {
                summary = findings.Summary,
                errors = findings.Errors,
                warnings = findings.Warnings,
                findings = findings.Findings.Select(f => new { severity = f.Severity, f.Code, f.Location, f.Message }),
                policies = JsonSerializer.SerializeToElement(findings.Policies, ProtocolJson.Options),
                writingExceptions = JsonSerializer.SerializeToElement(findings.WritingExceptions, ProtocolJson.Options),
            }));
        }
        else
        {
            foreach (FindingDto finding in findings.Findings)
            {
                Output.WriteLine(FindingText(finding));
            }

            Output.WriteLine($"{findings.Summary}: {findings.Errors} errors, {findings.Warnings} warnings");
            if (findings.Policies is { } policies) Output.Write(PolicyPresentation.Render(policies, includeDiagnostics: false));
            if (findings.WritingExceptions is { } writing) Output.Write(PolicyPresentation.Render(writing, includeDiagnostics: false));
        }

        return findings.Errors > 0 ? HasErrors : Clean;
    }

    /// <summary>Prints a batch refusal's summary and every finding, marked as text from the runtime.</summary>
    internal void ReportRuntimeProblem(Problem problem)
    {
        WriteRuntime(Error, problem.Message);
        ReportRuntimeFindings(problem);
    }

    internal void ReportRuntimeFindings(Problem? problem) => ReportRuntimeFindings(Output, problem);

    internal static void ReportRuntimeFindings(TextWriter output, Problem? problem)
    {
        foreach (FindingDto finding in problem?.Findings ?? [])
            output.WriteLine(PresenceNoticeReader.RuntimeMarker + DisplayText.SingleLinePreservingSpaces(FindingText(finding)));
    }

    internal void ReportRunStopFindings(IReadOnlyList<RunStopResponse>? stops)
    {
        foreach (RunStopResponse stop in stops ?? [])
        {
            if (stop.Problem is not { Findings.Count: > 0 } problem) continue;
            Output.WriteLine($"Run {stop.Run}, stop {stop.State}");
            ReportRuntimeFindings(problem);
        }
    }

    private static string FindingText(FindingDto finding) =>
        $"{finding.Severity.ToUpperInvariant()} {finding.Code} {finding.Location}: {finding.Message}";

    /// <summary>
    /// From 0.9.4 (CODE-80): the columns a writer's rows hold: the terminal's width when it writes to the console's own standard output or
    /// error and that stream is a terminal, else 80, as for output redirected to a file or a pipe, or a width that cannot be read.
    /// </summary>
    internal static int TerminalWidth(TextWriter writer)
    {
        const int Fallback = 80;
        try
        {
            // Only the console's own stream to a terminal has a width; a writer that collects text, as a test's or a caller's does, is 80.
            bool terminal = writer is not StringWriter
                && (ReferenceEquals(writer, Console.Error) ? !Console.IsErrorRedirected : ReferenceEquals(writer, Console.Out) && !Console.IsOutputRedirected);
            if (!terminal) return Fallback;
            int columns = Console.WindowWidth;
            return columns > 0 ? columns : Fallback;
        }
        catch (Exception exception) when (exception is IOException or PlatformNotSupportedException or InvalidOperationException)
        {
            return Fallback;
        }
    }

    /// <summary>
    /// From 0.9.4 (CODE-80): writes what the runtime wrote, such as a presence-related action's problem, as the presence display writes the
    /// runtime's words: every row begins with <c>runtime: </c>, its control characters are shown escaped and its runs of spaces are one
    /// space, folded to the writer's width, so it cannot pass for a line the command line derived itself.
    /// </summary>
    internal static void WriteRuntime(TextWriter writer, string? text)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteLine(PresenceNoticeReader.Fold(PresenceNoticeReader.Runtime(text), TerminalWidth(writer)));
    }

    public int Fail(string message)
    {
        Error.WriteLine("error: " + message);
        return Failed;
    }

    internal string ReadHidden(string prompt, int maxLength = int.MaxValue, Func<ConsoleKeyInfo>? readKey = null)
    {
        Error.Write(prompt);
        Error.Flush();
        readKey ??= static () => Console.ReadKey(intercept: true);
        var text = new StringBuilder();
        int excess = 0;
        while (true)
        {
            ConsoleKeyInfo key = readKey();
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace)
            {
                if (excess > 0) excess--;
                else text.Length = Math.Max(0, text.Length - 1);
            }
            else if (!char.IsControl(key.KeyChar))
            {
                if (text.Length < maxLength) text.Append(key.KeyChar);
                else if (excess < int.MaxValue) excess++;
            }
        }
        Error.WriteLine();
        return excess == 0 ? text.ToString() : "";
    }

    public static EstateModel LoadCopy(string root)
    {
        if (!IsEstate(root))
        {
            return EstateLoader.Load(root);
        }

        using EstateSession session = EstateSession.Open(root);
        return session.Load();
    }

    public static string VersionText() =>
        Assembly.GetExecutingAssembly().GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "unknown";

    public static bool IsEstate(string root) => EstateFiles.Exists(root, EstateLayout.ManifestPath);

    public static string NotAnEstate(string root) => $"{Path.GetFullPath(root)} is not an estate root (no {EstateLayout.ManifestPath}).";

    public static FindingsResponse ToFindings(FindingList findings, string summary) =>
        new(summary, findings.Errors, findings.Warnings, findings.Sorted().Select(f => new FindingDto(f.Severity.ToString().ToLowerInvariant(), f.Code, f.Location, f.Message)).ToList());

    private static byte[] ReadStandardInput()
    {
        using Stream input = Console.OpenStandardInput();
        using var buffer = new MemoryStream();
        input.CopyTo(buffer);
        return buffer.ToArray();
    }
}
