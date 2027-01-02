// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Vericairn.Adapters.Git;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// FIX-250: the scan of an outgoing range reads the message, author and committer of each commit that the push carries, as the scan of a
/// whole history does. Until 0.9.7 it read the patches alone, so a credential in one of these texts was pushed after a scan that passed.
/// Each case scans real commits of a repository made for it with the installed gitleaks. Skipped without one.
/// </summary>
public sealed class OutgoingCommitTextScanTests : IDisposable
{
    private const string Branch = "work/change";
    private const string Person = "Test <test@example.invalid> 1790000000 +0000";

    private readonly string root = Path.Combine(Path.GetTempPath(), "vericairn-commit-texts-" + Guid.NewGuid().ToString("N"));

    private string Work => Path.Combine(root, "work");

    private string Remote => Path.Combine(root, "remote.git");

    [Theory]
    [InlineData("message", false)]
    [InlineData("message", true)]
    [InlineData("author name", false)]
    [InlineData("author name", true)]
    [InlineData("author address", false)]
    [InlineData("author address", true)]
    [InlineData("committer name", false)]
    [InlineData("committer name", true)]
    [InlineData("committer address", false)]
    [InlineData("committer address", true)]
    [InlineData("message in another encoding", false)]
    [InlineData("message in another encoding", true)]
    [InlineData("message with bytes that are no text", false)]
    [InlineData("message with bytes that are no text", true)]
    [InlineData("merge commit's message", false)]
    [InlineData("merge commit's message", true)]
    [InlineData("root commit's message", false)]
    [InlineData("root commit's message", true)]
    [InlineData("older commit's message", false)]
    [InlineData("older commit's message", true)]
    [InlineData("extra header", false)]
    [InlineData("line before the author", false)]
    [InlineData("merged signed tag", false)]
    [InlineData("merged tag's object line", false)]
    public void ACredentialInACommitsTextRefusesThePushAsOneInAFileDoes(string place, bool guarded)
    {
        string basis = Start();
        string material = SecretScanConfigurationTests.Token();
        string clean = Commit([basis], "Clean change");
        string head = place switch
        {
            "message" => Commit([basis], "Add the setting " + material + "\n"),
            "author name" => Commit([basis], "Change", author: $"{material} <test@example.invalid> 1790000000 +0000"),
            "author address" => Commit([basis], "Change", author: $"Test <{material}@example.invalid> 1790000000 +0000"),
            "committer name" => Commit([basis], "Change", committer: $"{material} <test@example.invalid> 1790000000 +0000"),
            "committer address" => Commit([basis], "Change", committer: $"Test <{material}@example.invalid> 1790000000 +0000"),
            "message in another encoding" => Commit([basis], [(byte)'R', 0xe9, (byte)'v', (byte)'\n', .. Encoding.ASCII.GetBytes(material + "\n")], header: "encoding ISO-8859-1"),
            "message with bytes that are no text" => Commit([basis], [0xff, 0xfe, 0x80, 0x01, (byte)'\n', .. Encoding.ASCII.GetBytes(material + "\n")]),
            "merge commit's message" => Commit([clean, Commit([basis], "Other side")], "Merge the other side\n\n" + material + "\n"),
            "root commit's message" => Commit([clean, Commit([], "First import " + material + "\n")], "Take in the import"),
            "older commit's message" => Commit([Commit([basis], "Older " + material + "\n")], "Newer change"),
            "extra header" => Commit([basis], "Change", header: "fixture-review " + material),
            "line before the author" => Commit([basis + "\nfixture-review " + material], "Change", Git(Work, "rev-parse", basis + "^{tree}")),
            "merged tag's object line" => Commit([clean, basis], "Merge a signed tag", header: "mergetag object " + basis + " " + material + "\n type commit\n tag held\n tagger " + Person + "\n \n Tagged"),
            _ => Commit([clean, basis], "Merge a signed tag", header: "mergetag object " + basis + "\n type commit\n tag held\n tagger " + Person + "\n \n " + material),
        };

        // A file with the same material sets the expected answer: the same code and words, and the same facts in the record.
        string file = Commit([basis], "Change", Tree("settings.txt", "credential = " + material + "\n"));
        if (guarded)
        {
            GuardRefusedException expected = Assert.Throws<GuardRefusedException>(() => Judge(file));
            GuardRefusedException refused = Assert.Throws<GuardRefusedException>(() => Judge(head));
            Assert.Equal("guard.scan", refused.Code);
            Assert.Equal(expected.Message.Replace(file, head, StringComparison.Ordinal), refused.Message);
            Assert.DoesNotContain(material, refused.ToString(), StringComparison.Ordinal);
            return;
        }

        (ChangeResponse asFile, JsonElement fileScan, _) = Push(file);
        (ChangeResponse response, JsonElement scan, string kept) = Push(head);
        Assert.False(response.Ok);
        Assert.Equal((asFile.Status, asFile.Message), (response.Status, response.Message));
        Assert.Equal("findings", scan.GetProperty("verdict").GetString());
        Assert.Equal(1, scan.GetProperty("findingCount").GetInt32());
        Assert.Equal(basis + ".." + head, scan.GetProperty("range").GetString());
        Assert.Equal(fileScan.GetProperty("version").GetString(), scan.GetProperty("version").GetString());
        Assert.Equal(fileScan.EnumerateObject().Select(member => member.Name), scan.EnumerateObject().Select(member => member.Name));
        Assert.DoesNotContain(material, kept, StringComparison.Ordinal);
        Assert.Empty(Git(Remote, "for-each-ref", "refs/heads/work"));
    }

    // Git writes an address between brackets, and most rules do not accept a bracket as a credential's end. Each kind of credential stands
    // in a commit of its own and is pushed on its own, since one that is found would hold the others too.
    [Theory]
    [InlineData("author", false, false)]
    [InlineData("author", false, true)]
    [InlineData("author", true, false)]
    [InlineData("author", true, true)]
    [InlineData("committer", false, false)]
    [InlineData("committer", false, true)]
    [InlineData("committer", true, false)]
    [InlineData("committer", true, true)]
    [InlineData("Co-authored-by", false, false)]
    [InlineData("Co-authored-by", false, true)]
    [InlineData("Co-authored-by", true, false)]
    [InlineData("Co-authored-by", true, true)]
    public void ACredentialInAPersonsAddressRefusesThePushWhateverEndItsRuleNeeds(string person, bool beforeAtSign, bool guarded)
    {
        string basis = Start();
        using var f = Open();
        var log = new List<string>();
        f.Service.ChangeLog = log.Add;
        var outcomes = new List<string>();
        var expected = new List<string>();
        foreach ((string rule, string value) in MadeUpCredentials.OfEveryKind())
        {
            string named = $"Test <{(beforeAtSign ? value + "@example.invalid" : value)}>";
            string head = person switch
            {
                "author" => Commit([basis], "Change", author: named + " 1790000000 +0000"),
                "committer" => Commit([basis], "Change", committer: named + " 1790000000 +0000"),
                _ => Commit([basis], $"Change\n\n{person}: {named}\n"),
            };
            if (guarded)
            {
                expected.Add(rule + " guard.scan");
                try
                {
                    Judge(f, head);
                    outcomes.Add(rule + " admitted");
                }
                catch (GuardRefusedException refused)
                {
                    outcomes.Add(rule + " " + refused.Code);
                    Assert.DoesNotContain(value, refused.ToString(), StringComparison.Ordinal);
                }
                continue;
            }

            // A branch of its own, so that a kind that is pushed leaves the next one's push as it is.
            CheckOut(head, "work/" + rule);
            ChangeResponse response = f.Service.ExerciseCheckedPush(new(f.Product, "work/" + rule, head, f.Estate.OperatorId));
            EstateModel model = f.Service.Session.Load();
            RecordEnvelope record = model.Latest(model.ById[response.Operation!.Id]);
            JsonElement scan = record.Body.GetProperty("scan");
            expected.Add(rule + " refused, findings 1");
            outcomes.Add($"{rule} {(response.Ok ? "pushed" : "refused")}, {scan.GetProperty("verdict").GetString()} {scan.GetProperty("findingCount").GetInt32()}");
            Assert.DoesNotContain(value, JsonSerializer.Serialize(response) + record.Body.GetRawText() + string.Join('\n', log), StringComparison.Ordinal);
        }
        Assert.Equal(expected, outcomes);
        Assert.Empty(Git(Remote, "for-each-ref", "refs/heads/work"));
    }

    // FIX-277: the allowance for the words true, false and null passes one of them alone, and no credential that holds one.
    [Theory]
    [InlineData("a file", false)]
    [InlineData("a file", true)]
    [InlineData("a message", false)]
    [InlineData("a message", true)]
    public void ACredentialThatHoldsAWordOfAnAllowanceRefusesThePush(string place, bool guarded)
    {
        string basis = Start();
        using var f = Open();
        var expected = new List<string>();
        var outcomes = new List<string>();
        foreach ((string rule, string held, string text) in MadeUpCredentials.HoldingAWord())
        {
            string kind = rule + ", " + held;
            string head = place == "a file" ? Commit([basis], "Change", Tree("settings.txt", text + "\n")) : Commit([basis], "Change\n\n" + text + "\n");
            if (guarded)
            {
                expected.Add(kind + ": guard.scan");
                string answer = "admitted";
                try { Judge(f, head); }
                catch (GuardRefusedException refused) { answer = refused.Code; }
                outcomes.Add(kind + ": " + answer);
                continue;
            }

            // A branch of its own, so that one that is pushed leaves the next push as it is.
            string branch = "work/" + kind.Replace(", ", "-", StringComparison.Ordinal).Replace(' ', '-');
            CheckOut(head, branch);
            ChangeResponse response = f.Service.ExerciseCheckedPush(new(f.Product, branch, head, f.Estate.OperatorId));
            EstateModel model = f.Service.Session.Load();
            JsonElement scan = model.Latest(model.ById[response.Operation!.Id]).Body.GetProperty("scan");
            expected.Add(kind + ": refused, findings 1");
            outcomes.Add($"{kind}: {(response.Ok ? "pushed" : "refused")}, {scan.GetProperty("verdict").GetString()} {scan.GetProperty("findingCount").GetInt32()}");
        }
        Assert.Equal(expected, outcomes);
        Assert.Empty(Git(Remote, "for-each-ref", "refs/heads/work"));
    }

    [Theory]
    [InlineData("true")]
    [InlineData("False")]
    [InlineData("NULL")]
    public void AWordAloneStillPassesInAFileAndInAMessage(string word)
    {
        string basis = Start();
        string text = $"widget_token = {word}\npassword: \"{word}\"\napi_key = '{word}'\n";
        string head = Commit([basis], "Change\n\n" + text, Tree("settings.txt", text));
        Assert.Empty(Judge(head));
        (ChangeResponse response, JsonElement scan, _) = Push(head);
        Assert.True(response.Ok, response.Message);
        Assert.Equal(("passed", 0), (scan.GetProperty("verdict").GetString(), scan.GetProperty("findingCount").GetInt32()));
    }

    [Theory]
    [InlineData("one commit")]
    [InlineData("empty message")]
    [InlineData("message in another encoding")]
    [InlineData("merge commit")]
    [InlineData("root commit")]
    [InlineData("an author whose name is a token rule's keyword")]
    [InlineData("a merged tag whose tagger's name is that keyword")]
    public void ACleanRangePassesThroughTheGuardAndTheCheckedPush(string range)
    {
        string basis = Start();
        string first = Commit([basis], "Clean change", Tree("notes.txt", "A plain note.\n"));
        string head = range switch
        {
            "one commit" => first,
            "empty message" => Commit([basis], ""),
            "message in another encoding" => Commit([basis], [(byte)'R', 0xe9, (byte)'v', (byte)'\n'], header: "encoding ISO-8859-1"),
            "merge commit" => Commit([first, Commit([basis], "Other side")], "Merge the other side"),
            // The rule finds any bare commit id beside its keyword (FIX-168), and a header begins with the ids of its tree and parents.
            "an author whose name is a token rule's keyword" => Commit([first], "Change", author: "Sourcegraph <batch-changes@example.invalid> 1790000000 +0000"),
            "a merged tag whose tagger's name is that keyword" => Commit([first, basis], "Merge a signed tag",
                header: "mergetag object " + basis + "\n type commit\n tag held\n tagger Sourcegraph <batch-changes@example.invalid> 1790000000 +0000\n \n Tagged"),
            _ => Commit([first, Commit([], "First import")], "Take in the import"),
        };

        Assert.Empty(Judge(head));
        (ChangeResponse response, JsonElement scan, _) = Push(head);
        Assert.True(response.Ok, response.Message);
        Assert.Equal("passed", scan.GetProperty("verdict").GetString());
        Assert.Equal(0, scan.GetProperty("findingCount").GetInt32());
        Assert.EndsWith("; rules " + GitleaksScanner.ConfigurationHash, scan.GetProperty("version").GetString(), StringComparison.Ordinal);
        Assert.Equal(head, Git(Remote, "rev-parse", "refs/heads/" + Branch));
    }

    // The guard names the head it judged, so it says what to do about a finding in a message or an author. The range can hold commits
    // that a plain push already took to the remote branch, and those are never rewritten.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TheGuardsRefusalSaysWhatToDoAboutAMessageOrAnAuthor(bool pushed)
    {
        string basis = Start();
        string first = Commit([basis], "First change");
        if (pushed) Git(Work, "push", "--quiet", "--", Remote, first + ":refs/heads/" + Branch);
        string head = Commit([first], "Add " + SecretScanConfigurationTests.Token());
        GuardRefusedException refused = Assert.Throws<GuardRefusedException>(() => Judge(head, pushed ? first : null));
        Assert.Equal($"Commit `{head}` could not pass the required secret scan. The scan found a possible secret in the covered range. "
            + "Review its files and each commit's message, author and committer. If the secret is in a message or an author, change that commit before it is pushed."
            + (pushed ? " If the remote branch already holds the commit, revoke the credential first, then push the corrected commits on a new branch." : ""), refused.Message);
    }

    [Fact]
    public void FindingsInAFileAndInATextAreCountedTogether()
    {
        string basis = Start();
        string head = Commit([basis], "Add " + SecretScanConfigurationTests.Token(), Tree("settings.txt", "credential = " + SecretScanConfigurationTests.Token() + "\n"));
        SecretScan scan = Scan(basis, head);
        Assert.Equal(("findings", 2), (scan.Verdict, scan.FindingCount));
    }

    // The target already holds the commit, so the push does not carry it and nobody can change it. A push that continues an earlier one
    // and takes in the newer target has such a commit between its base and its head.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ACommitThatTheTargetHoldsRefusesNothing(bool takenIn)
    {
        string basis = Start();
        string first = Commit([basis], "First change");
        string held = Commit([basis], "Landed with " + SecretScanConfigurationTests.Token());
        if (takenIn)
        {
            Assert.True(Push(first).Response.Ok);
            Git(Work, "push", "--quiet", "--", Remote, held + ":refs/heads/main");
            string merged = Commit([first, held], "Take in main");
            SecretScan continued = Scan(first, merged, held);
            Assert.Equal((first + ".." + merged, "passed", 0), (continued.Range, continued.Verdict, continued.FindingCount));
            Assert.Equal(held, Git(Work, "rev-list", "--no-merges", merged, "^" + first));
            Assert.Empty(Judge(merged, first));
            return;
        }

        Git(Work, "push", "--quiet", "--", Remote, held + ":refs/heads/main");
        string head = Commit([held], "Change after it");
        Assert.Empty(Judge(head));
        Assert.True(Push(head).Response.Ok);
    }

    // The allowance for inventory lines and the one for a release basis's revisions are in force for the files of the same push, and the
    // recorded version names them. A message or an author that holds the same line or revision is found.
    [Theory]
    [InlineData("inventory", "message")]
    [InlineData("inventory", "author name")]
    [InlineData("release basis", "message")]
    [InlineData("release basis", "author name")]
    public void AnAllowanceForAFileNeverHoldsForAMessageOrAnAuthor(string allowance, string place)
    {
        string basis = Start();
        string text = allowance == "inventory" ? SecretScanConfigurationTests.InventoryLines()[1]
            : "DocumentSourceGraph.cs " + ReleaseBasisEvidenceFixture.Revisions[0];
        byte[] content = allowance == "inventory" ? Encoding.UTF8.GetBytes(text + "\n") : ReleaseBasisEvidenceFixture.Basis(40);
        string files = Commit([basis], "Add an object", Tree(ReleaseBasisEvidenceFixture.ObjectPath(content), content));
        SecretScan allowed = Scan(basis, files);
        Assert.Equal(("passed", 0), (allowed.Verdict, allowed.FindingCount));
        if (allowance == "inventory") Assert.EndsWith("; rules " + GitleaksScanner.ConfigurationHash, allowed.Version, StringComparison.Ordinal);
        else Assert.DoesNotContain(GitleaksScanner.ConfigurationHash, allowed.Version, StringComparison.Ordinal);

        string head = place == "message" ? Commit([files], text + "\n")
            : Commit([files], "Change", author: text + " <test@example.invalid> 1790000000 +0000");
        SecretScan found = Scan(basis, head);
        Assert.Equal("findings", found.Verdict);
        Assert.True(found.FindingCount >= 1);
        Assert.Equal(allowed.Version, found.Version);
    }

    // Git stores such a commit and pushes it, and its message or its author cannot be read whole.
    [Theory]
    [InlineData("a zero byte in the message")]
    [InlineData("an author without an address")]
    [InlineData("no author")]
    public void ACommitWhoseTextCannotBeReadWholeLeavesTheScanIncomplete(string damage)
    {
        string basis = Start();
        string head = damage switch
        {
            "a zero byte in the message" => Commit([basis], [(byte)'A', 0, .. Encoding.ASCII.GetBytes(SecretScanConfigurationTests.Token() + "\n")]),
            "an author without an address" => Commit([basis], "Change", author: "Test 1790000000 +0000"),
            _ => Commit([basis], "Change", author: ""),
        };
        SecretScan scan = Scan(basis, head);
        Assert.Equal(("incomplete", (int?)null), (scan.Verdict, scan.FindingCount));
        Assert.False(scan.Passed(new(Branch, "main", head, basis, null, basis)));
    }

    // Whatever the scan's end, the clone keeps every ref, object, setting and file as it was, and the scan's own folder is gone.
    [Theory]
    [InlineData("passes", "passed")]
    [InlineData("finds a credential", "findings")]
    [InlineData("cannot read a text", "incomplete")]
    [InlineData("cannot store the texts", "incomplete")]
    [InlineData("is canceled before it reads the texts", "incomplete")]
    [InlineData("is canceled while gitleaks reads the texts", "incomplete")]
    [InlineData("cannot be read by gitleaks", "incomplete")]
    public void TheScanLeavesTheCloneAsItWasAndNothingOfItsOwn(string end, string verdict)
    {
        string basis = Start();
        string head = end switch
        {
            "finds a credential" => Commit([basis], SecretScanConfigurationTests.Token()),
            "cannot read a text" => Commit([basis], [0]),
            _ => Commit([basis], "Clean change"),
        };
        CheckOut(head);
        SortedDictionary<string, string> before = Files(Work);
        string? folder = null;
        bool read = false;
        using var cancel = new CancellationTokenSource();
        SecretScan scan = PushGuardCancellation.Run(() => Scan(basis, head, beside: info =>
        {
            folder ??= Path.GetDirectoryName(info.WorkingDirectory)!;
            bool listed = info.ArgumentList.Contains("^" + basis);
            string texts = Path.Combine(folder, "texts");
            if (listed && end == "cannot store the texts")
            {
                // The import's ref needs a folder of this name.
                Directory.CreateDirectory(Path.Combine(texts, "refs"));
                File.WriteAllText(Path.Combine(texts, "refs", "vericairn"), string.Empty);
            }
            if (listed && end == "is canceled before it reads the texts") return cancel.Cancel;
            if (info.FileName == "git" || !info.Environment.TryGetValue("GIT_DIR", out string? directory) || directory != texts) return null;
            read = true;
            if (!OperatingSystem.IsWindows())
                Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute, File.GetUnixFileMode(folder));
            if (end == "cannot be read by gitleaks") info.Environment["GIT_TRACE"] = "1";
            if (end == "is canceled while gitleaks reads the texts") cancel.Cancel();
            return null;
        }), cancel.Token);

        Assert.Equal(verdict, scan.Verdict);
        Assert.Equal(verdict is "passed" or "findings" || end.Contains("gitleaks", StringComparison.Ordinal), read);
        Assert.NotNull(folder);
        Assert.False(Directory.Exists(folder));
        Assert.Equal(before, Files(Work));
    }

    // A command whose judgment was canceled stops waiting for its scan, and its process exits. The exit waits for the scan to end, and
    // deletes the folder of one that does not end in time or that could not delete it.
    [Theory]
    [InlineData("the scan ends")]
    [InlineData("the scan does not end")]
    [InlineData("the scan could not delete it")]
    public async Task AnExitingProcessLeavesNoFolderOfAScan(string end)
    {
        string folder = Path.Combine(root, "scan");
        ScanFolders.Scan running = ScanFolders.Begin(folder, CancellationToken.None);
        Directory.CreateDirectory(folder);
        string text = Path.Combine(folder, "history-text");
        await File.WriteAllTextAsync(text, "A message.\n", TestContext.Current.CancellationToken);
        File.SetAttributes(text, FileAttributes.ReadOnly);
        if (end == "the scan could not delete it") running.Dispose();
        TimeSpan wait = end == "the scan does not end" ? TimeSpan.FromMilliseconds(50) : TestTiming.HangTimeout;
        Task exit = Task.Run(() => ScanFolders.EndAll(own => own == folder, wait), TestContext.Current.CancellationToken);
        if (end == "the scan ends")
        {
            // The exit stops the scan, which otherwise goes on.
            await Task.Delay(Timeout.InfiniteTimeSpan, running.Stopped).ContinueWith(_ => { }, TaskScheduler.Default)
                .WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            Assert.False(exit.IsCompleted);
            Assert.True(ScanFolders.TryDelete(folder));
            running.Dispose();
        }
        await exit.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        Assert.False(Directory.Exists(folder));
        running.Dispose();
    }

    // The push takes effect and its answer is lost. The observation settles it, and the next push continues from it.
    [Fact]
    public void APushThatContinuesOneWithAnUncertainOutcomeReadsTheTextsOfItsOwnCommits()
    {
        string basis = Start();
        string first = Commit([basis], "First change");
        CheckOut(first);
        bool lost = false;
        using var f = Open(info =>
        {
            ProcessResult result = BoundedProcess.Run(info, TestTiming.HangTimeout);
            if (!info.ArgumentList.Contains("push") || lost) return result;
            lost = true;
            Assert.Equal(0, result.ExitCode);
            return new(ProcessOutcome.TimedOut, true, null, string.Empty, string.Empty);
        });
        ChangeResponse uncertain = f.Service.ExerciseCheckedPush(new(f.Product, Branch, first, f.Estate.OperatorId));
        Assert.Equal("uncertain", uncertain.Status);
        ChangeResponse settled = f.Service.ChangesObserve(new(uncertain.Operation!.Id, f.Estate.OperatorId));
        Assert.True(settled.Ok, settled.Message);

        string refused = Commit([first], "Add " + SecretScanConfigurationTests.Token());
        CheckOut(refused);
        ChangeResponse next = f.Service.ExerciseCheckedPush(new(f.Product, Branch, refused, f.Estate.OperatorId));
        Assert.False(next.Ok);
        JsonElement scan = f.Current("change-push").Body.GetProperty("scan");
        Assert.Equal((first + ".." + refused, "findings"), (scan.GetProperty("range").GetString(), scan.GetProperty("verdict").GetString()));
        Assert.Equal(first, Git(Remote, "rev-parse", "refs/heads/" + Branch));

        string clean = Commit([first], "Second change");
        CheckOut(clean);
        ChangeResponse pushed = f.Service.ExerciseCheckedPush(new(f.Product, Branch, clean, f.Estate.OperatorId));
        Assert.True(pushed.Ok, pushed.Message);
        Assert.Equal(first + ".." + clean, f.Current("change-push").Body.GetProperty("scan").GetProperty("range").GetString());
        Assert.Equal(clean, Git(Remote, "rev-parse", "refs/heads/" + Branch));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(5_000)]
    public void EveryCommitOfARangeIsReadWhateverItsLength(int commits)
    {
        string basis = Start();
        string material = SecretScanConfigurationTests.Token();
        string clean = Import("clean", null);
        string found = Import("found", material);

        SecretScan passed = Timed("clean", clean);
        Assert.Equal(("passed", 0), (passed.Verdict, passed.FindingCount));
        SecretScan refused = Timed("with a credential in one message", found);
        Assert.Equal(("findings", 1), (refused.Verdict, refused.FindingCount));

        string Import(string name, string? secret)
        {
            using var history = new MemoryStream();
            using (var writer = new StreamWriter(history, new UTF8Encoding(false), leaveOpen: true))
            {
                for (int index = 0; index < commits; index++)
                {
                    string message = index == commits / 2 && secret is not null ? "Add " + secret : FormattableString.Invariant($"Change {index}");
                    string content = FormattableString.Invariant($"Content {index}\n");
                    writer.Write(FormattableString.Invariant($"commit refs/heads/{name}\ncommitter Test <test@example.invalid> {1_790_000_000 + index} +0000\n"));
                    writer.Write(FormattableString.Invariant($"data {message.Length}\n{message}\n"));
                    if (index == 0) writer.Write("from " + basis + "\n");
                    writer.Write(FormattableString.Invariant($"M 100644 inline file-{index % 50}.txt\ndata {content.Length}\n{content}\n"));
                }
                writer.Write("done\n");
            }
            history.Position = 0;
            using GitHardening hardening = GitHardening.Create();
            Assert.Equal(0, GitFileSource.Run(GitPushAdapter.Local(Work, hardening, ["fast-import", "--quiet", "--done"]), out _, history));
            return Git(Work, "rev-parse", "refs/heads/" + name);
        }

        SecretScan Timed(string range, string head)
        {
            Assert.Equal(commits.ToString(CultureInfo.InvariantCulture), Git(Work, "rev-list", "--count", basis + ".." + head));
            var elapsed = Stopwatch.StartNew();
            SecretScan scan = Scan(basis, head);
            TestContext.Current.TestOutputHelper?.WriteLine(
                FormattableString.Invariant($"Range scan ({commits} commits, {range}): {elapsed.Elapsed.TotalSeconds:F2} s."));
            return scan;
        }
    }

    // A clone and a bare remote that hold one commit, main's head and the base of each range here. Skipped without an installed gitleaks.
    private string Start()
    {
        Assert.SkipWhen(Gitleaks is null, "Set VERICAIRN_TEST_GITLEAKS to an installed gitleaks of at least 8.25.0 to scan real commits.");
        TestPrerequisites.RequireGit();
        Directory.CreateDirectory(Work);
        File.WriteAllText(Path.Combine(root, "gitconfig"), string.Empty);
        Git(Work, "init", "--quiet", "--initial-branch=main");
        string basis = Commit([], "Initial content", Tree("readme.txt", "Initial content.\n"));
        Git(Work, "update-ref", "refs/heads/main", basis);
        Git(root, "clone", "--quiet", "--bare", "--no-hardlinks", "--", Work, Remote);
        return basis;
    }

    // The checked push of the head, the scan that it recorded, and everything that it answered, recorded and logged.
    private (ChangeResponse Response, JsonElement Scan, string Kept) Push(string head)
    {
        CheckOut(head);
        using var f = Open();
        var log = new List<string>();
        f.Service.ChangeLog = log.Add;
        ChangeResponse response = f.Service.ExerciseCheckedPush(new(f.Product, Branch, head, f.Estate.OperatorId));
        RecordEnvelope record = f.Current("change-push");
        string kept = JsonSerializer.Serialize(response) + record.Body.GetRawText() + string.Join('\n', log);
        return (response, record.Body.GetProperty("scan").Clone(), kept);
    }

    // The guard's judgment of a plain push of the head: its warnings, or its refusal.
    private IReadOnlyList<string> Judge(string head, string? remoteHead = null)
    {
        using var f = Open();
        return Judge(f, head, remoteHead);
    }

    private IReadOnlyList<string> Judge(ChangesFlowTests.Fixture f, string head, string? remoteHead = null)
    {
        SoftwareGuardDestinations.Register(f.Service.Providers);
        f.Service.Providers.RegisterIfAbsent(new GuardJudgmentTests.MemoryGuardDestination(f.Provider));
        using EstateService readOnly = EstateService.OpenReadOnly(f.Estate.Root);
        readOnly.Providers = f.Service.Providers;
        using var input = new StringReader($"refs/heads/local {head} refs/heads/{Branch} {remoteHead ?? new string('0', 40)}\n");
        return readOnly.ChangesGuard(f.Entry("code")["repository"]!.GetValue<string>(), Work, Remote, GitPrePushUpdates.Read(input),
            TestContext.Current.CancellationToken);
    }

    // The runtime with the git push adapter and the gitleaks scanner over this case's clone and remote.
    private ChangesFlowTests.Fixture Open(Func<ProcessStartInfo, ProcessResult>? run = null)
    {
        var f = new ChangesFlowTests.Fixture(clone: Work);
        f.Provider.Remote = Remote;
        f.Service.Providers = new()
        {
            // The adapter isolates its own git processes. Only its read of the user's credential settings sees this stand-in for them.
            PushAdapter = new GitPushAdapter(info =>
            {
                if (info.ArgumentList.Contains("config"))
                {
                    info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
                    info.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(root, "gitconfig");
                }
                return run?.Invoke(info) ?? BoundedProcess.Run(info, TestTiming.HangTimeout);
            }),
            SecretScanner = Scanner(),
        };
        f.Service.Providers.Register(f.Provider);
        return f;
    }

    private SecretScan Scan(string basis, string head, string? target = null, Func<ProcessStartInfo, Action?>? beside = null) =>
        Scanner(beside).Scan(Work, new PushPlan(Branch, "main", head, basis, null, target ?? basis));

    // The installed gitleaks. A case can look at or change each process before it starts, and act after it ends.
    private static GitleaksScanner Scanner(Func<ProcessStartInfo, Action?>? beside = null) => new(info =>
    {
        Action? after = beside?.Invoke(info);
        if (info.FileName == "gitleaks") info.FileName = Gitleaks!;
        ProcessResult result = BoundedProcess.Run(info, TestTiming.HangTimeout, GitleaksScanner.OutputLimit, cancellationToken: PushGuardCancellation.Token);
        after?.Invoke();
        return result;
    });

    private string Commit(string[] parents, string message, string? tree = null, string author = Person, string committer = Person, string? header = null) =>
        Commit(parents, Encoding.UTF8.GetBytes(message), tree, author, committer, header);

    // A commit object written by its bytes, which git's own commit command would clean, encode or refuse.
    private string Commit(string[] parents, byte[] message, string? tree = null, string author = Person, string committer = Person, string? header = null)
    {
        string fields = "tree " + (tree ?? Git(Work, "rev-parse", (parents.Length == 0 ? "main" : parents[0]) + "^{tree}")) + "\n"
            + string.Concat(parents.Select(parent => "parent " + parent + "\n")) + (author.Length == 0 ? "" : "author " + author + "\n")
            + "committer " + committer + "\n" + (header is null ? "" : header + "\n") + "\n";
        string file = Path.Combine(root, "commit");
        File.WriteAllBytes(file, [.. Encoding.UTF8.GetBytes(fields), .. message]);
        return Git(Work, "hash-object", "--literally", "-w", "-t", "commit", "--", file);
    }

    private string Tree(string path, string content) => Tree(path, Encoding.UTF8.GetBytes(content));

    // A tree that holds one file.
    private string Tree(string path, byte[] content)
    {
        string file = Path.Combine(root, "content");
        File.WriteAllBytes(file, content);
        Git(Work, "read-tree", "--empty");
        Git(Work, "update-index", "--add", "--cacheinfo", "100644," + Git(Work, "hash-object", "-w", "--", file) + "," + path);
        return Git(Work, "write-tree");
    }

    // A checked push needs its branch checked out at the head it names.
    private void CheckOut(string head, string branch = Branch)
    {
        Git(Work, "update-ref", "refs/heads/" + branch, head);
        Git(Work, "symbolic-ref", "HEAD", "refs/heads/" + branch);
    }

    private static SortedDictionary<string, string> Files(string directory) => new(Directory.EnumerateFileSystemEntries(directory, "*", SearchOption.AllDirectories)
        .ToDictionary(path => Path.GetRelativePath(directory, path),
            path => Directory.Exists(path) ? "folder" : Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)))), StringComparer.Ordinal);

    private string Git(string directory, params string[] args)
    {
        var info = new ProcessStartInfo("git") { WorkingDirectory = directory, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
        info.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        info.Environment["GIT_CONFIG_GLOBAL"] = Path.Combine(root, "gitconfig");
        // Git can repack a clone in the background, which would change its files under the comparison here.
        foreach (string value in new[] { "core.autocrlf=false", "maintenance.auto=false", "gc.auto=0" })
        {
            info.ArgumentList.Add("-c");
            info.ArgumentList.Add(value);
        }
        foreach (string argument in args) info.ArgumentList.Add(argument);
        ProcessResult result = BoundedProcess.Run(info, TestTiming.HangTimeout);
        Assert.True(result is { Outcome: ProcessOutcome.Exited, ExitCode: 0 }, "The fixture's git command did not succeed: " + args[0] + " " + result.StandardError);
        return result.StandardOutput.Trim();
    }

    private static string? Gitleaks => Environment.GetEnvironmentVariable("VERICAIRN_TEST_GITLEAKS");

    public void Dispose()
    {
        if (Directory.Exists(root)) WorkspaceCleanup.Delete(root);
    }
}
