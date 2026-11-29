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
}

/// <summary>
/// From 0.9.4 (FIX-152): a read that stopped at its request limit: the operation's name, the limit, and what the runtime serving it last
/// reported it was judging, or null when it reported nothing (a daemon in another process reports nothing to its client).
/// </summary>
internal sealed record StoppedRead(string Operation, TimeSpan Limit, string? Judging);

/// <summary>
/// From 0.9.4 (FIX-152): what one client operation's runtime reports it is judging, as far as it knows, so that a read stopped at its
/// request limit can say so. Each operation opens its own for the work it starts, and a runtime in this process reports each stage of
/// its derivation through <see cref="Stage"/>, which finds the operation of the calling flow, so concurrent requests never read each
/// other's stage. It changes no answer and is read only when the operation stops at its limit.
/// </summary>
internal sealed class ClientOperationActivity
{
    private static readonly AsyncLocal<ClientOperationActivity?> Current = new();
    private string? judging;

    /// <summary>What the operation's runtime last reported it was judging, or null.</summary>
    internal string? Judging => Volatile.Read(ref judging);

    /// <summary>Opens the activity of an operation for the flow that starts its work.</summary>
    internal static ClientOperationActivity Begin()
    {
        var activity = new ClientOperationActivity();
        Current.Value = activity;
        return activity;
    }

    /// <summary>
    /// Reports what the calling flow's operation is judging until the result is disposed, when the stage it replaced is reported again.
    /// Outside an operation, such as a request a daemon serves, or without a stage, it reports nothing.
    /// </summary>
    internal static IDisposable Stage(string? judging)
    {
        if (judging is null || Current.Value is not { } activity) return Unreported.Instance;
        return new Scope(activity, Interlocked.Exchange(ref activity.judging, judging));
    }

    /// <summary>Replaces what the current stage reports as it learns more, such as how many records it judges; nothing outside an operation.</summary>
    internal static void Report(string judging)
    {
        if (Current.Value is { } activity) Volatile.Write(ref activity.judging, judging);
    }

    private sealed class Scope(ClientOperationActivity activity, string? previous) : IDisposable
    {
        private ClientOperationActivity? owner = activity;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref owner, null) is { } ended) Volatile.Write(ref ended.judging, previous);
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
    public static TimeSpan EffectDeadline { get; } = PresenceWait + TimeSpan.FromMinutes(1);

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
        "QualifyHarness" or "RunPrepare" or "RunStart" or "GoalStep" or "ReleaseSubmit" or "ReleaseObserve" or "OperatorRecord" or "OperatorFinish" or "OperatorClose" or "OperatorAnswer" or "OperatorAct" => TimeSpan.FromMinutes(15),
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
        long started = clock.GetTimestamp();
        using var deadline = new CancellationTokenSource(budget, clock);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, deadline.Token);
        bool DeadlineElapsed() => budget != Timeout.InfiniteTimeSpan && clock.GetElapsedTime(started) >= budget;
        // From 0.9.4 (FIX-152) the work this operation starts reports its stages to this operation alone, and a read stopped at its own
        // deadline names it, the deadline and the stage its runtime last reported; a timeout that was not this deadline names none.
        ClientOperationActivity activity = ClientOperationActivity.Begin();
        ClientTimeoutException TimedOut(bool outcomeUnknown, Exception? inner = null) => new(outcomeUnknown, inner)
        {
            Read = !mayHaveEffect() && (deadline.IsCancellationRequested || DeadlineElapsed()) ? new StoppedRead(operation, budget, activity.Judging) : null,
        };
        Task<T>? pending = null;
        try
        {
            pending = action(linked.Token);
            T result = await pending.WaitAsync(linked.Token).ConfigureAwait(false);
            // A completed task can beat an overdue timer callback (or bypass WaitAsync's cancelled token).
            // Decide at observation using monotonic elapsed time, preserving caller cancellation's precedence.
            cancellationToken.ThrowIfCancellationRequested();
            if (deadline.IsCancellationRequested || DeadlineElapsed()) throw TimedOut(mayHaveEffect());
            return result;
        }
        catch (OperationCanceledException exception)
        {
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
            if (pending is not null && !pending.IsCompletedSuccessfully)
            {
                // A non-cooperative embedded operation may finish after the caller stops waiting. Observe its exception;
                // do not turn its eventual completion into a retry or a new claim about the effect.
                _ = pending.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
        }
    }
}
