// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Store;
using Vericairn.Runtime.Workers;
using Vericairn.TestSupport;
using Fixture = Vericairn.Runtime.Tests.ReleaseExposureExitTests.Fixture;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// One version of one estate, a host that counts its builds, and one or two Vericairn homes. Each home has a folder with a copy of the
/// estate, a release journal and an admitted device of its own. Every command runs in a runtime of its own, in the home that is chosen,
/// and is judged there: no home starts two builds, and no record says that nothing was started once a build was.
/// </summary>
internal sealed class ReleaseClaimWorld : IDisposable
{
    private const string CancelReason = "It never left.";
    private readonly Fixture fixture = new();
    private readonly List<Home> homes = [];
    private readonly HashSet<string> judged = new(StringComparer.Ordinal);
    private readonly List<string> trace = [];
    private readonly Copy before;
    private ReleaseExposureExitTests.ProviderStub host = new();
    // The first records of the releases that a build was started for, in either home.
    private ImmutableHashSet<string> started = [];
    private Home home;
    private bool changed, applying;
    // A home that was put back signs what it can know. It is judged again from the moment when it gets the newest records.
    private bool unaware;
    private int documents;

    /// <summary>A world of one home, with a second one, or with a second folder of the estate in the first home.</summary>
    public ReleaseClaimWorld(bool secondHome = false, bool secondFolder = false)
    {
        fixture.Service.Providers.Register(new Host(this));
        fixture.PrepareRelease(fixture.Service, exposed: false);
        var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        IReadOnlyList<IDeviceKeyStore>? desk = fixture.Service.KeyStores;
        var secondSigner = secondHome || secondFolder ? new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null) : null;
        IReadOnlyList<IDeviceKeyStore>? secondDesk = fixture.Service.KeyStores;
        home = new(() => fixture.Service, fixture.Run.Reopen, signer, desk, signsWithDesk: false);
        homes.Add(home);
        fixture.Run.Reopen();
        before = Take();
        if (secondSigner is not null) homes.Add(OpenSecond(secondSigner, secondDesk, secondFolder));
    }

    internal enum Command { Submit, SubmitReconciled, Observe, Cancel, Resume, Reconcile }

    internal enum Outcome { RefusedBefore, RefusedByHost, LostAnswer, Started }

    /// <summary>
    /// What a check finds changed: the product was revised, a registered clone was changed and is put right again after the command, or a
    /// document of the estate, which the approved evidence names, was added.
    /// </summary>
    internal enum Change { None, Product, Clone, Evidence }

    public string Name { get; init; } = "";
    public int Commands { get; private set; }
    public int Builds => home.Builds;
    public bool WasEnded { get; private set; }
    public Outcome Next { get; set; } = Outcome.Started;
    public bool Exposed { get; set; }
    public Change LastCheck { get; set; }

    /// <summary>Whether that change is there before the command, and not only when the last check before the handoff reads it.</summary>
    public bool Early { get; set; }

    public EstateService Service => home.Service;

    /// <summary>
    /// Runs a chain and returns the copy before it and after each step, one step a letter. One step can end early; the chain then goes on
    /// from there. See <see cref="ReleaseClaimRuleTests.Chains"/> for the letters.
    /// </summary>
    public List<Copy> Run(string chain, int interrupted = -1, int end = 0)
    {
        Restore(before, before, $"The chain {chain}");
        (host, WasEnded) = (new(), false);
        Journals.Clear();
        Journals.Add(before.Journal);
        List<Copy> copies = [before];
        for (int step = 0; step < chain.Length; step++)
        {
            WasEnded |= Step(chain[step], step == interrupted ? end : 0);
            copies.Add(Take());
        }

        // Without an interruption the chain is the one its letters name, or its copies prove nothing.
        int expected = chain.IndexOfAny(['s', 'l']) < 0 ? 0 : 1;
        Assert.True(interrupted >= 0 || Builds == expected, $"The chain {chain} made {Builds} builds.\n{string.Join('\n', trace)}");
        Correct();
        return copies;
    }

    /// <summary>Runs the step of one letter from where the release stands. True when it ended early.</summary>
    public bool Step(char letter, int end = 0)
    {
        Next = letter switch { 'b' => Outcome.RefusedBefore, 'h' => Outcome.RefusedByHost, 'l' => Outcome.LostAnswer, _ => Outcome.Started };
        Exposed = letter == 'e';
        LastCheck = letter switch { 'a' or 'p' => Change.Product, 'm' => Change.Clone, 'n' => Change.Evidence, _ => Change.None };
        Early = letter is 'p' or 'n';
        if (letter == 'f') Finish();
        return Do(letter switch { 'c' => Command.Cancel, 'f' => Command.Observe, _ => Stops().Length > 0 ? Command.Resume : Command.SubmitReconciled }, end);
    }

    /// <summary>
    /// Puts this home back as a whole, its records and its journal, as a backup does. The builds that were started meanwhile stay started,
    /// and nothing in the home knows of them.
    /// </summary>
    public void PutBack(Copy backup)
    {
        Restore(backup, backup with { Builds = home.Builds, Started = started });
        unaware = true;
    }

    /// <summary>Adds the records of another moment to these, as a pull does. The journal stays.</summary>
    public void Pull(Copy other)
    {
        Copy here = Take();
        Restore(here with { Files = here.Files.Concat(other.Files.Where(file => !here.Files.ContainsKey(file.Key))).ToDictionary() });
        foreach (RecordEnvelope record in Service.Session.Load().Records) judged.Add(record.Id);
        unaware = false;
        trace.Add("The records of the other moment are pulled in.");
    }

    /// <summary>
    /// A person settles what a pull brought together, for the record that this home wrote last: revisions of one record, or two beginnings
    /// of one release. False when nothing is to be settled or the estate does not take it.
    /// </summary>
    public bool Settle(RecordEnvelope kept)
    {
        EstateModel model = Service.Session.Load();
        RecordEnvelope[] dispatches = [.. model.OfType("operation").Where(record => EstateModel.BodyString(record, "action") == ReleaseFlow.DispatchAction)];
        foreach (string id in model.Chain(kept))
        {
            RecordEnvelope own = model.ById[id];
            string[] others = [.. dispatches.Where(record => record.Id != own.Id && own.Supersedes is not null && record.Supersedes == own.Supersedes).Select(record => record.Id)];
            if (others.Length > 0) return Keep(own, others, model.ById[own.Supersedes!].Reference);
        }

        string[] beginnings = [.. dispatches.Where(record => model.IsCurrent(record) && record.Id != kept.Id && model.Chain(record)[0] != model.Chain(kept)[0]
            && EstateModel.BodyString(record, "identity") == EstateModel.BodyString(kept, "identity")).Select(record => record.Id)];
        return beginnings.Length > 0 && Keep(kept, beginnings, kept.Reference);

        bool Keep(RecordEnvelope own, string[] others, RecordReference subject) => Write("reconciliation", new JsonObject
        {
            ["kept"] = own.Id, ["withdrawn"] = new JsonArray([.. others.Select(other => (JsonNode?)other)]), ["note"] = "I keep what this home wrote.",
        }, subject).Ok;
    }

    /// <summary>Removes every cause that held a build back.</summary>
    public void Correct() => (Next, Exposed, LastCheck, Early) = (Outcome.Started, false, Change.None, false);

    /// <summary>
    /// Whether a build could have started since the records last changed: a command that starts one ran to its end, every cause outside
    /// Vericairn that holds one back was removed, and nobody had canceled the held release before it. A case that is not open proves nothing
    /// of the rule, since no build would have started without it either.
    /// </summary>
    public bool Open { get; private set; }

    // This home's own cancellation of a held release, after which nothing starts in any case.
    private bool over;

    /// <summary>The commands that could start a build, or sign that none was started, one after the other.</summary>
    public void TryEveryWayOut()
    {
        Do(Command.Cancel);
        Do(Command.SubmitReconciled);
        Do(Command.Resume);
    }

    /// <summary>Runs one command. It can end at the given journal entry or signature, as a process that is stopped there; true when it did.</summary>
    public bool Do(Command command, int end = 0)
    {
        Commands++;
        int reached = 0;
        bool held = Stops().Length > 0, free = !over && (Next, Exposed, LastCheck) == (Outcome.Started, false, Change.None) && command == (held ? Command.Resume : Command.SubmitReconciled);
        bool known = home.Builds > 0 || Releases().Overlaps(started);
        Expose();
        if (Early) Apply();
        Service.BeforeSigningRecord = Reach;
        Service.ReleaseJournalBoundary = moment =>
        {
            if (moment == "journal-written") Journals.Add(JournalNow());
            Reach();
        };
        Service.ReleaseBoundary = LastCheck == Change.None || Early ? null : stage =>
        {
            if (stage == "before-dispatch") Apply();
        };
        List<ReleaseResponse> answers = [];
        bool ended = false;
        try
        {
            foreach (Func<ReleaseResponse> run in Calls(command)) answers.Add(run());
        }
        catch (ProcessEnded)
        {
            ended = true;
        }

        changed = false;
        Answers = answers;
        Open |= free && !ended;
        over |= held && command == Command.Cancel && answers.Exists(answer => answer is { Ok: true, Status: "canceled" });
        trace.Add($"{(homes.Count > 1 ? $"Home {homes.IndexOf(home) + 1}, " : "")}{command}{(ended ? $", ended at {end}" : "")}: "
            + string.Join(" | ", answers.Select(answer => $"{answer.Status} [{answer.Recovery?.Evidence}] {answer.Message}")) + $" ({home.Builds} builds)");
        home.Reopen();
        Check(answers, known);
        return ended;

        void Reach()
        {
            if (!applying && ++reached == end) throw new ProcessEnded();
        }
    }

    // The change is another command's. No interruption of this one counts its signature.
    private void Apply()
    {
        applying = true;
        // The records of two homes brought together can hold an error, and an estate with one takes no revision.
        if (LastCheck == Change.Product && ActingRefusal.BeforeActing(Service.Session.Load(), "revising the product") is null) ReviseProduct();
        if (LastCheck == Change.Clone) changed = true;
        if (LastCheck == Change.Evidence)
        {
            string document = Path.Combine(Service.Root, "docs", $"evidence-{++documents}.md");
            Directory.CreateDirectory(Path.GetDirectoryName(document)!);
            File.WriteAllText(document, "# Added evidence\n");
        }
        applying = false;
    }

    /// <summary>Submits another version of the product from this home.</summary>
    public ReleaseResponse SubmitVersion(string version)
    {
        ReleaseGateSource.Prepare(Service, "Example/widget", fixture.Commit);
        RecordEnvelope product = Service.Session.Load().Latest(fixture.Product);
        ReleaseResponse answer = Service.ReleaseSubmit(fixture.Submit with { Version = version, Product = product.Id, Expected = product.ComputedHash, Reconciliation = null });
        home.Reopen();
        return answer;
    }

    /// <summary>Overwrites one of this home's two files of claims, so that nothing can read it.</summary>
    public void DamageJournal(string name)
    {
        File.WriteAllText(JournalPaths()[name], "This is no database.");
        home.Reopen();
    }

    /// <summary>A person writes the cancellation of each stop that is still open on its own line, as a record by hand.</summary>
    public void CancelByHand()
    {
        bool known = home.Builds > 0 || Releases().Overlaps(started);
        foreach (RecordEnvelope stop in Stops().Where(stop => Service.Session.Load().Latest(stop).Id == stop.Id))
        {
            WriteOutcome written = Service.NewRecord(new("operation", fixture.Operator, JsonSerializer.SerializeToElement(ReleaseFlow.Canceled(stop.Body, CancelReason)),
                $"{stop.Subject!.Type}:{stop.Subject.Id}" + (stop.Subject.Hash is { } hash ? ":" + hash : ""), stop.Id, Expected: stop.ComputedHash));
            trace.Add($"A person cancels stop {stop.Id} by hand: {(written.Ok ? "written" : written.Problem?.Message)} ({home.Builds} builds)");
        }

        home.Reopen();
        Check([], known);
    }

    /// <summary>A person records by hand that the unknown attempt failed, without its run, for this reason.</summary>
    public WriteOutcome FailByHand(string reason) => ByHand(Unknown!, body => ReleaseFlow.AfterRefusal(JsonSerializer.SerializeToElement(body), reason));

    /// <summary>How many requests to the operator this folder holds, answered or not.</summary>
    public int Requests => Service.Session.Load().OfType("operator-request").Count();

    /// <summary>The number of the last run at the provider, whoever started it.</summary>
    public string? LastRun => host.LastRun;

    /// <summary>A person takes a record of the release as a template and writes its next revision by hand.</summary>
    public WriteOutcome ByHand(RecordEnvelope record, Func<JsonObject, JsonObject> change, string? id = null)
    {
        JsonObject body = change(JsonNode.Parse(record.Body.GetRawText())!.AsObject());
        WriteOutcome written = Service.NewRecord(new("operation", fixture.Operator, JsonSerializer.SerializeToElement(body),
            $"{record.Subject!.Type}:{record.Subject.Id}" + (record.Subject.Hash is { } hash ? ":" + hash : ""), record.Id, Id: id, Expected: record.ComputedHash));
        // That statement is the person's own. What the runtime signs after it is judged as ever.
        if (written.Written is { } own) judged.Add(own.Id);
        home.Reopen();
        return written;
    }

    /// <summary>
    /// A person starts the build themselves, beside the runtime, and it counts as one of the version's from now on. The run's number, or
    /// null when they lost it.
    /// </summary>
    public string StartOutside()
    {
        foreach (RecordEnvelope record in Service.Session.Load().Records) judged.Add(record.Id);
        home.Builds++;
        started = started.Union(Releases());
        string run = host.SimulateOutsideDispatch().RunId!;
        trace.Add($"A person starts run {run} at the provider ({home.Builds} builds).");
        return run;
    }

    /// <summary>
    /// A person writes the next revision of the release's own record, or of the stop's: what they canceled, started, observed or found
    /// failed, with a run's number or without. Every fact that the record before it names stays. The id can be one that a computer gives
    /// whose clock is behind: it is older than every other one.
    /// </summary>
    public WriteOutcome Say(string status, string? run = null, bool ofTheStop = false, bool clockBehind = false)
    {
        RecordEnvelope record = ofTheStop ? Service.Session.Load().Latest(Stops()[^1]) : ReleaseRecord;
        WriteOutcome written = ByHand(record, body =>
        {
            body["status"] = status;
            body["reconciliation"] = "By hand.";
            if (run is not null) body["target"]!["run"] = run;
            if (status is "dispatched" or "uncertain" or "observed-success") body["dispatchedAt"] ??= "2026-12-26T10:00:00Z";
            body.Remove("observed");
            if (status is "known-failure" or "observed-success")
            {
                body["observed"] = new JsonObject { ["summary"] = "What I found at the provider.", ["at"] = "2026-12-26T10:00:00Z" };
                if (run is not null) body["observed"]!["reference"] = run;
            }
            return body;
        }, clockBehind ? "01K00" + Ulid.NewUlid().ToString()[5..] : null);
        trace.Add($"A person writes {status}{(run is null ? "" : $" with run {run}")} on the {(ofTheStop ? "stop's" : "release's")} record {record.Id}: "
            + $"{(written.Ok ? written.Written!.Id : written.Problem?.Message)} ({home.Builds} builds)");
        return written;
    }

    /// <summary>The operator writes any other record by hand.</summary>
    public WriteOutcome Write(string type, JsonObject body, RecordReference? subject = null, string? revises = null)
    {
        WriteOutcome written = Service.NewRecord(new(type, fixture.Operator, JsonSerializer.SerializeToElement(body),
            subject is null ? null : $"{subject.Type}:{subject.Id}" + (subject.Hash is { } hash ? ":" + hash : ""), revises));
        if (written.Written is { } own) judged.Add(own.Id);
        trace.Add($"A person writes a {type}: {(written.Ok ? written.Written!.Id : written.Problem?.Message)} ({home.Builds} builds)");
        home.Reopen();
        return written;
    }

    /// <summary>What this home's journal files held before the chain and after each entry since, oldest first.</summary>
    public List<IReadOnlyDictionary<string, byte[]>> Journals => home.Journals;

    /// <summary>Puts this home's journal back to an earlier moment. The records stay.</summary>
    public void PutJournalBack(int moment)
    {
        PlaceJournal(Journals[moment]);
        trace.Add($"The journal is put back to its moment {moment} of {Journals.Count}.");
        home.Reopen();
    }

    /// <summary>What the last command answered.</summary>
    public IReadOnlyList<ReleaseResponse> Answers { get; private set; } = [];

    public void Finish()
    {
        if (host.LastRun is { } run) host.Complete(run);
    }

    /// <summary>Goes to the first or the second home. Every later step is taken there.</summary>
    public void GoTo(int number) => home = homes[number - 1];

    /// <summary>Brings the other home's records here, in place of these or added to them, as a copy of the folder or a pull does.</summary>
    public void Bring(bool added)
    {
        Home here = home;
        home = homes.Single(other => other != here);
        Copy there = Take();
        home = here;
        Restore(added ? there with { Files = there.Files.Concat(Take().Files.Where(file => !there.Files.ContainsKey(file.Key))).ToDictionary() } : there);
        trace.Add($"Home {homes.IndexOf(here) + 1} {(added ? "adds the other home's records to its own." : "takes the other home's records.")}");
    }

    /// <summary>Puts a case's records into the second home, which has never seen a release. The first one's builds stay started.</summary>
    public void RestoreUnknowing(Copy records, Copy end) =>
        Restore(records, end with { Journal = ImmutableDictionary<string, byte[]>.Empty, Builds = 0 });

    public Copy Take() => new(Files().ToDictionary(path => path, path => File.ReadAllBytes(Path.Combine(Service.Root, path)), StringComparer.Ordinal),
        JournalNow(), home.Builds, started);

    private Dictionary<string, byte[]> JournalNow() =>
        JournalPaths().Where(pair => File.Exists(pair.Value)).ToDictionary(pair => pair.Key, pair => File.ReadAllBytes(pair.Value), StringComparer.Ordinal);

    /// <summary>Puts the records back to a copy. This home's journal stays, or is the one of the chain's end where a new case begins.</summary>
    public void Restore(Copy records, Copy? end = null, string? start = null)
    {
        if (start is not null) trace.Clear();
        (Open, over) = (false, false);
        trace.Add(start ?? "The records are put back to an earlier copy.");
        foreach (string path in Files().Where(path => !records.Files.ContainsKey(path)).ToArray()) File.Delete(Path.Combine(Service.Root, path));
        foreach ((string path, byte[] bytes) in records.Files)
        {
            string file = Path.Combine(Service.Root, path);
            if (File.Exists(file)) continue;
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, bytes);
        }

        if (end is not null)
        {
            (home.Builds, started, unaware) = (end.Builds, end.Started, false);
            PlaceJournal(end.Journal);
        }

        home.Reopen();
    }

    private void PlaceJournal(IReadOnlyDictionary<string, byte[]> journal)
    {
        foreach ((string name, string path) in JournalPaths())
        {
            // Written as the runtime writes it. A file that others can read is refused, and a case with one would prove nothing.
            if (!journal.TryGetValue(name, out byte[]? bytes)) File.Delete(path);
            else
            {
                OwnerOnlyState.CreateDirectory(Path.GetDirectoryName(path)!, Service.Session.Home);
                File.WriteAllBytes(path, bytes);
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(path, OwnerOnlyState.FileMode);
            }
        }
    }

    public string Trace => $"{Name}\nThe steps:\n{string.Join('\n', trace)}";

    public void Dispose()
    {
        foreach (Home each in homes.Skip(1)) each.Service.Dispose();
        foreach (Home each in homes) each.Signer.Dispose();
        fixture.Dispose();
    }

    private Home OpenSecond(WritePresenceSigner signer, IReadOnlyList<IDeviceKeyStore>? desk, bool inThisHome)
    {
        string root = Path.Combine(fixture.Run.Scratch, "second", "estate"), state = inThisHome ? fixture.Service.Session.Home : Path.Combine(fixture.Run.Scratch, "second", "home");
        foreach ((string path, byte[] bytes) in before.Files)
        {
            string file = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllBytes(file, bytes);
        }

        Directory.CreateDirectory(state);
        if (!inThisHome) fixture.RememberNotes(state);
        EstateService service = Open();
        return new(() => service, () => { service.Dispose(); service = Open(); }, signer, desk, signsWithDesk: true);

        EstateService Open()
        {
            EstateService opened = EstateService.Open(root, null, state);
            opened.Providers = fixture.Service.Providers;
            opened.WorkerOptions = fixture.Service.WorkerOptions;
            opened.KeyStores = desk;
            return opened;
        }
    }

    private IEnumerable<Func<ReleaseResponse>> Calls(Command command)
    {
        RecordEnvelope product = Service.Session.Load().Latest(fixture.Product);
        ReleaseSubmitRequest submit = fixture.Submit with { Product = product.Id, Expected = product.ComputedHash };
        switch (command)
        {
            case Command.Submit: yield return () => Service.ReleaseSubmit(submit); break;
            case Command.SubmitReconciled: yield return () => Service.ReleaseSubmit(submit with { Reconciliation = "The cause is removed." }); break;
            case Command.Observe: yield return () => Service.ReleaseObserve(fixture.Observe); break;
            case Command.Cancel: yield return () => Service.ReleaseObserve(fixture.Observe with { Cancel = CancelReason }); break;
            case Command.Reconcile: yield return () => Service.ReleaseObserve(fixture.Observe with { Reconcile = true }); break;
            case Command.Resume:
                // Every stop of this copy, approved as far as it can be, not only the current one.
                foreach (RecordEnvelope stop in Stops())
                    yield return () =>
                    {
                        Approve(stop);
                        return Service.ReleaseObserve(fixture.Observe with { Resume = stop.Id });
                    };
                break;
        }
    }

    private void Check(List<ReleaseResponse> answers, bool known)
    {
        var problems = new List<string>();
        if (home.Builds > 1 && !unaware) problems.Add($"The version has {home.Builds} builds from one home.");
        known &= !unaware;
        EstateModel model = Service.Session.Load();
        foreach (RecordEnvelope record in model.Records)
        {
            // Records of a restored copy, and those that stood when the build started, are judged already.
            if (!unaware && judged.Add(record.Id) && (home.Builds > 0 || started.Contains(Release(model, record))) && SaysNothingStarted(record))
                problems.Add($"This record was signed after a build started: {record.Body.GetRawText()}");
        }

        if (known && answers.Any(answer => answer.Recovery?.Evidence == "verified-non-dispatch"
            || answer.Message.Contains("Nothing was dispatched", StringComparison.Ordinal)
            || answer.Message.Contains("Nothing was started", StringComparison.Ordinal)))
            problems.Add("An answer says that nothing was dispatched, after a build started.");
        Assert.True(problems.Count == 0, $"{Name}\n{string.Join('\n', problems)}\n{Trace}");
    }

    // A dispatch operation says so by its status, its reason or what it observed. A failure that names the run it observed says the opposite.
    private static bool SaysNothingStarted(RecordEnvelope record)
    {
        if (record.Type != "operation" || EstateModel.BodyString(record, "action") != ReleaseFlow.DispatchAction) return false;
        JsonElement observed = RunExposure.Child(record.Body, "observed");
        return EstateModel.BodyString(record, "status") is "not-started" or "canceled"
            || EstateModel.BodyString(record, "status") == "known-failure" && RunExposure.Text(observed, "reference") is null
            || RunExposure.Text(observed, "summary")?.Contains("before any dispatch", StringComparison.Ordinal) == true
            || EstateModel.BodyString(record, "reconciliation") is { } reason
                && (reason.Contains("Nothing was dispatched", StringComparison.Ordinal) || reason.Contains("no provider was called", StringComparison.Ordinal));
    }

    /// <summary>The first record of the release that a dispatch operation, or the stop that replaced it, belongs to.</summary>
    private static string Release(EstateModel model, RecordEnvelope operation)
    {
        string root = model.Chain(operation)[0];
        return RunExposure.Text(RunExposure.Child(model.ById[root].Body, "target"), "priorReleaseIntent") is { } prior && model.ById.TryGetValue(prior, out RecordEnvelope? original)
            ? model.Chain(original)[0] : root;
    }

    private HashSet<string> Releases()
    {
        EstateModel model = Service.Session.Load();
        return [.. model.OfType("operation").Where(record => EstateModel.BodyString(record, "action") == ReleaseFlow.DispatchAction).Select(record => Release(model, record))];
    }

    private void Expose() => fixture.PrepareRelease(Service, Exposed, () => new(!changed, "main", fixture.Commit));

    /// <summary>The newest dispatch operation with this status.</summary>
    public RecordEnvelope Operation(string status) => Service.Session.Load().Current("operation").Last(record => EstateModel.BodyString(record, "action") == ReleaseFlow.DispatchAction
        && EstateModel.BodyString(record, "status") == status);

    /// <summary>
    /// The newest attempt to resume a stop whose outcome the records do not know, read from the records alone: it was signed, and neither
    /// its refusal, its run nor its end was. Null when there is none.
    /// </summary>
    public RecordEnvelope? Unknown => Service.Session.Load().Current("operation").FirstOrDefault(record => EstateModel.BodyString(record, "status") is "not-started" or "uncertain"
        && record.Body.GetProperty("target") is var target && RunExposure.Text(target, "releaseStop") is not null && RunExposure.Text(target, "run") is null);

    /// <summary>The newest record of the release itself, and not of a stop that holds it on a line of its own.</summary>
    public RecordEnvelope ReleaseRecord => Service.Session.Load().Current("operation").Last(record => EstateModel.BodyString(record, "action") == ReleaseFlow.DispatchAction
        && RunExposure.Text(record.Body.GetProperty("target"), "priorReleaseIntent") is null);

    /// <summary>The dispatch operation that was written last here, of the release or of its stop; null when there is none.</summary>
    public RecordEnvelope? LastDispatch => Service.Session.Load().Current("operation").Where(record => EstateModel.BodyString(record, "action") == ReleaseFlow.DispatchAction
        && RunExposure.Text(record.Body.GetProperty("target"), "priorReleaseIntent") is null).LastOrDefault();

    /// <summary>Every attempt to resume a stop, as it was signed before its handoff, oldest first.</summary>
    public RecordEnvelope[] Attempts() => [.. Service.Session.Load().OfType("operation").Where(record => EstateModel.BodyString(record, "status") == "uncertain"
        && RunExposure.Text(record.Body.GetProperty("target"), "releaseStop") is not null).OrderBy(record => record.Id, StringComparer.Ordinal)];

    /// <summary>Whether a person canceled a release that was held, which ends its version.</summary>
    public bool CanceledStop => Stops().Length > 0 && Service.Session.Load().Current("operation").Any(record => EstateModel.BodyString(record, "status") == "canceled"
        && EstateModel.BodyString(record, "reconciliation") == CancelReason);

    /// <summary>
    /// Whether a journal holds the entry that the provider verifiably refused this attempt, or the unknown one of these records, and
    /// nothing after it.
    /// </summary>
    public bool Refused(IReadOnlyDictionary<string, byte[]> journal, Copy records, RecordEnvelope? attempt = null)
    {
        Restore(records, records with { Journal = journal });
        return (attempt ?? Unknown) is { } refused
            && new ReleaseDispatchJournal(Service.Session).State("github-releases:example/widget:v1.0.0", refused) == ReleaseClaimState.NothingStarted;
    }

    /// <summary>Every signed operation of this folder.</summary>
    public RecordReference[] Operations() => [.. Service.Session.Load().OfType("operation").Select(record => record.Reference)];

    public RecordEnvelope[] Stops() => [.. Service.Session.Load().OfType("operation").Where(record => OutwardExposure.IsStop(record)
        && record.Supersedes is null && EstateModel.BodyString(record, "action") == ReleaseFlow.DispatchAction)];

    /// <summary>The operator approves this stop, or dismisses its request, when that is there and open; the record of it, or null.</summary>
    public RecordWritten? Approve(RecordEnvelope stop, bool dismiss = false)
    {
        if (Service.Session.Load().Current("operator-request").FirstOrDefault(item => item.Subject == stop.Reference) is not { } request) return null;
        IReadOnlyList<IDeviceKeyStore>? here = Service.KeyStores;
        Service.KeyStores = home.Desk;
        Service.RenderedCutReview = (device, _) => device == home.Signer.Device;
        WriteOutcome approval = dismiss ? Service.OperatorRequestDismiss(request.Id, new(fixture.Operator, Reason: "I do not want it.", Expected: request.ComputedHash))
            : Service.OperatorRequestDone(request.Id, new(fixture.Operator, Expected: request.ComputedHash));
        Service.RenderedCutReview = null;
        Service.KeyStores = here;
        return approval.Written;
    }

    // A new product revision between the intent and its handoff is an admission that changed.
    private void ReviseProduct()
    {
        RecordEnvelope product = Service.Session.Load().Latest(fixture.Product);
        RunEstate.Ok(Service.NewRecord(new("product", fixture.Operator, product.Body, Supersedes: product.Id, Expected: product.ComputedHash)));
    }

    // This folder's journal, and the claims that every folder of the estate in this home shares.
    private Dictionary<string, string> JournalPaths()
    {
        var session = Service.Session;
        string state = Path.GetDirectoryName(EstateLocations.LiveStorePath(session.Root, session.Manifest.Estate, session.Manifest.Profile, session.Home))!;
        return new() { ["journal"] = Path.Combine(state, "release-dispatch.db"), ["shared"] = Path.Combine(Path.GetDirectoryName(state)!, "release-claims.db") };
    }

    private IEnumerable<string> Files() => Directory.EnumerateFiles(Service.Root, "*", SearchOption.AllDirectories)
        .Select(path => Path.GetRelativePath(Service.Root, path)).Where(path => !path.StartsWith(".git", StringComparison.Ordinal));

    /// <summary>The records of one moment, and what this home's journal and the host held then.</summary>
    internal sealed record Copy(IReadOnlyDictionary<string, byte[]> Files, IReadOnlyDictionary<string, byte[]> Journal, int Builds, ImmutableHashSet<string> Started);

    private sealed class ProcessEnded : Exception;

    private sealed class Home(Func<EstateService> service, Action reopen, WritePresenceSigner signer, IReadOnlyList<IDeviceKeyStore>? desk, bool signsWithDesk)
    {
        public EstateService Service => service();
        public WritePresenceSigner Signer => signer;
        public IReadOnlyList<IDeviceKeyStore>? Desk => desk;
        public int Builds { get; set; }
        public List<IReadOnlyDictionary<string, byte[]>> Journals { get; } = [ImmutableDictionary<string, byte[]>.Empty];

        public void Reopen()
        {
            reopen();
            if (signsWithDesk) Service.KeyStores = desk;
        }
    }

    private sealed class Host(ReleaseClaimWorld world) : IReleaseProvider
    {
        private ReleaseExposureExitTests.ProviderStub Stub => world.host;
        public string Provider => Stub.Provider;
        public ProviderDescriptor Descriptor => Stub.Descriptor;
        public string CanonicalDestination(string destination) => Stub.CanonicalDestination(destination);

        public DispatchReceipt Dispatch(DispatchRequest request) => throw new InvalidOperationException("The runtime dispatches with its handoff.");

        public DispatchReceipt Dispatch(DispatchRequest request, Action handedOff)
        {
            if (world.Next == Outcome.RefusedBefore) throw new ProviderRefusedException("The login is missing.");
            if (world.Next == Outcome.RefusedByHost)
            {
                handedOff();
                throw new ProviderRefusedException("The host refused, and its list shows no run.") { VerifiedNonDispatch = true };
            }

            // What stands signed as the build starts was signed before it.
            foreach (RecordEnvelope record in world.Service.Session.Load().Records) world.judged.Add(record.Id);
            world.home.Builds++;
            world.started = world.started.Union(world.Releases());
            DispatchReceipt receipt = Stub.Dispatch(request);
            handedOff();
            return world.Next == Outcome.LostAnswer ? throw new ProviderUncertainException("The answer was lost.") : receipt;
        }

        public ReleaseDispatchObservation? ObserveDispatch(DispatchRequest request) => Stub.ObserveDispatch(request);
        public RunObservation? ObserveRun(string destination, string runId) => Stub.ObserveRun(destination, runId);
        public ReleaseObservation? ObserveRelease(string destination, string tag, IReadOnlyDictionary<string, string> settings) =>
            Stub.ObserveRelease(destination, tag, settings);
        public string ManualPublicationCommand(string destination, string tag) => Stub.ManualPublicationCommand(destination, tag);
    }
}
