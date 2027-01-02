// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Records.Types;
using Vericairn.Runtime.Changes;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using static Vericairn.Runtime.Tests.TargetAuditGapTests;
using static Vericairn.Runtime.Tests.TargetAuditModel;
using Fault = Vericairn.Runtime.Tests.TargetBranch.Fault;
using Finding = Vericairn.Runtime.Tests.TargetAuditModel.Finding;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// Random orders of events on one target: operator actions that merge, wait and finish, audits on demand and observations in two processes
/// on one clone, direct pushes and side commits, a branch that loses its newest commits and checked merges, gets them back, is pushed from an
/// old copy or takes an old commit in under a new merge, also from below the first audited commit, parts of the history and host settings that
/// cannot be read or change for a while, interruptions at each write of an audit, and what the other process does while one reads. What
/// version 0.9.7 named before FIX-267 is the measure: each look finds at least what a look found then with the same records and the same
/// branch, and by <see cref="TargetAuditModel"/> its own question names all of it. A failure states its seed and its steps.
/// </summary>
public sealed class TargetAuditRandomOrderTests
{
    [Theory]
    [MemberData(nameof(Seeds))]
    public void EveryLookNamesAllThatItFoundAndEveryActionGoesOn(int seed)
    {
        using var world = new World(seed);
        for (int turn = 0; turn < world.Turns; turn++) world.Step();
        world.Settle();
    }

    /// <summary>
    /// The suite's own seeds. When an action's own look, the order of the audits, the recovery of a lost ask before each read, its way with the
    /// action or the start after a later audited merge is taken out, several of them fail. A larger range runs on request:
    /// VERICAIRN_AUDIT_ORDER_SEEDS=1-2000.
    /// </summary>
    public static TheoryData<int> Seeds() => Environment.GetEnvironmentVariable("VERICAIRN_AUDIT_ORDER_SEEDS")?.Split('-') is [var first, var last]
        ? [.. Enumerable.Range(int.Parse(first, CultureInfo.InvariantCulture), int.Parse(last, CultureInfo.InvariantCulture) - int.Parse(first, CultureInfo.InvariantCulture) + 1)]
        : [3, 5, 13, 23, 30, 34, 35, 40, 44, 47];

    // Each action adds some twenty signed records, and every write judges the whole estate.
    private const int Actions = 4;
    private const string VisibilityUnread = "The host's visibility could not be read.";
    private const string RulesUnread = "The required host rules could not be read.";
    private const string Rewritten = "The first-parent path no longer reaches the recorded baseline. The target may have been rewritten.";
    // The writes of an audit. The question is lost more often than the others, because that leaves something behind.
    private static readonly string[] AuditWrites = ["not-started", "dispatched", "settle", "ask", "ask"];

    /// <summary>One command in one process: what it last read, what it wrote, and the write at which it is interrupted, once or each time.</summary>
    private sealed class Run(int process, string command, string? interruptedAt, bool once, bool waits, int began)
    {
        internal int Process => process;
        internal string Command => command;
        internal bool Waits => waits;
        internal int Began => began;
        internal string? InterruptedAt { get; private set; } = interruptedAt;
        internal bool Interrupted { get; private set; }

        /// <summary>The last look, whether it was interrupted, and its receipt once that is on record.</summary>
        internal Look? Look { get; private set; }
        internal bool LookInterrupted { get; private set; }
        internal string? Receipt { get; set; }
        internal HashSet<string> Runs { get; } = new(StringComparer.Ordinal);
        internal int TargetChecks { get; set; }

        internal void Read(Look look) => (Look, LookInterrupted, Receipt) = (look, false, null);
        internal void Interrupt()
        {
            (Interrupted, LookInterrupted) = (true, true);
            if (once) InterruptedAt = null;
            throw new IOException("Interrupted write.");
        }
    }

    private sealed record OperatorAction(OperatorRecordRequest Request, string Merge, string Landing);

    private sealed class World : IDisposable
    {
        private readonly int seed;
        private readonly Random random;
        private readonly TestEstate estate = new(3);
        private readonly string product;
        private readonly EstateService[] processes;
        private readonly WorkingTree tree;
        private readonly Host host;
        private readonly TargetAuditModel model;
        private readonly Queue<OperatorRecordRequest> requests = [];
        private readonly List<OperatorAction> actions = [];
        private readonly Stack<Run> running = new();
        private readonly List<string> steps = [];

        // The target's branch, its oldest commit, where the first merge found it, the tips that it was moved away from, the one of them that was last, the merges whose
        // checks have passed, and the starts of the audits on demand.
        private readonly TargetBranch branch = new();
        private readonly string root;
        private string? first;
        private readonly List<string> earlier = [];
        private string? moved;
        private readonly HashSet<string> passed = new(StringComparer.Ordinal);
        private readonly List<string> starts = [];
        private Fault? fault;
        private string? visibility = "private";
        private CheckedPushRulesObservation rules = Rules(false, CheckedPushStatus.Context);

        // When a passing target run came on record, and the records in the working tree that belong to no operator action.
        private readonly Dictionary<string, (int At, string Landing)> runs = new(StringComparer.Ordinal);
        private readonly HashSet<string> onDemand = new(StringComparer.Ordinal);
        private readonly HashSet<string> foreign = new(StringComparer.Ordinal);
        private bool unfinished;
        private bool settling;
        private bool nextPasses;
        private Action? during;
        private int clock;
        private int commits;
        private int questions;
        private (int All, int Merged) oldCopies;
        private int pastEnd;

        internal World(int seed)
        {
            this.seed = seed;
            random = new(seed);
            model = new(Check);
            string by = estate.OperatorId;
            RecordEnvelope repository = estate.Add("resource", by, """{"kind":"repository","name":"Widget","role":"Estate","location":{"github":"Example/widget"},"visibility":"private"}""");
            product = estate.Add("product", by, $$"""
                {"name":"Widget","slug":"widget","summary":"A widget.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Commands."}],
                 "changes":{"provider":"memory-pull-requests","repository":"{{repository.Id}}","target":"main","requiredChecks":["tests","{{CheckedPushStatus.Context}}"]} }
                """).Id;
            for (int number = 1; number <= Actions; number++)
            {
                RecordEnvelope order = estate.Add("work-order", by, $$"""{"key":"M-{{number}}","kind":"milestone","title":"Milestone {{number}}","intent":"Finish.","scope":["work"],"exitQuestion":"Done?","inputs":[],"deliverables":["result"]}""");
                estate.Add("work-status", by, """{"status":"submitted","note":"Ready."}""", order.Reference);
                requests.Enqueue(new("acceptance", by, JsonSerializer.SerializeToElement(new { statement = "I accept this milestone.", basis = Array.Empty<string>(), self = true }),
                    $"work-order:{order.Id}:{order.ComputedHash}", WaitSeconds: 0));
            }
            RepositoryClones.Register(estate.Estate.Id, repository.Id, estate.Root);
            root = branch.Tip = branch.Add(Commit());
            for (int below = random.Next(1, 4); below > 0; below--) branch.Tip = branch.Add(Commit(), branch.Tip);
            tree = new(estate.Root, Commit) { Head = branch.Tip };
            host = new(this);
            processes = [Open(0), Open(1)];
            string device = processes[0].DeviceCreate(new(by, "Operator device", "file")).Written!.Id;
            Assert.True(processes[0].DeviceAdmit(new(device, by, "Admit the operator's own device.")).Ok);
            tree.CommitAll();
        }

        private string By => estate.OperatorId;
        private OperatorAction? Active => unfinished ? actions[^1] : null;

        private EstateService Open(int process)
        {
            EstateService service = EstateService.Open(estate.Root);
            service.Providers = new() { RecordCommitAdapter = tree, PushAdapter = host, SecretScanner = host };
            service.Providers.Register(host);
            SoftwareEffectReviews.Register(service.Providers);
            service.BeforeValidatingRecords = records =>
            {
                if (running.TryPeek(out Run? run) && run.InterruptedAt is { } step && records.Any(record => At(record.Envelope, step))) run.Interrupt();
            };
            Action<RecordEnvelope>? written = service.Session.Written;
            service.Session.Written = record =>
            {
                written?.Invoke(record);
                if (running.TryPeek(out Run? run)) Recorded(run, record);
            };
            return service;
        }

        // Every second world mostly moves its branch and looks at it, and one in ten mostly looks at a branch that cannot be read whole.
        internal int Turns => seed % 2 == 1 ? 12 : seed % 10 == 4 ? 14 : 16;

        internal void Step()
        {
            if (actions.Count == 0) { NextAction(); return; }
            if (seed % 2 == 1 && random.Next(4) != 0)
            {
                switch (random.Next(6))
                {
                    case 0: OldCopy(); break;
                    case 1: PassOver(); break;
                    default: Push(); break;
                }
                return;
            }
            if (seed % 10 == 4 && random.Next(3) != 0) { Hide(); return; }
            // A lost question often meets an action or an observation before the next audit.
            switch (model.Lost.Length > 0 && random.Next(2) == 0 ? random.Next(12, 18) : random.Next(22))
            {
                case <= 3: Push(); break;
                case 4 or 5: BreakOrMend(); break;
                case 6 or 7: ChangeSettings(); break;
                case 8: Pass(); break;
                case 9 or 10 or 11: Audits(); break;
                case 12 or 13: Observe(); break;
                case 14 or 15 when Active is not null: Finish(); break;
                case 18 or 19: OldCopy(); break;
                case 20 or 21: PassOver(); break;
                default: NextAction(); break;
            }
        }

        // The operator finishes what is open, commits what belongs to no action, and the next action starts in a clean working tree.
        internal void Settle()
        {
            steps.Add("settle");
            passed.UnionWith(actions.Select(action => action.Landing));
            settling = true;
            if (Active is not null) Finish();
            Audit(from: null);
            tree.CommitPaths(foreign);
            foreign.Clear();
            NextAction();
            Check(!unfinished, "the last action did not finish");
            // A finished action still answers with its own evidence, whatever closed and came back since.
            foreach (OperatorAction action in actions)
                Check(processes[0].OperatorRecord(action.Request, TestContext.Current.CancellationToken) is { Ok: true }, "a finished action no longer answers");
            Check(processes[0].Validate().Errors == 0, "the estate has errors");
            TargetAuditStarts.Compare(processes[0].Session.Load(), Check);
            TestContext.Current.TestOutputHelper?.WriteLine($"Seed {seed}: {questions} questions name {model.Named.All} findings, {model.Named.Again} of them again. "
                + $"The branch came back from {oldCopies.All} old copies, {oldCopies.Merged} of them with a checked merge. "
                + $"{pastEnd} audits of a merge started after it.");
        }

        // The branch grows, or is moved as somebody with the right to push can move it. What leaves it mostly comes back, and somebody often
        // looks in between, because only that says what the branch was without.
        private void Push()
        {
            for (int more = random.Next(1, 4); more > 0; more--) Grow();
            if (random.Next(3) == 0) return;
            string? start = Start();
            LookAround(start);
            for (int moves = random.Next(1, 5); moves > 0; moves--)
            {
                Move();
                LookAround(start);
            }
        }

        // An old copy from below the first audited commit is on the branch for a while, and mostly a checked merge lands on it. Then the
        // branch goes back, and all that it had is on it again.
        private void OldCopy()
        {
            string before = branch.Tip;
            int merges = actions.Count;
            string[] below = [.. branch.Line(before).SkipWhile(commit => commit != first).Skip(1)];
            if (below.Length == 0) { Push(); return; }
            string? start = random.Next(2) == 0 ? null : Start();
            branch.Tip = below[random.Next(below.Length)];
            steps.Add($"the branch is reset to {Short(branch.Tip)}, which is older than the first merge");
            Left(before);
            if (random.Next(3) == 0) LookAround(start);
            if (random.Next(5) != 0) NextMerge();
            else Grow();
            LookAround(start);
            oldCopies = (oldCopies.All + 1, oldCopies.Merged + (actions.Count > merges ? 1 : 0));
            string old = branch.Tip;
            branch.Tip = before;
            steps.Add($"the branch goes back to {Short(branch.Tip)}");
            Left(old);
            LookAround(start);
            if (random.Next(2) == 0) NextAction();
        }

        // A merge is audited while something cannot be read, and a later merge's audit reads past it. Then the older one is observed again, where
        // it is or after the branch was put back to it.
        private void PassOver()
        {
            int merges = actions.Count;
            if (random.Next(2) == 0) fault = new("end", branch.Tip, "The end of the branch could not be read.");
            else visibility = null;
            steps.Add(fault is { Kind: "end" } ? "unread: the end of the branch" : "host: no visibility");
            NextMerge();
            (fault, visibility, rules) = (null, "private", Rules(false, CheckedPushStatus.Context));
            steps.Add("all can be read again");
            if (actions.Count == merges) return;
            if (random.Next(2) == 0) Grow();
            NextMerge();
            string before = branch.Tip, older = actions[merges].Landing;
            if (actions.Count > merges + 1 && random.Next(2) == 0 && branch.Line(before).Contains(older))
            {
                branch.Tip = older;
                steps.Add($"the branch is put back to merge {Short(older)}");
                Left(before);
            }
            Observe(merges);
            if (random.Next(2) == 0) LookAround(null);
        }

        // The next action, which no pending check holds back.
        private void NextMerge()
        {
            passed.UnionWith(actions.Select(action => action.Landing));
            NextAction(passes: true);
        }

        // What cannot be read comes and goes while the branch moves, and the looks mostly come from the same start.
        private void Hide()
        {
            Grow();
            string? start = Start();
            for (int looks = random.Next(3, 7); looks > 0; looks--)
            {
                int change = random.Next(4);
                if (change == 0) Move();
                else if (change < 3) BreakOrMend();
                Audit(random.Next(4) == 0 ? Start() : start);
            }
        }

        // The looks around a move mostly come from the same start.
        private void LookAround(string? start)
        {
            switch (random.Next(8))
            {
                case 0: break;
                case 1 or 2: Observe(); break;
                case 3: Audit(Start()); break;
                default: Audit(start); break;
            }
        }

        private void Grow()
        {
            string before = branch.Tip;
            string[] parents = random.Next(2) == 0 ? [before, branch.Add(Commit(), before)] : [before];
            branch.Tip = branch.Add(new TargetBranch.Commit(Commit(), parents, random.Next(5) == 0));
            steps.Add($"direct push {Short(branch.Tip)}{(parents is [_, var side] ? " with side commit " + Short(side) : "")}{(branch[branch.Tip].ChangesWorkflow ? " and a workflow change" : "")}");
        }

        private void Move()
        {
            string before = branch.Tip;
            string[] line = [.. branch.Line(before).Skip(1)];
            switch (random.Next(11))
            {
                case >= 8 when moved is not null && moved != before:
                    branch.Tip = moved;
                    steps.Add($"the last move is taken back, to {Short(branch.Tip)}");
                    break;
                case <= 2 when earlier.Count > 0:
                    branch.Tip = earlier[random.Next(earlier.Count)];
                    steps.Add($"the branch goes back to {Short(branch.Tip)}");
                    break;
                case <= 5 when line.Length > 0:
                    branch.Tip = line[random.Next(Math.Min(line.Length, 5))];
                    steps.Add($"the branch is reset to {Short(branch.Tip)}");
                    break;
                case 6 when line.Length > 0:
                    string old = line[random.Next(line.Length)];
                    branch.Tip = branch.Add(Commit(), old);
                    steps.Add($"push {Short(branch.Tip)} from an old copy at {Short(old)}");
                    break;
                case 7 when Elsewhere() is { } other:
                    branch.Tip = random.Next(3) == 0 ? branch.Add(Commit(), other, before) : branch.Add(Commit(), before, other);
                    steps.Add($"direct merge {Short(branch.Tip)} of {string.Join(" and ", branch[branch.Tip].Parents.Select(Short))}");
                    break;
                default:
                    Grow();
                    break;
            }
            Left(before);
        }

        private void Left(string before)
        {
            moved = before;
            earlier.Remove(before);
            if (!branch.Line(branch.Tip).Contains(before)) earlier.Add(before);
        }

        // An earlier tip that the branch does not have now.
        private string? Elsewhere()
        {
            HashSet<string> held = branch.Reach(branch.Tip);
            string[] others = [.. earlier.Where(tip => !held.Contains(tip))];
            return others.Length == 0 ? null : others[random.Next(others.Length)];
        }

        private void BreakOrMend()
        {
            if (fault is not null && random.Next(2) == 0) fault = null;
            else
            {
                string[] line = [.. branch.Line(branch.Tip).Where(landing => landing != root).DefaultIfEmpty(root)];
                string at = line[random.Next(line.Length)];
                string kind = random.Next(branch[at].Parents.Length < 2 ? 4 : 6) switch { 0 => "end", 1 => "workflow", 2 => "link", 3 => "list", _ => "side" };
                fault = new(kind, at, kind switch
                {
                    "workflow" => "The queue workflow could not be read there.",
                    "end" => "The end of the branch could not be read.",
                    _ => random.Next(3) == 0 ? "A newer page could not be read." : "An older page could not be read.",
                });
            }
            steps.Add(fault is null ? "the whole history can be read" : $"unread: {fault.Kind} at {Short(fault.Landing)}, \"{fault.Reason}\"");
        }

        private void ChangeSettings()
        {
            if (random.Next(2) == 0) visibility = random.Next(5) switch { 0 => null, 1 or 2 => "public", _ => "private" };
            else rules = random.Next(6) switch
            {
                0 => new(false, [], false),
                1 => Rules(false),
                2 => Rules(true),
                3 => Rules(true, CheckedPushStatus.Context),
                _ => Rules(false, CheckedPushStatus.Context),
            };
            steps.Add($"host: {visibility ?? "no visibility"}, {(rules.Complete ? $"queue {rules.MergeQueueRequired}, checks {string.Join(' ', rules.RequiredChecks)}" : "no rules")}");
        }

        // Audits from two starts that take turns: after a gap, one of the two can read only the rest of it.
        private void Audits()
        {
            string?[] starts = [Start(), Start()];
            for (int look = random.Next(1, 5); look > 0 && model.Lost.Length == 0; look--) Audit(starts[look % 2]);
        }

        private string? Start()
        {
            string[] line = [.. branch.Line(branch.Tip)];
            string? start = random.Next(6) switch
            {
                0 => null,
                1 when fault is not null && branch.Reach(branch.Tip).Contains(fault.Landing) => fault.Landing,
                2 or 3 when starts.Count > 0 => starts[random.Next(starts.Count)],
                _ => line[random.Next(line.Length)],
            };
            if (start is not null && !starts.Contains(start)) starts.Add(start);
            return start;
        }

        private void Audit(string? from)
        {
            Command("changes audit" + (from is null ? "" : " from " + Short(from)), service =>
            {
                ChangeResponse answer = service.ChangesAudit(new(product, By) { From = from });
                return (answer.Observation, answer.Ask, answer.Message);
            }, run => Check(run.Look is null || run.Look.Start == (from ?? first), "the audit on demand starts elsewhere"));
        }

        private void Observe(int? number = null)
        {
            // The runtime's own advice after a lost question names its audit or its merge.
            string merge = actions[number ?? random.Next(actions.Count)].Merge;
            string operation = number is null && random.Next(3) == 0 && model.Lost is [var receipt, ..] ? receipt : merge;
            bool looks = operation == merge && !HasWholeAudit(merge);
            Command((operation == merge ? "changes observe of merge " + (1 + actions.FindIndex(action => action.Merge == merge)) : "changes observe of an audit"), service =>
            {
                ChangeResponse answer = service.ChangesObserve(new(operation, By));
                return operation == merge ? (answer.Audit, answer.AuditAsk, answer.Message) : (answer.Observation, answer.Ask, answer.Message);
            }, run => Check(!looks || run.Look is not null || run.Interrupted, "the observation did not read the history of a merge without a whole audit"));
        }

        // Whether the merge's newest audit is whole. Before FIX-267 an observation read the history again exactly when it is not.
        private bool HasWholeAudit(string merge) => processes[0].Session.Load().Current("operation").Where(IsAuditReceipt)
            .Where(audit => audit.Body.GetProperty("target").TryGetProperty("operation", out JsonElement of) && of.ValueEquals(merge))
            .OrderBy(audit => audit.AtTime).ThenBy(audit => audit.Id, StringComparer.Ordinal).LastOrDefault()
            is { } newest && newest.Body.GetProperty("target").GetProperty("complete").ValueEquals("true");

        private void Finish()
        {
            OperatorAction action = Active!;
            bool again = random.Next(3) == 0;
            int wait = Wait();
            Act(again ? "operator record again" : "operator unfinished --finish", wait, service => again
                ? service.OperatorRecord(action.Request with { WaitSeconds = wait }, TestContext.Current.CancellationToken)
                : service.OperatorFinish(new(By, wait), TestContext.Current.CancellationToken), (run, response) => Finished(run, response, action, mayStop: false));
        }

        private void NextAction(bool passes = false)
        {
            // The last request is for the end, when the next action has to start.
            if (requests.Count == (settling ? 0 : 1)) return;
            if (foreign.Count > 0 && (settling || random.Next(4) != 0))
            {
                tree.CommitPaths(foreign);
                foreign.Clear();
                steps.Add("the operator commits the audits on demand");
            }
            OperatorAction? before = Active;
            bool clean = foreign.Count == 0;
            tree.Switch(branch.Tip);
            nextPasses = settling || passes || random.Next(2) == 0;
            int wait = Wait();
            OperatorRecordRequest request = requests.Peek() with { WaitSeconds = wait };
            Act("operator record", wait, service => service.OperatorRecord(request, TestContext.Current.CancellationToken), (run, response) =>
            {
                if (actions.Count > 0 && actions[^1].Request.Subject == request.Subject)
                {
                    Check(clean, "a new action started in a working tree that holds other records");
                    requests.Dequeue();
                    Finished(run, response, actions[^1], mayStop: foreign.Count > 0);
                }
                else if (before is not null && response.Message.StartsWith("An earlier operator action is unfinished", StringComparison.Ordinal))
                    Finished(run, response with { Status = "stopped" }, before, mayStop: false);
                else
                {
                    Check(foreign.Count > 0, "a new action was refused in a clean working tree: " + response.Message);
                    unfinished = false;
                }
            });
        }

        // The working tree is looked at before each poll of a wait, so a short one is enough.
        private int Wait() => !settling && random.Next(8) == 0 ? 1 : 0;

        // An action finishes exactly when its merge's run has passed and its own look, begun after that run was on record, has its question.
        private void Finished(Run run, OperatorRecordResponse response, OperatorAction action, bool mayStop)
        {
            if (response.Status != "completed")
            {
                bool ready = runs.Any(item => item.Value.Landing == action.Landing && (item.Value.At < run.Began || run.Runs.Contains(item.Key)));
                Check(run.Interrupted || mayStop || !ready, "the action did not go on: " + response.Message + " " + response.NextStep);
                return;
            }
            unfinished = false;
            ChangeResponse change = response.Change!;
            Check(runs.TryGetValue(change.Observation!.Id, out var passing) && run.Look?.Began > passing.At && !run.LookInterrupted,
                "the action finished without a look of its own after its run");
            Answered(run, (change.Audit, change.AuditAsk, change.Message));
        }

        private void Act(string command, int wait, Func<EstateService, OperatorRecordResponse> act, Action<Run, OperatorRecordResponse> judge)
        {
            OperatorRecordResponse? response = null;
            Command(command, service =>
            {
                response = act(service);
                return null;
            }, run => judge(run, response!), process: 0, waits: wait > 0);
        }

        private void Command(string command, Func<EstateService, (RecordWritten? Audit, RecordWritten? Ask, string Message)?> act, Action<Run>? judge = null,
            int? process = null, bool waits = false)
        {
            bool nested = running.Count > 0;
            int by = process ?? (nested ? 1 - running.Peek().Process : random.Next(2));
            string? interruptedAt = !settling && random.Next(3) == 0 ? AuditWrites[random.Next(AuditWrites.Length)] : null;
            var run = new Run(by, command, interruptedAt, once: random.Next(2) == 0, waits, clock);
            steps.Add($"{(nested ? "  meanwhile " : "")}process {by}: {command}{(waits ? " and wait" : "")}{(interruptedAt is null ? "" : ", interrupted at " + interruptedAt)}");
            Action? outer = during;
            during = nested || settling || random.Next(3) != 0 ? null : Meanwhile;
            running.Push(run);
            var answer = act(processes[by]);
            running.Pop();
            during = outer;
            if (answer is { } given) Answered(run, given);
            judge?.Invoke(run);
        }

        private void Meanwhile()
        {
            for (int turn = random.Next(1, 3); turn > 0; turn--)
                switch (random.Next(7))
                {
                    case 0: BreakOrMend(); break;
                    case 1: ChangeSettings(); break;
                    case 2: Pass(); break;
                    case 3 or 4: Audit(Start()); break;
                    default: Observe(); break;
                }
        }

        private void Pass()
        {
            passed.Add(actions[^1].Landing);
            steps.Add("the checks of the last merge pass");
        }

        // What a command answers after its own look: the receipt that says what the look saw, and the question about it.
        private void Answered(Run run, (RecordWritten? Audit, RecordWritten? Ask, string Message) answer)
        {
            if (run.Look is not { } look || run.LookInterrupted) return;
            Check(run.Receipt is not null && answer.Audit?.Id == run.Receipt, "the answer does not give the audit of its own look: " + answer.Message);
            model.Answered(run.Receipt!, answer.Ask?.Id);
            RecordEnvelope receipt = processes[0].Session.Load().ById[run.Receipt!];
            string evidence = string.Join(' ', receipt.Body.GetProperty("evidence").EnumerateArray().Select(item => item.GetProperty("summary").GetString()));
            Check(look.Found.All(finding => evidence.Contains(finding.Sentence, StringComparison.Ordinal)), "the answer's audit does not show what the look saw");
            Check((EstateModel.BodyString(receipt, "status") == "observed-success") == look.Whole, "the answer's audit has another coverage than the look");
        }

        private void Recorded(Run run, RecordEnvelope record)
        {
            if (record.Type == "ask" && record.Subject is { Type: "operation" } subject)
            {
                // A question belongs to the action of its merge. One that an earlier audit on demand lost belongs to the action that is open,
                // or to the one whose merge the command looks at.
                bool recovered = run.Receipt != subject.Id;
                bool travels = !onDemand.Contains(subject.Id) || recovered && (Active is not null || !run.Command.StartsWith("changes audit", StringComparison.Ordinal)
                    && !run.Command.EndsWith("an audit", StringComparison.Ordinal));
                if (!travels) foreign.Add(record.ExpectedPath);
                questions++;
                model.Ask(subject.Id, record.Id, EstateModel.BodyString(record, "question")!);
                return;
            }
            if (record.Type != "operation" || !record.Body.TryGetProperty("target", out JsonElement target)) return;
            bool settled = EstateModel.BodyString(record, "status") == "observed-success";
            string? observation = target.TryGetProperty("observation", out JsonElement kind) ? kind.GetString() : null;
            bool demanded = observation == "target-history" && !target.TryGetProperty("operation", out _);
            if (demanded) foreign.Add(record.ExpectedPath);
            if (EstateModel.BodyString(record, "action") == "change-merge" && settled)
            {
                actions.Add(new(requests.Peek(), record.Id, target.GetProperty("mergeCommit").GetString()!));
                unfinished = true;
            }
            else if (observation == "target-run" && settled && record.Body.GetProperty("checks").GetArrayLength() > 0)
            {
                runs[record.Id] = (++clock, target.GetProperty("mergeCommit").GetString()!);
                run.Runs.Add(record.Id);
            }
            else if (IsAuditReceipt(record))
            {
                if (demanded) onDemand.Add(record.Id);
                run.Receipt = record.Id;
                model.Record(record.Id, run.Look!, ++clock);
            }
        }

        // One read of the target. What it saw is fixed here, whatever the other process does before the read is recorded.
        private TargetHistoryObservation Read(string baseline, string? through)
        {
            TargetHistoryObservation observed = branch.Read(baseline, through, fault);
            string? seen = visibility;
            CheckedPushRulesObservation required = rules;
            List<Finding> found = [.. Found(observed)];
            if (seen != "private") found.Add(seen is null ? new(VisibilityUnread, Asks: false) : new("The host reports public visibility."));
            found.AddRange(Unmet(required).Select(sentence => new Finding(sentence, Asks: sentence != RulesUnread)));
            var look = new Look(++clock, baseline, observed.Complete && seen is not null && required.Complete, found);
            Run run = running.Peek();
            // The look before this one recorded nothing, because another process had recorded something meanwhile.
            Check(run is not { Look: { } last, LookInterrupted: false, Receipt: null } || last.Began < model.Recorded, "a look is not on record, and nothing else came on record");
            run.Read(look);
            steps.Add($"    reads {Short(baseline)} to {(through is null ? "the tip " : "")}{Short(through ?? observed.Head ?? branch.Tip)}: {string.Join(' ', found.Select(finding => finding.Sentence))}");
            if (through is not null) Compare(baseline, through, found);

            Action? meanwhile = during;
            during = null;
            meanwhile?.Invoke();
            host.Visibility = seen;
            host.AuditRules = required;
            return observed;
        }

        private IEnumerable<Finding> Found(TargetHistoryObservation observed)
        {
            foreach (string commit in observed.Commits.Select(row => row.Commit).Concat(observed.AdditionalCommits.Select(row => row.Commit)))
                if (!actions.Exists(action => action.Landing == commit)) yield return new(Unmatched(commit));
            foreach (TargetHistoryCommit row in observed.Commits.Where(row => row.QueueWorkflowChanged))
                yield return new($"Target commit `{row.Commit}` changed the checked-push queue workflow.");
            if (observed.BaselineMissing) yield return new(Rewritten);
            // An unread workflow alone keeps the audit open and asks nothing.
            if (observed.Reason is { } reason) yield return new(reason, Asks: observed.CommitHistoryRead != true || observed.BaselineMissing);
        }

        // The audit of a merge starts where it started before FIX-267 with the same records. So it finds all that an audit found then, without an
        // exception, and nobody missed a question about what is below its start.
        private void Compare(string baseline, string through, List<Finding> found)
        {
            EstateModel records = processes[0].Session.Load();
            string before = TargetAuditStarts.Start(records, records.ById[actions.Find(action => action.Landing == through)!.Merge], through);
            string[] silent = [.. Found(branch.Read(before, through, fault)).Select(finding => finding.Sentence).Except(found.Select(finding => finding.Sentence))];
            Check(silent.Length == 0, "an audit named this before FIX-267, and this one does not: " + string.Join(" ", silent));
            Check(baseline == before, $"the audit starts at {Short(baseline)}, and before FIX-267 at {Short(before)}");
            if (baseline != through && branch.Line(baseline).Contains(through)) pastEnd++;
            HashSet<string> older = branch.Reach(first!);
            foreach (string commit in branch.Reach(baseline).Where(commit => !older.Contains(commit) && !actions.Exists(action => action.Landing == commit)))
                Check(model.IsAsked(Unmatched(commit)), $"the audit starts after {Short(commit)}, about which nobody was asked");
        }

        private static string Unmatched(string commit) => $"Target commit `{commit}` has no recorded checked merge.";

        private static CheckedPushRulesObservation Rules(bool queue, params string[] checks) => new(true, checks, queue);

        private static IEnumerable<string> Unmet(CheckedPushRulesObservation rules)
        {
            const string differ = "The host target rules differ from the declaration: ";
            bool status = rules.RequiredChecks.Contains(CheckedPushStatus.Context);
            if (!rules.Complete) yield return RulesUnread;
            else if (!rules.MergeQueueRequired && !status) yield return differ + "the host does not require `vericairn/checked-push`.";
            if (rules.Complete && rules.MergeQueueRequired && status) yield return differ + "the host requires `vericairn/checked-push` in its merge queue, where no push reports it.";
            if (rules.Complete && rules.MergeQueueRequired) yield return differ + "the host does not require the merge queue's check `vericairn-checked-push`.";
        }

        private static bool At(RecordEnvelope record, string step) => step switch
        {
            "ask" => record.Type == "ask",
            "settle" => IsAuditReceipt(record),
            _ => record.Type == "operation" && record.Body.TryGetProperty("target", out JsonElement target) && target.TryGetProperty("observation", out JsonElement kind)
                && kind.ValueEquals("target-history") && !IsAuditReceipt(record) && EstateModel.BodyString(record, "status") == step,
        };

        private static string Id(int number) => number.ToString("x40", CultureInfo.InvariantCulture);
        private static string Short(string id) => id[^3..].TrimStart('0');
        private string Commit() => Id(++commits);
        private void Check(bool condition, string problem) => Assert.True(condition, $"Seed {seed}: {problem}\n{string.Join('\n', steps)}");

        public void Dispose()
        {
            foreach (EstateService process in processes) process.Dispose();
            estate.Dispose();
        }

        /// <summary>The host: pull requests and checks in memory, and the target's history from the world.</summary>
        private sealed class Host(World world) : IPushAdapter, ISecretScanner, ICheckedPushProvider, ITargetHistoryProvider
        {
            private readonly MemoryPullRequestProvider memory = new();
            private string? pushed;
            internal string? Visibility { get; set; }
            /// <summary>What the next audit reads. A merge needs the declared rules, so it always sees them met.</summary>
            internal CheckedPushRulesObservation? AuditRules { get; set; }

            public string Provider => memory.Provider;
            public ProviderDescriptor Descriptor => memory.Descriptor with { Operations = [.. memory.Descriptor.Operations, "observe-target-history"] };
            public string PushRemote(string destination) => memory.PushRemote(destination);
            public PushPlan Prepare(string directory, string remote, string branch, string target, string head) => throw new NotSupportedException();
            public PushPlan Prepare(string directory, string remote, string branch, string target, string head, IReadOnlyList<string> recorded)
            {
                memory.Checks = [new("tests", head, "completed", "success")];
                memory.TargetHead = world.branch.Tip;
                return new(branch, target, head, world.branch.Tip, null, world.branch.Tip);
            }
            public SecretScan Scan(string directory, PushPlan plan) => new("scanner", "1.0.0", plan.Range, "passed", 0);
            public void Push(string directory, string remote, PushPlan plan, SecretScan scan) => throw new NotSupportedException();
            public void Push(string directory, string remote, PushPlan plan, SecretScan scan, IReadOnlyList<string> recorded) => pushed = plan.Head;
            public string? Observe(string directory, string remote, string branch) => pushed;
            public IReadOnlyList<PushedCommit> CommitMessages(string directory, PushPlan plan) => [new(plan.Head, "Record the operator action.")];
            public ChangeReceipt Open(string destination, string branch, string target, string head, string title, string body) => memory.Open(destination, branch, target, head, title, body);
            public PullRequestObservation? Observe(string destination, string numberOrBranch) => memory.Observe(destination, numberOrBranch);
            public ChangeReceipt Merge(string destination, string number, string head)
            {
                // The merge can also bring in commits of an old copy, which its own head does not have.
                string? old = world.random.Next(3) == 0 ? world.Elsewhere() : null;
                world.first ??= world.branch.Tip;
                string id = world.branch.Tip = world.branch.Add(world.Commit(), old is null ? [world.branch.Tip] : [world.branch.Tip, old]);
                if (world.nextPasses) world.passed.Add(id);
                memory.MergeCommit = id;
                world.steps.Add($"    merge {Short(id)}{(old is null ? "" : " with " + Short(old))}");
                return memory.Merge(destination, number, head);
            }
            public TargetObservation ObserveTarget(string destination, string branch, string commit)
            {
                if (world.running.Peek() is { Waits: true } run && run.TargetChecks++ == 1) world.passed.Add(commit);
                return new(branch, commit, world.passed.Contains(commit) ? [new("tests", commit, "completed", "success")] : []);
            }
            public MergeQueueObservation ObserveQueue(string destination, string number) => memory.ObserveQueue(destination, number);
            public void SetCheckedPushStatus(string destination, string head) => memory.SetCommitStatus(destination, head, CheckedPushStatus.Context);
            public CheckedPushRulesObservation ObserveCheckedPushRules(string destination, string branch)
            {
                CheckedPushRulesObservation seen = AuditRules ?? Rules(false, CheckedPushStatus.Context);
                AuditRules = null;
                return seen;
            }
            public string? ObserveVisibility(string destination) => Visibility;
            // A push needs the recorded visibility, so it always sees that.
            public RepositoryVisibility ObserveRepositoryVisibility(string destination, CancellationToken cancellationToken = default) =>
                memory.ObserveRepositoryVisibility(destination, cancellationToken);
            public TargetHistoryObservation ObserveTargetHistory(string destination, string branch, string baseline, string? through, CancellationToken cancellationToken) => world.Read(baseline, through);
        }
    }

    /// <summary>The clone's working tree. It refuses each step of an action while it holds a record that is neither committed nor let through.</summary>
    private sealed class WorkingTree(string root, Func<string> commit) : IRecordCommitAdapter
    {
        private readonly HashSet<string> committed = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> heads = new(StringComparer.Ordinal);
        private string branch = "main";
        internal required string Head { get; set; }

        internal void CommitAll() => committed.UnionWith(Files());
        internal void CommitPaths(IEnumerable<string> paths) => committed.UnionWith(paths);
        internal void Switch(string head) => (branch, Head) = ("main", head);

        public RecordCommitBasis Prepare(string directory) => Prepare(directory, new HashSet<string>());
        public RecordCommitBasis Prepare(string directory, IReadOnlySet<string> receipts)
        {
            Clean(receipts);
            return new(branch, Head);
        }
        public void Branch(string directory, RecordCommitBasis basis, string next, IReadOnlyDictionary<string, string> files) => throw new NotSupportedException();
        public void Branch(string directory, RecordCommitBasis basis, string next, IReadOnlyDictionary<string, string> files, IReadOnlySet<string> receipts)
        {
            Clean([.. receipts, .. files.Keys]);
            branch = next;
        }
        public string Commit(string directory, string name, string basis, IReadOnlyDictionary<string, string> files, IReadOnlySet<string> receipts) => throw new NotSupportedException();
        public string Commit(string directory, string name, string basis, IReadOnlyDictionary<string, string> files, IReadOnlySet<string> receipts, IReadOnlyDictionary<string, string> carried)
        {
            Clean([.. receipts, .. files.Keys]);
            committed.UnionWith(files.Keys.Concat(carried.Keys));
            return Head = heads[name] = commit();
        }
        public void Check(string directory, string name, string head, IReadOnlySet<string> receipts)
        {
            Clean(receipts);
            if (branch != name || Head != head) throw new ProviderRefusedException("The branch moved.");
        }
        public void Verify(string directory, string head, string basis, IReadOnlyDictionary<string, string> files) { }
        public void Verify(string directory, string head, string basis, IReadOnlyDictionary<string, string> files, IReadOnlyDictionary<string, string> carried) { }
        public bool HasRuntimeCommitMetadata(string directory, string head, string recordPath, int carriedCount, IReadOnlyList<string> trailers) => heads.ContainsValue(head);
        public IReadOnlySet<string> Untracked(string directory, IReadOnlySet<string> paths) => paths.Except(committed).ToHashSet(StringComparer.Ordinal);

        private void Clean(IReadOnlySet<string> allowed)
        {
            if (Files().Except(committed).Except(allowed).Any()) throw new ProviderRefusedException("The estate working tree holds other changes.");
        }
        private void Clean(IEnumerable<string> allowed) => Clean(allowed.ToHashSet(StringComparer.Ordinal));
        private IEnumerable<string> Files() => Directory.EnumerateFiles(Path.Combine(root, "records"), "*.json", SearchOption.AllDirectories)
            .Select(file => Path.GetRelativePath(root, file).Replace(Path.DirectorySeparatorChar, '/'));
    }
}
