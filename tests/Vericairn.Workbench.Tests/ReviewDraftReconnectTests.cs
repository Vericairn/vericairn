// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Updates;
using Vericairn.Sdk;

namespace Vericairn.Workbench.Tests;

public sealed partial class ReviewTabTests
{
    [Theory]
    [InlineData(1200, 800, false, false, false)]
    [InlineData(1200, 800, true, true, false)]
    [InlineData(720, 480, false, true, false)]
    [InlineData(720, 480, true, false, false)]
    [InlineData(1200, 800, false, false, true)]
    [InlineData(1200, 800, true, true, true)]
    [InlineData(720, 480, false, true, true)]
    [InlineData(720, 480, true, false, true)]
    public async Task AnotherSpellingOfTheSameCheckoutKeepsTheDraftAndRetryHold(
        int width, int height, bool dark, bool closeDraft, bool trailingSeparator)
    {
        Estate estate = SeedEstate(profile: trailingSeparator ? "local-only" : "repository-synced");
        string alias = trailingSeparator ? estate.Root + Path.DirectorySeparatorChar
            : Path.Combine(Path.GetDirectoryName(estate.Root)!, ".", Path.GetFileName(estate.Root));
        Assert.NotEqual(estate.Root, alias);
        Assert.Equal(EstateLocations.EndpointFilePath(estate.Root), EstateLocations.EndpointFilePath(alias));
        ReviewTestConnection? active = null;
        int writes = 0;
        using var shell = NewShell(root =>
        {
            active = new ReviewTestConnection(root);
            active.Intercept = (method, _, call) =>
            {
                if (method != nameof(IEstateApi.NewRecordAsync)) return call();
                Interlocked.Increment(ref writes);
                return StoreThenLoseReplyAsync((Task<WriteOutcome>)call()!);
            };
            return active;
        }, estate.Operator);

        await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
        MainWindow window = await ShowReconnectWindowAsync(shell, width, height, dark);
        try
        {
            ReviewWorkspace original = Assert.IsType<ReviewWorkspace>(await fixture.UiAsync(() => shell.OpenReviewAsync(estate.Result, Token)));
            await fixture.UiAsync(async () =>
            {
                Keys.Focus(window, "Review summary");
                Keys.Type(window, ReviewDraft, "Review summary");
                PressReviewSend(window);
                await shell.PendingOperation;
            });
            Assert.False(original.CanSubmit);
            Assert.Equal(1, writes);
            Assert.Single(active!.Service.Records("review"));
            if (closeDraft) await fixture.Ui(() => shell.Close(original));

            await fixture.UiAsync(() => shell.OpenEstateAsync(alias, Token));
            ReviewWorkspace reopened = Assert.IsType<ReviewWorkspace>(await fixture.UiAsync(() => shell.OpenReviewAsync(estate.Result, Token)));

            (string summary, bool canSubmit, string notice) = (reopened.ReviewSummary, reopened.CanSubmit, reopened.Status);
            await fixture.UiAsync(async () =>
            {
                Keys.Focus(window, "Review summary");
                if (string.IsNullOrEmpty(summary)) Keys.Type(window, ReviewDraft, "Review summary");
                PressReviewSend(window);
                await shell.PendingOperation;
            });
            Assert.Single(active!.Service.Records("review"));
            Assert.Equal(1, writes);
            Assert.Equal((closeDraft ? string.Empty : ReviewDraft, false), (summary, canSubmit));
            Assert.Contains("outcome is unknown", notice, StringComparison.OrdinalIgnoreCase);
            Assert.Same(reopened, Assert.Single(shell.Documents.OfType<ReviewWorkspace>()));
        }
        finally { await fixture.Ui(window.Close); }
    }

    [Theory]
    [InlineData(1200, 800, false)]
    [InlineData(1200, 800, true)]
    [InlineData(720, 480, false)]
    [InlineData(720, 480, true)]
    public async Task ReopeningTheSamePairedEntryKeepsDraftWordsAndBasis(
        int width, int height, bool dark)
    {
        Estate estate = SeedEstate();
        using var service = new ReviewTestConnection(estate.Root);
        RecordResponse result = Assert.IsType<RecordResponse>(service.Service.Record(estate.Result));
        WriteOutcome earlier = service.Service.NewRecord(new("review", estate.Reviewer,
            Seed.Json("""{"independence":"independent-agent","outcome":"pass","summary":"The earlier copy is complete.","findings":[]}"""),
            $"result:{result.Id}:{result.Hash}"));
        Assert.True(earlier.Ok, earlier.Problem?.Message);
        var target = new RuntimeConnection(Ulid.NewUlid().Value, "runtime.invalid:7443", "estate", "Example Estate",
            "pin", Ulid.NewUlid().Value, "key", estate.Operator, "Operator", ["local-network"], "");
        RuntimeConnections store = PairedEstatePathTests.Keep(target);
        using var shell = new ShellViewModel(_ => throw new InvalidOperationException("Do not open a local runtime."),
            new FakeRuntimeManager(), new Preferences(Seed.Temp("wb-review-reconnect-prefs")),
            new ReleaseUpdates(new RecordedReleaseSource(null)), store,
            entry => new PairedEstateConnection(entry, (value, _) => Task.FromResult(PairedEstatePathTests.Observation(value)), _ => service.Api));

        await fixture.UiAsync(() => shell.OpenPairedEstateAsync(target.Id, Token));
        MainWindow window = await ShowReconnectWindowAsync(shell, width, height, dark);
        try
        {
            ReviewWorkspace original = Assert.IsType<ReviewWorkspace>(await fixture.UiAsync(() => shell.OpenReviewAsync(result.Id, Token)));
            await fixture.Ui(() =>
            {
                Keys.Focus(window, "Review summary");
                Keys.Type(window, ReviewDraft, "Review summary");
                original.ReviewOutcome = "fail";
                original.ReviewFindings = ReviewFindings;
                Keys.Focus(window, "Acceptance statement");
                Keys.Type(window, AcceptanceDraft, "Acceptance statement");
                Assert.Single(original.Reviews).Selected = true;
            });

            await fixture.UiAsync(() => shell.OpenPairedEstateAsync(target.Id, Token));
            await fixture.UiAsync(() => shell.SubmitReviewAsync(original, Token));
            Assert.Contains("reopen the subject", original.Status, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(earlier.Written!.Id, Assert.Single(service.Service.Records("review")).Id);

            ReviewWorkspace reopened = Assert.IsType<ReviewWorkspace>(await fixture.UiAsync(() => shell.OpenReviewAsync(result.Id, Token)));
            Assert.Equal((ReviewDraft, "fail", ReviewFindings, AcceptanceDraft, true),
                (reopened.ReviewSummary, reopened.ReviewOutcome, reopened.ReviewFindings, reopened.AcceptanceStatement, Assert.Single(reopened.Reviews).Selected));
            Assert.Same(reopened, Assert.Single(shell.Documents.OfType<ReviewWorkspace>()));
        }
        finally { await fixture.Ui(window.Close); }
    }

    private Task<MainWindow> ShowReconnectWindowAsync(ShellViewModel shell, int width, int height, bool dark) =>
        fixture.Ui(() =>
        {
            shell.SelectedRegion = shell.Regions.First(region => region.Name == "Work");
            ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
            var window = new MainWindow(shell) { Width = width, Height = height, RequestedThemeVariant = theme };
            window.Show();
            window.UpdateLayout();
            Assert.Equal(new Size(width, height), window.ClientSize);
            Assert.Equal(theme, window.ActualThemeVariant);
            return window;
        });

    private static void PressReviewSend(MainWindow window)
    {
        var shortcut = OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control;
        window.KeyPress(Key.Enter, shortcut, PhysicalKey.Enter, null);
    }

    private static async Task<WriteOutcome> StoreThenLoseReplyAsync(Task<WriteOutcome> write)
    {
        WriteOutcome result = await write;
        Assert.True(result.Ok, result.Problem?.Message);
        throw new ClientTimeoutException(outcomeUnknown: true);
    }
}
