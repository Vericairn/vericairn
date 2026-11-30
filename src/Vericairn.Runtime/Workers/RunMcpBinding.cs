// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using static Vericairn.Runtime.Workers.RunExposure;

namespace Vericairn.Runtime.Workers;

/// <summary>The local worker's capability for one run's MCP server, checked against its intent on every call.</summary>
public sealed record RunMcpBinding(string Run, string Principal, string Device)
{
    /// <summary>The local transport header. Its value is a capability and is never retained in a record.</summary>
    public const string Header = "Vericairn-Run-Mcp";
    internal const string TicketVariable = "VERICAIRN_RUN_MCP_TICKET";

    private sealed record Binding(string Run, string Principal, string Device, byte[] Proof);

    private static string BindingFile(RunDirectory directory) => Path.Combine(directory.Path, "mcp-binding.json");
    internal static string TicketFile(RunDirectory directory) => Path.Combine(directory.Path, "mcp-ticket");

    internal static void RemoveTicket(string estate, string run)
    {
        try { File.Delete(TicketFile(new RunDirectory(estate, run))); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // Filesystem failure cannot undo a written settlement. Authentication also checks the settled run.
        }
    }

    internal static string? SelectDevice(EstateModel model, string principal)
    {
        IReadOnlyList<IDeviceKeyStore> stores = DeviceKeyStores.All();
        return model.Current("device").Where(device => EstateModel.BodyString(device, "purpose") == "run"
                && EstateModel.BodyString(device, "principal") == principal && SignatureChecks.IsAdmitted(model, device)
                && EstateModel.BodyString(device, "presence") != "required")
            .Select(device => model.Chain(device)[0]).Order(StringComparer.Ordinal)
            .FirstOrDefault(identity => stores.Any(store => store.Has(identity)));
    }

    internal static void Create(RunDirectory directory, string run, string principal, string device)
    {
        WorkerConfigurationStore.CreateOwnerDirectory(directory.Path);
        byte[] random = RandomNumberGenerator.GetBytes(32);
        string ticket = run + "." + Convert.ToHexStringLower(random);
        var binding = new Binding(run, principal, device, SHA256.HashData(random));
        OwnerOnlyState.WriteAllBytes(BindingFile(directory), JsonSerializer.SerializeToUtf8Bytes(binding, ProtocolJson.Options));
        OwnerOnlyState.WriteAllBytes(TicketFile(directory), Encoding.ASCII.GetBytes(ticket));
    }

    internal static string ReadBrief(RunDirectory directory, AgentRuns.Run run)
    {
        byte[] bytes = File.ReadAllBytes(directory.BriefFile);
        string hash = ContentHash.Sha256(bytes);
        if (!Items(Child(run.Intent.Body, "evidence")).Any(item => Text(item, "hash") == hash))
            throw new UnauthorizedAccessException("The retained brief does not match the run's intent.");
        return Encoding.UTF8.GetString(bytes);
    }

    internal static JsonElement[] Sources(RunDirectory directory, AgentRuns.Run run)
    {
        using var brief = JsonDocument.Parse(File.ReadAllBytes(directory.ContextFile));
        JsonElement context = Child(brief.RootElement, "context");
        JsonElement payload = Child(context, "payload");
        string? expected = Text(Child(run.Intent.Body, "execution"), "contextPackage");
        if (expected is null || payload.ValueKind != JsonValueKind.Object
            || expected != ContentHash.Sha256(CanonicalJson.SerializePrettyUtf8(payload)))
            throw new UnauthorizedAccessException("The retained brief does not match the run's intent.");
        return Items(Child(Child(Child(payload, "manifest"), "content"), "sources")).Select(source => source.Clone()).ToArray();
    }

    internal static bool OwnWrite(RunDirectory directory, string id, string? hash = null)
    {
        if (!Ulid.IsValid(id)) return false;
        try
        {
            string path = Path.Combine(directory.Path, "mcp-writes", id);
            return File.Exists(path) && OwnerOnlyState.IsOwnRegularFile(path) != false && new FileInfo(path).Length == 71
                && (hash is null || File.ReadAllText(path) == hash);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static void KeepWrite(RunDirectory directory, RecordWritten record)
    {
        string parent = OwnerOnlyState.CreateDirectory(Path.Combine(directory.Path, "mcp-writes"));
        OwnerOnlyState.WriteAllBytes(Path.Combine(parent, record.Id), Encoding.ASCII.GetBytes(record.Hash));
    }

    internal static bool PinnedRecord(RunDirectory directory, AgentRuns.Run run, string id, string? hash = null) =>
        Sources(directory, run).Any(source => Text(source, "kind") == "record" && Text(source, "id") == id
            && (hash is null || Text(source, "hash") == hash));

    internal static bool PinnedOriginal(RunDirectory directory, AgentRuns.Run run, string pin) =>
        Sources(directory, run).Any(source => Text(source, "pin") == pin);

    internal static bool Triage(AgentRuns.Run run) => Child(Child(run.Intent.Body, "execution"), "triage").ValueKind == JsonValueKind.True;
    internal static bool BriefOnly(AgentRuns.Run run) => Text(Child(run.Intent.Body, "execution"), "recordReach") == "brief";

    internal static string? ReadTicket()
    {
        if (Environment.GetEnvironmentVariable(TicketVariable) is not string path) return null;
        if (!PrivateFile(path) || new FileInfo(path).Length != 91)
            throw new UnauthorizedAccessException("The run MCP ticket is unavailable.");
        return File.ReadAllText(path);
    }

    private static bool PrivateFile(string path) => OwnerOnlyState.IsOwnRegularFile(path) != false
        && (OperatingSystem.IsWindows() || File.GetUnixFileMode(path) == OwnerOnlyState.FileMode);

    internal static (RunMcpBinding Binding, AgentRuns.Run Run)? Authenticate(EstateModel model, string estate, string ticket)
    {
        if (ticket.Length != 91 || ticket[26] != '.' || !Ulid.IsValid(ticket[..26])) return null;
        byte[] token;
        try { token = Convert.FromHexString(ticket.AsSpan(27)); }
        catch (FormatException) { return null; }

        var directory = new RunDirectory(estate, ticket[..26]);
        try
        {
            string path = BindingFile(directory);
            if (!PrivateFile(path) || new FileInfo(path).Length > 1024) return null;
            Binding? stored = JsonSerializer.Deserialize<Binding>(File.ReadAllBytes(path), ProtocolJson.Options);
            if (stored is null || stored.Run != ticket[..26] || stored.Proof is not { Length: 32 }
                || !CryptographicOperations.FixedTimeEquals(stored.Proof, SHA256.HashData(token))) return null;
            if (directory.Read()?.ExitedAt is not null) return null;
            AgentRuns.Run? run = AgentRuns.All(model).FirstOrDefault(candidate => candidate.Id == stored.Run);
            if (run is null || !run.InFlight || run.Principal != stored.Principal
                || Text(Child(Child(run.Intent.Body, "execution"), "exposure"), "runDevice") != stored.Device)
                return null;
            RecordEnvelope? device = model.Current("device").SingleOrDefault(revision => model.Chain(revision)[0] == stored.Device);
            if (device is null || EstateModel.BodyString(device, "principal") != stored.Principal || EstateModel.BodyString(device, "purpose") != "run"
                || EstateModel.BodyString(device, "presence") == "required" || !SignatureChecks.IsAdmitted(model, device)) return null;
            return (new(stored.Run, stored.Principal, stored.Device), run);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException)
        {
            return null;
        }
    }
}
