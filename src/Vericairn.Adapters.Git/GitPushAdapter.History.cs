// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text;
using Vericairn.Protocol;
using Vericairn.Records.Hashing;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Adapters.Git;

public sealed partial class GitPushAdapter
{
    private const string HistoryRefs = "refs/vericairn/history/";
    private const string HistoryRemote = "vericairn-history";
    private const string HistoryError = "Git could not establish a complete snapshot of the remote's advertised history. Check the remote and run the history scan again.";

    private sealed record SnapshotRef(string Original, string Id, string Local);

    /// <inheritdoc />
    public string ObserveHistory(string remote) => ObserveHistory(remote, allowSsh: false);

    /// <inheritdoc />
    string IRepositoryHistoryAdapter.ObserveGuardHistory(string boundRemote) => ObserveHistory(boundRemote, allowSsh: true);

    private string ObserveHistory(string remote, bool allowSsh) => WithRemoteRepository(remote, (control, protocol, settings) =>
        RefDigest(AdvertisedRefs(RunRemote(control, protocol, settings, ["ls-remote", "--", remote]))), allowSsh);

    /// <inheritdoc />
    public RepositoryHistoryScan ScanHistory(string directory, string remote, ISecretScanner scanner)
    {
        if (scanner is not IHistorySecretScanner history)
            throw new ProviderRefusedException("The secret scanner does not support whole-history scans.");

        try
        {
            return WithRemoteRepository(remote, (control, protocol, settings) =>
            {
                SortedDictionary<string, string> Observe() => AdvertisedRefs(RunRemote(control, protocol, settings, ["ls-remote", "--", remote]));
                SortedDictionary<string, string> advertised = Observe();
                string digest = RefDigest(advertised);
                if (advertised.Count > 0)
                {
                    SnapshotRef[] snapshot = ConfigureSnapshot(control, advertised);
                    string shallowClone = HistoryRead(Invoke(directory, ["rev-parse", "--is-shallow-repository"])).Trim();
                    // A shallow or partial object store can advertise commits whose history or blobs are absent.
                    // The isolated fetch must get those objects directly from the remote.
                    if (shallowClone == "false")
                    {
                        string objects = Objects(directory);
                        string packs = Path.Combine(objects, "pack");
                        if (!Directory.Exists(packs) || !Directory.EnumerateFiles(packs, "*.promisor").Any())
                            BorrowObjects(control, objects);
                    }
                    else if (shallowClone != "true") throw new ProviderRefusedException(HistoryError);

                    ProcessResult fetched = RunRemote(control, protocol, settings, ["-c", "remote." + HistoryRemote + ".url=" + remote,
                        "fetch", "--no-tags", "--no-recurse-submodules", "--no-write-fetch-head", "--no-auto-gc", "--update-shallow", "--", HistoryRemote]);
                    if (fetched is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 })
                    {
                        if (ChangedObject(advertised, Observe()) is { } changed) throw SnapshotChanged(changed);
                        if (snapshot.All(reference => reference.Id == snapshot[0].Id)) throw SnapshotChanged(snapshot[0].Id);
                        throw new ProviderRefusedException(HistoryError);
                    }

                    // Compare the installed refs with the observation before reading. A different snapshot must never be recorded as this one.
                    VerifySnapshot(control, snapshot);
                }

                var commits = new List<PushedCommit>();
                var policyText = new List<HistoryScanText>();
                GitHistoryScanLocations locations = IncludeHistoryText(control, advertised, commits, policyText);
                IReadOnlyList<HistoryScanFinding> findings = [];
                SecretScan secrets = history is GitleaksScanner gitleaks
                    ? gitleaks.ScanHistory(control, digest, locations, out findings)
                    : history.ScanHistory(control, digest);
                if (ChangedObject(advertised, Observe()) is { } moved)
                    throw new ProviderRefusedException($"The remote refs changed during the whole-history scan for object {moved}. Run the history scan again.");
                return new RepositoryHistoryScan(digest, secrets, commits) { Findings = findings, PolicyText = policyText };
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new ProviderRefusedException(HistoryError, error);
        }
    }

    private static SnapshotRef[] ConfigureSnapshot(string control, SortedDictionary<string, string> advertised)
    {
        // Each advertised name has a different, filesystem-safe local name, even when two names differ only by case.
        SnapshotRef[] snapshot = [.. advertised.Select((reference, index) =>
            new SnapshotRef(reference.Key, reference.Value, HistoryRefs + index.ToString("D8", CultureInfo.InvariantCulture)))];
        var configuration = new StringBuilder("\n[remote \"" + HistoryRemote + "\"]\n");
        foreach (SnapshotRef reference in snapshot)
        {
            // Git does not permit backslashes in refnames. Quote the remaining character special to git config.
            configuration.Append("\tfetch = \"+").Append(reference.Original.Replace("\"", "\\\"", StringComparison.Ordinal))
                .Append(':').Append(reference.Local).Append("\"\n");
        }

        File.AppendAllText(Path.Combine(control, "config"), configuration.ToString());
        return snapshot;
    }

    private static void BorrowObjects(string control, string objects)
    {
        if (objects.Contains('\n', StringComparison.Ordinal) || objects.Contains('\r', StringComparison.Ordinal))
            throw new ProviderRefusedException(HistoryError);
        string info = Path.Combine(control, "objects", "info");
        Directory.CreateDirectory(info);
        File.WriteAllText(Path.Combine(info, "alternates"), (OperatingSystem.IsWindows() ? objects.Replace('\\', '/') : objects) + "\n");
    }

    private static SortedDictionary<string, string> AdvertisedRefs(ProcessResult result)
    {
        var refs = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var peeled = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string name, string id) in ReadRefRows(HistoryRead(result)))
        {
            if (name == "HEAD" || name.StartsWith("refs/", StringComparison.Ordinal) && !name.EndsWith("^{}", StringComparison.Ordinal))
            {
                if (!refs.TryAdd(name, id)) throw RefAdvertisementProblem(id, "a duplicate ref");
            }
            else if (name.StartsWith("refs/", StringComparison.Ordinal) && name.EndsWith("^{}", StringComparison.Ordinal))
            {
                if (!peeled.TryAdd(name[..^3], id)) throw RefAdvertisementProblem(id, "a duplicate peeled ref");
            }
            else
            {
                throw RefAdvertisementProblem(id, "an unsupported ref name");
            }
        }

        // A peeled tag line is derived from its tag object, whose own id is included in the digest and verified when fetched.
        foreach ((string name, string id) in peeled)
            if (!refs.ContainsKey(name)) throw RefAdvertisementProblem(id, "a peeled ref without its tag");
        return refs;
    }

    private static ProviderRefusedException RefAdvertisementProblem(string id, string cause) =>
        new($"Git's advertisement contains {cause} for object {id}. Check the corresponding ref on the remote and run the history scan again.");

    private static IEnumerable<(string Name, string Id)> ReadRefRows(string output)
    {
        if (output.Length == 0) yield break;
        if (!output.EndsWith('\n')) throw new ProviderRefusedException(HistoryError);
        foreach (string row in output[..^1].Split('\n'))
        {
            string[] fields = row.TrimEnd('\r').Split('\t');
            if (!Patterns.Commit.IsMatch(fields[0])) throw new ProviderRefusedException(HistoryError);
            if (fields.Length != 2 || fields[1].Length == 0
                || fields[1].Any(c => char.IsControl(c) || c is '\uFFFD' or '\\' or ':' or '*' or '?' or '[' or '~' or ' '))
                throw new ProviderRefusedException($"Git could not read the advertised name for object {fields[0]}. Check the ref at that object on the remote and run the history scan again.");
            yield return (fields[1], fields[0]);
        }
    }

    private static string RefDigest(SortedDictionary<string, string> refs) => ContentHash.Sha256(Encoding.UTF8.GetBytes(
        "vericairn.remote-refs/1\n" + string.Concat(refs.Select(pair => pair.Value + "\t" + pair.Key + "\n"))));

    private static string? ChangedObject(SortedDictionary<string, string> before, SortedDictionary<string, string> after) =>
        before.FirstOrDefault(pair => after.GetValueOrDefault(pair.Key) != pair.Value).Value
        ?? after.FirstOrDefault(pair => !before.ContainsKey(pair.Key)).Value;

    private static ProviderRefusedException SnapshotChanged(string id) =>
        new($"Git could not establish a complete snapshot for advertised object {id}. Check that the ref is available on the remote and run the history scan again.");

    private void VerifySnapshot(string control, SnapshotRef[] snapshot)
    {
        if (HistoryRead(Invoke(control, ["rev-parse", "--is-shallow-repository"])).Trim() != "false")
        {
            string? boundary = File.ReadLines(Path.Combine(control, "shallow")).FirstOrDefault();
            string commit = boundary is not null && Patterns.Commit.IsMatch(boundary) ? boundary : snapshot[0].Id;
            throw new ProviderRefusedException($"The remote advertised a shallow history at {commit}. Restore the remote's complete history and run the history scan again.");
        }

        var fetched = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach ((string name, string id) in ReadRefRows(HistoryRead(Invoke(control, ["for-each-ref", "--format=%(objectname)%09%(refname)"]))))
            if (!fetched.TryAdd(name, id)) throw SnapshotChanged(id);

        foreach (SnapshotRef reference in snapshot)
            if (!fetched.Remove(reference.Local, out string? id) || id != reference.Id) throw SnapshotChanged(reference.Id);
        if (fetched.Count != 0) throw SnapshotChanged(fetched.First().Value);
    }

    private GitHistoryScanLocations IncludeHistoryText(string control, SortedDictionary<string, string> advertised,
        List<PushedCommit> commits, List<HistoryScanText> policyText)
    {
        const string MetadataRef = "refs/vericairn/history-text";
        string[] candidates = HistoryRead(Invoke(control, ["rev-list", "--all"], textRun)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var commitIds = new HashSet<string>(StringComparer.Ordinal);
        var treeIds = new HashSet<string>(StringComparer.Ordinal);
        var names = new HashSet<byte[]>(HistoryNameComparer.Instance).GetAlternateLookup<ReadOnlySpan<byte>>();
        var otherIds = new HashSet<string>(StringComparer.Ordinal);
        var standalone = new Dictionary<string, string>(StringComparer.Ordinal);
        var fields = new List<GitHistorySource>();
        var marks = new List<string>();
        if (advertised.Count == 0) return new(null, fields, commitIds, standalone);

        using GitHardening hardening = Harden();
        using GitBlobBatch source = GitBlobBatch.Start(Local(control, hardening, ["cat-file", "--batch"]))
            ?? throw new ProviderRefusedException("Git could not start reading the advertised objects. Check the Git installation and run the history scan again.");
        using var input = new FileStream(Path.Combine(control, "history-text"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            4096, FileOptions.DeleteOnClose);

        foreach (string candidate in candidates)
        {
            string commit = candidate.TrimEnd('\r');
            if (!Patterns.Commit.IsMatch(commit) || !commitIds.Add(commit)) throw new ProviderRefusedException(HistoryError);
            if (GitCommitText.Read(source, commit) is not { } text)
                throw new ProviderRefusedException($"Git could not read the complete metadata for commit {commit}. Check that commit on the remote, then run the history scan again.");

            IncludeMergedTagPolicyText(commit, text.Header.Span, policyText);
            Blob(new(commit, "message"), text.Message.Span);
            Blob(new(commit, "header", text.Author, text.Committer), text.Header.Span);
            commits.Add(new(commit, text.MessageEncoding.GetString(text.Message.Span)));
            IncludeTreeNames(text.Tree, commit);
        }

        foreach ((string name, string id) in advertised)
        {
            Blob(new(id, "ref name"), Encoding.UTF8.GetBytes(name));
            if (name.StartsWith("refs/heads/", StringComparison.Ordinal) || name.StartsWith("refs/tags/", StringComparison.Ordinal))
                policyText.Add(new(id, "ref name", name));
        }

        // A diff scan walks commit trees. Also read names, tagged text, blobs and standalone trees advertised without a commit.
        foreach ((string type, string id) in ReadRefRows(HistoryRead(Invoke(control, ["for-each-ref", "--format=%(objectname)%09%(objecttype)"]))))
            IncludeObject(type, id);

        // A disposable root presents each field as an added file to the same diff scanner as repository files.
        // Numeric paths identify the fields without including their text. Sharding keeps the import's directories small.
        Write($"commit {MetadataRef}\ncommitter Vericairn <history@example.invalid> 0 +0000\ndata 0\n\n");
        for (int index = 0; index < marks.Count; index++)
            Write("M 100644 " + marks[index] + " " + GitHistoryScanLocations.MetadataPath(index) + "\n");
        Write("\ndone\n");
        input.Position = 0;
        int code = GitFileSource.Run(Local(control, hardening, ["fast-import", "--quiet", "--done"]), out _, input, out bool timedOut);
        if (timedOut)
            throw new ProviderRefusedException("Git timed out while importing the advertised metadata for scanning. Check whether temporary storage on the runtime's machine is slow or busy. If the import keeps timing out, report the timeout.");
        if (code != 0)
        {
            string cause = code < 0 ? "could not run to completion" : $"failed with exit status {code}";
            throw new ProviderRefusedException($"Git {cause} while importing the advertised metadata for scanning. Check the Git installation and the runtime's temporary storage before retrying.");
        }

        string metadataCommit = HistoryRead(Invoke(control, ["rev-parse", "--verify", MetadataRef])).Trim();
        if (!Patterns.Commit.IsMatch(metadataCommit)) throw new ProviderRefusedException(HistoryError);
        return new(metadataCommit, fields, commitIds, standalone);

        void Blob(GitHistorySource field, ReadOnlySpan<byte> bytes)
        {
            fields.Add(field);
            string mark = ":" + fields.Count.ToString(CultureInfo.InvariantCulture);
            marks.Add(mark);
            Write("blob\nmark " + mark + "\ndata " + bytes.Length.ToString(CultureInfo.InvariantCulture) + "\n");
            input.Write(bytes);
            input.WriteByte((byte)'\n');
        }

        void Write(string command) => input.Write(Encoding.ASCII.GetBytes(command));

        void IncludeTreeNames(string root, string objectId)
        {
            if (!treeIds.Add(root)) return;
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.TryPop(out string? tree))
            {
                if (source.ReadTree(tree) is not { } bytes) throw UnreadableObject(tree);
                int idBytes = tree.Length / 2;
                ReadOnlySpan<byte> entries = bytes;
                while (!entries.IsEmpty)
                {
                    int nameStart = entries.IndexOf((byte)' ') + 1;
                    int nameEnd = entries.IndexOf((byte)0);
                    if (nameStart <= 1 || nameEnd <= nameStart || entries.Length - nameEnd - 1 < idBytes)
                        throw UnreadableObject(tree);
                    ReadOnlySpan<byte> mode = entries[..(nameStart - 1)];
                    bool folder = mode.SequenceEqual("40000"u8) || mode.SequenceEqual("040000"u8);
                    // The first tree entry with these exact bytes supplies the finding's original object and kind.
                    // Later trees still need their child objects visited, but contribute only names we have not scanned.
                    ReadOnlySpan<byte> name = entries[nameStart..nameEnd];
                    if (names.Add(name))
                        Blob(new(objectId, folder ? "folder name" : "file name"), name);
                    if (folder)
                    {
                        string child = Convert.ToHexStringLower(entries.Slice(nameEnd + 1, idBytes));
                        if (treeIds.Add(child)) pending.Push(child);
                    }

                    entries = entries[(nameEnd + 1 + idBytes)..];
                }
            }
        }

        void IncludeObject(string type, string id)
        {
            while (type != "commit" && otherIds.Add(id))
            {
                switch (type)
                {
                    case "tag":
                        if (source.ReadTag(id) is not { } bytes) throw UnreadableObject(id);
                        int targetEnd = bytes.AsSpan().IndexOf((byte)'\n');
                        int split = bytes.AsSpan().IndexOf("\n\n"u8);
                        if (targetEnd != "object ".Length + id.Length || !bytes.AsSpan().StartsWith("object "u8) || split < targetEnd)
                            throw UnreadableObject(id);
                        string targetId = Encoding.ASCII.GetString(bytes, "object ".Length, id.Length);
                        if (!Patterns.Commit.IsMatch(targetId)) throw UnreadableObject(id);

                        ReadOnlySpan<byte> header = bytes.AsSpan(0, split + 1);
                        ReadOnlySpan<byte> message = bytes.AsSpan(split + 2);
                        Blob(new(id, "header", TaggerLocation(header)), header);
                        Blob(new(id, "message"), message);
                        IncludeTagPolicyText(id, header, message, policyText);
                        id = targetId;
                        ProcessResult target = Invoke(control, ["cat-file", "-t", id]);
                        if (target is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 }) throw UnreadableObject(id);
                        type = target.StandardOutput.Trim();
                        break;
                    case "blob":
                        fields.Add(new(id, "content"));
                        marks.Add(id);
                        return;
                    case "tree":
                        IncludeTreeNames(id, id);
                        IncludeStandaloneTree(id);
                        return;
                    default:
                        throw UnreadableObject(id);
                }
            }
        }

        void IncludeStandaloneTree(string tree)
        {
            // The tree's own paths stay in Git. Only the disposable commit id leaves the diff scanner.
            string root = HistoryRead(Invoke(control, ["-c", "user.name=Vericairn", "-c", "user.email=history@example.invalid",
                "-c", "commit.gpgsign=false", "commit-tree", tree, "-m", "Tree advertised outside commit history"])).Trim();
            if (!Patterns.Commit.IsMatch(root)) throw UnreadableObject(tree);
            standalone.Add(root, tree);
            _ = HistoryRead(Invoke(control, ["update-ref", "refs/vericairn/history-trees/" + tree, root]));
        }
    }

    private sealed class HistoryNameComparer : IEqualityComparer<byte[]>, IAlternateEqualityComparer<ReadOnlySpan<byte>, byte[]>
    {
        internal static readonly HistoryNameComparer Instance = new();

        // Compare Git's bytes directly. Decoding can map different names to the same string.
        public byte[] Create(ReadOnlySpan<byte> name) => name.ToArray();

        public bool Equals(ReadOnlySpan<byte> name, byte[] other) => name.SequenceEqual(other);

        public bool Equals(byte[]? name, byte[]? other) => name is null ? other is null : other is not null && name.AsSpan().SequenceEqual(other);

        public int GetHashCode(byte[] name) => GetHashCode(name.AsSpan());

        public int GetHashCode(ReadOnlySpan<byte> name)
        {
            var hash = new HashCode();
            hash.AddBytes(name);
            return hash.ToHashCode();
        }
    }

    private static void IncludeMergedTagPolicyText(string commit, ReadOnlySpan<byte> header, List<HistoryScanText> policyText)
    {
        // Git embeds the signed tag as a mergetag header, with one space prefixed to each continuation line.
        ReadOnlySpan<byte> marker = "\nmergetag "u8;
        int start;
        while ((start = header.IndexOf(marker)) >= 0)
        {
            header = header[(start + marker.Length)..];
            int end = header.IndexOf((byte)'\n');
            if (end < 0) return;
            while (end + 1 < header.Length && header[end + 1] == (byte)' ')
            {
                int next = header[(end + 2)..].IndexOf((byte)'\n');
                if (next < 0) break;
                end += next + 2;
            }

            ReadOnlySpan<byte> tag = header[..(end + 1)];
            ReadOnlySpan<byte> separator = "\n \n"u8;
            int split = tag.IndexOf(separator);
            if (split >= 0)
            {
                ReadOnlySpan<byte> message = tag[(split + separator.Length)..];
                if (message.StartsWith(" "u8)) message = message[1..];
                IncludeTagPolicyText(commit, tag[..(split + 1)], message, policyText, embedded: true);
            }
            header = header[end..];
        }
    }

    private static void IncludeTagPolicyText(string objectId, ReadOnlySpan<byte> header, ReadOnlySpan<byte> message,
        List<HistoryScanText> policyText, bool embedded = false)
    {
        ReadOnlySpan<byte> marker = embedded ? "\n tag "u8 : "\ntag "u8;
        int nameStart = header.IndexOf(marker);
        if (nameStart >= 0)
        {
            ReadOnlySpan<byte> name = header[(nameStart + marker.Length)..];
            int nameEnd = name.IndexOf((byte)'\n');
            if (nameEnd >= 0) name = name[..nameEnd];
            policyText.Add(new(objectId, "tag name", Encoding.UTF8.GetString(name)));
        }

        string text = Encoding.UTF8.GetString(message);
        if (embedded) text = text.Replace("\n ", "\n", StringComparison.Ordinal);
        policyText.Add(new(objectId, "message", text));
    }

    private static GitIdentityLocation? TaggerLocation(ReadOnlySpan<byte> header)
    {
        int line = 0;
        while (!header.IsEmpty)
        {
            int end = header.IndexOf((byte)'\n');
            if (end < 0) break;
            line++;
            if (header.StartsWith("tagger "u8)) return GitIdentityLocation.Read(header[..end], "tagger ".Length, line);
            header = header[(end + 1)..];
        }

        return null;
    }

    private static ProviderRefusedException UnreadableObject(string id) =>
        new($"Git could not read advertised object {id}. Verify that the object is intact on the remote and run the history scan again.");

    private static string HistoryRead(ProcessResult result) => result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }
        ? result.StandardOutput : throw new ProviderRefusedException(HistoryError);
}
