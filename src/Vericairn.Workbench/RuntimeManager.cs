// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text;
using Vericairn.Protocol;
using Vericairn.Records.Processes;

namespace Vericairn.Workbench;

/// <summary>The local daemon process and the identifier in its launch receipt.</summary>
public readonly record struct DaemonInstance(int ProcessId, Guid InstanceId);

/// <summary>What a runtime operation observed: the command's exit, its output and any launch that answered.</summary>
public sealed record RuntimeOutcome(bool Ok, string Output)
{
    /// <summary>The new instance observed answering by this start command.</summary>
    public DaemonInstance? Launch { get; init; }

    // A receipt exists for the start's request, or its directory cannot be read, yet no usable receipt identifies a launch.
    internal bool LaunchReceiptUnavailable { get; init; }

    // The start launched nothing: no receipt exists for its request, as when the command found a daemon already serving.
    internal bool LaunchedNothing { get; init; }
}

/// <summary>Starts, stops and plans the daemon for an estate; Workbench is the runtime's manager, never its host.</summary>
public interface IRuntimeManager
{
    /// <summary>Starts a daemon for the estate and waits until it answers.</summary>
    Task<RuntimeOutcome> StartAsync(string root);

    /// <summary>The cancellable start operation; stopping observation does not undo a service change.</summary>
    async Task<RuntimeOutcome> StartAsync(string root, CancellationToken cancellationToken)
    {
        Func<string, Task<RuntimeOutcome>> legacy = StartAsync;
        return await ClientOperation.RunAsync("RuntimeStart", token => Task.Run(() => legacy(root), token), true, TimeSpan.FromMinutes(15), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Asks the daemon to stop.</summary>
    Task<RuntimeOutcome> StopAsync(string root);

    /// <summary>The cancellable stop operation; stopping observation does not undo a service change.</summary>
    async Task<RuntimeOutcome> StopAsync(string root, CancellationToken cancellationToken)
    {
        Func<string, Task<RuntimeOutcome>> legacy = StopAsync;
        return await ClientOperation.RunAsync("RuntimeStop", token => Task.Run(() => legacy(root), token), true, TimeSpan.FromMinutes(15), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The per-user service unit and commands, without installing anything.</summary>
    Task<RuntimeOutcome> InstallPlanAsync(string root);

    /// <summary>The cancellable installplan operation; stopping observation does not undo a service change.</summary>
    async Task<RuntimeOutcome> InstallPlanAsync(string root, CancellationToken cancellationToken)
    {
        Func<string, Task<RuntimeOutcome>> legacy = InstallPlanAsync;
        return await ClientOperation.RunAsync("RuntimeInstallPlan", token => Task.Run(() => legacy(root), token), false, TimeSpan.FromMinutes(15), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Installs the daemon as a per-user service that starts at login; the plan says what this does.</summary>
    Task<RuntimeOutcome> InstallAsync(string root);

    /// <summary>The cancellable install operation; stopping observation does not undo a service change.</summary>
    async Task<RuntimeOutcome> InstallAsync(string root, CancellationToken cancellationToken)
    {
        Func<string, Task<RuntimeOutcome>> legacy = InstallAsync;
        return await ClientOperation.RunAsync("RuntimeInstall", token => Task.Run(() => legacy(root), token), true, TimeSpan.FromMinutes(15), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Removes the per-user service installed before.</summary>
    Task<RuntimeOutcome> UninstallAsync(string root);

    /// <summary>The cancellable uninstall operation; stopping observation does not undo a service change.</summary>
    async Task<RuntimeOutcome> UninstallAsync(string root, CancellationToken cancellationToken)
    {
        Func<string, Task<RuntimeOutcome>> legacy = UninstallAsync;
        return await ClientOperation.RunAsync("RuntimeUninstall", token => Task.Run(() => legacy(root), token), true, TimeSpan.FromMinutes(15), cancellationToken).ConfigureAwait(false);
    }
}

/// <summary>Drives the vericairn command line found beside this executable, named by VERICAIRN_CLI, or on the path.</summary>
public sealed class CliRuntimeManager : IRuntimeManager
{
    private readonly Action<ProcessStartInfo>? configure;
    private readonly Func<Guid>? launchRequests;

    /// <summary>Uses the installed command line for local runtime operations.</summary>
    public CliRuntimeManager() { }

    // Tests choose each start's launch request, so they can hold the daemon its receipt names from the moment it is published.
    internal CliRuntimeManager(Action<ProcessStartInfo> configure, Func<Guid>? launchRequests = null)
    {
        this.configure = configure;
        this.launchRequests = launchRequests;
    }

    /// <summary>Where the command line was found, for the target context.</summary>
    public static string Locate()
    {
        string? configured = Environment.GetEnvironmentVariable("VERICAIRN_CLI");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
        {
            return configured;
        }

        string name = OperatingSystem.IsWindows() ? "vericairn.exe" : "vericairn";
        string sibling = Path.Combine(AppContext.BaseDirectory, name);
        return File.Exists(sibling) ? sibling : name;
    }

    /// <inheritdoc />
    public Task<RuntimeOutcome> StartAsync(string root) => StartAsync(root, CancellationToken.None);

    /// <inheritdoc />
    public Task<RuntimeOutcome> StartAsync(string root, CancellationToken cancellationToken) =>
        ClientOperation.RunAsync("RuntimeStart", token => StartAndObserveAsync(root, token), true, TimeSpan.FromMinutes(15), cancellationToken);

    /// <inheritdoc />
    public Task<RuntimeOutcome> StopAsync(string root) => StopAsync(root, CancellationToken.None);

    /// <inheritdoc />
    public Task<RuntimeOutcome> StopAsync(string root, CancellationToken cancellationToken) =>
        ClientOperation.RunAsync("RuntimeStop", token => RunAsync(root, token, "runtime", "stop"), true, TimeSpan.FromMinutes(15), cancellationToken);

    /// <inheritdoc />
    public Task<RuntimeOutcome> InstallPlanAsync(string root) => InstallPlanAsync(root, CancellationToken.None);

    /// <inheritdoc />
    public Task<RuntimeOutcome> InstallPlanAsync(string root, CancellationToken cancellationToken) =>
        ClientOperation.RunAsync("RuntimeInstallPlan", token => RunAsync(root, token, "runtime", "install", "--plan"), false, TimeSpan.FromMinutes(15), cancellationToken);

    /// <inheritdoc />
    public Task<RuntimeOutcome> InstallAsync(string root) => InstallAsync(root, CancellationToken.None);

    /// <inheritdoc />
    public Task<RuntimeOutcome> InstallAsync(string root, CancellationToken cancellationToken) =>
        ClientOperation.RunAsync("RuntimeInstall", token => RunAsync(root, token, "runtime", "install"), true, TimeSpan.FromMinutes(15), cancellationToken);

    /// <inheritdoc />
    public Task<RuntimeOutcome> UninstallAsync(string root) => UninstallAsync(root, CancellationToken.None);

    /// <inheritdoc />
    public Task<RuntimeOutcome> UninstallAsync(string root, CancellationToken cancellationToken) =>
        ClientOperation.RunAsync("RuntimeUninstall", token => RunAsync(root, token, "runtime", "uninstall"), true, TimeSpan.FromMinutes(15), cancellationToken);

    private readonly record struct CommandOutput(bool Ok, string StandardOutput, string StandardError)
    {
        internal RuntimeOutcome Outcome => new(Ok, WithDiagnostics(StandardOutput));

        internal string WithDiagnostics(string message) => string.IsNullOrEmpty(StandardError) ? message
            : string.IsNullOrEmpty(message) ? StandardError : message + Environment.NewLine + StandardError;
    }

    private async Task<RuntimeOutcome> StartAndObserveAsync(string root, CancellationToken cancellationToken)
    {
        Guid request = launchRequests?.Invoke() ?? Guid.NewGuid();
        CommandOutput command = await RunCommandAsync(root, request, cancellationToken, "runtime", "start").ConfigureAwait(false);
        if (!command.Ok) return command.Outcome;

        DaemonLaunchReceipt? receipt = DaemonLaunchReceipt.ReadFor(root, request);
        if (receipt is null || receipt.InstanceId != request)
        {
            // A start that finds a daemon already serving launches nothing, so no receipt exists for its request.
            bool launchedNothing = DaemonLaunchReceipt.IsAbsentFor(root, request);
            return new RuntimeOutcome(true, command.WithDiagnostics(string.Empty))
            {
                LaunchedNothing = launchedNothing,
                LaunchReceiptUnavailable = !launchedNothing,
            };
        }

        return new RuntimeOutcome(true, command.WithDiagnostics($"Daemon process {receipt.ProcessId} answered."))
        {
            Launch = new DaemonInstance(receipt.ProcessId, request),
        };
    }

    private async Task<RuntimeOutcome> RunAsync(string root, CancellationToken cancellationToken, params string[] arguments) =>
        (await RunCommandAsync(root, null, cancellationToken, arguments).ConfigureAwait(false)).Outcome;

    private async Task<CommandOutput> RunCommandAsync(string root, Guid? launchRequest, CancellationToken cancellationToken, params string[] arguments)
    {
        try
        {
            var start = new ProcessStartInfo(Locate()) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            start.ArgumentList.Add("--estate");
            start.ArgumentList.Add(root);
            foreach (string argument in arguments)
            {
                start.ArgumentList.Add(argument);
            }

            configure?.Invoke(start);
            if (launchRequest is { } request) start.Environment[DaemonLaunchReceipt.RequestVariable] = request.ToString("N");
            cancellationToken.ThrowIfCancellationRequested();
            using Process? process = ProgramPath.Start(start);
            if (process is null)
            {
                return new CommandOutput(false, string.Empty, "The command line could not be started.");
            }

            // The command's exit is what is awaited, never the end of its output: a service it starts may hold that output
            // open for as long as it runs. What the command wrote is collected while it runs and for a moment after it exits.
            var stdout = new StringBuilder();
            var stderr = new StringBuilder();
            var gate = new object();
            Task readOutput = Collect(process.StandardOutput, stdout, gate, cancellationToken);
            Task readError = Collect(process.StandardError, stderr, gate, cancellationToken);
            try
            {
                await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
                await Task.WhenAny(Task.WhenAll(readOutput, readError), Task.Delay(OutputGrace, cancellationToken)).ConfigureAwait(false);
                cancellationToken.ThrowIfCancellationRequested();
            }
            finally
            {
                if (cancellationToken.IsCancellationRequested)
                {
                    try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
                    catch (Exception exception) when (exception is InvalidOperationException or System.ComponentModel.Win32Exception) { }
                }
            }
            lock (gate)
            {
                return new CommandOutput(process.ExitCode == 0, stdout.ToString().Trim(), stderr.ToString().Trim());
            }
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return new CommandOutput(false, string.Empty, exception.Message);
        }
    }

    /// <summary>How long output is still collected after the command exits.</summary>
    private static readonly TimeSpan OutputGrace = TimeSpan.FromSeconds(2);

    private static async Task Collect(StreamReader reader, StringBuilder sink, object gate, CancellationToken cancellationToken)
    {
        var buffer = new char[4096];
        try
        {
            int read;
            while ((read = await reader.ReadAsync(buffer.AsMemory(), cancellationToken).ConfigureAwait(false)) > 0)
            {
                lock (gate)
                {
                    sink.Append(buffer, 0, read);
                }
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or InvalidOperationException or OperationCanceledException)
        {
            // The process was disposed while a service still held the stream open; what was read is kept.
        }
    }
}
