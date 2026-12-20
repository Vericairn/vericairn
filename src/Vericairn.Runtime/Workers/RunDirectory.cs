// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Workers;

/// <summary>A stop asked of a run on this machine: when, by whom, why, and how long its harness has before the stop is escalated.</summary>
/// <param name="RequestedAt">When it was asked, RFC 3339 UTC seconds.</param>
/// <param name="RequestedBy">The principal that asked, or worker for a cap the run reached.</param>
/// <param name="Reason">Why, when given.</param>
/// <param name="GraceSeconds">How long the harness has to stop after the stop is transmitted before its process tree is killed; the worker's default when null.</param>
public sealed record StopRequest(string RequestedAt, string RequestedBy, string? Reason = null, int? GraceSeconds = null)
{
    /// <summary>The reason identifying a pending stop whose grace period this containment request ends.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? SupersedesReason { get; init; }
}

/// <summary>What the worker supervising a run on this machine has observed, written as it observes it.</summary>
public sealed class RunObservedState
{
    /// <summary>The run's id.</summary>
    public string Run { get; set; } = string.Empty;

    /// <summary>The process id of the worker supervising it.</summary>
    public int Supervisor { get; set; }

    /// <summary>The supervising worker process identity's start in UTC ticks on macOS and Windows, or in older Linux state.</summary>
    public long? SupervisorStartedUtcTicks { get; set; }

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal Guid? LinuxBootId { get; set; }

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal LinuxProcessView? LinuxView { get; set; }

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal long? SupervisorStartedBootTicks { get; set; }

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal ulong? SupervisorLinuxPidInode { get; set; }

    /// <summary>How often the worker observes the harness, in seconds.</summary>
    public double HeartbeatSeconds { get; set; }

    /// <summary>The harness's process id, once it started.</summary>
    public int? ProcessId { get; set; }

    /// <summary>The harness process identity's start in UTC ticks on macOS and Windows, or in older Linux state.</summary>
    public long? ProcessStartedUtcTicks { get; set; }

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal long? ProcessStartedBootTicks { get; set; }

    [JsonInclude, JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    internal ulong? ProcessLinuxPidInode { get; set; }

    /// <summary>When the harness started.</summary>
    public string? LaunchedAt { get; set; }

    /// <summary>When the worker last observed the harness running.</summary>
    public string? Heartbeat { get; set; }

    /// <summary>How many times the worker observed it running.</summary>
    public long Heartbeats { get; set; }

    /// <summary>When the harness last wrote to its output.</summary>
    public string? Output { get; set; }

    /// <summary>The worker's event-stream observation.</summary>
    public RunLiveness? Liveness { get; set; }

    /// <summary>The worker's bounded command, loop and spending observations; never raw invocation inputs.</summary>
    public List<RunSignal> Signals { get; set; } = [];

    /// <summary>Reported execution facts and unknowns, kept without raw event values.</summary>
    public JsonElement? Execution { get; set; }

    /// <summary>The tokens the harness reported so far, when it reported any.</summary>
    public long? Tokens { get; set; }

    /// <summary>The harness's exit code, once its exit was observed.</summary>
    public int? ExitCode { get; set; }

    /// <summary>When its exit was observed.</summary>
    public string? ExitedAt { get; set; }

    /// <summary>The complete exit observation, retained before attempting settlement.</summary>
    public RunOutcome? Outcome { get; set; }

    /// <summary>The final workspace audit, when retained; absence never means a clean audit.</summary>
    public RunScope? Scope { get; set; }

    /// <summary>The prepared base and observed head, absent for older or incomplete observations.</summary>
    public WorkspaceCommits? Commits { get; set; }

    /// <summary>Whether the worker finished retaining both scope and attempt audits before settlement.</summary>
    public bool SettlementPrepared { get; set; }

    /// <summary>The accounting minute used by the observing worker, in ticks; absent in older observations.</summary>
    public long? MinuteTicks { get; set; }

    /// <summary>The stop's facts as observed so far.</summary>
    public RunStop? Stop { get; set; }

    /// <summary>The status the settlement recorded, once it was recorded.</summary>
    public string? Settled { get; set; }

    /// <summary>A failed containment escalation, retained even after a successful retry.</summary>
    public string? EscalationFailure { get; set; }

    /// <summary>Why settlement or subsequent local branch retention failed, when it did.</summary>
    public string? Problem { get; set; }

    [JsonInclude]
    internal Problem? SettlementProblem { get; set; }
}

/// <summary>
/// The per-machine state of one run, beside the estate's per-machine state under the Vericairn home and never in a record or a
/// repository: what the supervising worker observed, the stop asked of it, the stop file the harness is told of, the harness's
/// output and the MCP configuration the harness was given.
/// </summary>
public sealed class RunDirectory
{
    private static readonly TimeSpan FileRetryLimit = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan FileRetryDelay = TimeSpan.FromMilliseconds(10);

    internal Action? BeforeStopRequestSerialization { get; init; }

    internal Action? AfterReadOpen { get; init; }

    internal Action? BeforeReadOpen { get; init; }

    internal Action? BeforeMove { get; init; }

    internal TimeProvider RetryClock { get; init; } = TimeProvider.System;

    internal Action<TimeSpan> RetryWait { get; init; } = Thread.Sleep;

    /// <summary>The directory of a run of an estate on this machine.</summary>
    public RunDirectory(string estate, string run)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(estate);
        ArgumentException.ThrowIfNullOrWhiteSpace(run);
        if (!Records.Identity.Ulid.IsValid(run))
        {
            throw new ArgumentException("A run is named by a ULID.", nameof(run));
        }

        Estate = estate;
        Path = System.IO.Path.Combine(RunsDirectory(estate), run);
        ReachFile = System.IO.Path.Combine(VericairnHome.Path(), "estates", estate, "reach", run + ".json");
    }

    internal string Estate { get; }

    /// <summary>The directory.</summary>
    public string Path { get; }

    /// <summary>What the supervising worker observed.</summary>
    public string StateFile => System.IO.Path.Combine(Path, "state.json");

    /// <summary>The stop asked of the run.</summary>
    public string StopRequestFile => System.IO.Path.Combine(Path, "stop-request.json");

    private string ContainmentRequestFile => System.IO.Path.Combine(Path, "containment-request.json");

    /// <summary>The file the worker creates to transmit a stop, which the harness is told of in VERICAIRN_STOP_FILE.</summary>
    public string StopFile => System.IO.Path.Combine(Path, "stop");

    /// <summary>The harness's output, as it wrote it.</summary>
    public string OutputLog => System.IO.Path.Combine(Path, "output.log");

    /// <summary>The run's own temporary directory, given to the harness in place of the user's.</summary>
    public string Temporary => System.IO.Path.Combine(Path, "tmp");

    /// <summary>The variables that name a temporary directory on this platform.</summary>
    public static IReadOnlyList<string> TemporaryVariables => OperatingSystem.IsWindows() ? ["TMPDIR", "TEMP", "TMP"] : ["TMPDIR"];

    /// <summary>
    /// Gives the harness <paramref name="temporary"/> in place of the user's temporary directory, and names the user's for Vericairn's MCP
    /// server, which runs outside the harness's sandbox and must not keep its files where the agent can write. The server's variables are
    /// always set, from the worker's environment or else the worker's resolved temporary directory, so a harness that passes its own
    /// environment to the servers it starts can never hand the server the run's. Dispatch and qualification both use it, so their probes
    /// see the same environment names.
    /// </summary>
    public static void UseTemporary(IDictionary<string, string> harness, IDictionary<string, string> server, string temporary)
    {
        ArgumentNullException.ThrowIfNull(harness);
        ArgumentNullException.ThrowIfNull(server);
        ArgumentException.ThrowIfNullOrEmpty(temporary);
        string resolved = WorkerTemporary(harness, temporary);
        foreach (string name in TemporaryVariables)
        {
            server[name] = harness.TryGetValue(name, out string? shared) && Outside(shared, temporary) ? shared! : resolved;
            harness[name] = temporary;
        }
    }

    /// <summary>The worker's own temporary directory: its environment's, else the process's; never the run's or inside it.</summary>
    private static string WorkerTemporary(IDictionary<string, string> harness, string temporary)
    {
        string[] names = OperatingSystem.IsWindows() ? ["TMP", "TEMP", "TMPDIR"] : ["TMPDIR"];
        IEnumerable<string?> named = names.Select(name => harness.TryGetValue(name, out string? value) ? value : null);
        foreach (string? candidate in named.Append(System.IO.Path.GetTempPath()))
        {
            if (Outside(candidate, temporary)) return System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(candidate!));
        }

        throw new InvalidOperationException("No temporary directory outside the run's own is available for Vericairn's MCP server.");
    }

    private static bool Outside(string? candidate, string temporary)
    {
        if (string.IsNullOrEmpty(candidate) || !System.IO.Path.IsPathFullyQualified(candidate)) return false;
        StringComparison comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        string path = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(candidate));
        string run = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(temporary));
        return !path.Equals(run, comparison) && !path.StartsWith(run + System.IO.Path.DirectorySeparatorChar, comparison);
    }

    /// <summary>The MCP configuration the harness was given.</summary>
    public string McpConfiguration => System.IO.Path.Combine(Path, "mcp.json");

    /// <summary>The disposable configuration in which Claude Code receives its copy of the worker's sign-in.</summary>
    internal const string ClaudeConfigurationDirectoryName = "claude";

    internal static string ClaudeConfigurationDirectory(string mcpConfiguration) =>
        System.IO.Path.Combine(System.IO.Path.GetDirectoryName(mcpConfiguration)!, ClaudeConfigurationDirectoryName);

    private string ClaudeConfigurationLease => System.IO.Path.Combine(Path, "claude-configuration.lock");

    internal static string RunsDirectory(string estate) => System.IO.Path.Combine(VericairnHome.Path(), "estates", estate, "runs");

    // Hold the lease before putting any sign-in in this directory. It is also the marker for a copy that reached dispatch,
    // even when the sweep is opened against another checkout without this run's intent.
    internal FileStream AcquireClaudeConfigurationLease() => WorkerConfigurationStore.CreateOwnerFile(ClaudeConfigurationLease);

    internal static void MarkClaudeConfigurationDispatched(FileStream lease)
    {
        lease.WriteByte(1);
        lease.Flush(flushToDisk: true);
    }

    internal FileStream? TryAcquireOrphanedClaudeConfiguration()
    {
        FileStream? lease = null;
        try
        {
            if (!PlainDirectory(Path)) return null;
            if (Attributes(StateFile) is not null || !PlainDirectory(ClaudeConfigurationDirectory(McpConfiguration))) return null;
            FileAttributes? leaseAttributes = Attributes(ClaudeConfigurationLease);
            if (leaseAttributes is { } existing && (existing & (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0) return null;

            // Earlier workers did not leave a lease. Take one for those directories too, so two recoveries agree on who owns the copy.
            lease = leaseAttributes is null ? AcquireClaudeConfigurationLease()
                : new FileStream(ClaudeConfigurationLease, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
            if ((leaseAttributes is null || lease.Length == 0) && Attributes(StateFile) is null)
            {
                FileStream acquired = lease;
                lease = null;
                return acquired;
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ProviderRefusedException)
        {
            // Another worker may hold the lease, or another sweep may already have removed the copy.
        }
        finally
        {
            lease?.Dispose();
        }
        return null;
    }

    internal static bool PlainDirectory(string path) =>
        Attributes(path) is FileAttributes attributes
        && (attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory;

    private static FileAttributes? Attributes(string path)
    {
        try { return File.GetAttributes(path); }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { return null; }
    }

    // This can also run during recovery, before the host registers its launcher providers.
    internal string? RemoveHarnessConfiguration(string? launcher)
    {
        if (launcher != "claude-code") return null;
        try
        {
            if (File.GetAttributes(Path).HasFlag(FileAttributes.ReparsePoint)) throw new IOException();
            bool configurationRemoved = DeleteDisposable(ClaudeConfigurationDirectory(McpConfiguration));
            bool temporaryRemoved = DeleteDisposable(Temporary);
            if (configurationRemoved && temporaryRemoved) return null;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { }
        return "The worker could not remove the run's Claude Code configuration or temporary files. Remove the run's sign-in before releasing its reservation.";

        static bool DeleteDisposable(string path)
        {
            try
            {
                if (File.GetAttributes(path).HasFlag(FileAttributes.Directory)) WorkspaceCleanup.Delete(path);
                else File.Delete(path);
                return true;
            }
            catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException) { return true; }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    /// <summary>The searches the run's MCP server served its agent, one selection per line, which settlement records.</summary>
    public string SearchesFile => System.IO.Path.Combine(Path, "searches.jsonl");

    /// <summary>The exact dispatched machine brief, containing its context package and originals.</summary>
    public string ContextFile => System.IO.Path.Combine(Path, "context.json");

    /// <summary>The exact human rendering exported to the workspace for this run.</summary>
    public string BriefFile => System.IO.Path.Combine(Path, "brief.md");

    /// <summary>Retains dispatch context in this run's local custody, never in estate objects or records.</summary>
    internal void RetainContext(JsonElement context, string brief)
    {
        File.WriteAllBytes(ContextFile, Records.Canonical.CanonicalJson.SerializePrettyUtf8(context));
        File.WriteAllText(BriefFile, brief);
    }

    /// <summary>
    /// From 0.9.4 (CODE-82), what the run could reach before it started: the marker and test-host measurement and the secret-bearing
    /// paths its operating-system user can read, by path and kind, never content. Kept on this machine only, never in a record, and
    /// outside the run's directory, whose temporary directory and stop file the harness is told of, so the run is not handed a map of
    /// those paths beside its own files; a process of the same user can still read it.
    /// </summary>
    internal string ReachFile { get; }

    /// <summary>From 0.9.4 (RUN-04), a retrieval run's log of its web tool invocations and the results it retained.</summary>
    internal string SourcesFile => System.IO.Path.Combine(Path, "sources.jsonl");

    /// <summary>From 0.9.4 (RUN-04), the retrieved originals of a retrieval run, each named by its content hash, never in a record.</summary>
    internal string SourcesDirectory => System.IO.Path.Combine(Path, "sources");

    /// <summary>Retains a run's reach in its own custody, owner-only, in the estate's reach directory on this machine.</summary>
    internal void RetainReach(JsonObject reach)
    {
        ArgumentNullException.ThrowIfNull(reach);
        string directory = System.IO.Path.GetDirectoryName(ReachFile)!;
        Directory.CreateDirectory(directory);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using var stream = new FileStream(ReachFile, options);
        stream.Write(Records.Canonical.CanonicalJson.SerializePrettyUtf8(JsonSerializer.SerializeToElement(reach)));
    }

    /// <summary>True when this machine holds the run's directory.</summary>
    public bool Exists => Directory.Exists(Path);

    /// <summary>Creates the directory and its temporary directory, readable by their owner only on Linux and macOS.</summary>
    public void Create()
    {
        Directory.CreateDirectory(Path);
        Directory.CreateDirectory(Temporary);
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(Path, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            File.SetUnixFileMode(Temporary, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    /// <summary>What the supervising worker observed, or null when absent. An unreadable snapshot throws after bounded retries of sharing or access failures.</summary>
    public RunObservedState? Read() => ReadJson<RunObservedState>(StateFile);

    // Recovery must distinguish missing facts from the CLR defaults used for partial live observations.
    internal RunObservedState? ReadForSettlement()
    {
        JsonObject? snapshot = ReadJson<JsonObject>(StateFile);
        if (snapshot is null) return null;
        Require(snapshot, "run", "heartbeats", "heartbeatSeconds", "signals");
        if (snapshot["outcome"] is JsonObject outcome)
            Require(outcome, "exitCode", "launchedAt", "exitedAt", "heartbeats", "elapsed", "signals");
        if (snapshot["scope"] is JsonObject scope) Require(scope, "changed", "outsideCount", "outside");
        return snapshot.Deserialize<RunObservedState>(ProtocolJson.Options)
            ?? throw new JsonException("A run snapshot must contain an object.");

        static void Require(JsonObject json, params ReadOnlySpan<string> names)
        {
            foreach (string name in names)
                if (json[name] is null) throw new JsonException("The retained run observation is incomplete.");
        }
    }

    /// <summary>Writes what the supervising worker observed, whole, so that a reader never sees half of it.</summary>
    public void Write(RunObservedState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        WriteWhole(StateFile, state);
    }

    /// <summary>Publishes the stop file whole, replacing an existing entry without opening it for writing.</summary>
    internal void TransmitStop(StopRequest request) => WriteWhole(StopFile, request);

    /// <summary>The stop asked of the run, or null when absent. An unreadable request throws after bounded retries of sharing or access failures.</summary>
    public StopRequest? ReadStop() => ReadContainment() ?? ReadJson<StopRequest>(StopRequestFile);

    internal StopRequest? ReadContainment() => ReadJson<StopRequest>(ContainmentRequestFile);

    // The original stop is immutable. Only one follow-on containment may take precedence.
    internal StopRequest RequestContainment(StopRequest request)
    {
        try
        {
            WriteWhole(ContainmentRequestFile, request, overwrite: false);
            return request;
        }
        catch (IOException) when (File.Exists(ContainmentRequestFile))
        {
            return ReadContainment() ?? throw new IOException("The existing containment request could not be read.");
        }
    }

    /// <summary>Asks the run to stop; the first completely published request stands and a later one changes nothing. Returns the request that stands.</summary>
    public StopRequest RequestStop(StopRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        Create();
        try
        {
            WriteWhole(StopRequestFile, request, overwrite: false, BeforeStopRequestSerialization);
            return request;
        }
        catch (IOException) when (File.Exists(StopRequestFile))
        {
            return ReadJson<StopRequest>(StopRequestFile) ?? throw new IOException("The existing stop request could not be read.");
        }
    }

    private void WriteWhole<T>(string target, T value, bool overwrite = true, Action? beforeSerialization = null)
    {
        // CREATE_ALWAYS refuses an existing hidden/system file on Windows. Exclusive staging plus rename also avoids
        // writing through an existing link, and a unique staging name leaves a stranded earlier write untouched.
        string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                beforeSerialization?.Invoke();
                JsonSerializer.Serialize(stream, value, ProtocolJson.Options);
            }

            // A stop request becomes visible only when complete. A non-overwriting move elects one
            // winner across processes; competing callers read that winner, never their own unkept request.
            WithFileRetries(() =>
            {
                BeforeMove?.Invoke();
                File.Move(temporary, target, overwrite);
                return true;
            });
        }
        finally
        {
            File.Delete(temporary);
        }
    }

    private T? ReadJson<T>(string file) where T : class => WithFileRetries<T?>(() =>
    {
        FileStream stream;
        try
        {
            // Delete sharing permits overlapping access, but Windows MoveFileEx can still refuse
            // replacement until this handle closes. The writer retries that contention separately.
            BeforeReadOpen?.Invoke();
            stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }

        using (stream)
        {
            AfterReadOpen?.Invoke();
            return JsonSerializer.Deserialize<T>(stream, ProtocolJson.Options)
                ?? throw new JsonException("A run snapshot must contain an object.");
        }
    });

    private T WithFileRetries<T>(Func<T> operation)
    {
        long started = RetryClock.GetTimestamp();
        while (true)
        {
            try
            {
                return operation();
            }
            catch (Exception exception) when (IsSharingOrAccessFailure(exception))
            {
                TimeSpan remaining = FileRetryLimit - RetryClock.GetElapsedTime(started);
                if (remaining <= TimeSpan.Zero) throw;
                RetryWait(remaining < FileRetryDelay ? remaining : FileRetryDelay);
            }
        }
    }

    // Access denied can be temporary on Windows as well as a permanent permissions error. Retry it
    // briefly, then preserve the error. Missing files, bad JSON and other storage faults are distinct.
    private static bool IsSharingOrAccessFailure(Exception exception) => exception is UnauthorizedAccessException
        || (exception is IOException && (exception.HResult & 0xffff) is 5 or 32 or 33);
}
