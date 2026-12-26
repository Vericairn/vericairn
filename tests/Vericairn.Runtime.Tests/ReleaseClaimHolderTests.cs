// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Service;
using Vericairn.TestSupport;
using Fixture = Vericairn.Runtime.Tests.ReleaseExposureExitTests.Fixture;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// The answer when a version is held here although its records do not show why: this copy of the records is older than the journal, another
/// folder of the estate on this computer holds the version, or the shared list of claims cannot be read. Each is told apart, and the path
/// is shown to the operator alone.
/// </summary>
public sealed class ReleaseClaimHolderTests
{
    private const string Repository = "Example/widget";

    [Fact]
    public void AnOlderCopyOfTheRecordsIsToldApartFromAnotherFolder()
    {
        using var fixture = new Fixture();
        ReleaseGateSource.Prepare(fixture.Service, Repository, fixture.Commit);
        HashSet<string> before = [.. fixture.Service.Session.Load().Records.Select(record => record.Id)];
        Assert.True(fixture.Service.ReleaseSubmit(fixture.Submit).Ok);
        foreach (RecordEnvelope record in fixture.Service.Session.Load().Records.Where(record => !before.Contains(record.Id)))
            File.Delete(Path.Combine(fixture.Service.Root, record.ExpectedPath));
        fixture.Run.Reopen();

        foreach (ReleaseResponse answer in new[] { fixture.Service.ReleaseSubmit(fixture.Submit), fixture.Service.ReleaseCheck(fixture.Submit) })
        {
            Assert.Contains("These records are older than this computer's release journal, which holds a later step of release 1.0.0. A build may have started. "
                + "Next: Put the newest copy of the records back, then observe the release.", answer.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("another folder", answer.Message, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void AnotherFolderIsNamedAndTheReleaseGoesOnThere()
    {
        using var fixture = new Fixture();
        // Both folders have the held release. The first one resumes it.
        RecordEnvelope stop = fixture.Stop();
        using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        fixture.Approve(stop, signer);
        string first = fixture.Service.Root, second = Path.Combine(fixture.Run.Scratch, "second");
        Copy(first, second);
        ReleaseResponse resumed = fixture.Service.ReleaseObserve(fixture.Observe with { Resume = stop.Id });
        Assert.True(resumed.Ok, resumed.Message);

        using EstateService other = Open(fixture, second);
        var records = Records(other);
        string held = $"Release 1.0.0 belongs to another folder of this estate on this computer: {first}. Its submission there may have started a build, so this folder submits, resumes and "
            + "cancels nothing of it. Next: go on with the release in that folder, or observe it here to record its build.";
        AssertHeld(held, other.ReleaseSubmit(fixture.Submit), other.ReleaseCheck(fixture.Submit), other.ReleaseObserve(fixture.Observe with { Resume = stop.Id }),
            other.ReleaseObserve(fixture.Observe with { PreviewRecovery = true }), other.ReleaseObserve(fixture.Observe with { Cancel = "It never left." }));
        Assert.Contains(held, other.ReleaseObserve(fixture.Observe).Message, StringComparison.Ordinal);
        AssertOnlyTheOperatorSeesThePath(fixture, other, first);
        Assert.Equal(records, Records(other));

        // What the answer names works: an observation here finds the build, and so does the folder that started it.
        fixture.Provider.Complete(resumed.Run!);
        ReleaseResponse observed = other.ReleaseObserve(fixture.Observe);
        Assert.True(observed is { Ok: true, Candidate: not null }, observed.Message);
        fixture.AssertCandidate(fixture.Service.ReleaseObserve(fixture.Observe));
        AssertNoRecordNames(other, first);
        Assert.Single(fixture.Provider.Builds.Dispatches);
    }

    [Fact]
    public void AFolderThatIsGoneStillHoldsTheVersionAndTheAnswerNamesTheWayOn()
    {
        using var fixture = new Fixture();
        ReleaseGateSource.Prepare(fixture.Service, Repository, fixture.Commit);
        string first = Path.Combine(fixture.Run.Scratch, "first"), older = Path.Combine(fixture.Run.Scratch, "older"), newest = Path.Combine(fixture.Run.Scratch, "newest");
        Copy(fixture.Service.Root, first);
        Copy(fixture.Service.Root, older);
        string run;
        using (EstateService claiming = Open(fixture, first)) run = claiming.ReleaseSubmit(fixture.Submit).Run!;
        Copy(first, newest);
        Directory.Move(first, first + "-moved");

        string held = $"Release 1.0.0 belongs to another folder of this estate on this computer: {first}. The estate is no longer there. Its submission may have started a build, so the version stays "
            + "held. Next: if the folder was moved or its disk is not connected, put it back and go on there. If it is gone, bring the newest records of the estate into this folder and observe the "
            + "release, which records its build when there is one. If there is none, this version cannot be submitted again, because nothing can prove any more that no build was started: use the next "
            + "version number, for example 1.0.1.";
        using (EstateService without = Open(fixture, older))
        {
            AssertHeld(held, without.ReleaseSubmit(fixture.Submit), without.ReleaseCheck(fixture.Submit));
            AssertOnlyTheOperatorSeesThePath(fixture, without, first);
            Assert.Empty(without.Session.Load().OfType("operation"));
            Assert.True(without.ReleaseCheck(fixture.Submit with { Version = "1.0.1" }).Ok);
        }

        // Put back, the folder has its journal again and holds the version itself. No answer names another folder there.
        Copy(first + "-moved", first);
        using (EstateService back = Open(fixture, first))
        {
            ReleaseResponse refused = back.ReleaseSubmit(fixture.Submit with { Reconciliation = "It never left." });
            Assert.False(refused.Ok);
            Assert.DoesNotContain("another folder", refused.Message, StringComparison.Ordinal);
            Assert.False(back.ReleaseObserve(fixture.Observe with { Cancel = "It never left." }).Ok);
        }

        // The newest records in any other folder show the build.
        fixture.Provider.Complete(run);
        using EstateService other = Open(fixture, newest);
        AssertHeld("belongs to another folder of this estate", other.ReleaseObserve(fixture.Observe with { Cancel = "It never left." }));
        ReleaseResponse observed = other.ReleaseObserve(fixture.Observe);
        Assert.True(observed is { Ok: true, Candidate: not null }, observed.Message);
        AssertNoRecordNames(other, first);
        Assert.Single(fixture.Provider.Builds.Dispatches);
    }

    [Theory]
    [InlineData("release-claims.db", "damaged", "The list of release claims that the folders of this estate share in this Vericairn home cannot be read", "which folder submitted a version")]
    [InlineData("release-claims.db", "open to others", "The list of release claims that the folders of this estate share in this Vericairn home cannot be read", "which folder submitted a version")]
    [InlineData("release-dispatch.db", "damaged", "The release journal of this folder in its Vericairn home cannot be read", "what was submitted from here")]
    public void AFileOfClaimsThatCannotBeReadIsNamedWithWhatToDo(string name, string problem, string says, string holds)
    {
        if (problem == "open to others" && OperatingSystem.IsWindows()) Assert.Skip("Windows has no file mode; the owner is judged there.");
        using var fixture = new Fixture();
        RecordEnvelope stop = fixture.Stop();
        using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        fixture.Approve(stop, signer);
        // The list exists once any version was claimed from this home.
        ReleaseSubmitRequest never = fixture.Submit with { Version = "2.0.0", Reconciliation = null };
        var session = fixture.Service.Session;
        string state = Path.GetDirectoryName(EstateLocations.LiveStorePath(session.Root, session.Manifest.Estate, session.Manifest.Profile, session.Home))!;
        string file = Path.Combine(name == "release-claims.db" ? Path.GetDirectoryName(state)! : state, name);
        byte[]? sound = File.Exists(file) ? File.ReadAllBytes(file) : null;
        if (sound is null)
        {
            ReleaseGateSource.Prepare(fixture.Service, Repository, fixture.Commit);
            Assert.True(fixture.Service.ReleaseSubmit(fixture.Submit with { Version = "3.0.0" }).Ok);
            fixture.PrepareNotes();
            sound = File.ReadAllBytes(file);
        }

        int dispatched = fixture.Provider.Builds.Dispatches.Count;
        if (problem == "damaged") File.WriteAllText(file, "This is no database.");
        else if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.OtherRead);
        var records = Records(fixture.Service);

        string answer = $"{says}: {file}. It says {holds}, so every version stays held until it can be read. Next: end other Vericairn commands and try again. If that does not help, let the file "
            + "belong to your account alone, readable and writable by nobody else. Do not delete the file, and do not put an older one in its place: a release that has a build could then be started again. "
            + "A backup is as dangerous as deleting the file, unless it was made after the last submission, resumption and cancellation of every release of this estate. "
            + "Without such a backup, leave the file as it is and submit the next version number from another Vericairn home that has the newest records.";
        ReleaseGateSource.Prepare(fixture.Service, Repository, fixture.Commit);
        foreach (ReleaseResponse refused in new[]
        {
            fixture.Service.ReleaseSubmit(never), fixture.Service.ReleaseCheck(never),
            fixture.Service.ReleaseSubmit(fixture.Submit), fixture.Service.ReleaseObserve(fixture.Observe with { Resume = stop.Id }),
            fixture.Service.ReleaseObserve(fixture.Observe with { PreviewRecovery = true }), fixture.Service.ReleaseObserve(fixture.Observe with { Cancel = "It never left." }),
            fixture.Service.ReleaseObserve(fixture.Observe),
        })
        {
            Assert.Contains(answer, refused.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("older than this computer's", refused.Message, StringComparison.Ordinal);
            Assert.NotEqual("reconcile", refused.Recovery?.NextAction);
            Assert.NotEqual("verified-non-dispatch", refused.Recovery?.Evidence);
        }

        using (fixture.Service.ForMcpRequest()) AssertWithoutPath(fixture.Service.ReleaseCheck(never), says + ". It says", state);
        Assert.Equal(records, Records(fixture.Service));
        AssertNoRecordNames(fixture.Service, state);
        Assert.Equal(dispatched, fixture.Provider.Builds.Dispatches.Count);

        // The newest content put back, as the answer allows, holds nothing back.
        File.WriteAllBytes(file, sound);
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        Assert.True(fixture.Service.ReleaseObserve(fixture.Observe with { Resume = stop.Id }).Ok);
        Assert.True(fixture.Service.ReleaseSubmit(never).Ok);
    }

    [Theory]
    [InlineData("1.0.0", ", for example 1.0.1")]
    [InlineData("0.9.9", ", for example 0.9.10")]
    [InlineData("1.0.0-rc.1", ", for example 1.0.0-rc.2")]
    [InlineData("1.0.0-beta", "")]
    [InlineData("1.0.0+5", "")]
    [InlineData("nightly", "")]
    public void TheNextVersionNumberIsAnExampleWhereTheVersionShowsOne(string version, string next) =>
        Assert.Equal(next, ReleaseCoordinationService.NextVersion(version));

    private static void AssertHeld(string message, params ReleaseResponse[] answers) => Assert.All(answers, answer =>
    {
        Assert.False(answer.Ok);
        Assert.Contains(message, answer.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("older than", answer.Message, StringComparison.Ordinal);
    });

    // An agent that asks for the same check, and a check for anyone but the operator, get the answer without the folder.
    private static void AssertOnlyTheOperatorSeesThePath(Fixture fixture, EstateService service, string path)
    {
        const string says = "belongs to another folder of this estate on this computer. ";
        using (service.ForMcpRequest()) AssertWithoutPath(service.ReleaseCheck(fixture.Submit), says, path);
        AssertWithoutPath(service.ReleaseCheck(fixture.Submit with { By = fixture.Run.Estate.BuilderId }), says, path);
        AssertNoRecordNames(service, path);
    }

    private static RecordReference[] Records(EstateService service) => [.. service.Session.Load().Records.Select(record => record.Reference)];

    private static void AssertWithoutPath(ReleaseResponse answer, string says, string path)
    {
        Assert.Contains(says, answer.Message, StringComparison.Ordinal);
        Assert.All([answer.Message, .. answer.Check!.Objections.Select(objection => objection.Message + objection.NextAction)],
            text => Assert.DoesNotContain(path, text, StringComparison.Ordinal));
    }

    // The path stands in the state beside the journals and in the operator's answers, and in no file of the estate.
    private static void AssertNoRecordNames(EstateService service, string path)
    {
        byte[] name = Encoding.UTF8.GetBytes(path);
        Assert.DoesNotContain(Directory.EnumerateFiles(service.Root, "*", SearchOption.AllDirectories).Where(file => !file.Contains(".git", StringComparison.Ordinal)
            && !file.Contains(".vericairn", StringComparison.Ordinal)), file => File.ReadAllBytes(file).AsSpan().IndexOf(name) >= 0);
    }

    private static EstateService Open(Fixture fixture, string root)
    {
        EstateService service = EstateService.Open(root);
        service.Providers = fixture.Service.Providers;
        service.KeyStores = fixture.Service.KeyStores;
        return service;
    }

    private static void Copy(string from, string to)
    {
        foreach (string file in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            string target = Path.Combine(to, Path.GetRelativePath(from, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }
}
