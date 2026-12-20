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
    private const string HistoryHead = "refs/vericairn/remote-head";
    private const string HistoryError = "Git could not establish a complete snapshot of the remote's advertised history.";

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
                    BorrowObjects(control, Objects(directory));
                    string[] refspecs = advertised.ContainsKey("HEAD")
                        ? ["+refs/*:" + HistoryRefs + "*", "+HEAD:" + HistoryHead]
                        : ["+refs/*:" + HistoryRefs + "*"];
                    _ = HistoryRead(RunRemote(control, protocol, settings, ["-c", "core.longpaths=true", "fetch", "--no-tags",
                        "--no-recurse-submodules", "--no-write-fetch-head", "--no-auto-gc", "--", remote, .. refspecs]));
                }

                // Compare the installed refs with the observation before reading. A different snapshot must never be recorded as this one.
                VerifySnapshot(control, advertised);
                List<PushedCommit> commits = HistoryMessages(control);
                IncludeNonCommitObjects(control);
                SecretScan secrets = history.ScanHistory(control, digest);
                if (digest != RefDigest(Observe()))
                    throw new ProviderRefusedException("The remote refs changed during the whole-history scan. Run the scan again.");
                return new RepositoryHistoryScan(digest, secrets, commits);
            });
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            throw new ProviderRefusedException(HistoryError, error);
        }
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
        var peeled = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string name, string id) in ReadRefRows(HistoryRead(result)))
        {
            if (name == "HEAD" || name.StartsWith("refs/", StringComparison.Ordinal) && !name.EndsWith("^{}", StringComparison.Ordinal))
            {
                if (!refs.TryAdd(name, id)) throw new ProviderRefusedException(HistoryError);
            }
            else if (!name.StartsWith("refs/", StringComparison.Ordinal) || !name.EndsWith("^{}", StringComparison.Ordinal) || !peeled.Add(name[..^3]))
            {
                throw new ProviderRefusedException(HistoryError);
            }
        }

        // A peeled tag line is derived from its tag object, whose own id is included in the digest and verified when fetched.
        if (peeled.Any(name => !refs.ContainsKey(name))) throw new ProviderRefusedException(HistoryError);
        return refs;
    }

    private static IEnumerable<(string Name, string Id)> ReadRefRows(string output)
    {
        if (output.Length == 0) yield break;
        if (!output.EndsWith('\n')) throw new ProviderRefusedException(HistoryError);
        foreach (string row in output[..^1].Split('\n'))
        {
            string[] fields = row.TrimEnd('\r').Split('\t');
            if (fields.Length != 2 || !Patterns.Commit.IsMatch(fields[0]) || fields[1].Length == 0
                || fields[1].Any(c => char.IsControl(c) || c == '\uFFFD'))
                throw new ProviderRefusedException(HistoryError);
            yield return (fields[1], fields[0]);
        }
    }

    private static string RefDigest(SortedDictionary<string, string> refs) => ContentHash.Sha256(Encoding.UTF8.GetBytes(
        "vericairn.remote-refs/1\n" + string.Concat(refs.Select(pair => pair.Value + "\t" + pair.Key + "\n"))));

    private void VerifySnapshot(string control, SortedDictionary<string, string> advertised)
    {
        var fetched = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach ((string name, string id) in ReadRefRows(HistoryRead(Invoke(control, ["for-each-ref", "--format=%(objectname)%09%(refname)"]))))
        {
            string? source = name == HistoryHead ? "HEAD" : name.StartsWith(HistoryRefs, StringComparison.Ordinal) ? "refs/" + name[HistoryRefs.Length..] : null;
            if (source is null || !fetched.TryAdd(source, id)) throw new ProviderRefusedException(HistoryError);
        }
        if (!advertised.SequenceEqual(fetched)) throw new ProviderRefusedException(HistoryError);
        if (HistoryRead(Invoke(control, ["rev-parse", "--is-shallow-repository"])).Trim() != "false")
            throw new ProviderRefusedException("The remote advertised a shallow history. A whole-history scan requires complete history.");
    }

    private List<PushedCommit> HistoryMessages(string control)
    {
        string output = HistoryRead(Invoke(control, ["-c", "i18n.logOutputEncoding=UTF-8", "log", "--all", "--no-show-signature", "--no-mailmap",
            "--no-notes", "-z", "--format=%H%n%B"], textRun));
        var commits = new List<PushedCommit>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (string entry in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            int split = entry.IndexOf('\n', StringComparison.Ordinal);
            if (split < 0 || !Patterns.Commit.IsMatch(entry[..split]) || !seen.Add(entry[..split]))
                throw new ProviderRefusedException(HistoryError);
            if (entry.Contains('\uFFFD', StringComparison.Ordinal))
                throw new ProviderRefusedException("An advertised commit message could not be read as UTF-8.");
            commits.Add(new(entry[..split], entry[(split + 1)..]));
        }

        string count = HistoryRead(Invoke(control, ["rev-list", "--count", "--all"])).Trim();
        if (count != commits.Count.ToString(CultureInfo.InvariantCulture)) throw new ProviderRefusedException(HistoryError);
        // Git's pretty formatter treats a NUL in a commit as the end of its text. Check the underlying objects before trusting it.
        foreach (PushedCommit[] batch in commits.Chunk(256))
        {
            string input = string.Concat(batch.Select(commit => commit.Commit + "\n"));
            if (WorkspaceGitCommand.RunWithInput(control, out string raw, TimeSpan.FromMinutes(2), input,
                    "--no-replace-objects", "cat-file", "--batch") != 0 || raw.Contains('\0', StringComparison.Ordinal))
                throw new ProviderRefusedException("An advertised commit contains unreadable message data.");
        }
        return commits;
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
                throw new ProviderRefusedException(HistoryError);
            int end = Array.IndexOf(bytes, (byte)'\n');
            if (end != "object ".Length + id.Length || !bytes.AsSpan(0, "object ".Length).SequenceEqual("object "u8))
                throw new ProviderRefusedException(HistoryError);
            string tagged = Encoding.ASCII.GetString(bytes.AsSpan("object ".Length, id.Length));
            if (!Patterns.Commit.IsMatch(tagged)) throw new ProviderRefusedException(HistoryError);

            string path = Path.Combine(control, "history-tag");
            File.WriteAllBytes(path, bytes);
            string blob = HistoryRead(Invoke(control, ["hash-object", "-w", "--no-filters", "--", path])).Trim();
            File.Delete(path);
            if (!Patterns.Commit.IsMatch(blob)) throw new ProviderRefusedException(HistoryError);
            entries.Add("tag-" + id, "100644 blob " + blob);
            id = tagged;
            type = HistoryRead(Invoke(control, ["cat-file", "-t", id])).Trim();
        }

        if (type is "tag" or "commit" || !seen.Add(id)) return;
        entries.Add(type + "-" + id, type switch
        {
            "blob" => "100644 blob " + id,
            "tree" => "040000 tree " + id,
            _ => throw new ProviderRefusedException(HistoryError),
        });
    }

    private static string HistoryRead(ProcessResult result) => result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }
        ? result.StandardOutput : throw new ProviderRefusedException(HistoryError);
}
