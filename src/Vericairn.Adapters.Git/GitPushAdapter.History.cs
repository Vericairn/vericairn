// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text;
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

                List<PushedCommit> commits = IncludeHistoryText(control, advertised.Keys);
                IncludeNonCommitObjects(control);
                SecretScan secrets = history.ScanHistory(control, digest);
                if (ChangedObject(advertised, Observe()) is { } moved)
                    throw new ProviderRefusedException($"The remote refs changed during the whole-history scan for object {moved}. Run the history scan again.");
                return new RepositoryHistoryScan(digest, secrets, commits);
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

    private List<PushedCommit> IncludeHistoryText(string control, IEnumerable<string> names)
    {
        string[] commits = HistoryRead(Invoke(control, ["rev-list", "--all"], textRun)).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var messages = new List<PushedCommit>(commits.Length);
        const string MetadataRef = "refs/vericairn/history-text";
        using GitHardening hardening = Harden();
        using GitBlobBatch? source = commits.Length == 0 ? null : GitBlobBatch.Start(Local(control, hardening, ["cat-file", "--batch"]));
        using var input = new FileStream(Path.Combine(control, "history-text"), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            4096, FileOptions.DeleteOnClose);
        var paths = new List<string>();
        foreach (string candidate in commits)
        {
            string commit = candidate.TrimEnd('\r');
            if (!Patterns.Commit.IsMatch(commit)) throw new ProviderRefusedException(HistoryError);
            if (source is null || GitCommitText.Read(source, commit) is not { } text)
                throw new ProviderRefusedException($"Git could not read the complete metadata for commit {commit}. Check that commit on the remote, then run the history scan again.");

            Blob("message-" + commit, text.Message.Span);
            Blob("author-name-" + commit, text.AuthorName.Span);
            Blob("author-address-" + commit, text.AuthorAddress.Span);
            Blob("committer-name-" + commit, text.CommitterName.Span);
            Blob("committer-address-" + commit, text.CommitterAddress.Span);
            messages.Add(new(commit, text.MessageEncoding.GetString(text.Message.Span)));
        }

        foreach (string name in names.Where(IsNamedBranchOrTag))
            Blob("ref-" + paths.Count.ToString(CultureInfo.InvariantCulture), Encoding.UTF8.GetBytes(name));

        if (paths.Count == 0) return messages;

        // A disposable root presents each field as an added file to the same diff scanner, with the same rules, as repository files.
        // Fast-import writes the blobs and the tree in one isolated process. Its length-delimited data is byte-for-byte source data.
        Write($"commit {MetadataRef}\ncommitter Vericairn <history@example.invalid> 0 +0000\ndata 0\n\n");
        for (int index = 0; index < paths.Count; index++)
            Write("M 100644 :" + (index + 1).ToString(CultureInfo.InvariantCulture) + " " + paths[index] + "\n");
        Write("\ndone\n");
        input.Position = 0;
        if (GitFileSource.Run(Local(control, hardening, ["fast-import", "--quiet", "--done"]), out _, input) != 0)
            throw new ProviderRefusedException("Git could not prepare the advertised metadata for scanning. Check the temporary directory and run the history scan again.");
        return messages;

        void Blob(string path, ReadOnlySpan<byte> bytes)
        {
            paths.Add(path);
            Write("blob\nmark :" + paths.Count.ToString(CultureInfo.InvariantCulture) + "\ndata " + bytes.Length.ToString(CultureInfo.InvariantCulture) + "\n");
            input.Write(bytes);
            input.WriteByte((byte)'\n');
        }

        void Write(string command) => input.Write(Encoding.ASCII.GetBytes(command));

        static bool IsNamedBranchOrTag(string name) =>
            name.StartsWith("refs/heads/", StringComparison.Ordinal) || name.StartsWith("refs/tags/", StringComparison.Ordinal);
    }

    private void IncludeNonCommitObjects(string control)
    {
        // A diff scan walks commit trees. Put standalone trees, blobs and annotated tag contents in an additional disposable root
        // so the same scanner also covers objects reachable through refs that cannot supply a commit diff of their own.
        var entries = new SortedDictionary<string, string>(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string type, string id) in ReadRefRows(HistoryRead(Invoke(control, ["for-each-ref", "--format=%(objectname)%09%(objecttype)"]))))
            IncludeHistoryObject(control, type, id, entries, seen);
        if (entries.Count == 0) return;

        const string ExtraObjects = "refs/vericairn/non-commit-objects";
        string input = string.Concat(entries.Select(entry => entry.Value + "\t" + entry.Key + "\n"));
        if (WorkspaceGitCommand.RunWithInput(control, out string tree, TimeSpan.FromMinutes(2), input, "mktree") != 0
            || !Patterns.Commit.IsMatch(tree.Trim()))
            throw new ProviderRefusedException(HistoryError);
        string root = HistoryRead(Invoke(control, ["-c", "user.name=Vericairn", "-c", "user.email=history@example.invalid", "-c", "commit.gpgsign=false",
            "commit-tree", tree.Trim(), "-m", "Objects advertised outside commit history"])).Trim();
        if (!Patterns.Commit.IsMatch(root)) throw new ProviderRefusedException(HistoryError);
        _ = HistoryRead(Invoke(control, ["update-ref", ExtraObjects, root]));
    }

    private void IncludeHistoryObject(string control, string type, string id, SortedDictionary<string, string> entries, HashSet<string> seen)
    {
        while (type == "tag" && seen.Add(id))
        {
            using GitHardening hardening = Harden();
            if (GitFileSource.Run(Local(control, hardening, ["cat-file", "tag", id]), out byte[] bytes) != 0)
                throw UnreadableObject(id);
            int end = Array.IndexOf(bytes, (byte)'\n');
            if (end != "object ".Length + id.Length || !bytes.AsSpan(0, "object ".Length).SequenceEqual("object "u8))
                throw UnreadableObject(id);
            string tagged = Encoding.ASCII.GetString(bytes.AsSpan("object ".Length, id.Length));
            if (!Patterns.Commit.IsMatch(tagged)) throw UnreadableObject(id);

            string path = Path.Combine(control, "history-tag");
            File.WriteAllBytes(path, bytes);
            string blob = HistoryRead(Invoke(control, ["hash-object", "-w", "--no-filters", "--", path])).Trim();
            File.Delete(path);
            if (!Patterns.Commit.IsMatch(blob)) throw UnreadableObject(id);
            entries.Add("tag-" + id, "100644 blob " + blob);
            id = tagged;
            ProcessResult target = Invoke(control, ["cat-file", "-t", id]);
            if (target is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 }) throw UnreadableObject(id);
            type = target.StandardOutput.Trim();
        }

        if (type is "tag" or "commit" || !seen.Add(id)) return;
        entries.Add(type + "-" + id, type switch
        {
            "blob" => "100644 blob " + id,
            "tree" => "040000 tree " + id,
            _ => throw UnreadableObject(id),
        });
    }

    private static ProviderRefusedException UnreadableObject(string id) =>
        new($"Git could not read advertised object {id}. Verify that the object is intact on the remote and run the history scan again.");

    private static string HistoryRead(ProcessResult result) => result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }
        ? result.StandardOutput : throw new ProviderRefusedException(HistoryError);
}
