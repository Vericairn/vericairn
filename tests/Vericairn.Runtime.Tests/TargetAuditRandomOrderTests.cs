// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using Vericairn.Packs.Software;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using static Vericairn.Runtime.Tests.TargetAuditGapTests;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// Small histories, two processes and random orders: who looks, where a look is interrupted, and what another process records while it
/// reads. A model of the readings says which earlier ask still names a gap. Each test states its seed when it fails.
/// </summary>
public sealed class TargetAuditRandomOrderTests
{
    private enum Reading { Whole, WorkflowUnread, SidesUnread, OlderUnread, EndpointUnread }

    private static readonly string[] Line = [ChangesFlowTests.Basis, ChangesFlowTests.Head, .. Enumerable.Range(2, 5).Select(Id)];
    private static readonly Dictionary<int, string> Sides = new() { [2] = Id(102), [4] = Id(104) };

    /// <summary>One read of the target: from where to where, what could be read, and what was on record when it began.</summary>
    private sealed record Look(int Start, int? End, Reading Kind, string? Visibility, int Began, int Index)
    {
        internal bool HistoryUnread => Kind is Reading.SidesUnread or Reading.OlderUnread or Reading.EndpointUnread;
        internal bool ReachedHead => Kind != Reading.EndpointUnread;
        internal string? Mismatch => Visibility == "public" ? "The host reports public visibility." : null;
        internal string Gap => string.Join(' ', new[] { Kind == Reading.Whole ? null : Kind.ToString(), Visibility is null ? "The host's visibility could not be read." : null }.OfType<string>());
        internal IEnumerable<int> Landings => Kind switch
        {
            Reading.EndpointUnread => [],
            Reading.OlderUnread => End > Start ? [End!.Value] : [],
            _ => Enumerable.Range(Start + 1, End!.Value - Start),
        };
        internal IEnumerable<string> Unchecked(IReadOnlySet<int> merged) =>
        [
            .. Landings.Where(landing => !merged.Contains(landing)).Select(landing => Line[landing]),
            .. Kind is Reading.Whole or Reading.WorkflowUnread ? Landings.Where(Sides.ContainsKey).Select(landing => Sides[landing]) : [],
        ];
        internal bool Asks(IReadOnlySet<int> merged) => HistoryUnread || Mismatch is not null || Unchecked(merged).Any();
    }

    private sealed record Receipt(string Id, Look Look, HashSet<string> Named, int Written);

    /// <summary>What a process does now: its last read, and the write at which it is interrupted.</summary>
    private sealed class Step(string? interruptedAt)
    {
        internal string? InterruptedAt => interruptedAt;
        internal Look? Last { get; set; }
        internal HashSet<string> Written { get; } = new(StringComparer.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void EveryFindingIsAskedOnceAndNoneIsLost(int seed)
    {
        using var world = new World(seed);
        for (int turn = 0; turn < 12; turn++) world.Act(world.Next(2), nested: false);
        world.Settle();
    }

    [Theory]
    [MemberData(nameof(Seeds))]
    public void NoActionFinishesOnALookFromBeforeItsRun(int seed)
    {
        using var world = new ActionWorld(seed);
        for (int turn = 0; turn < 10 && !world.Completed; turn++) world.Act();
        world.Settle();
    }

    public static TheoryData<int> Seeds()
    {
        // A larger range runs on request: VERICAIRN_AUDIT_ORDER_SEEDS=1-2000.
        int[] range = [.. (Environment.GetEnvironmentVariable("VERICAIRN_AUDIT_ORDER_SEEDS") ?? "1-10").Split('-').Select(value => int.Parse(value, CultureInfo.InvariantCulture))];
        return [.. Enumerable.Range(range[0], range[1] - range[0] + 1)];
    }

    private static string Id(int number) => number.ToString("x40", CultureInfo.InvariantCulture);

    private static string Status(RecordEnvelope record) => EstateModel.BodyString(record, "status")!;

    private static bool IsAudit(RecordEnvelope record) => record.Type == "operation" && record.Body.TryGetProperty("target", out JsonElement target)
        && target.TryGetProperty("observation", out JsonElement kind) && kind.ValueEquals("target-history");

    private static bool At(RecordEnvelope record, string step) => step switch
    {
        "ask" => record.Type == "ask",
        "settle" => IsAuditReceipt(record),
        _ => IsAudit(record) && !IsAuditReceipt(record) && Status(record) == step,
    };

    private static string[] Evidence(RecordEnvelope receipt) =>
        [.. receipt.Body.GetProperty("evidence").EnumerateArray().Where(item => !item.TryGetProperty("location", out _)).Select(item => item.GetProperty("summary").GetString()!)];

    /// <summary>One checked target, its merges and audits, and the model of what each process read and recorded.</summary>
    private sealed class World : IDisposable
    {
        private readonly int seed;
        private readonly Random random;
        private readonly TargetAuditTests.AuditProvider provider = new();
        private readonly ChangesFlowTests.Fixture fixture;
        private readonly EstateService[] processes;
        private readonly Stack<Step> running = new();
        private readonly Step?[] current = new Step?[2];
        private readonly List<Receipt> receipts = [];
        private readonly HashSet<int> merged = [];
        private readonly List<string> merges = [];
        private readonly List<string> story = [];
        private int clock;
        private int tip = 2;
        private Reading kind;
        private string? visibility = "private";
        private Action? during;

        internal World(int seed)
        {
            this.seed = seed;
            random = new(seed);
            fixture = new(provider: provider);
            fixture.SeedPull();
            processes = [fixture.Service, fixture.OpenAnother()];
            for (int index = 0; index < processes.Length; index++)
            {
                int process = index;
                processes[index].BeforeValidatingRecords = records => Record(process, records);
            }
            provider.TargetHistory = Read;
        }

        internal int Next(int below) => random.Next(below);

        internal void Act(int process, bool nested)
        {
            int choice = random.Next(nested ? 8 : 10);
            if (choice < 3) { ChangeHost(); return; }
            string? interruptedAt = random.Next(3) == 0 ? new[] { "not-started", "dispatched", "settle", "ask" }[random.Next(4)] : null;
            if (!nested && random.Next(3) == 0)
                during = () => { for (int turn = random.Next(1, 3); turn > 0; turn--) Act(1 - process, nested: true); };
            if (choice >= 8 && merged.DefaultIfEmpty(1).Max() + 1 < Line.Length) Run(process, "merge", interruptedAt, Merge);
            else if (choice >= 6 && merges.Count > 0)
            {
                string merge = merges[random.Next(merges.Count)];
                Run(process, "observe " + merges.IndexOf(merge), interruptedAt, service => service.ChangesObserve(new(merge, fixture.Estate.OperatorId)));
            }
            else
            {
                int from = random.Next(Math.Min(tip, Line.Length - 1) + 1);
                Run(process, "audit from " + from, interruptedAt, service => service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = Line[from] }));
            }
            during = null;
        }

        private void ChangeHost()
        {
            switch (random.Next(3))
            {
                case 0: kind = (Reading)random.Next(5); break;
                case 1: visibility = new[] { "private", "private", "public", null }[random.Next(4)]; break;
                default: tip = random.Next(1, Line.Length); break;
            }
            story.Add($"host: {kind}, {visibility ?? "no visibility"}, tip {tip}");
        }

        private ChangeResponse Merge(EstateService service)
        {
            int landing = Math.Min(merged.DefaultIfEmpty(1).Max() + random.Next(1, 3), Line.Length - 1);
            string number = (merges.Count + 1).ToString(CultureInfo.InvariantCulture);
            provider.Memory.MergeCommit = Line[landing];
            provider.Memory.SetTarget("Example/widget", new("main", Line[landing], ChangesFlowTests.Checks(Line[landing])));
            provider.Memory.Set("Example/widget", new(number, "work/change", "main", ChangesFlowTests.Head, "open", null, ChangesFlowTests.Checks(ChangesFlowTests.Head)));
            merged.Add(landing);
            tip = landing;
            ChangeResponse response = service.ChangesMerge(fixture.Merge with { PullRequest = number });
            Check(response.Operation is not null && response.Status == "observed-success", "merge: " + response.Message);
            merges.Add(response.Operation!.Id);
            return response;
        }

        private void Run(int process, string action, string? interruptedAt, Func<EstateService, ChangeResponse> run)
        {
            var step = new Step(interruptedAt);
            story.Add($"process {process}: {action}{(interruptedAt is null ? "" : ", interrupted at " + interruptedAt)}");
            Step? outer = current[process];
            current[process] = step;
            running.Push(step);
            ChangeResponse response = run(processes[process]);
            running.Pop();
            current[process] = outer;
            Judge(action, step, response);
        }

        private TargetHistoryObservation Read(string baseline, string? through)
        {
            int start = Array.IndexOf(Line, baseline);
            int end = through is null ? tip : Array.IndexOf(Line, through);
            Reading read = end < start ? Reading.EndpointUnread : kind;
            string? seen = visibility;
            var look = new Look(start, read == Reading.EndpointUnread && through is null ? null : end, read, seen, ++clock, receipts.Count);
            running.Peek().Last = look;
            TargetHistoryCommit[] rows = [.. look.Landings.Select(landing => new TargetHistoryCommit(Line[landing], false,
                read == Reading.OlderUnread ? null : Line[landing - 1]))];
            TargetHistoryObservation observed = new(look.ReachedHead ? Line[end] : null, rows, Complete: read == Reading.Whole,
                Reason: read == Reading.Whole ? null : read.ToString())
            {
                CommitHistoryRead = !look.HistoryUnread,
                AdditionalCommits = read is Reading.Whole or Reading.WorkflowUnread
                    ? [.. look.Landings.Where(Sides.ContainsKey).Select(landing => new TargetHistoryAddition(Sides[landing], Line[landing], [Line[landing - 1]]))] : [],
            };
            Action? next = during;
            during = null;
            if (next is not null)
            {
                story.Add("  meanwhile");
                next();
                story.Add("  end");
            }
            // The visibility belongs to this read, whatever happened after it.
            provider.TargetAuditVisibility = seen;
            return observed;
        }

        private void Record(int process, IReadOnlyList<AuthoredRecord> records)
        {
            if (current[process] is not { } step) return;
            foreach (RecordEnvelope record in records.Select(record => record.Envelope))
            {
                if (step.InterruptedAt is { } at && At(record, at)) throw new IOException("Interrupted write.");
                if (!IsAuditReceipt(record)) continue;
                Look look = step.Last!;
                // What is recorded was read after everything that was recorded before it.
                Check(look.Index == receipts.Count, "a reading was recorded after another process had recorded one");
                receipts.Add(new(record.Id, look, [.. look.Unchecked(merged)], ++clock));
                step.Written.Add(record.Id);
            }
        }

        // The answer of a look that read the target and was not interrupted has a receipt and an ask that name all of what it read, and it
        // has a new one exactly when no earlier ask still names it.
        private void Judge(string action, Step step, ChangeResponse response)
        {
            bool merge = !action.StartsWith("audit", StringComparison.Ordinal);
            RecordWritten? audit = merge ? response.Audit : response.Observation;
            RecordWritten? ask = merge ? response.AuditAsk : response.Ask;
            if (step.Last is not { } look || step.InterruptedAt is not null) return;
            Check(audit is not null && !response.Message.Contains("pending. Run", StringComparison.Ordinal), action + ": " + response.Message);
            EstateModel model = fixture.Service.Session.Load();
            RecordEnvelope receipt = model.ById[audit!.Id];
            string[] evidence = Evidence(receipt);
            foreach (string commit in look.Unchecked(merged))
                Check(evidence.Any(finding => finding.Contains(commit, StringComparison.Ordinal)), $"{action} lost commit {commit}");
            if (look.Kind != Reading.Whole) Check(evidence.Any(finding => finding.Contains(look.Kind.ToString(), StringComparison.Ordinal)), action + " lost the gap");
            if (look.Mismatch is { } mismatch) Check(evidence.Any(finding => finding.StartsWith(mismatch, StringComparison.Ordinal)), action + " lost the visibility");
            if (!look.Asks(merged)) return;
            Check(ask is not null && model.ById[ask.Id].Subject?.Id == audit.Id, action + " has no ask");
            if (look.Gap.Length == 0) return;
            Receipt? standing = Standing(look);
            Check(standing is null ? step.Written.Contains(audit.Id) : standing.Id == audit.Id,
                standing is null ? action + " answered with an ask whose gap had closed or changed" : action + " asked again about a gap that an ask names");
        }

        // The rule, stated on the readings: a receipt of the same interval has the same gap and names everything that was read now, and
        // nothing that was read after it covers what it lacks. Another gap that was found in between changes nothing.
        private Receipt? Standing(Look look)
        {
            for (int index = look.Index - 1; index >= 0; index--)
            {
                Receipt receipt = receipts[index];
                Look earlier = receipt.Look;
                if ((earlier.Start, earlier.End) != (look.Start, look.End)) continue;
                if (earlier.Gap != look.Gap || earlier.Mismatch != look.Mismatch || !AskedFor(receipt)
                    || !receipt.Named.IsSupersetOf(look.Unchecked(merged))) continue;
                Look[] later = [.. receipts.Take(look.Index).Skip(index + 1).Select(item => item.Look)];
                bool settings = later.Any(item => item.Visibility is not null && (look.Visibility is null || item.Mismatch != look.Mismatch));
                bool endpoint = look.End is null && later.Any(item => item.Start == look.Start && item.ReachedHead);
                return settings || endpoint || look.Kind != Reading.Whole && Covered(look, later) ? null : receipt;
            }
            return null;

            bool AskedFor(Receipt receipt) => receipt.Look.HistoryUnread || receipt.Look.Mismatch is not null || receipt.Named.Count > 0;
        }

        private static bool Covered(Look look, Look[] later)
        {
            Look[] proofs = [.. later.Where(item => item.Kind == Reading.Whole || look.HistoryUnread && item.Kind == Reading.WorkflowUnread)];
            HashSet<int> links = [.. proofs.SelectMany(item => Enumerable.Range(item.Start + 1, item.End!.Value - item.Start))];
            IEnumerable<int> ends = look.End is int end ? [end] : proofs.Select(item => item.End!.Value);
            return ends.Any(last => last == look.Start ? proofs.Any(item => item.Start <= last && item.End >= last)
                : last > look.Start && Enumerable.Range(look.Start + 1, last - look.Start).All(links.Contains));
        }

        // Without interruptions each route finds every lost ask. Then each receipt that needs an ask has exactly one.
        internal void Settle()
        {
            during = null;
            Run(0, "audit from 0", null, service => service.ChangesAudit(new(fixture.Product, fixture.Estate.OperatorId) { From = Line[0] }));
            EstateModel model = fixture.Service.Session.Load();
            foreach (RecordEnvelope receipt in AuditReceipts(fixture))
            {
                int asks = model.Current("ask").Count(ask => ask.Subject == receipt.Reference);
                bool needs = receipt.Body.GetProperty("target").GetProperty("attention").GetString() == "true";
                Check(asks == (needs ? 1 : 0), $"receipt {receipt.Id} has {asks} asks");
            }
            Check(fixture.Service.Validate().Errors == 0, "the estate has errors");
        }

        private void Check(bool condition, string problem) => Assert.True(condition, $"Seed {seed}: {problem}\n{string.Join('\n', story)}");

        public void Dispose()
        {
            processes[1].Dispose();
            fixture.Dispose();
        }
    }

    /// <summary>One operator action that is recorded, waits and is finished, while another process looks at the same merge.</summary>
    private sealed class ActionWorld : IDisposable
    {
        private const string Destination = "Example/widget";
        private readonly int seed;
        private readonly Random random;
        private readonly OperatorRecordTests.Fixture fixture = new();
        private readonly EstateService observer;
        private readonly TargetObservation passing;
        private readonly Dictionary<string, int> runs = new(StringComparer.Ordinal);
        private readonly List<string> story = [];
        private readonly List<(string Process, int Began, string? Gap, bool Changed)> reads = [];
        private int clock;
        private string process = "action";
        private string? interruptedAt;
        private string? gap;
        private bool workflowChanged;
        private string? merge;
        private Action? during;

        internal ActionWorld(int seed)
        {
            this.seed = seed;
            random = new(seed);
            passing = fixture.Remote.Memory.ObserveTarget(Destination, "main", ChangesFlowTests.Merged);
            if (random.Next(4) != 0) fixture.Remote.Memory.SetTarget(Destination, passing with { Checks = [] });
            observer = fixture.OpenAnother();
            observer.BeforeValidatingRecords = records => Record("observer", records);
            fixture.Service.BeforeValidatingRecords = records => Record("action", records);
            fixture.Remote.ReadTargetHistory = Read;
        }

        internal bool Completed { get; private set; }

        internal void Act()
        {
            switch (random.Next(merge is null ? 1 : 6))
            {
                case 0 or 1 or 2:
                    interruptedAt = random.Next(3) == 0 ? new[] { "not-started", "dispatched", "settle", "ask" }[random.Next(4)] : null;
                    if (merge is not null && random.Next(2) == 0) during = Meanwhile;
                    Action();
                    break;
                case 3: ChangeHost(); break;
                default: Observe(); break;
            }
        }

        internal void Settle()
        {
            fixture.Remote.Memory.SetTarget(Destination, passing);
            interruptedAt = null;
            during = null;
            if (!Completed) Action();
            if (!Completed) Action();
            Check(Completed, "the action did not finish");
            Check(fixture.Service.Validate().Errors == 0, "the estate has errors");
        }

        private void Action()
        {
            story.Add("action" + (interruptedAt is null ? "" : ", interrupted at " + interruptedAt));
            int before = reads.Count;
            bool finish = merge is not null && random.Next(2) == 0;
            OperatorRecordResponse response = finish
                ? fixture.Service.OperatorFinish(new(fixture.Estate.OperatorId, 0), TestContext.Current.CancellationToken) : fixture.Run();
            merge ??= response.Change?.Operation?.Id;
            during = null;
            interruptedAt = null;
            if (response.Status != "completed") { story.Add("  " + response.Status); return; }

            // The action read the target after its passing run was on record, and it completes on a receipt and an ask that name what it read.
            Completed = true;
            ChangeResponse change = response.Change!;
            Check(runs.TryGetValue(change.Observation!.Id, out int run), "the passing run is not on record");
            var own = reads.Skip(before).Where(read => read.Process == "action").ToArray();
            Check(own.Length > 0 && own[^1].Began > run, "the action finished without a look of its own after its run");
            EstateModel model = fixture.Service.Session.Load();
            string[] evidence = Evidence(model.ById[change.Audit!.Id]);
            bool complete = model.ById[change.Audit.Id].Body.GetProperty("target").GetProperty("complete").GetString() == "true";
            Check(complete == own[^1].Gap is null, "the action finished on an audit that says something else than its look");
            if (own[^1].Gap is { } unread)
                Check(evidence.Any(finding => finding.Contains(unread, StringComparison.Ordinal))
                    && EstateModel.BodyString(model.ById[change.AuditAsk!.Id], "question")!.Contains(unread, StringComparison.Ordinal), "the action lost the gap that it read");
            else Check(evidence.Any(finding => finding.Contains("queue workflow", StringComparison.Ordinal)) == own[^1].Changed, "the action lost a finding that it read");
        }

        private void Meanwhile()
        {
            for (int turn = random.Next(1, 3); turn > 0; turn--)
                if (random.Next(2) == 0) ChangeHost();
                else Observe();
        }

        private void ChangeHost()
        {
            switch (random.Next(3))
            {
                case 0: fixture.Remote.Memory.SetTarget(Destination, passing); break;
                case 1: gap = new[] { null, "The oldest page could not be read.", "The newest page could not be read." }[random.Next(3)]; break;
                default: workflowChanged = !workflowChanged; break;
            }
            story.Add($"host: {gap ?? "whole"}, {(workflowChanged ? "workflow changed" : "same workflow")}, {fixture.Remote.Memory.ObserveTarget(Destination, "main", ChangesFlowTests.Merged).Checks.Count} checks");
        }

        private void Observe()
        {
            string outer = process;
            string? outerInterruption = interruptedAt;
            process = "observer";
            interruptedAt = random.Next(3) == 0 ? new[] { "not-started", "dispatched", "settle", "ask" }[random.Next(4)] : null;
            if (outer == "action" && during is null && random.Next(3) == 0) during = ActionMeanwhile;
            story.Add("observer" + (interruptedAt is null ? "" : ", interrupted at " + interruptedAt));
            observer.ChangesObserve(new(merge!, fixture.Estate.OperatorId));
            (process, interruptedAt, during) = (outer, outerInterruption, null);
        }

        // The action's own process works while the observer reads: the order of review 1276.
        private void ActionMeanwhile()
        {
            if (Completed || running) return;
            string outer = process;
            string? outerInterruption = interruptedAt;
            process = "action";
            running = true;
            interruptedAt = random.Next(2) == 0 ? "settle" : null;
            if (random.Next(2) == 0) ChangeHost();
            Action();
            running = false;
            (process, interruptedAt) = (outer, outerInterruption);
        }

        private bool running;

        private TargetHistoryObservation Read(string baseline, string? through)
        {
            string merged = ChangesFlowTests.Merged;
            Assert.Equal(merged, through);
            reads.Add((process, ++clock, gap, workflowChanged));
            TargetHistoryObservation seen = gap is { } reason
                ? new(merged, [new(merged, false)], Complete: false, Reason: reason) { CommitHistoryRead = false }
                : new(merged, [new(merged, workflowChanged, baseline)]) { CommitHistoryRead = true };
            Action? next = during;
            during = null;
            if (next is not null)
            {
                story.Add("  meanwhile");
                next();
                story.Add("  end");
            }
            return seen;
        }

        private void Record(string writer, IReadOnlyList<AuthoredRecord> records)
        {
            foreach (RecordEnvelope record in records.Select(record => record.Envelope))
            {
                if (writer == process && interruptedAt is { } at && At(record, at)) throw new IOException("Interrupted write.");
                if (record.Type == "operation" && Status(record) == "observed-success" && record.Body.TryGetProperty("target", out JsonElement target)
                    && target.TryGetProperty("observation", out JsonElement kind) && kind.ValueEquals("target-run"))
                    runs[record.Id] = ++clock;
            }
        }

        private void Check(bool condition, string problem) => Assert.True(condition, $"Seed {seed}: {problem}\n{string.Join('\n', story)}");

        public void Dispose()
        {
            observer.Dispose();
            fixture.Dispose();
        }
    }
}
