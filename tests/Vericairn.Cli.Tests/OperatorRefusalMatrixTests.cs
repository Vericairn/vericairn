// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Vericairn.Cli;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Tests;
using Vericairn.Runtime.Workers;

namespace Vericairn.Cli.Tests;

// Stdin refreshes can save relative paths, so each row temporarily uses its own working directory.
[CollectionDefinition("operator refusal matrix", DisableParallelization = true)]
public sealed class OperatorRefusalMatrixIsolation;

[Collection("operator refusal matrix")]
public sealed class OperatorRefusalMatrixTests(OperatorRefusalMatrixTests.Estates estates)
    : IClassFixture<OperatorRefusalMatrixTests.Estates>
{
    public enum Verb { Act, Close }
    public enum Selection { Select, Skip, All, AllSkip, SelectSkip, DismissOne, DismissTwo, NoChoice }
    public enum Listing { Fresh, StaleSameItems, StaleItemGone, StaleNewItem, Unreadable, Missing, Stdin }
    public enum Live { Ready, HeldOutcome, HeldUnreviewed, HeldReview, HeldRendered, HeldReviewAndRendered, Gone, DismissalNoLongerOffered }

    private const string Target = "TARGET-1";
    private const string Waiting = "WAIT-2";
    private const string Removed = "REMOVED-3";
    private const string Added = "ADDED-4";
    private const string FirstReason = "First reason stays exact.";
    private const string SecondReason = "Second reason stays exact, too.";
    private static readonly string[] PrintedMarkers = ["Run: ", "or: ", "then: ", "Sign from this listing: ", "Close: ", "or, confirming in a terminal: "];

    public static TheoryData<Verb, Selection, Listing, Live> Combinations
    {
        get
        {
            var cases = new TheoryData<Verb, Selection, Listing, Live>();
            foreach (Verb verb in Enum.GetValues<Verb>())
            foreach (Selection choice in verb == Verb.Act ? Enum.GetValues<Selection>() : [Selection.Select, Selection.All, Selection.NoChoice])
            foreach (Listing listing in Enum.GetValues<Listing>())
            foreach (Live live in Enum.GetValues<Live>())
                cases.Add(verb, choice, listing, live);
            return cases;
        }
    }

    [Theory]
    [MemberData(nameof(Combinations))]
    public void RefusalPreservesTypedIntentAndProtectsSavedListings(Verb verb, Selection choice, Listing listing, Live live)
    {
        Scenario scenario = estates.For(live);
        OperatorCloseFixture fixture = scenario.Fixture;
        JsonElement current = scenario.Fresh(verb);
        Assert.Equal(current.GetRawText(), ReadLive(fixture, verb).GetRawText());
        JsonElement snapshot = scenario.ReadListing(verb, listing);
        ExpectedWrite[]? expected = ExpectedWrites(verb, choice, listing, live, scenario, snapshot, current);
        bool signsDirectly = expected is not null && (listing == Listing.Fresh || choice is Selection.DismissOne or Selection.DismissTwo);
        DirectoryInfo directory = Directory.CreateTempSubdirectory("operator-replay-");
        string previous = Directory.GetCurrentDirectory();
        Directory.SetCurrentDirectory(directory.FullName);
        int signatures = 0;
        fixture.Api.BeforeSigningRecord = () => signatures++;
        try
        {
            string source = Path.Combine(directory.FullName, "listing read.json");
            string embedded = verb == Verb.Act ? "--embedded" : "--embedded=true";
            string[] prefix = ["--estate", fixture.Estate.Root, embedded, "--json", "operator", verb == Verb.Act ? "act" : "close"];
            string[] mode = verb == Verb.Act ? ["--ready", "--stake", "medium"] : [];
            string[] originalChoice = ChoiceArguments(verb, choice, live, scenario);
            string[] args = [.. prefix, .. mode, "--by", fixture.Estate.OperatorId, .. originalChoice,
                "--from", listing == Listing.Stdin ? "-" : source];
            string saved = snapshot.GetRawText();
            if (listing is not (Listing.Missing or Listing.Stdin))
                File.WriteAllText(source, listing == Listing.Unreadable ? "{incomplete" : saved);
            // Existing, valid files at both historical default names catch a refusal offering an overwrite.
            File.WriteAllText("listing.json", saved);
            File.WriteAllText("closing.json", saved);
            Dictionary<string, byte[]> protectedFiles = Directory.GetFiles(directory.FullName).ToDictionary(path => path, File.ReadAllBytes);

            CliHarness.Outcome outcome = listing == Listing.Stdin
                ? CliHarness.RunWithOperatorInput(fixture.Api, Encoding.UTF8.GetBytes(saved), args)
                : CliHarness.RunWithApi(fixture.Api, null, args);
            CheckProtection();
            if (signsDirectly)
            {
                Assert.True(outcome.Code == 0, outcome.Out + outcome.Err);
                CheckWrites(expected);
                return;
            }

            Assert.NotEqual(0, outcome.Code);
            CheckNoSignature();
            string refusal = CliHarness.Unfold(outcome.Err);
            bool inputUnreadable = listing is Listing.Missing or Listing.Unreadable;
            if (inputUnreadable)
                Assert.Contains("readable UTF-8 JSON listing", refusal, StringComparison.Ordinal);
            if (choice == Selection.NoChoice)
                Assert.Contains(verb == Verb.Act ? "Use --from with a choice." : "Use --from with --select or --all.", refusal, StringComparison.Ordinal);
            if (verb == Verb.Act && (choice is Selection.Skip or Selection.SelectSkip))
                Assert.Contains("--all", refusal, StringComparison.Ordinal);

            bool targetWasReady = Items(snapshot).ContainsKey(CloseId(verb, Target)) && !inputUnreadable;
            bool targetChosen = choice is Selection.Select or Selection.SelectSkip
                || (choice is Selection.All or Selection.AllSkip) && targetWasReady;
            if (targetChosen && scenario.Hold(verb) is { } hold)
            {
                Assert.Contains(Target, refusal, StringComparison.OrdinalIgnoreCase);
                Assert.Contains(hold.Reason, refusal, StringComparison.Ordinal);
                foreach (string clearance in hold.Clears.Split('\n'))
                    Assert.Contains(clearance, refusal, StringComparison.Ordinal);
                if (live is Live.HeldRendered or Live.HeldReviewAndRendered)
                {
                    Assert.Contains("rendered review", refusal, StringComparison.OrdinalIgnoreCase);
                    Assert.Contains("verified presence", refusal, StringComparison.OrdinalIgnoreCase);
                }
                if (live is Live.HeldReview or Live.HeldReviewAndRendered)
                {
                    Assert.Contains(scenario.FindingsReview, refusal, StringComparison.Ordinal);
                    Assert.Contains("--supersedes " + scenario.FindingsReview, refusal, StringComparison.Ordinal);
                }
            }

            if (targetChosen && live == Live.Gone)
            {
                Assert.Contains(Target, refusal, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("Choose again from the fresh listing.", refusal, StringComparison.Ordinal);
            }
            if (verb == Verb.Act && live == Live.DismissalNoLongerOffered && (choice is Selection.DismissOne or Selection.DismissTwo))
            {
                Assert.Contains("Item close:" + Target + " is not a request", refusal, StringComparison.Ordinal);
                Assert.Contains("Choose again from the fresh listing.", refusal, StringComparison.Ordinal);
            }
            if ((choice is Selection.All or Selection.AllSkip) && listing == Listing.StaleNewItem)
                Assert.Contains(CloseId(verb, Added) + " is newly ready.", refusal, StringComparison.Ordinal);

            var saves = new HashSet<string>();
            int signingLines = 0;
            foreach (string command in PrintedCommands(outcome))
            {
                string[] words = LiteralWords(command);
                Assert.Equal("vericairn", words[0]);
                Assert.Equal(verb == Verb.Act ? "act" : "close", words[Array.IndexOf(words, "operator") + 1]);
                Assert.Equal(fixture.Estate.Root, Option(words, "--estate"));
                Assert.Contains(embedded, words);
                string[] options = [.. ChoiceWords(words)];
                if (options.Length > 0)
                {
                    signingLines++;
                    Assert.Equal(originalChoice, options);
                    Assert.Equal(fixture.Estate.OperatorId, Option(words, "--by"));
                    Assert.Contains("--json", words);
                    if (verb == Verb.Act) Assert.Equal("medium", Option(words, "--stake"));
                    string? refreshed = Option(words, "--from");
                    Assert.NotNull(refreshed);
                    Assert.Contains(Path.GetFullPath(refreshed), saves);
                    Assert.NotNull(expected);
                    CliHarness.Outcome replayed = CliHarness.RunWithApi(fixture.Api, null, words[1..]);
                    Assert.True(replayed.Code == 0, replayed.Out + replayed.Err);
                    CheckWrites(expected);
                }
                else if (Option(words, "--out") is string output)
                {
                    string path = Path.GetFullPath(output);
                    Assert.Equal(WorkspacePaths.Canonical(directory.FullName), WorkspacePaths.Canonical(Path.GetDirectoryName(path)!));
                    Assert.NotEqual(source, path);
                    Assert.False(File.Exists(path) || Directory.Exists(path), "An emitted save must name a fresh destination.");
                    // Simulate another writer claiming the name after the CLI printed it.
                    File.WriteAllText(path, saved);
                    Assert.NotEqual(0, CliHarness.RunWithApi(fixture.Api, null, words[1..]).Code);
                    Assert.Equal(saved, File.ReadAllText(path));
                    CheckNoSignature();
                    File.Delete(path);

                    CliHarness.Outcome read = CliHarness.RunWithApi(fixture.Api, null, words[1..]);
                    Assert.True(read.Code == 0, read.Out + read.Err);
                    Assert.True(File.Exists(path));
                    CheckNoSignature();
                    saves.Add(path);
                    protectedFiles.Add(path, File.ReadAllBytes(path));
                }
                else
                {
                    CliHarness.Outcome read = CliHarness.RunWithApi(fixture.Api, null, words[1..]);
                    Assert.True(read.Code == 0, read.Out + read.Err);
                    CheckNoSignature();
                }
                CheckProtection();
            }

            Assert.Equal(expected is null ? 0 : 1, signingLines);
            if (expected is null) CheckNoSignature();
            else Assert.Single(saves);

            void CheckProtection()
            {
                foreach ((string path, byte[] bytes) in protectedFiles)
                    Assert.Equal(bytes, File.ReadAllBytes(path));
            }

            void CheckNoSignature()
            {
                Assert.Equal(0, signatures);
                Assert.Empty(scenario.NewRecords());
            }

            void CheckWrites(ExpectedWrite[]? requested)
            {
                Assert.NotNull(requested);
                RecordEnvelope[] written = scenario.NewRecords();
                Assert.Equal(requested.Length, signatures);
                Assert.All(written, record =>
                {
                    Assert.Equal(fixture.Estate.OperatorId, record.By);
                    Assert.Equal(fixture.Device, Assert.Single(record.Signatures).Device);
                });
                ExpectedWrite[] actual = [.. written.Select(record => new ExpectedWrite(record.Type, record.Subject!,
                    EstateModel.BodyString(record, "reason"), EstateModel.BodyString(record, "outcome"))).OrderBy(write => write.Subject.Id, StringComparer.Ordinal)];
                Assert.Equal(requested, actual);
            }
        }
        finally
        {
            fixture.Api.BeforeSigningRecord = null;
            // Reuse only untouched estates. A later row never has to wait for a prior signed record to disappear.
            try { if (expected is not null || signatures > 0) estates.Discard(live); }
            finally
            {
                Directory.SetCurrentDirectory(previous);
                directory.Delete(recursive: true);
            }
        }
    }

    [Theory]
    [InlineData(Verb.Act, Selection.All)]
    [InlineData(Verb.Act, Selection.AllSkip)]
    [InlineData(Verb.Close, Selection.All)]
    public void StaleAllReplayCannotSignAnItemMadeReadyAfterTheRefusal(Verb verb, Selection choice)
    {
        using var fixture = new OperatorCloseFixture();
        var first = fixture.Add("ONE-1");
        fixture.Add("TWO-2");
        DirectoryInfo directory = Directory.CreateTempSubdirectory("operator-all-replay-");
        try
        {
            string listing = Path.Combine(directory.FullName, "listing read.json");
            string[] prefix = ["--estate", fixture.Estate.Root, "--embedded", "--json", "operator", verb == Verb.Act ? "act" : "close"];
            string[] ready = verb == Verb.Act ? ["--ready"] : [];
            string[] all = choice == Selection.AllSkip ? ["--all", "--skip", CloseId(verb, "TWO-2")] : ["--all"];
            CliHarness.Outcome saved = CliHarness.RunWithApi(fixture.Api, null,
                [.. prefix, .. ready, "--by", fixture.Estate.OperatorId, "--out", listing]);
            Assert.True(saved.Code == 0, saved.Out + saved.Err);
            byte[] original = File.ReadAllBytes(listing);
            Assert.Equal(new[] { CloseId(verb, "ONE-1"), CloseId(verb, "TWO-2") }, Items(JsonSerializer.Deserialize<JsonElement>(original)).Keys);

            fixture.Review(first.Result, supersedes: first.Review.Id);
            int signatures = 0;
            fixture.Api.BeforeSigningRecord = () => signatures++;
            CliHarness.Outcome refusal = CliHarness.RunWithApi(fixture.Api, null,
                [.. prefix, .. ready, .. all, "--by", fixture.Estate.OperatorId, "--from", listing]);
            Assert.NotEqual(0, refusal.Code);
            Assert.Equal("conflict", refusal.Json.GetProperty("problem").GetProperty("code").GetString());
            Assert.Equal(0, signatures);

            var newlyReady = fixture.Add("NEW-3");
            string lateId = CloseId(verb, "NEW-3");
            Assert.Contains(lateId, Items(ReadLive(fixture, verb)).Keys);
            string[][] commands = [.. PrintedCommands(refusal).Select(LiteralWords)];
            foreach (string[] words in commands)
            {
                CliHarness.Outcome run = CliHarness.RunWithApi(fixture.Api, null, words[1..]);
                Assert.True(run.Code == 0, run.Out + run.Err);
            }

            Assert.DoesNotContain(fixture.Estate.Load().Records, record => record.Type == "acceptance" && record.Subject == newlyReady.Result.Reference);
            Assert.Equal(0, signatures);
            Assert.Contains(CloseId(verb, "ONE-1") + " has different evidence", refusal.Err, StringComparison.Ordinal);
            Assert.Contains("Choose again from the fresh listing.", refusal.Err, StringComparison.Ordinal);
            string[] save = Assert.Single(commands);
            string? freshFile = Option(save, "--out");
            Assert.NotNull(freshFile);
            Assert.Contains(lateId, Items(JsonSerializer.Deserialize<JsonElement>(File.ReadAllBytes(freshFile))).Keys);
            Assert.Equal(original, File.ReadAllBytes(listing));
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    private static string[] ChoiceArguments(Verb verb, Selection choice, Live state, Scenario scenario)
    {
        string target = verb == Verb.Act ? "target-1" : "cLoSe:target-1";
        string skip = CloseId(verb, Waiting);
        string dismiss = state == Live.DismissalNoLongerOffered ? "close:" + Target : "request:" + scenario.FirstRequest.Id;
        return choice switch
        {
            Selection.Select => ["--all=false", "--select", target],
            Selection.Skip => ["--skip", skip],
            Selection.All => ["--all"],
            Selection.AllSkip => ["--all", "--skip", skip],
            Selection.SelectSkip => ["--select", target, "--skip", skip],
            Selection.DismissOne => ["--dismiss", dismiss + "=" + FirstReason],
            Selection.DismissTwo => ["--dismiss", dismiss + "=" + FirstReason, "--dismiss", "request:" + scenario.SecondRequest.Id + "=" + SecondReason],
            _ => [],
        };
    }

    private static ExpectedWrite[]? ExpectedWrites(Verb verb, Selection choice, Listing listing, Live state, Scenario scenario,
        JsonElement snapshot, JsonElement live)
    {
        Dictionary<string, JsonElement> current = Items(live);
        Dictionary<string, JsonElement> saved = Items(snapshot);
        string target = CloseId(verb, Target), waiting = CloseId(verb, Waiting);
        if (listing is Listing.Unreadable or Listing.Missing) return null;
        if ((choice is Selection.All or Selection.AllSkip) && listing != Listing.Fresh) return null;
        if ((choice is Selection.DismissOne or Selection.DismissTwo) && state == Live.DismissalNoLongerOffered) return null;

        (string Id, string? Reason)[] selected = choice switch
        {
            Selection.Select => [(target, null)],
            Selection.All => [.. saved.Keys.Select(id => (id, (string?)null))],
            Selection.AllSkip => [.. saved.Keys.Where(id => id != waiting).Select(id => (id, (string?)null))],
            Selection.DismissOne => [("request:" + scenario.FirstRequest.Id, FirstReason)],
            Selection.DismissTwo => [("request:" + scenario.FirstRequest.Id, FirstReason), ("request:" + scenario.SecondRequest.Id, SecondReason)],
            _ => [],
        };
        if (selected.Length == 0 || selected.Any(item => !saved.ContainsKey(item.Id) || !current.ContainsKey(item.Id))) return null;
        return [.. selected.Select(item =>
        {
            JsonElement candidate = current[item.Id];
            bool request = item.Id.StartsWith("request:", StringComparison.Ordinal);
            var pin = candidate.TryGetProperty("subject", out JsonElement subject) ? subject : candidate.GetProperty("result");
            return new ExpectedWrite(request ? "operator-request-close" : "acceptance",
                new(request ? "operator-request" : "result", pin.GetProperty("id").GetString()!, pin.GetProperty("hash").GetString()!),
                item.Reason, request ? item.Reason is null ? "done" : "dismissed" : null);
        }).OrderBy(write => write.Subject.Id, StringComparer.Ordinal)];
    }

    private static Dictionary<string, JsonElement> Items(JsonElement listing) => listing.GetProperty("items").EnumerateArray()
        .ToDictionary(item => (item.TryGetProperty("id", out JsonElement id) ? id : item.GetProperty("key")).GetString()!, StringComparer.Ordinal);

    private static JsonElement ReadLive(OperatorCloseFixture fixture, Verb verb) => verb == Verb.Act
        ? JsonSerializer.SerializeToElement(fixture.Api.OperatorActItems(fixture.Estate.OperatorId), ProtocolJson.Options)
        : JsonSerializer.SerializeToElement(fixture.Api.OperatorCloseCandidates(), ProtocolJson.Options);

    private static string CloseId(Verb verb, string key) => verb == Verb.Act ? "close:" + key : key;

    private static IEnumerable<string> PrintedCommands(CliHarness.Outcome outcome)
    {
        foreach (string line in (outcome.Err + "\n" + outcome.Out).ReplaceLineEndings("\n").Split('\n'))
        {
            string trimmed = line.TrimStart();
            if (PrintedMarkers.FirstOrDefault(marker => trimmed.StartsWith(marker + "vericairn ", StringComparison.Ordinal)) is { } marker)
                yield return trimmed[marker.Length..];
        }
    }

    private static readonly HashSet<string> Choices = new(["--select", "--skip", "--all", "--dismiss"], StringComparer.Ordinal);

    private static IEnumerable<string> ChoiceWords(string[] words)
    {
        for (int i = 1; i < words.Length; i++)
        {
            string word = words[i];
            (string option, string? value) = OptionWord(word);
            if (!Choices.Contains(option)) continue;
            yield return option == "--all" && value is not null ? option + "=" + value : option;
            if (option != "--all")
            {
                yield return Decode(words, value ?? words[++i]);
                while (i + 1 < words.Length && !words[i + 1].StartsWith("--", StringComparison.Ordinal))
                {
                    yield return option;
                    yield return Decode(words, words[++i]);
                }
            }
        }
    }

    private static string? Option(string[] words, string name)
    {
        for (int i = 1; i < words.Length; i++)
        {
            (string option, string? value) = OptionWord(words[i]);
            if (option == name) return Decode(words, value ?? words[i + 1]);
        }
        return null;
    }

    private static (string Option, string? Value) OptionWord(string word)
    {
        int equals = word.IndexOf('=');
        return equals < 0 ? (word, null) : (word[..equals], word[(equals + 1)..]);
    }

    private static string Decode(string[] words, string value) =>
        OperatorShellCommand.Decode(value, words.Contains("--encoded-args", StringComparer.Ordinal))!;

    // Matrix inputs use only literal shell words. Strip the shell's quotes, then invoke the pinned parser in-process.
    // OperatorNativeCommandLineTests exercise the same printed commands through each installed native shell.
    private static string[] LiteralWords(string line)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        char quote = '\0';
        for (int i = 0; i < line.Length; i++)
        {
            char character = line[i];
            if (quote != '\0')
            {
                if (character == quote) quote = '\0';
                else word.Append(character);
            }
            else if (character is '"' or '\'') quote = character;
            else if (!OperatingSystem.IsWindows() && character == '\\') word.Append(line[++i]);
            else if (char.IsWhiteSpace(character)) EndWord();
            else word.Append(character);
        }
        Assert.Equal('\0', quote);
        EndWord();
        return [.. words];

        void EndWord()
        {
            if (word.Length == 0) return;
            words.Add(word.ToString());
            word.Clear();
        }
    }

    private sealed record ExpectedWrite(string Type, RecordReference Subject, string? Reason, string? Outcome);

    public sealed class Estates : IDisposable
    {
        private readonly Dictionary<Live, Scenario> scenarios = [];

        // Admit fixture devices after the CLI has selected its isolated signing home.
        public Estates() => CliHarness.EnsureHome();

        internal Scenario For(Live state)
        {
            if (!scenarios.TryGetValue(state, out Scenario? scenario))
                scenarios.Add(state, scenario = new(state));
            return scenario;
        }

        internal void Discard(Live state)
        {
            if (scenarios.Remove(state, out Scenario? scenario)) scenario.Fixture.Dispose();
        }

        public void Dispose()
        {
            foreach (Scenario scenario in scenarios.Values) scenario.Fixture.Dispose();
        }
    }

    internal sealed class Scenario
    {
        private readonly Live state;
        private readonly OperatorActListResponse actBefore;
        private readonly OperatorCloseCandidatesResponse closeBefore;
        private readonly OperatorActListResponse actFresh;
        private readonly OperatorCloseCandidatesResponse closeFresh;
        private readonly HashSet<string> initialRecords;
        internal OperatorCloseFixture Fixture { get; } = new();
        internal RecordEnvelope FirstRequest { get; }
        internal RecordEnvelope SecondRequest { get; }
        internal string FindingsReview { get; } = string.Empty;

        internal Scenario(Live state)
        {
            this.state = state;
            var target = Fixture.Add(Target);
            var waiting = Fixture.Add(Waiting);
            var removed = Fixture.Add(Removed);
            FirstRequest = OperatorActTests.Request(Fixture, "action");
            SecondRequest = OperatorActTests.Request(Fixture, "action");
            actBefore = Fixture.Api.OperatorActItems(Fixture.Estate.OperatorId);
            closeBefore = Fixture.Api.OperatorCloseCandidates();
            Assert.True(actBefore.Ok, actBefore.Problem?.Message);
            Assert.True(closeBefore.Ok, closeBefore.Problem?.Message);
            Fixture.Accept(removed.Result);
            Fixture.Add(Added);
            Fixture.Review(waiting.Result, supersedes: waiting.Review.Id);

            switch (state)
            {
                case Live.Ready:
                case Live.DismissalNoLongerOffered:
                    Fixture.Review(target.Result, supersedes: target.Review.Id);
                    break;
                case Live.HeldOutcome:
                    Fixture.Result(target.Attempt, "partial", supersedes: target.Result.Id);
                    break;
                case Live.HeldUnreviewed:
                    Fixture.Result(target.Attempt, supersedes: target.Result.Id);
                    break;
                case Live.HeldReview:
                    FindingsReview = Fixture.Review(target.Result, "findings", supersedes: target.Review.Id).Id;
                    break;
                case Live.HeldRendered:
                case Live.HeldReviewAndRendered:
                    Fixture.Api.Session.Live.SetMeta(ExposureOrigins.SessionWriteKey(target.Result), "fixture");
                    if (state == Live.HeldReviewAndRendered)
                    {
                        string reviewer = Fixture.Estate.Add("principal", Fixture.Estate.OperatorId,
                            """{"kind":"agent","name":"Test Reviewer","roles":["reviewer"],"agent":{"vendor":"Example","product":"Example Reviewer"}}""").Id;
                        FindingsReview = Fixture.Estate.Add("review", reviewer,
                            """{"independence":"independent-agent","outcome":"findings","summary":"Inspected the result.","findings":[]}""",
                            target.Result.Reference).Id;
                    }
                    break;
                case Live.Gone:
                    Fixture.Accept(target.Result);
                    break;
            }

            actFresh = Fixture.Api.OperatorActItems(Fixture.Estate.OperatorId);
            closeFresh = Fixture.Api.OperatorCloseCandidates();
            Assert.True(actFresh.Ok, actFresh.Problem?.Message);
            Assert.True(closeFresh.Ok, closeFresh.Problem?.Message);
            bool held = state is Live.HeldOutcome or Live.HeldUnreviewed or Live.HeldReview or Live.HeldRendered or Live.HeldReviewAndRendered;
            Assert.Equal(held, Hold(Verb.Act) is not null);
            Assert.Equal(held, Hold(Verb.Close) is not null);
            initialRecords = [.. Fixture.Estate.Load().Records.Select(record => record.Id)];
        }

        internal RecordEnvelope[] NewRecords() => [.. Fixture.Estate.Load().Records.Where(record => !initialRecords.Contains(record.Id))];

        internal OperatorHeldItem? Hold(Verb verb) => (verb == Verb.Act ? actFresh.Held : closeFresh.Held).SingleOrDefault(item => item.Key == Target);

        internal JsonElement Fresh(Verb verb) => verb == Verb.Act
            ? JsonSerializer.SerializeToElement(actFresh, ProtocolJson.Options)
            : JsonSerializer.SerializeToElement(closeFresh, ProtocolJson.Options);

        internal JsonElement ReadListing(Verb verb, Listing listing)
        {
            if (listing is not (Listing.StaleSameItems or Listing.StaleItemGone or Listing.StaleNewItem or Listing.Stdin)) return Fresh(verb);
            // Start with the live identities and use their real earlier pins. Add exactly one disappeared ready
            // item or omit exactly one newly ready item in the two membership-change cases. The stdin case
            // supplies exact UTF-8 bytes for the earlier pins, as valid input needing a refresh.
            string disappeared = Hold(verb) is not null || state == Live.Gone ? Target : Removed;
            if (verb == Verb.Act)
            {
                OperatorActItem[] items = Stale(actBefore.Items, actFresh.Items, item => item.Id, item => item.Key);
                if (state == Live.DismissalNoLongerOffered)
                    items = [.. items.Select(item => item.Key == Target ? item with { Dismissable = true } : item)];
                return JsonSerializer.SerializeToElement(actBefore with { Items = items }, ProtocolJson.Options);
            }

            OperatorCloseItem[] closing = Stale(closeBefore.Items, closeFresh.Items, item => item.Key, item => item.Key);
            return JsonSerializer.SerializeToElement(closeBefore with { Items = closing }, ProtocolJson.Options);

            T[] Stale<T>(IReadOnlyList<T> earlier, IReadOnlyList<T> current, Func<T, string> id, Func<T, string?> key) where T : class
            {
                Dictionary<string, T> prior = earlier.ToDictionary(id, StringComparer.Ordinal);
                IEnumerable<T> items = current.Where(item => listing != Listing.StaleNewItem || key(item) != Added)
                    .Select(item => prior.TryGetValue(id(item), out T? old) ? old : item);
                return listing == Listing.StaleItemGone
                    ? [.. items, earlier.Single(item => key(item) == disappeared)]
                    : [.. items];
            }
        }
    }
}
