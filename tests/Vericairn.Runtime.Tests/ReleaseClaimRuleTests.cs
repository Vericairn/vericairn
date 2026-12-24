// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Release;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;
using Fixture = Vericairn.Runtime.Tests.ReleaseExposureExitTests.Fixture;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// The rule on the claims of a version (ReleaseDispatchJournal), tested itself and not by its known cases: whatever earlier copy of the
/// records is put back beside this computer's journal, and wherever a command ends between the journal and the records, no version gets
/// two builds, and no record signed after a build started says that nothing was started.
/// </summary>
public sealed class ReleaseClaimRuleTests
{
    /// <summary>
    /// The chains, one step a letter. A submission, or the resumption of a held one, is refused before the handoff (b) or by the host with
    /// no run found (h), loses its answer (l), or starts the build (s). A submission is held for approval (e), or canceled before its
    /// handoff because admission changed (a). A cancellation (c) and the observation of the finished build (f) are steps of their own.
    /// </summary>
    public static TheoryData<string> Chains() => new(
        "bs", "hs", "bcs", "hcsf", "bhbs", "abs", "acs", "bl", "hsf",
        "es", "ebs", "ehs", "ebhs", "bes", "hebsf", "bebl", "ec", "ebc");

    [Theory]
    // Without any claim, a copy without the version's records starts it.
    [InlineData("a", 0, true)]
    [InlineData("e", 0, true)]
    [InlineData("ec", 0, true)]
    [InlineData("b", 0, false)]
    [InlineData("eb", 0, false)]
    // The proof stands on the last record that took it over.
    [InlineData("a", 1, true)]
    [InlineData("b", 1, true)]
    [InlineData("h", 1, true)]
    [InlineData("bc", 1, false)]
    [InlineData("bc", 2, true)]
    [InlineData("bh", 1, false)]
    [InlineData("bh", 2, true)]
    [InlineData("be", 1, false)]
    [InlineData("be", 2, true)]
    [InlineData("e", 1, true)]
    [InlineData("eb", 1, false)]
    [InlineData("eb", 2, true)]
    // The cancellation of a stop takes the proof and leaves none.
    [InlineData("ec", 1, false)]
    [InlineData("ec", 2, false)]
    public void OnlyTheRecordThatHoldsTheProofStartsTheBuild(string chain, int step, bool starts)
    {
        using var world = new World();
        List<Copy> copies = world.Run(chain);
        world.Restore(copies[step], copies[^1], $"{chain}, the copy after step {step}");

        world.Do(Command.SubmitReconciled);
        world.Do(Command.Resume);

        Assert.Equal(starts ? 1 : 0, world.Builds);
    }

    [Theory]
    [MemberData(nameof(Chains))]
    public void EveryEarlierCopyWithEveryCommandAndEveryInterruptionKeepsTheRule(string chain)
    {
        using var world = new World();
        List<Copy> copies = world.Run(chain);
        int cases = 0;
        for (int moment = 0; moment < copies.Count; moment++)
        {
            foreach (Command command in Enum.GetValues<Command>())
            {
                // The first pass runs to its end. Each later one ends the process at the next journal entry or signature it reaches.
                for (int end = 0; ; end++)
                {
                    world.Restore(copies[moment], copies[^1], $"{chain}, the copy after step {moment}");
                    bool ended = world.Do(command, end);
                    if (end > 0 && !ended) break;
                    world.TryEveryWayOut();
                    cases++;
                }
            }
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{chain}: {copies.Count} copies, {cases} cases, {world.Commands} commands.");
    }

    [Theory]
    [InlineData("hcsf")]
    [InlineData("bhbs")]
    [InlineData("acs")]
    [InlineData("ebhs")]
    [InlineData("hebsf")]
    [InlineData("bebl")]
    [InlineData("ebc")]
    public void AChainInterruptedAtAnyOfItsStepsKeepsTheRule(string chain)
    {
        using var world = new World();
        int cases = 0;
        for (int step = 0; step < chain.Length; step++)
        {
            for (int end = 1; ; end++)
            {
                List<Copy> copies = world.Run(chain, step, end);
                if (!world.WasEnded) break;
                Copy last = copies[^1];
                foreach (Copy copy in copies)
                {
                    world.Restore(copy, last, $"{chain}, step {step} ended at {end}, the copy after step {copies.IndexOf(copy)}");
                    world.TryEveryWayOut();
                    cases++;
                }
            }
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{chain}: {cases} cases, {world.Commands} commands.");
    }

    [Theory]
    [InlineData("a")]
    [InlineData("acb")]
    [InlineData("bch")]
    [InlineData("hbe")]
    [InlineData("e")]
    [InlineData("eb")]
    [InlineData("ea")]
    [InlineData("bebc")]
    public void TwoCopiesThatEachWentOnKeepTheRule(string chain)
    {
        // Nothing was started yet, so the first copy put back can start the one build. Every other copy is then put back in its turn.
        using var world = new World();
        List<Copy> copies = world.Run(chain);
        for (int first = 0; first < copies.Count; first++)
        {
            for (int second = 0; second < copies.Count; second++)
            {
                world.Restore(copies[first], copies[^1], $"{chain}, the copy after step {first} and then the one after step {second}");
                world.TryEveryWayOut();
                Copy went = world.Take();
                world.Restore(copies[second]);
                world.TryEveryWayOut();
                world.Restore(went);
                world.TryEveryWayOut();
            }
        }
    }

    [Fact]
    public void ARandomWalkOverCopiesCommandsAndInterruptionsKeepsTheRule()
    {
        // A longer sample: set the number of walks and the first seed. A failure prints its seed and every step.
        int walks = Setting("VERICAIRN_TEST_CLAIM_WALKS", 12), first = Setting("VERICAIRN_TEST_CLAIM_SEED", 1333), started = 0;
        for (int seed = first; seed < first + walks; seed++)
        {
            var random = new Random(seed);
            using var world = new World { Name = $"Seed {seed}" };
            List<Copy> copies = [world.Take()];
            for (int step = 0; step < 20; step++)
            {
                if (random.Next(3) == 0) world.Restore(copies[random.Next(copies.Count)]);
                world.Next = random.Next(20) switch { < 8 => Outcome.RefusedBefore, < 15 => Outcome.RefusedByHost, < 16 => Outcome.LostAnswer, _ => Outcome.Started };
                world.Exposed = random.Next(3) == 0;
                world.AdmissionChanges = random.Next(8) == 0;
                Command command = random.Next(20) switch
                {
                    < 2 => Command.Submit, < 9 => Command.SubmitReconciled, < 12 => Command.Cancel, < 17 => Command.Resume, < 19 => Command.Observe,
                    _ => Command.Reconcile,
                };
                world.Do(command, random.Next(3) == 0 ? random.Next(1, 9) : 0);
                if (random.Next(6) == 0) world.Finish();
                copies.Add(world.Take());
            }

            (world.Next, world.Exposed, world.AdmissionChanges) = (Outcome.Started, false, false);
            foreach (Copy copy in copies.OrderBy(_ => random.Next()).Take(6))
            {
                world.Restore(copy);
                world.TryEveryWayOut();
            }

            started += world.Builds;
        }

        TestContext.Current.TestOutputHelper?.WriteLine($"{walks} walks from seed {first}: {started} started a build.");

        static int Setting(string name, int fallback) =>
            int.TryParse(Environment.GetEnvironmentVariable(name), NumberStyles.None, CultureInfo.InvariantCulture, out int value) ? value : fallback;
    }

    private enum Command { Submit, SubmitReconciled, Observe, Cancel, Resume, Reconcile }

    private enum Outcome { RefusedBefore, RefusedByHost, LostAnswer, Started }

    private sealed class ProcessEnded : Exception;

    /// <summary>The records of one moment, and what this computer's journal and the host held then.</summary>
    private sealed record Copy(IReadOnlyDictionary<string, byte[]> Files, IReadOnlyDictionary<string, byte[]> Journal, int Builds);

    /// <summary>One estate, this computer's journal and a host that counts the builds. Every command runs in a runtime of its own.</summary>
    private sealed class World : IDisposable
    {
        private readonly Fixture fixture = new();
        private readonly WritePresenceSigner signer;
        private readonly IReadOnlyList<IDeviceKeyStore>? desk;
        private readonly HashSet<string> judged = new(StringComparer.Ordinal);
        private readonly List<string> trace = [];
        private readonly Copy before;
        private ReleaseExposureExitTests.ProviderStub host = new();

        public World()
        {
            fixture.Service.Providers.Register(new Host(this));
            Expose();
            signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
            desk = fixture.Service.KeyStores;
            fixture.Run.Reopen();
            before = Take();
        }

        public string Name { get; init; } = "";
        public int Commands { get; private set; }
        public int Builds { get; private set; }
        public bool WasEnded { get; private set; }
        public Outcome Next { get; set; } = Outcome.Started;
        public bool Exposed { get; set; }
        public bool AdmissionChanges { get; set; }

        private EstateService Service => fixture.Service;

        /// <summary>Runs a chain and returns the copy before it and after each step. One step can end early; the chain then goes on from there.</summary>
        public List<Copy> Run(string chain, int interrupted = -1, int end = 0)
        {
            Restore(before, before, $"The chain {chain}");
            (host, WasEnded) = (new(), false);
            List<Copy> copies = [before];
            for (int step = 0; step < chain.Length; step++)
            {
                Next = chain[step] switch { 'b' => Outcome.RefusedBefore, 'h' => Outcome.RefusedByHost, 'l' => Outcome.LostAnswer, _ => Outcome.Started };
                Exposed = chain[step] == 'e';
                AdmissionChanges = chain[step] == 'a';
                if (chain[step] == 'f') Finish();
                Command command = chain[step] switch
                {
                    'c' => Command.Cancel, 'f' => Command.Observe, _ => Stops().Length > 0 ? Command.Resume : Command.SubmitReconciled,
                };
                WasEnded |= Do(command, step == interrupted ? end : 0);
                copies.Add(Take());
            }

            // Without an interruption the chain is the one its letters name, or its copies prove nothing.
            int expected = chain.IndexOfAny(['s', 'l']) < 0 ? 0 : 1;
            Assert.True(interrupted >= 0 || Builds == expected, $"The chain {chain} made {Builds} builds.\n{string.Join('\n', trace)}");
            (Next, Exposed, AdmissionChanges) = (Outcome.Started, false, false);
            return copies;
        }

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
            int earlier = Builds, reached = 0;
            Expose();
            Service.BeforeSigningRecord = Reach;
            Service.ReleaseJournalBoundary = _ => Reach();
            Service.ReleaseBoundary = AdmissionChanges ? stage => { if (stage == "before-dispatch") ReviseProduct(); } : null;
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

            trace.Add($"{command}{(ended ? $", ended at {end}" : "")}: "
                + string.Join(" | ", answers.Select(answer => $"{answer.Status} [{answer.Recovery?.Evidence}] {answer.Message}")) + $" ({Builds} builds)");
            fixture.Run.Reopen();
            Check(answers, earlier);
            return ended;

            void Reach()
            {
                if (++reached == end) throw new ProcessEnded();
            }
        }

        public void Finish()
        {
            if (host.LastRun is { } run) host.Complete(run);
        }

        public Copy Take() => new(Files().ToDictionary(path => path, path => File.ReadAllBytes(Path.Combine(Service.Root, path)), StringComparer.Ordinal),
            JournalPaths().Where(File.Exists).ToDictionary(path => path, File.ReadAllBytes, StringComparer.Ordinal), Builds);

        /// <summary>Puts the records back to a copy. This computer's journal stays, or is the one of the chain's end where a new case begins.</summary>
        public void Restore(Copy records, Copy? end = null, string? start = null)
        {
            if (start is not null) trace.Clear();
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
                Builds = end.Builds;
                foreach (string path in JournalPaths().Where(path => !end.Journal.ContainsKey(path))) File.Delete(path);
                foreach ((string path, byte[] bytes) in end.Journal) File.WriteAllBytes(path, bytes);
            }

            fixture.Run.Reopen();
        }

        public void Dispose()
        {
            signer.Dispose();
            fixture.Dispose();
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
                case Command.Cancel: yield return () => Service.ReleaseObserve(fixture.Observe with { Cancel = "It never left." }); break;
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

        private void Check(List<ReleaseResponse> answers, int earlier)
        {
            var problems = new List<string>();
            if (Builds > 1) problems.Add($"The version has {Builds} builds.");
            foreach (RecordEnvelope record in Service.Session.Load().Records)
            {
                // Records of a restored copy, and those that stood when the build started, are judged already.
                if (judged.Add(record.Id) && Builds > 0 && SaysNothingStarted(record))
                    problems.Add($"This record was signed after a build started: {record.Body.GetRawText()}");
            }

            if (earlier > 0 && answers.Any(answer => answer.Recovery?.Evidence == "verified-non-dispatch"
                || answer.Message.Contains("Nothing was dispatched", StringComparison.Ordinal)))
                problems.Add("An answer says that nothing was dispatched, after a build started.");
            Assert.True(problems.Count == 0, $"{Name}\n{string.Join('\n', problems)}\nThe steps:\n{string.Join('\n', trace)}");
        }

        // A dispatch operation says so by its status or its reason. A failure that names the run it observed says the opposite.
        private static bool SaysNothingStarted(RecordEnvelope record)
        {
            if (record.Type != "operation" || EstateModel.BodyString(record, "action") != ReleaseFlow.DispatchAction) return false;
            JsonElement observed = RunExposure.Child(record.Body, "observed");
            return EstateModel.BodyString(record, "status") is "not-started" or "canceled"
                || EstateModel.BodyString(record, "status") == "known-failure" && RunExposure.Text(observed, "reference") is null
                || EstateModel.BodyString(record, "reconciliation") is { } reason
                    && (reason.Contains("Nothing was dispatched", StringComparison.Ordinal) || reason.Contains("no provider was called", StringComparison.Ordinal));
        }

        private void Expose()
        {
            if (Exposed) fixture.PrepareNotes();
            else ReleaseGateSource.Prepare(Service, "Example/widget", fixture.Commit);
        }

        private RecordEnvelope[] Stops() => [.. Service.Session.Load().OfType("operation").Where(record => OutwardExposure.IsStop(record)
            && record.Supersedes is null && EstateModel.BodyString(record, "action") == ReleaseFlow.DispatchAction)];

        private void Approve(RecordEnvelope stop)
        {
            if (Service.Session.Load().Current("operator-request").FirstOrDefault(item => item.Subject == stop.Reference) is not { } request) return;
            IReadOnlyList<IDeviceKeyStore>? here = Service.KeyStores;
            Service.KeyStores = desk;
            Service.RenderedCutReview = (device, _) => device == signer.Device;
            _ = Service.OperatorRequestDone(request.Id, new(fixture.Operator, Expected: request.ComputedHash));
            Service.RenderedCutReview = null;
            Service.KeyStores = here;
        }

        // A new product revision between the intent and its handoff is an admission that changed.
        private void ReviseProduct()
        {
            RecordEnvelope product = Service.Session.Load().Latest(fixture.Product);
            RunEstate.Ok(Service.NewRecord(new("product", fixture.Operator, product.Body, Supersedes: product.Id, Expected: product.ComputedHash)));
        }

        // This copy's journal, and the claims that every copy of the estate on this computer shares.
        private string[] JournalPaths()
        {
            var session = Service.Session;
            string state = Path.GetDirectoryName(EstateLocations.LiveStorePath(session.Root, session.Manifest.Estate, session.Manifest.Profile, session.Home))!;
            return [Path.Combine(state, "release-dispatch.db"), Path.Combine(Path.GetDirectoryName(state)!, "release-claims.db")];
        }

        private IEnumerable<string> Files() => Directory.EnumerateFiles(Service.Root, "*", SearchOption.AllDirectories)
            .Select(path => Path.GetRelativePath(Service.Root, path)).Where(path => !path.StartsWith(".git", StringComparison.Ordinal));

        private sealed class Host(World world) : IReleaseProvider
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
                world.Builds++;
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
}
