// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Security.Authentication;
using System.Text.Json;

namespace Vericairn.Protocol;

/// <summary>A runtime whose resources must stay alive until non-cooperative embedded operations actually finish.</summary>
public interface IClientOperationLifetime
{
    /// <summary>Retains the runtime for one operation, including work that outlives client cancellation.</summary>
    IDisposable RetainClientOperation();
}

/// <summary>
/// From 0.9.4 (FIX-152): a runtime whose embedded client operations observe their deadlines on a clock it names, so that a test can stop
/// one at its limit without waiting; every runtime outside a test names the system's clock.
/// </summary>
internal interface IClientOperationClock
{
    /// <summary>The clock this runtime's embedded operations measure their deadlines on.</summary>
    TimeProvider OperationClock { get; }
}

/// <summary>A client operation failed; its cause alone does not establish whether an effect happened.</summary>
public interface IClientOperationFailure
{
    /// <summary>True when the operation may have taken effect. Reconcile before any retry.</summary>
    bool OutcomeUnknown { get; }
}

/// <summary>The caller cancelled its observation of a request.</summary>
public sealed class ClientCancelledException(bool outcomeUnknown, CancellationToken cancellationToken, Exception? innerException = null)
    : OperationCanceledException(ClientFailure.CancelledMessage(outcomeUnknown), innerException, cancellationToken), IClientOperationFailure
{
    /// <inheritdoc />
    public bool OutcomeUnknown { get; } = outcomeUnknown;

    /// <summary>
    /// From 0.9.6 (FIX-204): the operation that may write that a person's second interrupt stopped at once, after it had begun writing,
    /// with what its runtime last reported; null otherwise.
    /// </summary>
    internal StoppedWrite? Write { get; init; }
}

/// <summary>
/// From 0.9.6 (FIX-204): how the command line's invocation is interrupted, for the operations it runs: a first interrupt cancels the
/// caller's token; while an operation that may write has begun writing or has an effect in flight, its client then asks it to stop at its
/// next safe point and waits for its answer, telling the person so, and a second interrupt (<see cref="Force"/>) stops it at once.
/// Without one, as for the SDK, MCP and Workbench, a cancellation stops waiting at once, as before.
/// </summary>
internal sealed class ClientInterrupt
{
    private static readonly AsyncLocal<ClientInterrupt?> Current = new();
    private readonly Action<string> notice;

    private ClientInterrupt(Action<string> notice, CancellationToken force)
    {
        Force = force;
        this.notice = notice;
    }

    /// <summary>The second interrupt, which stops waiting at once.</summary>
    internal CancellationToken Force { get; }

    /// <summary>The interrupt of the calling flow's invocation, or null.</summary>
    internal static ClientInterrupt? Active => Current.Value;

    /// <summary>Tells the person what the first interrupt does.</summary>
    internal void Notice(string text) => notice(text);

    /// <summary>Opens the interrupt of an invocation for its flow; disposing it restores the flow's earlier one.</summary>
    internal static IDisposable Open(Action<string> notice, CancellationToken force)
    {
        ClientInterrupt? previous = Current.Value;
        Current.Value = new ClientInterrupt(notice, force);
        return new Restore(previous);
    }

    private sealed class Restore(ClientInterrupt? previous) : IDisposable
    {
        public void Dispose() => Current.Value = previous;
    }
}

/// <summary>The operation's deadline expired, independently of a person's cancellation.</summary>
public sealed class ClientTimeoutException(bool outcomeUnknown, Exception? innerException = null)
    : TimeoutException(ClientFailure.TimeoutMessage(outcomeUnknown), innerException), IClientOperationFailure
{
    /// <inheritdoc />
    public bool OutcomeUnknown { get; } = outcomeUnknown;

    /// <summary>
    /// From 0.9.4 (FIX-152): the read that stopped at its own deadline, with that deadline and what its runtime last reported it was
    /// judging; null for an operation that may write and for a timeout that was not the operation's deadline, such as a transport's.
    /// </summary>
    internal StoppedRead? Read { get; init; }

    /// <summary>
    /// From 0.9.6 (FIX-204): the operation that may write whose client stopped waiting, after its deadline and a stretch without progress,
    /// with the stage its runtime last reported, the operation it recorded and the step it named next; null for a read and for a timeout
    /// that was not the client's own stop, such as a transport's.
    /// </summary>
    internal StoppedWrite? Write { get; init; }
}

/// <summary>
/// From 0.9.4 (FIX-152): a read that stopped at its request limit: the operation's name, the limit, and what the runtime serving it last
/// reported it was judging, or null when it reported nothing (a daemon in another process reports nothing to its client).
/// </summary>
internal sealed record StoppedRead(string Operation, TimeSpan Limit, string? Judging);

/// <summary>
/// From 0.9.6 (FIX-204): an operation that may write whose client stopped waiting: its name, its deadline, the stretch without progress
/// after which the client stopped, what its runtime last reported it was doing, the operation record it last reported and the step it
/// named next, each of these three null when the runtime reported none (a daemon in another process reports nothing to its client);
/// whether a runtime in this process ran it, so that it ended with this process; and whether a person's second interrupt stopped it,
/// rather than a stretch without progress before it had written any record.
/// </summary>
internal sealed record StoppedWrite(string Operation, TimeSpan Deadline, TimeSpan Stall, string? Stage, string? Recorded, string? Next,
    bool InProcess = false, bool Interrupted = false)
{
    /// <summary>
    /// From 0.9.6 (FIX-204): whether the operation had begun writing when its client stopped. False only where the client stopped it
    /// before its first write and no write can follow (<see cref="ClientOperationActivity.TryAbandon"/>), so nothing was written.
    /// </summary>
    internal bool Committed { get; init; } = true;

    /// <summary>From 0.9.6 (FIX-204): whether the client stopped at <see cref="ClientOperation.WriteCeiling"/>, after the operation had begun writing.</summary>
    internal bool Ceiling { get; init; }

    /// <summary>From 0.9.6 (FIX-204): whether nothing was written: a runtime in this process that its client stopped before its first write.</summary>
    internal bool NothingWritten => InProcess && !Committed && !Interrupted && !Ceiling;
}

/// <summary>
/// From 0.9.4 (FIX-152): what one client operation's runtime reports it is judging, as far as it knows, so that a read stopped at its
/// request limit can say so. Each operation opens its own for the work it starts, and a runtime in this process reports each stage of
/// its derivation through <see cref="Stage"/>, which finds the operation of the calling flow, so concurrent requests never read each
/// other's stage. It changes no answer and is read only when the operation stops at its limit.
/// </summary>
/// <remarks>
/// From 0.9.6 (FIX-204) it also carries what an operation that may write needs so that its deadline never abandons it mid-step: every
/// stage it reports is progress, which keeps its client waiting; once its deadline has passed and it then makes no progress for a
/// stretch, the client asks it to stop at its next safe point, before any repository effect is dispatched (<see cref="StopRequested"/>);
/// once it has begun to write a record (<see cref="Commit"/>) or dispatched an effect (<see cref="Dispatched"/>), the client waits
/// for its answer, whatever the time; and it names the operation record it wrote and the step that follows, and whether a runtime in
/// this process runs it (<see cref="Hosted"/>), which the client prints if it stops waiting all the same.
/// </remarks>
internal sealed class ClientOperationActivity : IDisposable
{
    private static readonly AsyncLocal<ClientOperationActivity?> Current = new();
    private readonly TimeProvider clock;
    private readonly CancellationTokenSource stop = new();
    private string? judging;
    private long progressed;
    private int inFlight;
    // 0 while the operation has written nothing; 1 once it begins to write; 2 once its client stopped waiting before that, after which it
    // writes nothing (Commit refuses).
    private int writing;
    private int hosted;
    private string? recorded;
    private string? next;
    private string? resume;

    private ClientOperationActivity(TimeProvider clock)
    {
        this.clock = clock;
        progressed = clock.GetTimestamp();
    }

    /// <summary>What the operation's runtime last reported it was judging, or null.</summary>
    internal string? Judging => Volatile.Read(ref judging);

    /// <summary>From 0.9.6 (FIX-204): when, on the operation's clock, its runtime last reported a stage; when it began, until it reports one.</summary>
    internal long Progressed => Interlocked.Read(ref progressed);

    /// <summary>From 0.9.6 (FIX-204): whether a repository effect the operation dispatched is still in flight.</summary>
    internal bool InFlight => Volatile.Read(ref inFlight) > 0;

    /// <summary>From 0.9.6 (FIX-204): the operation record the runtime last reported writing for this operation, or null.</summary>
    internal string? Recorded => Volatile.Read(ref recorded);

    /// <summary>
    /// From 0.9.6 (FIX-204): the step the runtime named to follow if its client stops waiting, or null: an enclosing action's resumption
    /// first, such as an operator record's, then the step its latest recorded operation needs.
    /// </summary>
    internal string? Next => Volatile.Read(ref resume) ?? Volatile.Read(ref next);

    /// <summary>From 0.9.6 (FIX-204): whether the operation has begun to write a record, after which its client waits for its answer.</summary>
    internal bool HasCommitted => Volatile.Read(ref writing) == 1;

    /// <summary>
    /// From 0.9.6 (FIX-204): the client stops waiting before the operation writes anything, and the operation may then write nothing: true
    /// unless it had begun to write, which its client then waits for.
    /// </summary>
    internal bool TryAbandon() => Interlocked.CompareExchange(ref writing, 2, 0) != 1;

    /// <summary>From 0.9.6 (FIX-204): whether a runtime in this process runs the operation, so that it would end with this process.</summary>
    internal bool InProcess => Volatile.Read(ref hosted) != 0;

    /// <summary>Opens the activity of an operation for the flow that starts its work.</summary>
    internal static ClientOperationActivity Begin() => Begin(TimeProvider.System);

    /// <summary>From 0.9.6 (FIX-204): opens the activity of an operation whose progress is timed on the given clock.</summary>
    internal static ClientOperationActivity Begin(TimeProvider clock)
    {
        var activity = new ClientOperationActivity(clock);
        Current.Value = activity;
        return activity;
    }

    /// <summary>
    /// From 0.9.6 (FIX-204): opens an activity for work this process serves for a client elsewhere, such as a daemon's request, that is asked
    /// to stop at its next safe point once <paramref name="deadline"/> has passed and it has then made no progress for
    /// <see cref="ClientOperation.StallLimit"/>, as an embedded client asks; disposing it ends the activity and restores the flow's earlier one.
    /// </summary>
    internal static IDisposable Serving(TimeSpan deadline, TimeProvider? clock = null)
    {
        TimeProvider time = clock ?? TimeProvider.System;
        ClientOperationActivity? previous = Current.Value;
        ClientOperationActivity activity = Begin(time);
        long started = time.GetTimestamp();
        ITimer? timer = null;
        // Checked at the deadline, then again when the stretch without progress could end; each check re-arms the one timer.
        timer = time.CreateTimer(_ =>
        {
            TimeSpan? left = activity.QuietLeft(started, deadline);
            if (left is null) activity.RequestStop();
            else
            {
                try { timer?.Change(left.Value, Timeout.InfiniteTimeSpan); }
                catch (ObjectDisposedException) { }
            }
        }, null, deadline, Timeout.InfiniteTimeSpan);
        return new Served(activity, previous, timer!);
    }

    /// <summary>
    /// From 0.9.6 (FIX-204): null once the deadline has passed and the operation has then made no progress for <see cref="ClientOperation.StallLimit"/>,
    /// counted from the later of the deadline and its last progress; otherwise how long until that could be so.
    /// </summary>
    internal TimeSpan? QuietLeft(long started, TimeSpan deadline)
    {
        TimeSpan elapsed = clock.GetElapsedTime(started);
        if (elapsed < deadline) return deadline - elapsed + ClientOperation.StallLimit;
        TimeSpan sinceProgress = clock.GetElapsedTime(Progressed);
        TimeSpan quiet = elapsed - deadline < sinceProgress ? elapsed - deadline : sinceProgress;
        return quiet >= ClientOperation.StallLimit ? null : ClientOperation.StallLimit - quiet;
    }

    /// <summary>From 0.9.6 (FIX-204): asks the operation to stop at its next safe point; it never stops a dispatched effect.</summary>
    internal void RequestStop()
    {
        try { stop.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    /// <summary>From 0.9.6 (FIX-204): whether the calling flow's operation was asked to stop at its next safe point; false outside an operation.</summary>
    internal static bool StopRequested => Current.Value is { } activity && activity.stop.IsCancellationRequested;

    /// <summary>
    /// From 0.9.6 (FIX-204): a token canceled when the caller cancels or the calling flow's operation is asked to stop, for work that stops
    /// at its own recorded steps, such as an operator record; dispose the result when the work ends.
    /// </summary>
    internal static CancellationTokenSource Cooperating(CancellationToken caller)
    {
        if (Current.Value is { } activity)
        {
            try { return CancellationTokenSource.CreateLinkedTokenSource(caller, activity.stop.Token); }
            catch (ObjectDisposedException) { }
        }

        return CancellationTokenSource.CreateLinkedTokenSource(caller);
    }

    /// <summary>From 0.9.6 (FIX-204): ends the activity once its operation has finished; a stop asked after that changes nothing.</summary>
    public void Dispose() => stop.Dispose();

    /// <summary>
    /// Reports what the calling flow's operation is judging until the result is disposed, when the stage it replaced is reported again.
    /// Outside an operation, such as a request a daemon serves, or without a stage, it reports nothing.
    /// </summary>
    internal static IDisposable Stage(string? judging)
    {
        if (judging is null || Current.Value is not { } activity) return Unreported.Instance;
        activity.Progress();
        return new Scope(activity, Interlocked.Exchange(ref activity.judging, judging));
    }

    /// <summary>Replaces what the current stage reports as it learns more, such as how many records it judges; nothing outside an operation.</summary>
    internal static void Report(string judging)
    {
        if (Current.Value is not { } activity) return;
        activity.Progress();
        Volatile.Write(ref activity.judging, judging);
    }

    /// <summary>
    /// From 0.9.6 (FIX-204): reports the operation record the calling flow's operation last wrote and the step that record needs if its
    /// client stops waiting, replacing the step reported for an earlier record; nothing outside an operation.
    /// </summary>
    internal static void Wrote(string operation, string? then)
    {
        if (Current.Value is not { } activity) return;
        activity.Progress();
        Volatile.Write(ref activity.recorded, operation);
        Volatile.Write(ref activity.next, then);
    }

    /// <summary>
    /// From 0.9.6 (FIX-204): reports how the enclosing action resumes if the client stops waiting, such as an operator record's command;
    /// the first one reported stands, and it is named before the step of any change the action carries. Nothing outside an operation.
    /// </summary>
    internal static void Then(string then)
    {
        if (Current.Value is { } activity) Interlocked.CompareExchange(ref activity.resume, then, null);
    }

    /// <summary>
    /// From 0.9.6 (FIX-204): marks that the calling flow's operation begins to write a record, before its store takes the working tree's write
    /// lock: from then its client waits for its answer, up to <see cref="ClientOperation.WriteCeiling"/>, so that it is never left part
    /// written by a client that stopped waiting. False when its client already stopped waiting before any write: the write must not happen,
    /// so that what the client said, that nothing was written, stays true. True outside an operation.
    /// </summary>
    internal static bool Commit()
    {
        if (Current.Value is not { } activity) return true;
        activity.Progress();
        return Interlocked.CompareExchange(ref activity.writing, 1, 0) != 2;
    }

    /// <summary>From 0.9.6 (FIX-204): marks that a runtime in this process runs the calling flow's operation, which ends with this process.</summary>
    internal static void Hosted()
    {
        if (Current.Value is { } activity) Volatile.Write(ref activity.hosted, 1);
    }

    /// <summary>
    /// From 0.9.6 (FIX-204): marks a repository effect the calling flow's operation dispatched as in flight until the result is disposed:
    /// its client keeps waiting for it to finish within its own bound, and records its outcome, however long the command has run.
    /// </summary>
    internal static IDisposable Dispatched()
    {
        if (Current.Value is not { } activity) return Unreported.Instance;
        activity.Progress();
        Interlocked.Increment(ref activity.inFlight);
        return new Flight(activity);
    }

    private void Progress() => Interlocked.Exchange(ref progressed, clock.GetTimestamp());

    private sealed class Scope(ClientOperationActivity activity, string? previous) : IDisposable
    {
        private ClientOperationActivity? owner = activity;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref owner, null) is not { } ended) return;
            ended.Progress();
            Volatile.Write(ref ended.judging, previous);
        }
    }

    private sealed class Flight(ClientOperationActivity activity) : IDisposable
    {
        private ClientOperationActivity? owner = activity;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref owner, null) is not { } ended) return;
            ended.Progress();
            Interlocked.Decrement(ref ended.inFlight);
        }
    }

    private sealed class Served(ClientOperationActivity activity, ClientOperationActivity? previous, ITimer timer) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 1) return;
            timer.Dispose();
            if (ReferenceEquals(Current.Value, activity)) Current.Value = previous;
            activity.Dispose();
        }
    }

    private sealed class Unreported : IDisposable
    {
        internal static readonly Unreported Instance = new();

        public void Dispose() { }
    }
}

/// <summary>The transport lost the response; a possible effect remains uncertain.</summary>
public sealed class ClientUnavailableException : HttpRequestException, IClientOperationFailure
{
    /// <summary>Creates an unavailable failure with the standard message.</summary>
    public ClientUnavailableException(bool outcomeUnknown, Exception innerException)
        : this(outcomeUnknown, ClientFailure.UnavailableMessage(outcomeUnknown), innerException)
    {
    }

    internal ClientUnavailableException(bool outcomeUnknown, string message, Exception innerException)
        : base(message, innerException) => OutcomeUnknown = outcomeUnknown;

    /// <inheritdoc />
    public bool OutcomeUnknown { get; }
}

/// <summary>A refusal that can carry the runtime's structured problem.</summary>
public interface IProblemRefusal
{
    /// <summary>The runtime's problem when the refusal has one.</summary>
    Problem? Problem { get; }
}

/// <summary>A definite refusal, before dispatch or in the runtime's answer; no effect is uncertain.</summary>
public sealed class ClientRefusedException(string message, Exception? innerException = null, HttpStatusCode? statusCode = null)
    : HttpRequestException(message, innerException, statusCode), IClientOperationFailure, IProblemRefusal
{
    /// <inheritdoc />
    public bool OutcomeUnknown => false;

    /// <inheritdoc />
    public Problem? Problem { get; init; }
}

/// <summary>The shared CLI, MCP and Workbench interpretation of an interrupted request.</summary>
public sealed record ClientFailure(string Code, string Message, bool OutcomeUnknown, int ExitCode)
{
    private const string Uncertain = " The outcome is unknown; reconcile the original operation before retrying.";

    /// <summary>Maps transport failures without changing the wire shape of successful responses.</summary>
    public static ClientFailure? FromException(Exception exception)
    {
        if (Refusal(exception) is Exception refusal) return new("refused", refusal.Message, false, 2);
        bool unknown = exception is IClientOperationFailure { OutcomeUnknown: true };
        if (exception is not IClientOperationFailure && TimedOut(exception)) return new("timed-out", TimeoutMessage(unknown), unknown, 124);
        return exception switch
        {
            TimeoutException => new("timed-out", TimeoutMessage(unknown), unknown, 124),
            OperationCanceledException => new("cancelled", CancelledMessage(unknown), unknown, 130),
            ClientUnavailableException unavailable => new("unavailable", unavailable.Message, unknown, 2),
            HttpRequestException => new("unavailable", UnavailableMessage(unknown), unknown, 2),
            _ => null,
        };
    }

    internal static Exception? Refusal(Exception exception)
    {
        // An explicit interruption already carries its outcome. Its cause is retained only for diagnosis.
        if (exception is IClientOperationFailure && exception is not ClientRefusedException) return null;
        for (Exception? cause = exception; cause is not null; cause = cause.InnerException)
        {
            if (cause is ClientRefusedException or AuthenticationException) return cause;
            if (cause is HttpRequestException { HttpRequestError: HttpRequestError.SecureConnectionError }) return cause;
        }

        return exception is HttpRequestException { StatusCode: not null } ? exception : null;
    }

    internal static bool TimedOut(Exception exception)
    {
        for (Exception? cause = exception; cause is not null; cause = cause.InnerException)
            if (cause is TimeoutException) return true;
        return false;
    }

    internal static string CancelledMessage(bool unknown) => "The request was cancelled." + (unknown ? Uncertain : string.Empty);
    internal static string TimeoutMessage(bool unknown) => "The request timed out." + (unknown ? Uncertain : string.Empty);
    internal static string UnavailableMessage(bool unknown) => "The runtime is unavailable." + (unknown ? Uncertain : string.Empty);
}

/// <summary>
/// Deadlines cover the entire operation, including its response body. Cancelling an observation never means rollback and never
/// triggers a retry. Embedded synchronous implementations run off the caller's thread until they can implement cooperative I/O.
/// </summary>
public static class ClientOperation
{
    /// <summary>The longest a device key waits for its owner's presence at one signature, as the Secure Enclave and secret-service stores do.</summary>
    public static TimeSpan PresenceWait { get; } = TimeSpan.FromMinutes(5);

    /// <summary>
    /// An operation that may write can sign with a device that asks for its owner's presence, so it is observed for a minute longer than
    /// <see cref="PresenceWait"/>. A timeout after that still reports an unknown outcome and never retries.
    /// </summary>
    /// <remarks>
    /// From 0.9.6 (FIX-204) this is the deadline of an operation that may write, not the end of its client's wait: after it, the client keeps
    /// waiting while the operation reports progress. Only after <see cref="StallLimit"/> without any does it ask the operation to stop at its
    /// next safe point, and it stops waiting itself only if the operation has written no record and has no effect in flight.
    /// </remarks>
    public static TimeSpan EffectDeadline { get; } = PresenceWait + TimeSpan.FromMinutes(1);

    /// <summary>
    /// From 0.9.6 (FIX-204): how long an operation that may write may go without reporting progress, once its deadline has passed, before its
    /// client asks it to stop at its next safe point: three times <see cref="PresenceWait"/>, as long as a whole-estate check may take, and
    /// longer than any single step's own bound (a git or gh process, a scan, a presence prompt or a judgment of a large estate on a slow disk).
    /// </summary>
    public static TimeSpan StallLimit { get; } = PresenceWait * 3;

    /// <summary>
    /// From 0.9.6 (FIX-204): the longest the client of an operation that may write waits once it has begun writing or dispatched an effect,
    /// counted from its start: past it, the client stops waiting and says that its records may be part-written and how to reconcile them.
    /// Every step has a bound of its own far below it; it ends a wait on a step that hangs. Set here alone.
    /// </summary>
    public static TimeSpan WriteCeiling { get; } = TimeSpan.FromHours(2);

    /// <summary>
    /// The deadline by operation name, for an observation that cannot write: interactive reads have a short deadline; checks, transfers
    /// and effect preparation have time to finish. An operation that may write uses <see cref="Deadline(string, bool)"/>.
    /// </summary>
    public static TimeSpan Deadline(string operation) => operation switch
    {
        "Check" or "Validate" or "Context" or "BriefContext" or "Handoff" or "ResumeHandoff" or
        "ObjectsVerify" or "ObjectGet" or "ObjectPut" or "Export" or "Upgrade" or "DocumentReview" or "DocumentPin" or "DecisionFromAsk" or "DocumentPass" or "DocumentPassAssign" or
        "Policies" or "Policy" or "PolicyEvaluate" or "WritingExceptions" or "WritingException" or
        "PolicyDeclare" or "PolicyRevise" or "PolicyRetire" or "PolicyExcept" or "PolicyRevokeException" or "WritingExceptionAdd" or "WritingExceptionRemove" or "WorkPlace" or "WorkMovePlan" or "ReleaseWithdraw" or "ReleaseReviewAssign" or "Result" or "ReviewResult" or "ReleaseBasis" or
        "QualifyHarness" or "RunPrepare" or "RunStart" or "GoalStep" or "ReleaseSubmit" or "ReleaseObserve" or "OperatorRecord" or "OperatorFinish" or "OperatorClose" or "OperatorAnswer" or "OperatorAct" or
        // From 0.9.6 (FIX-204) a checked change writes about six signed records, each judging the whole estate, besides its git, scan and
        // host steps: its deadline is that of the other multi-step effects, and it stops only at a safe point once it passes.
        "ChangesPush" or "ChangesOpen" or "ChangesMerge" or "ChangesObserve" or "ChangesAudit" or "ChangesScan" => TimeSpan.FromMinutes(15),
        "PackagesObserve" or "ReleaseCheck" or "SecurityReportsPoll" => TimeSpan.FromMinutes(3),
        // A long poll waits up to 25 seconds before it answers, and may first derive what changed.
        "Events" or "EventsSelect" or "PresencePrompts" => TimeSpan.FromMinutes(1),
        _ => TimeSpan.FromSeconds(30),
    };

    /// <summary>The deadline by operation name, never shorter than <see cref="EffectDeadline"/> for an operation that may write.</summary>
    public static TimeSpan Deadline(string operation, bool mayHaveEffect)
    {
        TimeSpan named = Deadline(operation);
        return mayHaveEffect && named < EffectDeadline ? EffectDeadline : named;
    }

    /// <summary>Adapts an embedded operation without running synchronous I/O on the caller's thread.</summary>
    public static Task<T> RunSynchronousAsync<T>(string operation, Func<T> action, bool mayHaveEffect, CancellationToken cancellationToken = default) =>
        RunAsync(operation, token => Task.Run(action, token), mayHaveEffect, cancellationToken: cancellationToken);

    /// <summary>Adapts an owned runtime while retaining its resources until the synchronous operation finishes.</summary>
    public static Task<T> RunSynchronousAsync<T>(string operation, Func<T> action, bool mayHaveEffect, IClientOperationLifetime? lifetime, CancellationToken cancellationToken = default) =>
        RunAsync(operation, async token =>
        {
            using IDisposable? retained = lifetime?.RetainClientOperation();
            // Cleanup follows actual task completion, including cancellation before the queued work starts.
            return await Task.Run(action, token).ConfigureAwait(false);
        }, () => mayHaveEffect, null, (lifetime as IClientOperationClock)?.OperationClock ?? TimeProvider.System, cancellationToken);

    /// <summary>Runs one operation with an explicit deadline and preserves uncertainty if observation is interrupted.</summary>
    public static Task<T> RunAsync<T>(string operation, Func<CancellationToken, Task<T>> action, bool mayHaveEffect,
        TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
        RunAsync(operation, action, () => mayHaveEffect, timeout, cancellationToken);

    /// <summary>Runs a staged operation whose possible effect begins only after its read-only preparation; without a timeout, its deadline is judged as it starts.</summary>
    public static Task<T> RunAsync<T>(string operation, Func<CancellationToken, Task<T>> action, Func<bool> mayHaveEffect,
        TimeSpan? timeout = null, CancellationToken cancellationToken = default) =>
        RunAsync(operation, action, mayHaveEffect, timeout, TimeProvider.System, cancellationToken);

    internal static async Task<T> RunAsync<T>(string operation, Func<CancellationToken, Task<T>> action, Func<bool> mayHaveEffect,
        TimeSpan? timeout, TimeProvider clock, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(action);
        ArgumentNullException.ThrowIfNull(mayHaveEffect);
        if (cancellationToken.IsCancellationRequested)
        {
            throw new ClientCancelledException(false, cancellationToken);
        }

        // Whether the operation may write is judged as it starts. A staged operation whose effect begins only after its read-only
        // preparation, such as pairing, gives its own timeout.
        TimeSpan budget = timeout ?? Deadline(operation, mayHaveEffect());
        // From 0.9.6 (FIX-204) an operation that may write, under its standard deadline, is waited for while it progresses (Progressing):
        // its deadline asks it to stop at its next safe point, and its client stops waiting only after a stretch without progress. A
        // caller that gives its own timeout keeps a fixed wall clock.
        bool progressing = timeout is null && budget != Timeout.InfiniteTimeSpan && mayHaveEffect();
        long started = clock.GetTimestamp();
        using var deadline = progressing ? new CancellationTokenSource() : new CancellationTokenSource(budget, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        bool DeadlineElapsed() => !progressing && budget != Timeout.InfiniteTimeSpan && clock.GetElapsedTime(started) >= budget;
        // From 0.9.4 (FIX-152) the work this operation starts reports its stages to this operation alone, and a read stopped at its own
        // deadline names it, the deadline and the stage its runtime last reported; a timeout that was not this deadline names none.
        ClientOperationActivity activity = ClientOperationActivity.Begin(clock);
        // From 0.9.6 (FIX-204) a write its client stopped before it wrote anything, in this process, wrote nothing and writes nothing: its
        // outcome is known.
        bool abandoned = false, ceiling = false;
        bool NothingWritten() => abandoned && activity.InProcess;
        ClientTimeoutException TimedOut(bool outcomeUnknown, Exception? inner = null) => new(outcomeUnknown && !NothingWritten(), inner)
        {
            Read = !mayHaveEffect() && (deadline.IsCancellationRequested || DeadlineElapsed()) ? new StoppedRead(operation, budget, activity.Judging) : null,
            Write = progressing && deadline.IsCancellationRequested ? Stopped(interrupted: false) with { Committed = !abandoned, Ceiling = ceiling } : null,
        };
        StoppedWrite Stopped(bool interrupted) => new(operation, budget, StallLimit, activity.Judging, activity.Recorded, activity.Next, activity.InProcess, interrupted)
        {
            Committed = activity.HasCommitted || activity.InFlight,
        };
        Task<T>? pending = null;
        try
        {
            pending = action(linked.Token);
            T result = progressing ? await Progressing(pending, activity, budget, started, clock, deadline, () => Stopped(interrupted: true),
                    before => { if (before) abandoned = true; else ceiling = true; }, cancellationToken).ConfigureAwait(false)
                : await pending.WaitAsync(linked.Token).ConfigureAwait(false);
            // A completed task can beat an overdue timer callback (or bypass WaitAsync's cancelled token).
            // Decide at observation using monotonic elapsed time, preserving caller cancellation's precedence. From 0.9.6 (FIX-204) a write
            // a person interrupted after it began writing was waited for: its answer stands.
            if (!progressing) cancellationToken.ThrowIfCancellationRequested();
            if (deadline.IsCancellationRequested || DeadlineElapsed()) throw TimedOut(mayHaveEffect());
            return result;
        }
        catch (OperationCanceledException exception)
        {
            if (exception is ClientCancelledException { Write: not null }) throw;
            if (cancellationToken.IsCancellationRequested)
            {
                throw new ClientCancelledException(mayHaveEffect(), cancellationToken, exception);
            }

            if (deadline.IsCancellationRequested || DeadlineElapsed() || (exception is not IClientOperationFailure && ClientFailure.TimedOut(exception)))
                throw TimedOut(mayHaveEffect(), exception);
            if (exception is ClientCancelledException) throw;
            // An unrelated transport cancellation is neither proof of a deadline nor a person's cancellation.
            throw new ClientUnavailableException(mayHaveEffect(), exception);
        }
        catch (TimeoutException exception) when (exception is not ClientTimeoutException)
        {
            throw TimedOut(mayHaveEffect(), exception);
        }
        catch (HttpRequestException exception) when (exception is not IClientOperationFailure &&
            exception.StatusCode is null && ClientFailure.Refusal(exception) is Exception refusal)
        {
            throw new ClientRefusedException(refusal.Message, exception);
        }
        catch (HttpRequestException exception) when (exception.StatusCode is null && exception is not IClientOperationFailure)
        {
            bool dispatched = exception.HttpRequestError is not (HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError);
            if (ClientFailure.TimedOut(exception)) throw TimedOut(mayHaveEffect() && dispatched, exception);
            throw new ClientUnavailableException(mayHaveEffect() && dispatched, exception);
        }
        catch (HttpRequestException exception) when (exception is not IClientOperationFailure && mayHaveEffect() && exception.StatusCode >= HttpStatusCode.InternalServerError)
        {
            throw new ClientUnavailableException(true, exception);
        }
        catch (Exception exception) when (mayHaveEffect() && exception is (IOException or JsonException))
        {
            throw new ClientUnavailableException(true, exception);
        }
        finally
        {
            // From 0.9.6 (FIX-204) the activity ends when the operation's own work does, which may outlast this wait.
            if (pending is null || pending.IsCompleted) activity.Dispose();
            else _ = pending.ContinueWith(_ => activity.Dispose(), CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            if (pending is not null && !pending.IsCompletedSuccessfully)
            {
                // A non-cooperative embedded operation may finish after the caller stops waiting. Observe its exception;
                // do not turn its eventual completion into a retry or a new claim about the effect.
                _ = pending.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
    }

    /// <summary>
    /// From 0.9.6 (FIX-204): waits for an operation that may write while it progresses. Until its deadline the client waits. After it, a
    /// stretch of <see cref="StallLimit"/> without progress, counted from the later of the deadline and the last progress, asks the operation
    /// to stop at its next safe point, where an effect not yet dispatched records that it was not; the client then stops waiting itself only
    /// if the operation has written no record and has no effect in flight, so the same command runs it again. Otherwise it waits for the
    /// answer, as it does through a dispatched effect, which runs to its own bound. To stop it cancels <paramref name="deadline"/> and throws,
    /// which the caller reports as a timeout naming the stage.
    /// <para>
    /// A person's interrupt stops waiting at once before the operation writes anything. Under the command line's interrupt
    /// (<see cref="ClientInterrupt"/>), once it has begun writing or has an effect in flight, the first interrupt asks it to stop at its next
    /// safe point and keeps waiting for its answer, saying so, and a second stops at once, naming what it last recorded.
    /// </para>
    /// </summary>
    private static async Task<T> Progressing<T>(Task<T> pending, ClientOperationActivity activity, TimeSpan budget, long started, TimeProvider clock,
        CancellationTokenSource deadline, Func<StoppedWrite> interrupted, Action<bool> stopping, CancellationToken cancellationToken)
    {
        ClientInterrupt? interrupt = ClientInterrupt.Active;
        bool holding = false;
        while (!pending.IsCompleted)
        {
            if (cancellationToken.IsCancellationRequested && !holding)
            {
                if (interrupt is null || !(activity.HasCommitted || activity.InFlight)) cancellationToken.ThrowIfCancellationRequested();
                holding = true;
                activity.RequestStop();
                interrupt!.Notice(InterruptNotice);
            }

            if (holding && interrupt!.Force.IsCancellationRequested)
                throw new ClientCancelledException(true, cancellationToken) { Write = interrupted() };

            TimeSpan elapsed = clock.GetElapsedTime(started);
            TimeSpan wait;
            if (elapsed < budget) wait = budget - elapsed;
            else
            {
                TimeSpan sinceProgress = clock.GetElapsedTime(activity.Progressed);
                TimeSpan quiet = elapsed - budget < sinceProgress ? elapsed - budget : sinceProgress;
                if (quiet >= StallLimit)
                {
                    activity.RequestStop();
                    // Before any write the client stops waiting, and the operation then writes nothing.
                    if (!activity.InFlight && activity.TryAbandon())
                    {
                        stopping(true);
                        await deadline.CancelAsync().ConfigureAwait(false);
                        throw new OperationCanceledException(deadline.Token);
                    }

                    // Written records and a dispatched effect are not abandoned: the stop is answered at the next safe point.
                    wait = StallLimit;
                }
                else wait = StallLimit - quiet;
            }

            // A step that hangs after the operation began writing is waited for up to the ceiling, past which the records may be part-written.
            if ((activity.HasCommitted || activity.InFlight) && elapsed >= WriteCeiling)
            {
                stopping(false);
                await deadline.CancelAsync().ConfigureAwait(false);
                throw new OperationCanceledException(deadline.Token);
            }

            if ((activity.HasCommitted || activity.InFlight) && WriteCeiling - elapsed < wait) wait = WriteCeiling - elapsed;

            using var tick = CancellationTokenSource.CreateLinkedTokenSource(holding ? interrupt!.Force : cancellationToken);
            Task delay = Task.Delay(wait, clock, tick.Token);
            await Task.WhenAny(pending, delay).ConfigureAwait(false);
            await tick.CancelAsync().ConfigureAwait(false);
        }

        return await pending.ConfigureAwait(false);
    }

    /// <summary>From 0.9.6 (FIX-204): what the command line says at a first interrupt of an operation that has begun writing.</summary>
    internal const string InterruptNotice = "Interrupted. The command has begun writing, so it asks the operation to stop at its next safe point and waits "
        + "for its answer; a push, opening or merge already requested finishes within its own bound and its outcome is recorded. "
        + "Press Ctrl+C again to stop at once; the outcome is then unknown.";
}
