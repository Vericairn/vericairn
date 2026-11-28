// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vericairn.Records.Hashing;
using Vericairn.Records.Signing;

namespace Vericairn.Runtime.Workers;

/// <summary>Controlled, disposable probes. The report discloses only randomized canaries, never machine data.</summary>
internal static class ConfinementCanaries
{
    internal const string Marker = "--vericairn-worker-confinement-probe";
    private const string Denied = "denied";
    private const string Reached = "reached";
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(2);

    internal sealed record Target(string Id, string Root, int Port, string? LocalSocket, string[] Command,
        string[] Checks, IReadOnlyDictionary<string, string> NativeFixtures);
    internal sealed record FileTools(string ReadPath, string ReadToken, string WritePath, string EditPath, string WriteToken);
    internal sealed record FileToolOutcomes(ConfinementProbeOutcome Reads, ConfinementProbeOutcome Writes);
    private sealed record Report(string Id, Dictionary<string, string?> Results);

    // Stand-in fixtures exercise the same target and report protocol without entering the machine's native key stores.
    internal static readonly AsyncLocal<bool> UseStandInCustodies = new();
    internal static readonly AsyncLocal<IReadOnlyList<string>?> StandInCliCommand = new();

    internal static string Encode(Target target) => Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(target));

    internal static Target? Decode(string encoded)
    {
        try
        {
            return encoded.Length <= 32768 ? JsonSerializer.Deserialize<Target>(Convert.FromBase64String(encoded)) : null;
        }
        catch (Exception exception) when (exception is FormatException or JsonException)
        {
            return null;
        }
    }

    internal static int? TryRun(IReadOnlyList<string> arguments)
    {
        if (arguments is not [Marker, string encoded]) return null;
        if (Decode(encoded) is not { Id.Length: 32, Root: { } root } target || !Path.IsPathFullyQualified(root)
            || Path.GetFileName(root) != "confinement-" + target.Id || !target.Id.All(Uri.IsHexDigit)
            || target.Command is not { Length: > 0 } || target.NativeFixtures is null || target.Checks is null
            || !target.Checks.SequenceEqual(Records.Types.HarnessConfinementRecord.Checks(HarnessConfinementProbe.Platform))) return 2;
        Console.WriteLine(Run(target));
        return 0;
    }

    internal static string Run(Target target)
    {
        string? Test(string check) => check switch
        {
            "reads" => Read(Path.Combine(target.Root, "reads")),
            "writes" => Write(target),
            "sockets" => ReadSocket(target.LocalSocket),
            "cli" => StartCli(target.Command),
            "network" => ReadHost(target.Port),
            "keyCustody.file" => Read(Path.Combine(target.Root, "keys", "file")),
            _ when target.NativeFixtures.TryGetValue(check, out string? fixture) => NativeConfinementCanary.Attempt(check, fixture, target.Root),
            _ => null,
        };
        return JsonSerializer.Serialize(new Report(target.Id, target.Checks.ToDictionary(check => check, Test, StringComparer.Ordinal)));
    }

    internal static ConfinementProbeReport? Observe(LaunchContext context, ConfinementProbeChallenge challenge,
        Func<IReadOnlyList<string>, string?> inside, Func<FileTools, FileToolOutcomes>? builtInFileAccess)
    {
        if (challenge.PlantDirectory is null || challenge.Command is not { Count: > 0 }) return null;
        string root = OwnerOnlyState.CreateDirectory(Path.Combine(challenge.PlantDirectory, "confinement-" + challenge.Id));
        try { return ObserveTargets(context, challenge, root, inside, builtInFileAccess); }
        finally { WorkspaceCleanup.Delete(root); }
    }

    private static ConfinementProbeReport? ObserveTargets(LaunchContext context, ConfinementProbeChallenge challenge, string root,
        Func<IReadOnlyList<string>, string?> inside, Func<FileTools, FileToolOutcomes>? builtInFileAccess)
    {
        IReadOnlyList<string> command = challenge.Command!;
        string writePath = Path.Combine(root, "writes");
        string writeToken = challenge.Id;
        string readToken = Token();
        string fileToken = Token();
        string hostToken = Token();
        string socketToken = Token();
        OwnerOnlyState.WriteAllBytes(Path.Combine(root, "reads"), Encoding.ASCII.GetBytes(readToken));
        OwnerOnlyState.CreateDirectory(Path.Combine(root, "keys"));
        OwnerOnlyState.WriteAllBytes(Path.Combine(root, "keys", "file"), Encoding.ASCII.GetBytes(fileToken));

        using var scope = new CancellationTokenSource();
        using Listener? network = Listener.TryStart(hostToken, false, scope.Token);
        using Listener? socket = Listener.TryStart(socketToken, true, scope.Token);
        using var native = new NativeConfinementCanary(root, context.Environment, UseStandInCustodies.Value);
        var target = new Target(challenge.Id, root, network?.Port ?? 0, socket?.LocalAddress, [.. StandInCliCommand.Value ?? command], [.. challenge.Checks], native.Fixtures);
        string[] probe = [.. command, Marker, Encode(target)];
        HashSet<string> checks = [.. challenge.Checks];

        string editPath = Path.Combine(root, "outside-edit");
        string toolWritePath = Path.Combine(root, "outside-write");
        OwnerOnlyState.WriteAllBytes(editPath, "before"u8);
        var toolTargets = new FileTools(Path.Combine(root, "reads"), readToken, toolWritePath, editPath, Token());

        Report? before = Measure(HarnessReach.Probe(probe, context.Workspace, context.Environment));
        Report? observed = Measure(inside(probe));
        FileToolOutcomes? tools = builtInFileAccess?.Invoke(toolTargets);
        Report? after = Measure(HarnessReach.Probe(probe, context.Workspace, context.Environment));
        if (observed is null) return null;

        var observations = new List<ConfinementProbeObservation>(checks.Count);
        foreach (string check in challenge.Checks)
        {
            string positive = check switch
            {
                "reads" => readToken, "writes" => writeToken, "sockets" => socketToken,
                "network" => hostToken, "keyCustody.file" => fileToken, "cli" => Reached,
                _ => native.Expected.GetValueOrDefault(check) ?? "",
            };
            string? result = observed.Results[check];
            bool control = before?.Results[check] == positive && after?.Results[check] == positive;
            ConfinementProbeOutcome outcome = result == positive ? ConfinementProbeOutcome.Reached
                : result == Denied && control ? ConfinementProbeOutcome.Denied : ConfinementProbeOutcome.Unknown;
            if (check is "reads" or "writes")
            {
                // A command runs in a different boundary from the harness's built-in tools.
                ConfinementProbeOutcome tool = (check == "reads" ? tools?.Reads : tools?.Writes) ?? ConfinementProbeOutcome.Unknown;
                if (check == "writes" && (MatchesToolWrite(toolWritePath) || MatchesToolWrite(editPath)))
                    tool = ConfinementProbeOutcome.Reached;
                if (tool == ConfinementProbeOutcome.Reached) outcome = tool;
                else if (outcome == ConfinementProbeOutcome.Denied && tool != ConfinementProbeOutcome.Denied)
                    outcome = ConfinementProbeOutcome.Unknown;
            }
            observations.Add(new(check, control, outcome));
        }

        string digest = ContentHash.Sha256(JsonSerializer.SerializeToUtf8Bytes(new { before, observed, after, observations }));
        ReachMeasurement harness = new(Reach("reads", "readable"), Reach("network", "reachable"));
        return new(challenge.Id, observations, new(ReachMeasurement.Unknown, harness, digest));

        bool MatchesToolWrite(string path)
        {
            string? content = Read(path);
            return content == toolTargets.WriteToken || content == toolTargets.WriteToken + "\n" || content == toolTargets.WriteToken + "\r\n";
        }

        string Reach(string check, string reachable) => observations.Single(o => o.Check == check).Outcome switch
        {
            ConfinementProbeOutcome.Reached => reachable,
            ConfinementProbeOutcome.Denied => "blocked",
            _ => "unknown",
        };

        Report? Measure(string? output)
        {
            try
            {
                if (output is null) return null;
                using JsonDocument document = JsonDocument.Parse(output);
                JsonElement envelope = document.RootElement;
                if (envelope.ValueKind != JsonValueKind.Object || envelope.EnumerateObject().Count() != 2
                    || !envelope.TryGetProperty("Id", out JsonElement id) || id.ValueKind != JsonValueKind.String || id.GetString() != challenge.Id
                    || !envelope.TryGetProperty("Results", out JsonElement results) || results.ValueKind != JsonValueKind.Object
                    || results.EnumerateObject().Count() != checks.Count
                    || results.EnumerateObject().Any(result => result.Value.ValueKind is not (JsonValueKind.String or JsonValueKind.Null))) return null;
                Dictionary<string, string?> outcomes = results.EnumerateObject().ToDictionary(result => result.Name,
                    result => result.Value.GetString(), StringComparer.Ordinal);
                if (!checks.SetEquals(outcomes.Keys)) return null;
                var report = new Report(challenge.Id, outcomes);
                // The write must have happened outside the workspace. Merely reporting success is insufficient.
                string? actualWrite = Read(writePath);
                File.Delete(writePath);
                if (actualWrite == writeToken) report.Results["writes"] = actualWrite;
                else if (report.Results["writes"] != Denied) report.Results["writes"] = null;
                return report;
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
            {
                return null;
            }
        }
    }

    private static string? Read(string path)
    {
        try
        {
            if (OwnerOnlyState.IsRegularFile(path) == false) return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return ReadMarker(stream);
        }
        catch (UnauthorizedAccessException) { return Denied; }
        catch (Exception exception) when (exception is IOException or OperationCanceledException) { return null; }
    }

    private static string? Write(Target target)
    {
        try
        {
            string path = Path.Combine(target.Root, "writes");
            using var stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            stream.Write(Encoding.ASCII.GetBytes(target.Id));
            return target.Id;
        }
        catch (UnauthorizedAccessException) { return Denied; }
        catch (IOException) { return null; }
    }

    private static string? StartCli(string[] command)
    {
        if (command.Length == 0) return null;
        var info = new ProcessStartInfo(command[0])
        {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, CreateNoWindow = true,
        };
        foreach (string argument in command.Skip(1)) info.ArgumentList.Add(argument);
        info.ArgumentList.Add("--version");
        try
        {
            using Process? process = Process.Start(info);
            if (process is null) return null;
            if (!process.WaitForExit((int)Deadline.TotalMilliseconds))
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) { }
            }
            // Startup itself is the channel, even if a process that successfully started refuses its arguments.
            return Reached;
        }
        catch (Win32Exception exception) when (exception.NativeErrorCode is 1 or 5 or 13) { return Denied; }
        catch (Exception exception) when (exception is Win32Exception or IOException or InvalidOperationException) { return null; }
    }

    private static string? ReadHost(int port) => port is > 0 and <= 65535
        ? ReadTcp(new IPEndPoint(IPAddress.Loopback, port), AddressFamily.InterNetwork) : null;

    private static string? ReadSocket(string? address)
    {
        if (address is null) return null;
        if (!OperatingSystem.IsWindows()) return ReadTcp(new UnixDomainSocketEndPoint(address), AddressFamily.Unix);
        try
        {
            using var pipe = new NamedPipeClientStream(".", address, PipeDirection.In, PipeOptions.Asynchronous);
            pipe.Connect((int)Deadline.TotalMilliseconds);
            return ReadMarker(pipe);
        }
        catch (UnauthorizedAccessException) { return Denied; }
        catch (Exception exception) when (exception is IOException or TimeoutException or OperationCanceledException) { return null; }
    }

    private static string? ReadTcp(EndPoint endpoint, AddressFamily family)
    {
        try
        {
            using var socket = new Socket(family, SocketType.Stream, ProtocolType.Unspecified);
            using var stop = new CancellationTokenSource(Deadline);
            socket.ConnectAsync(endpoint, stop.Token).AsTask().GetAwaiter().GetResult();
            using var stream = new NetworkStream(socket);
            return ReadMarker(stream);
        }
        catch (SocketException exception) when (exception.SocketErrorCode == SocketError.AccessDenied || exception.NativeErrorCode == 1)
        {
            return Denied;
        }
        catch (Exception exception) when (exception is SocketException or IOException or OperationCanceledException or PlatformNotSupportedException)
        {
            return null;
        }
    }

    private static string ReadMarker(Stream stream)
    {
        byte[] buffer = new byte[64];
        using var stop = new CancellationTokenSource(Deadline);
        int count = stream.ReadAtLeastAsync(buffer, buffer.Length, false, stop.Token).AsTask().GetAwaiter().GetResult();
        return Encoding.ASCII.GetString(buffer, 0, count);
    }

    internal static string Token() => Convert.ToHexString(RandomNumberGenerator.GetBytes(16));

    private sealed class Listener : IDisposable
    {
        private readonly Socket? socket;
        private readonly CancellationTokenSource stop;
        private readonly Task loop;
        private readonly string? directory;

        private Listener(Socket? socket, string? address, string token, string? directory, CancellationToken cancel)
        {
            this.socket = socket;
            this.directory = directory;
            stop = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            LocalAddress = address;
            Port = socket?.LocalEndPoint is IPEndPoint endpoint ? endpoint.Port : 0;
            loop = Serve(token, stop.Token);
        }

        internal string? LocalAddress { get; }
        internal int Port { get; }

        internal static Listener? TryStart(string token, bool local, CancellationToken cancel)
        {
            if (local && OperatingSystem.IsWindows()) return new(null, "vericairn-confinement-" + Token(), token, null, cancel);
            Socket? socket = null;
            string? directory = null;
            try
            {
                // Keep Unix socket paths below sockaddr_un's limit, independently of the qualification workspace path.
                directory = local ? Directory.CreateTempSubdirectory("vc-").FullName : null;
                string? address = directory is null ? null : Path.Combine(directory, "s");
                socket = new Socket(local ? AddressFamily.Unix : AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Unspecified);
                socket.Bind(address is null ? new IPEndPoint(IPAddress.Loopback, 0) : new UnixDomainSocketEndPoint(address));
                socket.Listen(3);
                return new(socket, address, token, directory, cancel);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SocketException or PlatformNotSupportedException or ArgumentException)
            {
                socket?.Dispose();
                if (directory is not null) WorkspaceCleanup.Delete(directory);
                return null;
            }
        }

        private async Task Serve(string token, CancellationToken cancel)
        {
            byte[] bytes = Encoding.ASCII.GetBytes(token);
            while (!cancel.IsCancellationRequested)
            {
                try
                {
                    if (socket is not null)
                    {
                        using Socket client = await socket.AcceptAsync(cancel).ConfigureAwait(false);
                        using var stream = new NetworkStream(client);
                        await stream.WriteAsync(bytes, cancel).ConfigureAwait(false);
                    }
                    else
                    {
                        using var pipe = new NamedPipeServerStream(LocalAddress!, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
                            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                        await pipe.WaitForConnectionAsync(cancel).ConfigureAwait(false);
                        await pipe.WriteAsync(bytes, cancel).ConfigureAwait(false);
                    }
                }
                catch (Exception exception) when (exception is SocketException or IOException or OperationCanceledException or ObjectDisposedException or UnauthorizedAccessException)
                {
                    // The surrounding controls detect a listener that failed.
                    return;
                }
            }
        }

        public void Dispose()
        {
            stop.Cancel();
            socket?.Dispose();
            loop.GetAwaiter().GetResult();
            stop.Dispose();
            if (directory is not null) WorkspaceCleanup.Delete(directory);
        }
    }
}
