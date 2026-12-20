// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Processes;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;
using DirectoryHandle = Vericairn.Records.Processes.RegularFileHandle.OpenedDirectory;

namespace Vericairn.Runtime.Store;

/// <summary>
/// An install's own observations, beside the clone's live store and outside its working tree.
/// Only an observing command publishes a receipt and admits its exact bytes to the local index.
/// </summary>
internal sealed class ObservationReceipts
{
    private const string StoreName = "observation-receipts";
    private const string IndexName = "members";
    private const int MaxReceiptBytes = 1024 * 1024;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly string root;
    private readonly string estate;
    private readonly string home;
    private readonly string parent;

    internal ObservationReceipts(string root, string estate, string profile, string home)
    {
        this.root = root;
        this.estate = estate;
        this.home = home;
        parent = Path.GetDirectoryName(EstateLocations.LiveStorePath(root, estate, profile, home))!;
    }

    private string DirectoryPath => Path.Combine(parent, StoreName);
    internal string IndexPath => Path.Combine(DirectoryPath, IndexName);
    internal string ReceiptPath(RecordReference record) => Path.Combine(DirectoryPath, ReceiptName(record));

    private sealed record Receipt(RecordReference Record, RecordReference Subject, DateTimeOffset ObservedAt, JsonElement Body);

    internal void Remember(RecordReference record, RecordReference subject, DateTimeOffset observedAt, JsonElement body)
    {
        if (!Ulid.IsValid(estate) || !Pinned(record) || !Pinned(subject) || body.ValueKind != JsonValueKind.Object || observedAt == default)
            throw new IOException("An observation receipt requires the exact recorded observation and subject.");

        byte[] receipt = CanonicalJson.SerializeUtf8(JsonSerializer.SerializeToElement(new Receipt(record, subject, observedAt.ToUniversalTime(), body), Json));
        if (receipt.Length > MaxReceiptBytes) throw new IOException("The observation receipt exceeds its size limit.");

        try
        {
            using DirectoryHandle baseDirectory = OpenParent();
            using DirectoryHandle state = OpenPrivate(baseDirectory, parent, StoreName, write: true);
            using DirectoryHandle index = OpenPrivate(state, DirectoryPath, IndexName, write: true);
            PublishOnce(state, DirectoryPath, ReceiptName(record), receipt);
            // A stop before this publication leaves a receipt payload that has never been admitted.
            PublishOnce(index, IndexPath, record.Id, Membership(state, receipt));
        }
        catch (ProviderRefusedException error)
        {
            throw new IOException("The runtime could not establish that its observations are kept outside run workspaces.", error);
        }
    }

    internal DateTimeOffset? Matches(RecordEnvelope record)
    {
        if (!Ulid.IsValid(estate) || !Pinned(record.Reference) || record.DeclaredHash != record.ComputedHash || record.Subject is not { } subject || !Pinned(subject)
            || !Directory.Exists(IndexPath))
            return null;

        try
        {
            using DirectoryHandle baseDirectory = OpenParent();
            using DirectoryHandle state = OpenPrivate(baseDirectory, parent, StoreName, write: false);
            using DirectoryHandle index = OpenPrivate(state, DirectoryPath, IndexName, write: false);
            byte[] expected = Read(index, IndexPath, record.Id, ContentHash.TextLength);
            byte[] bytes = Read(state, DirectoryPath, ReceiptName(record.Reference), MaxReceiptBytes);
            if (!Membership(state, bytes).AsSpan().SequenceEqual(expected)) return null;

            using JsonDocument parsed = CanonicalJson.Parse(bytes);
            Receipt? receipt = parsed.Deserialize<Receipt>(Json);
            return receipt is not null && receipt.Record == record.Reference && receipt.Subject == subject
                && receipt.ObservedAt != default
                && CanonicalJson.Serialize(receipt.Body) == CanonicalJson.Serialize(record.Body)
                ? receipt.ObservedAt : null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or CanonicalJsonException or JsonException or ProviderRefusedException)
        {
            return null;
        }
    }

    private DirectoryHandle OpenParent()
    {
        string state = VericairnHome.CanonicalIdentity(DirectoryPath);
        if (Overlaps(state, VericairnHome.CanonicalIdentity(root))
            || Overlaps(state, VericairnHome.CanonicalIdentity(Path.Combine(home, "estates", estate, "workspaces")))
            || new WorkerConfigurationStore(home).ReadWorkspaceRoot() is string workspaces && Overlaps(state, workspaces))
            throw new IOException("Observation receipts must be kept outside the estate and run workspaces.");

        // Use the owner-only home as the Unix trust boundary. The volume that contains it may
        // allow shared directory names. The home and each name inside it must be private.
        DirectoryHandle directory = RegularFileHandle.OpenUnredirectedRoot(home, windowsRelativeEntries: true);
        try
        {
            RequirePrivateUnix(directory);
            foreach (string leaf in Path.GetRelativePath(home, parent).Split(Path.DirectorySeparatorChar))
            {
                directory = directory.OpenDirectory(leaf, retainParent: true);
                RequirePrivateUnix(directory);
            }
            return directory;
        }
        catch
        {
            directory.Dispose();
            throw;
        }
    }

    private static void RequirePrivateUnix(DirectoryHandle directory)
    {
        if (!OperatingSystem.IsWindows() && !directory.IsPrivateUnixDirectory())
            throw new IOException("The runtime's observation receipts require owner-only directories.");
    }

    private static DirectoryHandle OpenPrivate(DirectoryHandle parentDirectory, string parentPath, string leaf, bool write)
    {
        string path = Path.Combine(parentPath, leaf);
        if (OperatingSystem.IsWindows() && write && !parentDirectory.HasEntry(leaf))
            CreatePrivateWindowsDirectory(path);

        DirectoryHandle folder = write && !OperatingSystem.IsWindows()
            ? parentDirectory.OpenOrCreateDirectory(leaf, OwnerOnlyState.DirectoryMode)
            : parentDirectory.OpenDirectory(leaf);
        try
        {
            bool ownerOnly = OperatingSystem.IsWindows()
                ? WorkerConfigurationStore.HasOwnerOnlyPermissions(path, isDirectory: true)
                : folder.IsPrivateUnixDirectory();
            if (!ownerOnly) throw new IOException("The runtime's observation receipts require owner-only directories.");
            return folder;
        }
        catch
        {
            folder.Dispose();
            throw;
        }
    }

    [SupportedOSPlatform("windows")]
    private static void CreatePrivateWindowsDirectory(string path)
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent();
        SecurityIdentifier owner = identity.User ?? throw new IOException("The runtime's observation receipt owner could not be established.");
        var access = new DirectorySecurity();
        access.SetOwner(owner);
        access.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        access.AddAccessRule(new FileSystemAccessRule(owner, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        // Apply the ACL at creation. A preexisting entry still has to pass the anchored open
        // and ACL checks. Never change its security by reopening its path.
        new DirectoryInfo(path).Create(access);
    }

    private byte[] Membership(DirectoryHandle state, byte[] receipt)
    {
        // The anchored directory identity changes when a store is copied. The payload hash pins
        // the record, subject, observed time, and full body as one unit.
        string digest = ContentHash.Sha256(receipt);
        byte[] scope = CanonicalJson.SerializeUtf8(JsonSerializer.SerializeToElement(new
        {
            directory = state.Identity,
            estate,
            clone = VericairnHome.CanonicalIdentity(root),
            home = VericairnHome.CanonicalIdentity(home),
            digest,
        }));
        return Encoding.ASCII.GetBytes(ContentHash.Sha256(scope));
    }

    private static byte[] Read(DirectoryHandle directory, string directoryPath, string leaf, int limit)
    {
        using var handle = directory.OpenFile(leaf, directory.Classify(leaf), out int mode);
        string path = Path.Combine(directoryPath, leaf);
        bool ownerOnly = OperatingSystem.IsWindows()
            ? WorkerConfigurationStore.HasOwnerOnlyPermissions(path, isDirectory: false)
            : (mode & 0xfff) == (int)OwnerOnlyState.FileMode && OwnerOnlyState.IsOwnRegularFile(path) is not false;
        if (!ownerOnly) throw new IOException("An observation receipt file is not owner-only.");
        using var stream = new FileStream(handle, FileAccess.Read);
        long length = stream.Length;
        if (length <= 0 || length > limit) throw new IOException("An observation receipt file has an invalid size.");
        byte[] bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new IOException("An observation receipt file changed while it was read.");
        return bytes;
    }

    private static void PublishOnce(DirectoryHandle directory, string directoryPath, string leaf, byte[] bytes)
    {
        if (directory.HasEntry(leaf))
        {
            RequireSameBytes();
            return;
        }

        string pending = Guid.NewGuid().ToString("N") + ".pending";
        string? identity = null;
        try
        {
            using (FileStream stream = OperatingSystem.IsWindows()
                ? WorkerConfigurationStore.CreateOwnerFile(Path.Combine(directoryPath, pending))
                : new FileStream(directory.CreateFile(pending, OwnerOnlyState.FileMode, exactMode: true), FileAccess.Write))
            {
                identity = RegularFileHandle.Identity(stream.SafeFileHandle);
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            try { directory.Move(pending, directory, leaf, overwrite: false, sourceIdentity: identity); }
            catch (IOException) when (directory.HasEntry(leaf)) { RequireSameBytes(); }
        }
        finally
        {
            if (identity is not null && directory.HasEntry(pending)) directory.Remove(pending, identity);
        }

        void RequireSameBytes()
        {
            if (!Read(directory, directoryPath, leaf, bytes.Length).AsSpan().SequenceEqual(bytes))
                throw new IOException("An observation receipt with that identity already has different local bytes.");
        }
    }

    private static bool Pinned(RecordReference reference) => Ulid.IsValid(reference.Id) && ContentHash.IsValid(reference.Hash);
    private static string ReceiptName(RecordReference reference)
    {
        if (!Pinned(reference)) throw new ArgumentException("An observation receipt names an exact record.", nameof(reference));
        return reference.Id + ".json";
    }

    private static bool Overlaps(string left, string right) => Contains(left, right) || Contains(right, left);

    private static bool Contains(string directory, string path)
    {
        StringComparison comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return path.Equals(directory, comparison)
            || path.StartsWith(Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar, comparison);
    }
}
