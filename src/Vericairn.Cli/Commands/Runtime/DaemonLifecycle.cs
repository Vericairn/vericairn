// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.IO.Pipes;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using Vericairn.Daemon;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Processes;
using Vericairn.Records.Signing;
using Vericairn.Records.Updates;
using Vericairn.Sdk;
using Vericairn.Runtime.Workers;
using static Vericairn.Cli.CommandContext;

namespace Vericairn.Cli;

/// <summary>What an upgrade found serving the estate and what it did about it (OPS-05).</summary>
/// <param name="Outcome">none, pinned, kept, replaced, stopped, not-stopped, unreachable or unchecked.</param>
/// <param name="Served">The daemon found serving, when one answered.</param>
/// <param name="Started">The pinned release's daemon started in its place.</param>
/// <param name="Done">What was found or done, when it needs nothing more.</param>
/// <param name="Warning">What still stands and exactly what to run, when something does.</param>
internal sealed record RuntimeReplacement(string Outcome, ServingRuntime? Served, ServingRuntime? Started, string? Done, string? Warning);

internal sealed class DaemonLifecycle(CommandContext context, Func<DaemonEndpoint, HealthResponse?>? probe = null,
    DaemonOptions? serveOptions = null)
{
    internal const string DaemonLogName = "daemon.log";
    private const string LaunchInstanceVariable = "VERICAIRN_DAEMON_LAUNCH_ID";

    public int RuntimeServe(string root, bool loopback, bool detached = false, string? serviceInvocation = null)
    {
        TextWriter? logWriter = null;
        TextWriter originalOut = Console.Out, originalError = Console.Error;
        try
        {
            if (!IsEstate(root))
            {
                return context.Fail(NotAnEstate(root));
            }

            Guid? launchInstance = null;
            if (detached && Environment.GetEnvironmentVariable(LaunchInstanceVariable) is { } launchValue)
            {
                Environment.SetEnvironmentVariable(LaunchInstanceVariable, null);
                if (!Guid.TryParseExact(launchValue, "N", out Guid instanceId) || instanceId == Guid.Empty)
                    return context.Fail("The detached daemon's launch identifier is invalid.");
                launchInstance = instanceId;
            }

            if (detached)
            {
                // Started by 'runtime start': whoever started that command may be reading its output to the end, so the daemon
                // writes to its own log beside the live store and never to the streams it was given, which that command closes.
                // The log is opened before anything else can fail, so every failure is written where 'runtime start' reads it.
                string log = DaemonLogPath(root);
                Directory.CreateDirectory(Path.GetDirectoryName(log)!);
                var writer = new StreamWriter(new FileStream(log, FileMode.Append, FileAccess.Write, FileShare.ReadWrite)) { AutoFlush = true };
                logWriter = TextWriter.Synchronized(new DaemonLogWriter(writer, new WorkerConfigurationStore()));
                Console.SetOut(logWriter);
                Console.SetError(logWriter);
            }

            DaemonLaunchReceipt? launch = null;
            if (launchInstance is Guid id)
            {
                // The launcher releases this child only after recording its identity and exact socket path.
                if (Console.ReadLine() != "start")
                    return context.Fail("The launcher did not release the daemon's recorded start.");
                using Process current = Process.GetCurrentProcess();
                launch = DaemonLaunchReceipt.ReadFor(root, id);
                if (launch is null || launch.InstanceId != id || !launch.Matches(current))
                    return context.Fail("The daemon's launch receipt could not be verified.");
            }

            // The service host checks the publication itself before opening the live store.
            if (serviceInvocation is null && DaemonHost.Discover(root) is { } existing && Probe(existing)?.Api == ApiVersion.Current)
            {
                return context.Fail($"Daemon {existing.ProcessId} already serves this estate; one process owns an estate's live state.");
            }

            using var stop = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
            using IDisposable interrupt = context.HandleInterrupt(stop.Cancel);
            using PosixSignalRegistration? hangup = IgnoreHangup();
            DaemonOptions options = (serveOptions ?? new()) with
            {
                Log = line => context.Output.WriteLine($"{RecordParser.FormatTimestamp(DateTimeOffset.UtcNow)} {line}"),
                ServiceInvocation = serviceInvocation,
                Launch = launch,
            };
            DaemonHost host = DaemonHost.StartAsync(root, loopback: loopback, options: options, cancellationToken: context.CancellationToken).GetAwaiter().GetResult();
            context.Output.WriteLine($"vericairnd {CommandContext.VersionText()} serving {host.Service.Root}");
            context.Output.WriteLine($"  {host.Endpoint.Kind}  {host.Endpoint.Address}");
            if (host.Endpoint.Loopback is LoopbackEndpoint published)
            {
                context.Output.WriteLine($"  loopback  https://{published.Host}:{published.Port} pinned to {published.Certificate}");
            }

            if (host.Endpoint.LocalNetwork is LocalNetworkEndpoint network)
            {
                context.Output.WriteLine($"  local network  {RuntimeEndpointText.Address(network)}, mutual TLS with paired devices; runtime identity {network.Identity}");
            }

            if (host.Endpoint.Mcp is string mcp)
            {
                context.Output.WriteLine($"  mcp  {mcp} on {(host.Endpoint.LocalNetwork is null ? "loopback" : "loopback and the local network")}, for agents' and services' devices");
            }

            context.Output.WriteLine($"  process {host.Endpoint.ProcessId}; stop with Ctrl+C or 'vericairn runtime stop'");
            host.WaitForShutdownAsync(stop.Token).GetAwaiter().GetResult();
            host.DisposeAsync().AsTask().GetAwaiter().GetResult();
            context.Output.WriteLine("vericairnd stopped");
            return Clean;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or System.Security.Cryptography.CryptographicException)
        {
            return context.Fail(exception.Message);
        }
        catch (Exception exception) when (detached && ClientFailure.FromException(exception) is null)
        {
            // Nobody reads a detached daemon's streams: an unexpected failure goes to its log, where 'runtime start' finds it.
            return context.Fail($"the daemon stopped on an unexpected {exception.GetType().Name}: {exception.Message}");
        }
        finally
        {
            if (logWriter is not null)
            {
                Console.SetOut(originalOut);
                Console.SetError(originalError);
                logWriter.Dispose();
            }
        }
    }

    internal delegate string? LaunchDaemon(string root, Action launched, out (DaemonEndpoint Endpoint, HealthResponse Health)? ready);

    public int RuntimeStart(string root, bool json) => RuntimeStart(root, json, Launch);

    internal int RuntimeStart(string root, bool json, LaunchDaemon launch)
    {
        bool launched = false;
        try
        {
            if (!IsEstate(root))
            {
                return context.Fail(NotAnEstate(root));
            }

            DaemonEndpoint? existing = DaemonHost.Discover(root);
            if (existing is not null && Probe(existing) is { } existingHealth)
            {
                return WriteRuntimeStatus(root, json, existing, existingHealth);
            }

            string? failure = launch(root, () => launched = true, out var ready);
            return ready is { } serving
                ? WriteRuntimeStatus(root, json, serving.Endpoint, serving.Health)
                : context.Fail(failure!);
        }
        catch (OperationCanceledException exception) when (launched)
        {
            throw new ClientCancelledException(true, context.CancellationToken, exception);
        }
        catch (TimeoutException exception) when (launched)
        {
            throw new ClientTimeoutException(true, exception);
        }
        catch (Exception exception) when (launched && exception is (IOException or InvalidOperationException or System.ComponentModel.Win32Exception))
        {
            throw new ClientUnavailableException(true, exception);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return context.Fail(exception.Message);
        }
    }

    /// <summary>
    /// Starts this command line's daemon for the estate in the background and waits until it answers: null once it serves, otherwise
    /// why it did not. Returns the readiness observation for the launched process without a second probe.
    /// <paramref name="launched"/> is called once its process exists; a timeout after that throws.
    /// </summary>
    private string? Launch(string root, Action launched, out (DaemonEndpoint Endpoint, HealthResponse Health)? ready)
    {
        ready = null;
        // The daemon's log is opened here first: a log that cannot be written stops the start with its reason, and a daemon
        // that fails before serving is explained from what it wrote there since this point.
        string log = DaemonLogPath(root);
        long logStart;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            using var probe = new FileStream(log, FileMode.Append, FileAccess.Write, FileShare.ReadWrite);
            logStart = probe.Length;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return $"The daemon's log {log} cannot be written, so no daemon was started: {exception.Message}";
        }

        // The daemon gets streams of its own and writes to its log: it never inherits this command's output, which a caller
        // (Workbench, a script capturing the output) may be reading to the end while the daemon runs for as long as it serves.
        ProcessStartInfo info = DaemonStart(ServiceInstaller.CurrentLauncher(), root, PresenceSessionBuild.Current);

        Guid instanceId = Guid.NewGuid();
        if (Guid.TryParseExact(Environment.GetEnvironmentVariable(DaemonLaunchReceipt.RequestVariable), "N", out Guid requested)
            && requested != Guid.Empty)
        {
            instanceId = requested;
        }
        info.Environment.Remove(DaemonLaunchReceipt.RequestVariable);
        info.Environment[LaunchInstanceVariable] = instanceId.ToString("N");
        string address = DaemonHost.DefaultEndpoint(root);
        string kind = OperatingSystem.IsWindows() ? "pipe" : "unix";
        string launchAddress = DaemonLaunchReceipt.LaunchAddress(kind, address, instanceId)!;
        string? socketPath = kind == "unix" ? launchAddress : null;
        string receiptPath = DaemonLaunchReceipt.PathFor(root, instanceId);

        NativeMethods.KeepStandardHandlesFromChildren();
        using Process? process = StartDaemonProcess(info, out string? startFailure);
        if (process is null)
        {
            return startFailure;
        }
        launched();
        DaemonLaunchProcess? launch = null;
        bool receiptPublished = false;
        bool released = false;
        try
        {
            process.StandardOutput.Close();
            process.StandardError.Close();

            try
            {
                launch = DaemonLaunchProcess.Capture(process, instanceId, socketPath);
                launch.Receipt.Publish(receiptPath);
                receiptPublished = true;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                string receiptFailure = $"Could not record daemon {process.Id}'s launch: {exception.Message}";
                return process.HasExited ? $"{ExitedBeforeServing(process, log, logStart)} {receiptFailure}" : receiptFailure;
            }

            released = true;
            process.StandardInput.WriteLine("start");
            process.StandardInput.Close();

            using var startup = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
            startup.CancelAfter(TimeSpan.FromSeconds(30));
            DaemonLaunchProcess verified = launch;
            return WaitForLaunch(verified, address, kind, launchAddress,
                () => DaemonHost.Discover(root), (endpoint, token) => AcceptsLaunchConnection(endpoint, verified, token),
                (endpoint, token) => ReadLaunchHealth(endpoint, verified, token),
                () => process.HasExited ? ExitedBeforeServing(process, log, logStart) : null, out ready, startup.Token);
        }
        finally
        {
            using (launch)
            {
                process.StandardInput.Close();
                if (ready is null)
                {
                    // Before release, closing this child's input refuses its start. After release, use the
                    // process reference captured for the receipt and retain the artifacts unless exit is confirmed.
                    ReapUnready(process, released ? launch : null);
                    if (receiptPublished && launch is not null)
                        launch.Receipt.RemoveArtifacts(Path.GetDirectoryName(DaemonHost.EndpointFilePath(root))!, context.Error.WriteLine);
                }
            }
        }
    }

    private static void ReapUnready(Process process, DaemonLaunchProcess? launch)
    {
        Exception? refused = null;
        try { launch?.TryKill(); }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            refused = exception;
        }

        if (!process.WaitForExit(5000))
            throw new InvalidOperationException($"Daemon {process.Id} did not exit after its failed launch was stopped.", refused);
    }

    private static Process? StartDaemonProcess(ProcessStartInfo info, out string? failure)
    {
        try
        {
            Process? process = ProgramPath.Start(info);
            failure = process is null ? "Daemon startup failed at the process start stage." : null;
            return process;
        }
        catch (Exception exception) when (exception is IOException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            failure = $"Daemon startup failed at the process start stage. {exception.Message}";
            return null;
        }
    }

    internal string? WaitForLaunch(DaemonLaunchProcess launch, string address, string kind, string launchAddress,
        Func<DaemonEndpoint?> discover, Func<DaemonEndpoint, CancellationToken, bool> accepts,
        Func<DaemonEndpoint, CancellationToken, HealthResponse?> read, Func<string?> exited,
        out (DaemonEndpoint Endpoint, HealthResponse Health)? ready, CancellationToken startup)
    {
        ready = null;
        string stage = "endpoint published";
        bool acceptedConnection = false;
        try
        {
            while (true)
            {
                startup.ThrowIfCancellationRequested();
                DaemonEndpoint? endpoint = discover();
                if (endpoint is not null && endpoint.ProcessId == launch.Receipt.ProcessId
                    && endpoint.Kind == kind && endpoint.Address == address && launch.IsAlive)
                {
                    var launchedEndpoint = endpoint with { Address = launchAddress };
                    if (!acceptedConnection) stage = kind == "pipe" ? "pipe accepting" : "socket accepting";
                    if (accepts(launchedEndpoint, startup))
                    {
                        acceptedConnection = true;
                        stage = "first status read (daemon health)";
                        if (read(launchedEndpoint, startup) is { Api: ApiVersion.Current } health
                            && health.ProcessId == launch.Receipt.ProcessId && launch.IsAlive)
                        {
                            ready = (endpoint, health);
                            return null;
                        }
                    }
                }

                if (exited() is { } failure) return failure;
                Task.Delay(200, startup).GetAwaiter().GetResult();
            }
        }
        catch (Exception exception) when (LocalPeerException.Find(exception) is { } refusal)
        {
            // Another process answered the launch's private address: nothing it said is reported as this launch's readiness.
            return $"Daemon {launch.Receipt.ProcessId}'s start was refused at the {stage} stage: {refusal.Message}.";
        }
        catch (Exception exception) when (!context.CancellationToken.IsCancellationRequested && startup.IsCancellationRequested
            && exception is OperationCanceledException or IOException or SocketException or TimeoutException or HttpRequestException)
        {
            context.Error.WriteLine($"Daemon {launch.Receipt.ProcessId} startup timed out at the {stage} stage after the process started.");
            throw new ClientTimeoutException(true);
        }
    }

    /// <summary>
    /// Whether the launch's private address accepts a connection. A connection whose operating-system peer is not the launched
    /// process throws <see cref="LocalPeerException"/>: it is refused, not retried.
    /// </summary>
    internal static bool AcceptsLaunchConnection(DaemonEndpoint endpoint, DaemonLaunchProcess launch, CancellationToken startup)
    {
        try
        {
            if (endpoint.Kind == "pipe")
            {
                using var pipe = new NamedPipeClientStream(".", endpoint.Address, PipeDirection.InOut, PipeOptions.Asynchronous);
                pipe.ConnectAsync(200, startup).GetAwaiter().GetResult();
                launch.RequirePeer(pipe);
            }
            else
            {
                using var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
                socket.ConnectAsync(new UnixDomainSocketEndPoint(endpoint.Address), startup).AsTask().GetAwaiter().GetResult();
                launch.RequirePeer(socket);
            }
            return true;
        }
        catch (Exception exception) when (!startup.IsCancellationRequested && exception is not LocalPeerException
            && exception is IOException or SocketException or TimeoutException)
        {
            return false;
        }
    }

    /// <summary>The launched daemon's health, read only over streams whose operating-system peer is the launched process.</summary>
    internal static HealthResponse? ReadLaunchHealth(DaemonEndpoint endpoint, DaemonLaunchProcess launch, CancellationToken startup) =>
        ServingRuntime.Probe(endpoint, startup, launch: launch).Health;

    private static string ExitedBeforeServing(Process process, string log, long logStart) =>
        $"The daemon exited with code {process.ExitCode} before serving{LogSince(log, logStart)}. Its log is {log}.";

    /// <summary>
    /// How the daemon of an estate is started: this command line's launcher with runtime serve --detached, streams of its own, and, from
    /// 0.9.4 (ID-16) in a release build, the .NET diagnostics channel off (DOTNET_EnableDiagnostics=0), read only from the environment.
    /// </summary>
    internal static ProcessStartInfo DaemonStart(IReadOnlyList<string> launcher, string root, PresenceSessionBuild build)
    {
        ArgumentNullException.ThrowIfNull(launcher);
        ArgumentNullException.ThrowIfNull(build);
        var info = new ProcessStartInfo(launcher[0]) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in launcher.Skip(1).Concat(["--estate", Path.GetFullPath(root), "runtime", "serve", "--detached"]))
        {
            info.ArgumentList.Add(argument);
        }

        foreach ((string name, string value) in build.RuntimeEnvironment)
        {
            info.Environment[name] = value;
        }

        return info;
    }

    public int RuntimeStop(string root, bool json)
    {
        if (!IsEstate(root))
        {
            return context.Fail(NotAnEstate(root));
        }

        DaemonEndpoint? endpoint = DaemonHost.Discover(root);
        if (endpoint is null || !context.IsAlive(endpoint))
        {
            context.Output.WriteLine(json ? "{\"stopped\":null}" : "no daemon is serving this estate");
            return Clean;
        }

        bool asked = false;
        try
        {
            using (var client = new VericairnClient(endpoint))
            {
                client.ShutdownAsync(context.CancellationToken).GetAwaiter().GetResult();
                asked = true;
            }

            var deadline = DateTimeOffset.UtcNow.AddSeconds(15);
            while (DateTimeOffset.UtcNow < deadline && context.IsAlive(endpoint))
            {
                Task.Delay(200, context.CancellationToken).GetAwaiter().GetResult();
            }

            bool stopped = !context.IsAlive(endpoint);
            context.Output.WriteLine(json ? JsonSerializer.Serialize(new { stopped = stopped ? endpoint.ProcessId : (int?)null, process = endpoint.ProcessId }) : $"asked daemon {endpoint.ProcessId} to stop; {(stopped ? "stopped" : "still answering")}");
            return stopped ? Clean : HasErrors;
        }
        catch (OperationCanceledException exception) when (asked)
        {
            throw new ClientCancelledException(true, context.CancellationToken, exception);
        }
        catch (TimeoutException exception) when (asked)
        {
            throw new ClientTimeoutException(true, exception);
        }
        catch (Exception exception) when ((exception is HttpRequestException or IOException or InvalidOperationException) && exception is not IClientOperationFailure)
        {
            return context.Fail(exception.Message);
        }
    }

    public int RuntimeStatus(string root, bool json)
    {
        if (!IsEstate(root))
        {
            return context.Fail(NotAnEstate(root));
        }

        DaemonEndpoint? endpoint = DaemonHost.Discover(root);
        HealthResponse? health = endpoint is null ? null : Probe(endpoint);
        return WriteRuntimeStatus(root, json, endpoint, health);
    }

    private int WriteRuntimeStatus(string root, bool json, DaemonEndpoint? endpoint, HealthResponse? health)
    {
        bool alive = health is not null;
        string requestedHome = VericairnHome.Path();
        string? servingHome = null;
        if (alive)
        {
            // Older daemons omit the field. Discovery read the endpoint from the requested home's live directory.
            servingHome = endpoint!.VericairnHome ?? requestedHome;
            if (!VericairnHome.SamePath(servingHome, requestedHome))
                return context.Fail($"the serving daemon uses Vericairn home '{servingHome}', which differs from the requested home '{requestedHome}'.");
        }

        ServingRuntime? serving = health is null ? null : ServingRuntime.Of(root, endpoint!, health);
        EstateManifest? pin = serving is null ? ServingRuntime.Pin(root) : serving.Manifest;
        string? configured = null;
        bool mcpConfigured = false;
        string? publicMcpConfigured = null;
        try
        {
            RuntimeSettings settings = RuntimeSettings.Load(Path.GetDirectoryName(DaemonHost.EndpointFilePath(root))!);
            configured = settings.LocalNetwork;
            mcpConfigured = settings.Mcp;
            if (!alive)
            {
                _ = settings.PublicEndpoint?.BindAddress();
            }

            publicMcpConfigured = settings.PublicEndpoint?.Issuer;
        }
        catch (InvalidOperationException exception)
        {
            context.Error.WriteLine("warning: " + exception.Message);
        }

        if (json)
        {
            context.Output.WriteLine(JsonSerializer.Serialize(new
            {
                mode = alive ? "daemon" : "embedded",
                daemon = alive ? endpoint : null,
                vericairnHome = servingHome,
                localNetwork = configured,
                mcp = mcpConfigured,
                publicEndpoint = publicMcpConfigured,
                servingRelease = serving?.Release,
                pin = pin?.Describe(),
                pinnedRelease = pin is { Mode: "release" } ? pin.Version : null,
                mismatch = serving?.Mismatch(),
            }, ProtocolJson.Options));
        }
        else if (alive)
        {
            context.Output.WriteLine($"daemon {endpoint!.ProcessId} serves {endpoint.Root} since {endpoint.StartedAt}");
            context.Output.WriteLine($"  home  {servingHome}");
            context.Output.WriteLine($"  {endpoint.Kind}  {endpoint.Address}");
            if (endpoint.Loopback is LoopbackEndpoint published)
            {
                context.Output.WriteLine($"  loopback  https://{published.Host}:{published.Port} pinned to {published.Certificate}");
            }

            if (endpoint.LocalNetwork is LocalNetworkEndpoint network)
            {
                context.Output.WriteLine($"  local network  {RuntimeEndpointText.Address(network)}, mutual TLS with paired devices; runtime identity {network.Identity}");
            }

            if (endpoint.Mcp is string mcp)
            {
                context.Output.WriteLine($"  mcp  {mcp} on {(endpoint.LocalNetwork is null ? "loopback" : "loopback and the local network")}, Streamable HTTP for agents' and services' devices, every request signed");
            }

            if (endpoint.McpGateway is { } gateway)
            {
                context.Output.WriteLine($"  MCP gateway  {gateway}");
            }

            if (endpoint.PublicMcp is { } token)
                context.Output.WriteLine($"  public MCP  {token.Url}; certificate expires {token.CertificateExpiresAt}");
            if (endpoint.PublicMcpFailure is { } unavailable)
                context.Output.WriteLine($"  public MCP  unavailable: {unavailable.Reason} {unavailable.Remedy}");

            if (serving is not null)
            {
                context.Output.WriteLine($"  release  {serving.ReleaseLine()}");
                if (serving.Mismatch() is { } mismatch)
                {
                    context.Output.WriteLine($"  mismatch: {mismatch}");
                }
            }
        }
        else
        {
            context.Output.WriteLine($"no daemon is serving this estate in Vericairn home '{requestedHome}'. Commands run the embedded runtime.");
            if (configured is not null)
            {
                context.Output.WriteLine($"  the local-network profile is configured at {configured} and served from the runtime's next start");
            }

            if (publicMcpConfigured is not null)
                context.Output.WriteLine($"  public MCP is configured at {publicMcpConfigured}/mcp");

            if (mcpConfigured)
            {
                context.Output.WriteLine("  network MCP at /mcp is on, served from the runtime's next start");
            }
        }

        return Clean;
    }

    private HealthResponse? Probe(DaemonEndpoint endpoint) =>
        probe is null ? (context.IsAlive(endpoint, out HealthResponse? health) ? health : null) : probe(endpoint);

    /// <summary>How a stop request reaches a daemon; a test stands in for a daemon that refuses or ignores it.</summary>
    internal static Func<VericairnClient, CancellationToken, Task> AskToStop { get; set; } = (client, token) => client.ShutdownAsync(token);

    /// <summary>How long a daemon asked to stop may keep answering before it counts as still running; a test shortens it.</summary>
    internal static TimeSpan StopWait { get; set; } = TimeSpan.FromSeconds(15);

    /// <summary>
    /// After an upgrade (OPS-05): when a daemon of a release older than the estate's pin serves the estate on this machine, stops it
    /// and starts the pinned release's in its place from this command line, when this command line is that release's build (its
    /// version and, where the pinned release record or dependency observation names one, its source commit); otherwise it says
    /// exactly what to run. A daemon of another estate or root, of the pinned release or of a newer one is never touched, and
    /// none is started where none served. It runs once the upgrade's runtime has answered or closed, so neither the upgrade nor
    /// the daemon it stops holds the working tree's write lock while the new daemon opens the estate. The upgrade's records and
    /// pin are the same whatever it finds.
    /// </summary>
    internal RuntimeReplacement ReplaceOlderRuntime(string root, Func<string?>? pinnedCommit = null)
    {
        ServingRuntime? serving = ServingRuntime.Read(root, context.CancellationToken);
        if (serving is null)
        {
            return new("none", null, null, null, null);
        }

        switch (serving.Relation)
        {
            case "pinned":
                return new("pinned", serving, null, $"daemon {serving.ProcessId} serves this estate with Vericairn {serving.Release}, the release it pins", null);
            case "unreadable":
                return new("unreachable", serving, null, null, serving.Mismatch());
            case "older":
                break;
            default:
                return new("kept", serving, null, null, serving.Mismatch());
        }

        string pinned = serving.PinnedRelease!;
        string stop = ServingRuntime.StopCommand(root);
        string start = ServingRuntime.StartCommand(root, pinned);
        string older = $"daemon {serving.ProcessId} of Vericairn {serving.Release}, older than the estate's pin, release {pinned}";
        if (StopServing(serving.Endpoint, DaemonHost.EndpointFilePath(root)) is { } refused)
        {
            return new("not-stopped", serving, null, null,
                $"{older}, still serves this estate: it could not be stopped ({refused}). The upgrade is applied. As the user that started it, run '{stop}' "
                + $"with Vericairn {serving.Release}'s command line or this one; if it still answers, end process {serving.ProcessId}. Then start the pinned release's runtime with {start}.");
        }

        string stopped = "stopped " + older;
        string identity = VersionText();
        string client = ServingRuntime.ReleaseOf(identity);
        string? commit = identity.Split('+') is [_, string built] && ReleaseBuild.IsCommit(built) ? built : null;
        string? pinnedSource = client == pinned ? pinnedCommit?.Invoke() : null;
        if (client != pinned || pinnedSource is not null && commit != pinnedSource)
        {
            string which = client != pinned
                ? $"Vericairn {client}, not the pinned release {pinned}"
                : $"a build of Vericairn {client} from commit {commit ?? "unknown"}, not the pinned release's commit {pinnedSource}";
            return new("stopped", serving, null, stopped,
                $"this command line is {which}, so it started no runtime in place of the one it stopped. Start the pinned release's runtime with {start}.");
        }

        string? failure;
        try
        {
            failure = Launch(root, () => { }, out _);
        }
        catch (Exception exception) when (!context.CancellationToken.IsCancellationRequested
            && exception is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException or System.ComponentModel.Win32Exception)
        {
            failure = ServingRuntime.Reason(exception);
        }

        ServingRuntime? started = failure is null ? ServingRuntime.Read(root, context.CancellationToken) : null;
        if (started is null)
        {
            return new("stopped", serving, null, stopped,
                $"the pinned release's runtime did not start in place of the one stopped: {Sentence(failure ?? "it stopped answering as soon as it started")} Start it with {start}.");
        }

        return new("replaced", serving, started, $"{stopped}; started daemon {started.ProcessId} of Vericairn {started.Release}", null);
    }

    /// <summary>Asks a daemon to stop and waits until it has: null once it stopped, otherwise why it is still running.</summary>
    private string? StopServing(DaemonEndpoint endpoint, string endpointFile)
    {
        string? refused = null;
        try
        {
            using var client = new VericairnClient(endpoint) { OperationTimeout = _ => ServingRuntime.ProbeDeadline };
            AskToStop(client, context.CancellationToken).GetAwaiter().GetResult();
        }
        catch (Exception exception) when (!context.CancellationToken.IsCancellationRequested
            && exception is HttpRequestException or IOException or System.Net.Sockets.SocketException or UnauthorizedAccessException or InvalidOperationException or TimeoutException or JsonException)
        {
            refused = ServingRuntime.Reason(exception);
        }

        var deadline = DateTimeOffset.UtcNow + StopWait;
        while (!Stopped(endpoint, endpointFile))
        {
            if (DateTimeOffset.UtcNow >= deadline)
            {
                return refused ?? $"it still answered {(StopWait.TotalSeconds < 2 ? "a second" : $"{StopWait.TotalSeconds:0} seconds")} after it was asked to stop";
            }

            Task.Delay(200, context.CancellationToken).GetAwaiter().GetResult();
        }

        return null;
    }

    /// <summary>
    /// Whether a daemon asked to stop has: nothing answers at its address, and for a Unix socket its endpoint file, the one name the
    /// daemon removes when it stops, is gone or its process has ended, so the daemon started next cannot lose its publication to the
    /// one stopping. A Unix daemon leaves its socket in place when it stops, so the socket file says nothing about whether it stopped.
    /// </summary>
    private bool Stopped(DaemonEndpoint endpoint, string endpointFile)
    {
        (HealthResponse? health, string? refused) = ServingRuntime.Probe(endpoint, context.CancellationToken);
        if (health is not null || refused is not null)
        {
            return false;
        }

        return endpoint.Kind != "unix" || !File.Exists(endpointFile) || !Runs(endpoint.ProcessId);
    }

    private static string Sentence(string text) => text.TrimEnd().EndsWith('.') ? text.TrimEnd() : text.TrimEnd() + ".";

    private static bool Runs(int processId)
    {
        try
        {
            using Process process = Process.GetProcessById(processId);
            return !process.HasExited;
        }
        catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return false;
        }
    }

    public int RuntimeInstall(string root, bool planOnly, bool json, ServicePlan? testPlan = null,
        Func<IReadOnlyList<string>, ServiceCommandResult>? execute = null, TimeSpan? startupWait = null)
    {
        try
        {
            if (!IsEstate(root))
            {
                return context.Fail(NotAnEstate(root));
            }

            if (planOnly)
            {
                PrintPlan(ServiceInstaller.PlanHere(root), json);
                return Clean;
            }

            root = Path.GetFullPath(root);
            string home = VericairnHome.Path();
            EstateManifest manifest = ServingRuntime.Pin(root) ?? throw new InvalidOperationException("The selected estate manifest could not be read.");
            string endpointFile = EstateLocations.EndpointFilePath(root, manifest.Estate, manifest.Profile, home);
            LocalRuntimeOwner.Publication? published = LocalRuntimeOwner.ReadEndpoint(endpointFile);
            if (published?.Endpoint is { } existing)
            {
                if (!LocalRuntimeOwner.CouldServe(existing, root, home, manifest))
                    return InstallPreflightInconclusive(root, home, "The publication does not match the selected live store.");

                (HealthResponse? health, string? refused) = ProbeInstall(existing, ServingRuntime.ProbeDeadline, context.CancellationToken);
                if (LocalRuntimeOwner.ReadEndpoint(endpointFile) != published || !IsCurrentEstate(root, manifest))
                    return InstallPreflightInconclusive(root, home, "The endpoint publication or the selected estate changed during the check.");
                if (refused is not null)
                    return context.Fail($"Unable to verify the daemon published for '{root}' in Vericairn home '{home}': {refused}");

                if (health is not null && LocalRuntimeOwner.MatchesHealth(existing, health, manifest))
                {
                    if (!LocalRuntimeOwner.HomeIsVerified(existing, root, home, manifest))
                    {
                        if (LocalRuntimeOwner.HasLegacyDefaultAddress(existing))
                            return context.Fail($"Daemon {health.ProcessId} answers this estate's legacy runtime endpoint. Verify its launch home before stopping it.\n"
                                + $"If it resolves to the selected Vericairn home '{home}', use that home to stop a detached or foreground daemon with\n  {InstallCommand(health.Root, "stop")}\n"
                                + $"Then retry from Vericairn home '{home}' with\n  {InstallCommand(root, "install")}");
                        return context.Fail($"A daemon answers the selected endpoint, but its publication does not verify Vericairn home '{home}'. Check the serving daemon's home before retrying.");
                    }

                    string ownerHome = existing.VericairnHome ?? home;
                    return context.Fail($"Daemon {health.ProcessId} already owns this estate's runtime endpoint "
                        + $"in Vericairn home '{home}'. Use Vericairn home '{ownerHome}' for the recovery commands.\n"
                        + $"For a detached or foreground daemon, stop it with\n  {InstallCommand(health.Root, "stop")}\n"
                        + $"For a login-managed daemon, remove its registration with\n  {InstallCommand(health.Root, "uninstall")}\n"
                        + $"Then retry from Vericairn home '{home}' with\n  {InstallCommand(root, "install")}");
                }

                if (health is not null || !LocalRuntimeOwner.ProcessIsAbsent(existing.ProcessId))
                    return InstallPreflightInconclusive(root, home, $"Could not confirm that the publication for process {existing.ProcessId} is stale.");
            }

            context.CancellationToken.ThrowIfCancellationRequested();
            ServicePlan plan = testPlan ?? ServiceInstaller.PlanHereForInstall(root, manifest.Estate);
            if (plan.EstateId != manifest.Estate)
                return context.Fail("The service plan does not match the selected estate.");
            if (LocalRuntimeOwner.ReadEndpoint(endpointFile) != published || !IsCurrentEstate(root, manifest))
                return InstallPreflightInconclusive(root, home, "The endpoint publication or the selected estate changed during the check.");

            IReadOnlyList<string> log;
            try
            {
                log = ServiceInstaller.Install(plan, ServiceInstaller.LegacyPlanHere(root, manifest.Estate), execute);
            }
            catch (ServiceStartException exception)
            {
                return InstallStartFailed($"The service manager's start command for '{plan.Label}' failed. {exception.Message}", plan, root, execute,
                    plan.Platform == "macos" ? "The service definition remains in place."
                    : "The registration remains in place.");
            }

            HealthResponse? serving;
            try
            {
                serving = AwaitInstalledRuntime(plan, root, home, manifest, endpointFile, execute, startupWait ?? TimeSpan.FromSeconds(30));
                context.CancellationToken.ThrowIfCancellationRequested();
            }
            catch (OperationCanceledException exception) when (context.CancellationToken.IsCancellationRequested)
            {
                context.Error.WriteLine($"The service manager accepted the start request for '{plan.Label}'. Its registration remains in place and the service may still start. "
                    + $"Check the runtime in Vericairn home '{home}' with\n  {InstallCommand(root, "status")}");
                throw new ClientCancelledException(true, context.CancellationToken, exception);
            }

            if (serving is null)
            {
                return InstallStartFailed($"The service manager accepted the start request for '{plan.Label}', but its runtime did not start serving "
                    + $"'{root}' in Vericairn home '{home}'.", plan, root, execute, "The registration remains in place.");
            }

            if (json)
            {
                context.Output.WriteLine(JsonSerializer.Serialize(new
                {
                    installed = plan.Label,
                    unit = plan.UnitPath,
                    log,
                    processId = serving.ProcessId,
                    vericairnHome = home,
                }));
            }
            else
            {
                foreach (string line in log)
                {
                    context.Output.WriteLine(line);
                }

                context.Output.WriteLine($"installed {plan.Label}: daemon {serving.ProcessId} serves {root} in Vericairn home '{home}'.");
                context.Output.WriteLine("The runtime starts at login and restarts after failure; remove it with 'vericairn runtime uninstall'.");
            }

            return Clean;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or PlatformNotSupportedException or System.ComponentModel.Win32Exception)
        {
            return context.Fail(exception.Message);
        }
    }

    private int InstallPreflightInconclusive(string root, string home, string detail) =>
        context.Fail($"Unable to verify whether a daemon serves '{root}' in Vericairn home '{home}'. {detail} Check the runtime before retrying.");

    private static bool IsCurrentEstate(string root, EstateManifest manifest) =>
        ServingRuntime.Pin(root) is { } current && current.Estate == manifest.Estate && current.Profile == manifest.Profile;

    private int InstallStartFailed(string message, ServicePlan plan, string root,
        Func<IReadOnlyList<string>, ServiceCommandResult>? execute, string recovery)
    {
        string inspect = plan.Platform switch
        {
            "macos" => $"launchctl print {ShellArgument(plan.Lookup[^1])}",
            "linux" => $"systemctl --user show -p ExecStart -p Environment -p FragmentPath {ShellArgument(plan.Label + ".service")}",
            _ => $"schtasks /Query /TN {ShellArgument(plan.Label)} /XML",
        };

        return context.Fail($"{message}\n{ServiceInstaller.StartupDiagnostics(plan, execute, context.CancellationToken)}\n"
            + $"{recovery} Inspect the manager's registration with\n  {inspect}\n"
            + $"Remove the registration through the service manager only if its effective action names checkout '{root}', "
            + $"Vericairn home '{plan.VericairnHome}' and service invocation '{plan.ServiceInvocation}'. "
            + (plan.Platform == "windows" ? "The action carries the home in its encoded --service-home argument.\n" : "\n")
            + $"Remove the saved definition '{plan.UnitPath}' only after independently verifying the same checkout, home and invocation in that file "
            + "and confirming a different registration does not use it.");
    }

    private static string InstallCommand(string root, string operation) =>
        $"vericairn --estate {ShellArgument(root)} runtime {operation}";

    // Single quotes preserve literal arguments in the platform's shell.
    private static string ShellArgument(string argument) => "'" + (OperatingSystem.IsWindows()
        ? argument.Replace("'", "''", StringComparison.Ordinal).Replace("‘", "‘‘", StringComparison.Ordinal).Replace("’", "’’", StringComparison.Ordinal)
        : argument.Replace("'", "'\\''", StringComparison.Ordinal)) + "'";

    private (HealthResponse? Health, string? Refused) ProbeInstall(DaemonEndpoint endpoint, TimeSpan timeout, CancellationToken cancellationToken) =>
        probe is null ? ServingRuntime.Probe(endpoint, cancellationToken, timeout) : (probe(endpoint), null);

    private HealthResponse? AwaitInstalledRuntime(ServicePlan plan, string root, string home, EstateManifest manifest, string endpointFile,
        Func<IReadOnlyList<string>, ServiceCommandResult>? execute, TimeSpan wait)
    {
        string invocation = plan.ServiceInvocation ?? throw new InvalidOperationException("The service plan has no invocation id.");
        if (wait <= TimeSpan.Zero)
            return null;

        using var startup = CancellationTokenSource.CreateLinkedTokenSource(context.CancellationToken);
        startup.CancelAfter(wait);
        var elapsed = Stopwatch.StartNew();
        TimeSpan pollInterval = TimeSpan.FromMilliseconds(200);
        try
        {
            for (TimeSpan remaining = wait; remaining > TimeSpan.Zero; remaining = wait - elapsed.Elapsed)
            {
                startup.Token.ThrowIfCancellationRequested();
                if (DaemonHost.DiscoverServiceAt(endpointFile, invocation) is { VericairnHome: not null } endpoint
                    && LocalRuntimeOwner.CouldServe(endpoint, root, home, manifest) && VericairnHome.SamePath(endpoint.Root, root)
                    && ProbeInstall(endpoint, remaining, startup.Token).Health is { } health && health.Api == ApiVersion.Current
                    && LocalRuntimeOwner.MatchesHealth(endpoint, health, manifest)
                    && IsCurrentEstate(root, manifest)
                    && ServiceOwnership.OwnsProcess(plan, health.ProcessId, execute, startup.Token))
                {
                    remaining = wait - elapsed.Elapsed;
                    if (remaining > TimeSpan.Zero && ProbeInstall(endpoint, remaining, startup.Token).Health is { } confirmed
                        && confirmed.Api == ApiVersion.Current && confirmed.StartedAt == health.StartedAt
                        && LocalRuntimeOwner.MatchesHealth(endpoint, confirmed, manifest)
                        && DaemonHost.DiscoverServiceAt(endpointFile, invocation) == endpoint
                        && IsCurrentEstate(root, manifest) && elapsed.Elapsed < wait)
                    {
                        startup.Token.ThrowIfCancellationRequested();
                        return confirmed;
                    }
                }

                remaining = wait - elapsed.Elapsed;
                if (remaining > TimeSpan.Zero)
                    Task.Delay(remaining < pollInterval ? remaining : pollInterval,
                        startup.Token).GetAwaiter().GetResult();
            }
        }
        catch (OperationCanceledException) when (!context.CancellationToken.IsCancellationRequested && startup.IsCancellationRequested)
        {
            // The startup budget expired before ownership and readiness could be confirmed.
        }

        return null;
    }

    public int RuntimeUninstall(string root, bool json)
    {
        try
        {
            if (!IsEstate(root))
            {
                return context.Fail(NotAnEstate(root));
            }

            ServicePlan plan = ServiceInstaller.PlanHere(root);
            (IReadOnlyList<string> labels, IReadOnlyList<string> log, string? error) = ServiceInstaller.Uninstall(plan, ServiceInstaller.LegacyPlanHere(root));
            if (json)
            {
                context.Output.WriteLine(JsonSerializer.Serialize(new { uninstalled = labels, log }));
            }
            else
            {
                foreach (string line in log)
                {
                    context.Output.WriteLine(line);
                }

                foreach (string label in labels)
                {
                    context.Output.WriteLine($"uninstalled {label}");
                }
            }

            return error is null ? Clean : context.Fail(error);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or PlatformNotSupportedException or System.ComponentModel.Win32Exception)
        {
            return context.Fail(exception.Message);
        }
    }



    /// <summary>Where a daemon started by 'runtime start' writes its output and its failures for an estate on this machine.</summary>
    internal static string DaemonLogPath(string root) => Path.Combine(Path.GetDirectoryName(DaemonHost.EndpointFilePath(root))!, DaemonLogName);

    /// <summary>What the daemon wrote to its log after an offset, quoted briefly for a failed start, or nothing.</summary>
    private static string LogSince(string log, long start)
    {
        try
        {
            using var stream = new FileStream(log, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (stream.Length <= start)
            {
                return string.Empty;
            }

            stream.Seek(start, SeekOrigin.Begin);
            using var reader = new StreamReader(stream);
            string[] lines = reader.ReadToEnd().Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
            string said = string.Join(" ", lines.TakeLast(5).Select(line => line.StartsWith("error: ", StringComparison.Ordinal) ? line["error: ".Length..] : line)).TrimEnd('.', ' ');
            return said.Length == 0 ? string.Empty : ": " + (said.Length > 1000 ? "..." + said[^1000..] : said);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return string.Empty;
        }
    }

    private static PosixSignalRegistration? IgnoreHangup()
    {
        try
        {
            return PosixSignalRegistration.Create(PosixSignal.SIGHUP, context => context.Cancel = true);
        }
        catch (PlatformNotSupportedException)
        {
            return null;
        }
    }

    private void PrintPlan(ServicePlan plan, bool json)
    {
        if (json)
        {
            context.Output.WriteLine(JsonSerializer.Serialize(plan, ProtocolJson.Options));
            return;
        }

        context.Output.WriteLine($"{plan.Platform}: {plan.Label}");
        context.Output.WriteLine($"  home  {plan.VericairnHome}");
        context.Output.WriteLine($"unit {plan.UnitPath}:");
        context.Output.Write(plan.UnitContent);
        foreach (IReadOnlyList<string> command in plan.Install)
        {
            context.Output.WriteLine("install: " + string.Join(' ', command));
        }

        foreach (IReadOnlyList<string> command in plan.Uninstall.Concat(plan.AfterUninstall))
        {
            context.Output.WriteLine("uninstall: " + string.Join(' ', command));
        }
    }
}
