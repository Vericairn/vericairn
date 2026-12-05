// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Workbench.Tests;

public partial class ReleaseJourneyTests
{
    [Fact]
    public async Task J158_TheReleaseWorkspaceShowsTheCandidateFromTheTallyReleaseGoal()
    {
        CancellationToken cancellationToken = TestContext.Current.CancellationToken;
        using ExampleWorkbenchJourney journey = await ExampleWorkbenchJourney.RunAsync("e1-release.json", "people", "observe-candidate", cancellationToken);
        IReadOnlyDictionary<string, string> pins = journey.Captures;
        using ServiceConnection connection = journey.OpenConnection();
        var shell = new ShellViewModel(_ => connection, new FakeRuntimeManager(), new Preferences(Path.Combine(journey.Scratch, "preferences")));
        await fixture.UiAsync(() => shell.OpenEstateAsync(journey.Estate, cancellationToken));

        GoalsWorkspace goals = Assert.IsType<GoalsWorkspace>(await fixture.UiAsync(() => shell.OpenGoalsAsync(pins["goal"], cancellationToken)));
        Assert.Equal(pins["goal"], goals.Selected?.Id);
        Assert.Equal("Release tally 0.2.0", goals.Selected?.Title);
        Assert.Contains(goals.Steps, step => step is { Key: "candidate", Status: "done" });
        Assert.Contains(goals.Steps, step => step is { Key: "publish", Status: "blocked" });

        ReleaseWorkspace release = Assert.IsType<ReleaseWorkspace>(await fixture.UiAsync(() => shell.OpenReleaseAsync(cancellationToken)));
        Assert.Equal(pins["product"], release.Product?.Id);
        DestinationRow destination = Assert.Single(release.Destinations, row => row.Version == "0.2.0");
        Assert.Equal("Example/tally", destination.Repository);
        Assert.Equal("observed-success", destination.OperationStatus);
        Assert.Equal(pins["candidate"], destination.ReleaseId);
        Assert.Equal("candidate", destination.ReleaseStatus);
        Assert.Equal(pins["commit"], Assert.Single(release.Releases, row => row.Id == destination.ReleaseId).Commit);

        ReviewWorkspace review = Assert.IsType<ReviewWorkspace>(await fixture.UiAsync(() => shell.OpenReviewAsync(destination.ReleaseId!, cancellationToken)));
        Assert.Equal(pins["candidate"], review.SubjectId);
        Assert.Equal(pins["candidateHash"], review.Prepared.SubjectHash);
    }
}
