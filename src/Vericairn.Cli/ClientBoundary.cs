// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;

namespace Vericairn.Cli;

/// <summary>One invocation's cancellation and shared client outcome boundary, independent of command output formats.</summary>
internal sealed class ClientBoundary(TextWriter error, CancellationToken cancellationToken = default) : IDisposable
{
    private readonly CancellationTokenSource source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    // From 0.9.6 (FIX-204) a second interrupt stops at once an operation that had begun writing when the first came.
    private readonly CancellationTokenSource force = new();
    private Action? interrupt;

    public CancellationToken Token => source.Token;

    internal Problem? FollowedRunProblem { get; set; }

    /// <summary>
    /// From 0.9.7 (FIX-220): what a command had already gathered for its JSON result when a later step failed, such as the receipts of a
    /// standing pause; a failure's JSON result carries these members alongside its own.
    /// </summary>
    internal JsonObject? PartialResult { get; set; }

    public int Invoke(Func<int> action) => Invoke(action, json: false, output: null);

    /// <summary>Runs the invocation's action as <see cref="Invoke(Func{int}, bool, TextWriter?, string?)"/> does, naming no command.</summary>
    public int Invoke(Func<int> action, bool json, TextWriter? output) => Invoke(action, json, output, command: null);

    /// <summary>
    /// Runs the invocation's action. From 0.9.6 (FIX-204) a write whose client stopped waiting, or that a second interrupt stopped, names
    /// the stage its runtime last reported, the operation it recorded and what the person does next; with --json, a failure whose outcome
    /// is unknown, the timeout included, also prints one JSON result on <paramref name="output"/>, as every other outcome of such a
    /// command does; and an interrupt of a write that has begun writing waits for its answer, saying so, unless a second one follows.
    /// </summary>
    /// <param name="action">The command's action.</param>
    /// <param name="json">Whether the command was given --json.</param>
    /// <param name="output">Where its JSON result goes.</param>
    /// <param name="command">The command's words after <c>vericairn</c>, which a stop names, or null.</param>
    public int Invoke(Func<int> action, bool json, TextWriter? output, string? command)
    {
        Console.CancelKeyPress += OnInterrupt;
        using IDisposable interruptible = ClientInterrupt.Open(line =>
        {
            error.WriteLine(line);
            error.Flush();
        }, force.Token);
        try
        {
            Token.ThrowIfCancellationRequested();
            return action();
        }
        catch (Exception exception) when (ClientFailure.FromException(exception) is not null
            || (FollowedRunProblem is not null || PartialResult is not null) && CommandContext.IsLocalApiFailure(exception))
        {
            ClientFailure failure = FollowedRunProblem is not null && CommandContext.IsLocalApiFailure(exception)
                ? new("read-failed", exception.Message, false, CommandContext.Failed)
                : ClientFailure.FromException(exception) ?? new("failed", exception.Message, false, CommandContext.Failed);
            Problem? refusal = exception is IProblemRefusal { Problem.Findings.Count: > 0 } refused ? refused.Problem : null;
            Problem? settlement = Equals(FollowedRunProblem, refusal) ? null : FollowedRunProblem;
            StoppedWrite? write = failure.Code is "timed-out" or "cancelled" ? StoppedWriting(exception) : null;
            // From 0.9.6 (FIX-204) a write stopped before it wrote anything says so, without the shared "outcome is unknown" diagnostic.
            string message = write is { NothingWritten: true } ? StoppedBeforeWriting + " " + Describe(write, command)
                : failure.Message + (failure.Code == "timed-out" && Stopped(exception) is { } read ? " " + Describe(read) : string.Empty)
                    + (write is null ? string.Empty : " " + Describe(write, command));
            error.WriteLine("error: " + message);
            if (json && output is not null && (failure.OutcomeUnknown || write is not null || refusal is not null || settlement is not null || PartialResult is not null))
            {
                output.WriteLine(Result(failure, message, write, refusal, settlement, PartialResult));
                output.Flush();
            }
            else if (!json)
            {
                CommandContext.ReportRuntimeFindings(output ?? error, refusal);
                if (settlement is not null)
                {
                    CommandContext.WriteRuntime(error, settlement.Message);
                    CommandContext.ReportRuntimeFindings(output ?? error, settlement);
                }
            }
            return failure.ExitCode;
        }
        finally { Console.CancelKeyPress -= OnInterrupt; }
    }

    private static StoppedWrite? StoppedWriting(Exception exception)
    {
        for (Exception? cause = exception; cause is not null; cause = cause.InnerException)
        {
            if (cause is ClientTimeoutException { Write: { } write }) return write;
            if (cause is ClientCancelledException { Write: { } stopped }) return stopped;
        }

        return null;
    }

    /// <summary>
    /// From 0.9.6 (FIX-204): what follows the shared diagnostic for a write whose client stopped waiting or that a second interrupt stopped:
    /// why, the stage its runtime last reported, the operation it recorded and what the person does next (<see cref="NextStep"/>).
    /// </summary>
    internal static string Describe(StoppedWrite write) => Describe(write, command: null);

    /// <summary>As <see cref="Describe(StoppedWrite)"/>, naming the command as the person typed its words, or else after its operation.</summary>
    internal static string Describe(StoppedWrite write, string? command)
    {
        string name = command is { Length: > 0 } words ? "vericairn " + words : Words(write.Operation);
        string stage = write.Stage is { } doing ? " while the runtime was " + doing + "." : "; the runtime did not report what it was doing.";
        string recorded = write.Recorded is { } id ? " It last recorded operation " + id + "." : string.Empty;
        string why = write.Interrupted ? "A second interrupt stopped it at once"
            : write.Ceiling ? $"The {name} command reached its {Limit(ClientOperation.WriteCeiling)} ceiling after the operation had begun writing, and its client stopped waiting"
            : $"The {name} command passed its {Limit(write.Deadline)} deadline, and its client stopped waiting after a {Limit(write.Stall)} stretch without progress";
        return $"{why}{stage}{recorded} {NextStep(write)}";
    }

    /// <summary>From 0.9.6 (FIX-204): what a write stopped before it wrote anything says first, in place of the shared diagnostic.</summary>
    internal const string StoppedBeforeWriting = "The command stopped before the operation wrote anything, so nothing was written.";

    /// <summary>From 0.9.6 (FIX-204): the JSON status and problem code of a write stopped before it wrote anything.</summary>
    internal const string StoppedBeforeWritingCode = "stopped-before-writing";

    /// <summary>
    /// From 0.9.6 (FIX-204): what the person does next: the step the runtime named, such as how an operator record resumes or what a change's
    /// latest record needs; otherwise, for a runtime in this process, which ended with it, that the client stopped waiting only before the
    /// operation wrote any record, so the same command runs it again, or after a second interrupt that what it wrote stands; and for a
    /// runtime in another process, that it keeps running there and records its outcome.
    /// </summary>
    internal static string NextStep(StoppedWrite write) => write.Ceiling
        ? "Its records may be part-written. " + (write.Next is { } reconcile ? Sentence(reconcile) : "Read what it recorded, with vericairn status, before running it again.")
        : write.Next is { } step ? Sentence(step)
        : !write.InProcess ? "The runtime serving it runs in another process, which keeps running and records the outcome; read it before any retry."
        : write.Interrupted ? "This command ran it in its own process, which ends here: the records it had written stand, and it wrote nothing more. Read what was recorded before running it again."
        : "This command ran it in its own process, which ends here, so the action resumes with the same command: run it again.";

    // A step the runtime named, as a sentence of its own.
    private static string Sentence(string step)
    {
        string text = char.ToUpperInvariant(step[0]) + step[1..];
        return text.EndsWith('.') ? text : text + ".";
    }

    /// <summary>The JSON result for an unknown outcome or a failure with structured runtime findings.</summary>
    internal static string Result(ClientFailure failure, string message, StoppedWrite? write, Problem? refusal = null, Problem? settlement = null,
        JsonObject? partial = null)
    {
        bool before = write is { NothingWritten: true };
        var result = new JsonObject
        {
            ["ok"] = false,
            ["status"] = before ? StoppedBeforeWritingCode : failure.OutcomeUnknown || write is not null ? "uncertain" : "failed",
            ["message"] = message,
            ["problem"] = JsonSerializer.SerializeToNode(refusal ?? new Problem(before ? StoppedBeforeWritingCode : failure.Code, message, []), ProtocolJson.Options),
            ["outcomeUnknown"] = failure.OutcomeUnknown && !before,
        };
        if (write?.Recorded is { } recorded) result["operation"] = new JsonObject { ["id"] = recorded };
        if (write?.Stage is { } stage) result["stage"] = stage;
        if (write is not null) result["nextStep"] = NextStep(write);
        if (settlement is not null) result["settlementProblem"] = JsonSerializer.SerializeToNode(settlement, ProtocolJson.Options);
        // What the command gathered before it failed is added beside the failure's own members, never in place of one.
        foreach (KeyValuePair<string, JsonNode?> member in partial ?? [])
            if (!result.ContainsKey(member.Key)) result[member.Key] = member.Value?.DeepClone();
        return result.ToJsonString(new JsonSerializerOptions { WriteIndented = false });
    }

    // The reads that stay light on a large estate, which a person can use while a heavier read stops at its limit (decision
    // 01M7XFRC7KTTKD96NNBRWERHDZ), each with the operation it asks the runtime for.
    private static readonly (string Operation, string Command)[] LighterReads =
        [("OperatorActions", "vericairn operator list"), ("Goals", "vericairn goal"), ("Check", "vericairn estate check")];

    private static StoppedRead? Stopped(Exception exception)
    {
        for (Exception? cause = exception; cause is not null; cause = cause.InnerException)
            if (cause is ClientTimeoutException { Read: { } read }) return read;
        return null;
    }

    /// <summary>
    /// From 0.9.4 (FIX-152): what follows "The request timed out." for a read that stopped at its request limit, such as status, human or
    /// --json: the read, its limit, what the runtime last reported it was judging, and the lighter reads to use meanwhile. From 0.9.7
    /// (FIX-225) some reads also name the judgment the client requested when the runtime sent no stage. A read timeout writes nothing
    /// to standard output.
    /// </summary>
    internal static string Describe(StoppedRead read)
    {
        string? requested = read.Operation switch
        {
            nameof(IEstateApi.GoalProposeCheck) => "check the proposal's inputs and reachable steps",
            nameof(IEstateApi.GoalNext) => "judge the goal's next steps and routes",
            nameof(IEstateApi.Goals) => "read the estate's goals",
            nameof(IEstateApi.Templates) => "read the available templates",
            nameof(IEstateApi.FirstAuthority) => "judge the estate's first authority and candidate self-admissions",
            nameof(IEstateApi.Status) => "derive estate status",
            nameof(IEstateApi.Check) => "check the estate's records and working tree",
            _ => null,
        };
        string judged = read.Judging is { } judging ? " while the runtime was " + judging + "."
            : requested is not null ? " while waiting for the runtime to " + requested + "."
            : "; the runtime did not report what it was judging.";
        string[] lighter = LighterReads.Where(r => r.Operation != read.Operation).Select(r => r.Command).ToArray();
        string reads = lighter.Length == 1 ? lighter[0] : string.Join(", ", lighter[..^1]) + " and " + lighter[^1];
        return $"The {Words(read.Operation)} read stopped at its {Limit(read.Limit)} request limit{judged} Lighter reads to use meanwhile: {reads}.";
    }

    // An operation's name as words: OperatorActions is "operator actions".
    private static string Words(string operation)
    {
        var words = new StringBuilder(operation.Length + 4);
        foreach (char c in operation)
        {
            if (char.IsUpper(c) && words.Length > 0) words.Append(' ');
            words.Append(char.ToLowerInvariant(c));
        }

        return words.ToString();
    }

    private static string Limit(TimeSpan limit) =>
        limit >= TimeSpan.FromHours(1) && limit.Ticks % TimeSpan.TicksPerHour == 0 ? string.Create(CultureInfo.InvariantCulture, $"{(long)limit.TotalHours}-hour")
        : limit >= TimeSpan.FromMinutes(1) && limit.Ticks % TimeSpan.TicksPerMinute == 0 ? string.Create(CultureInfo.InvariantCulture, $"{(long)limit.TotalMinutes}-minute")
        : limit.Ticks % TimeSpan.TicksPerSecond == 0 ? string.Create(CultureInfo.InvariantCulture, $"{(long)limit.TotalSeconds}-second")
        : string.Create(CultureInfo.InvariantCulture, $"{limit.TotalSeconds:0.###}-second");

    // Foreground worker following and runtime serving already define Ctrl+C as an explicit stop request.
    // Keep that behavior while the requests implementing it still have their own deadlines.
    public IDisposable HandleInterrupt(Action action)
    {
        Action? previous = interrupt;
        interrupt = action;
        return new Registration(() => interrupt = previous);
    }

    /// <summary>
    /// The console's interrupt: Ctrl+C or Ctrl+Break on Windows, SIGINT or SIGQUIT elsewhere, as <see cref="Console.CancelKeyPress"/> raises
    /// them on every platform. It keeps the process running, so that the invocation answers (<see cref="Interrupt"/>): a second one reaches
    /// this handler again, the same way on each platform, and forces the stop.
    /// </summary>
    internal void OnInterrupt(object? sender, ConsoleCancelEventArgs args)
    {
        args.Cancel = true;
        Interrupt();
    }

    /// <summary>
    /// A person's interrupt: a handler's, or the invocation's cancellation. From 0.9.6 (FIX-204) a second one stops at once a write that
    /// had begun writing when the first came, which its client otherwise waits for.
    /// </summary>
    internal void Interrupt()
    {
        if (interrupt is Action handler) handler();
        else if (source.IsCancellationRequested) force.Cancel();
        else source.Cancel();
    }

    public void Dispose()
    {
        source.Dispose();
        force.Dispose();
    }

    private sealed class Registration(Action release) : IDisposable
    {
        public void Dispose() => release();
    }
}
