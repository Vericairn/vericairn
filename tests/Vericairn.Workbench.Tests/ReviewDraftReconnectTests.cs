// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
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
    public async Task AManifestReadFailureKeepsTheReviewDraftAndRetryHold(int width, int height, bool failAtSend)
    {
        Estate estate = SeedEstate(profile: "local-only");
        string root = estate.Root + Path.DirectorySeparatorChar;
        string manifest = Path.Combine(estate.Root, "estate", "manifest.json");
        string moved = manifest + ".held";
        using var connection = new ReviewTestConnection(root);
        using var shell = NewShell(_ => connection, estate.Operator);
        connection.Intercept = (method, _, call) => method == nameof(IEstateApi.NewRecordAsync)
            ? StoreThenLoseReplyAsync((Task<WriteOutcome>)call()!)
            : call();
        await fixture.UiAsync(() => shell.OpenEstateAsync(root, Token));
        MainWindow window = await ShowReconnectWindowAsync(shell, width, height, dark: failAtSend);
        try
        {
            await SendReviewWithLostReplyAsync(shell, window, estate.Result, connection);
            bool hideAtReopen = true;
            connection.Intercept = (method, arguments, call) =>
            {
                if (hideAtReopen && method == nameof(IEstateApi.RecordsAsync) && Equals(arguments[0], "review"))
                {
                    hideAtReopen = false;
                    return HideAfterReadAsync((Task<IReadOnlyList<RecordResponse>>)call()!);
                }

                // If the hold is lost, let the unintended retry reach storage for the count below.
                if (method == nameof(IEstateApi.RecordAsync) && File.Exists(moved)) File.Move(moved, manifest);
                return call();
            };

            ReviewWorkspace reopened = Assert.IsType<ReviewWorkspace>(
                await fixture.UiAsync(() => shell.OpenReviewAsync(estate.Result, Token)));
            Assert.False(File.Exists(manifest));
            Assert.Throws<InvalidOperationException>(() => EstateLocations.EndpointFilePath(root));
            if (!failAtSend) File.Move(moved, manifest);
            await RetryHeldReviewAsync(shell, window, reopened, connection);
        }
        finally
        {
            if (File.Exists(moved)) File.Move(moved, manifest);
            await fixture.Ui(window.Close);
        }

        async Task<IReadOnlyList<RecordResponse>> HideAfterReadAsync(Task<IReadOnlyList<RecordResponse>> read)
        {
            IReadOnlyList<RecordResponse> records = await read;
            File.Move(manifest, moved);
            return records;
        }
    }

    [Theory]
    [InlineData(1200, 800, false, false, false, false)]
    [InlineData(1200, 800, true, true, false, false)]
    [InlineData(720, 480, false, false, true, false)]
    [InlineData(720, 480, true, true, true, false)]
    [InlineData(720, 480, true, true, true, true)]
    public async Task ALinkedLocalCheckoutKeepsItsReviewDraftAndRetryHold(
        int width, int height, bool dark, bool linkParent, bool trailingSeparator, bool failAtReopen)
    {
        Estate estate = SeedEstate(profile: "local-only");
        string link = Path.Combine(Seed.Temp("wb-review-link"), "alias");
        string parent = Path.GetDirectoryName(estate.Root)!;
        CreateCheckoutLink(link, linkParent ? parent : estate.Root);
        string alias = linkParent ? Path.Combine(link, Path.GetFileName(estate.Root)) : link;
        if (trailingSeparator) alias += Path.DirectorySeparatorChar;

        string publication = EstateLocations.EndpointFilePath(estate.Root);
        Assert.Equal(publication, EstateLocations.EndpointFilePath(alias));
        string manifest = Path.Combine(estate.Root, "estate", "manifest.json");
        string moved = manifest + ".held";
        var endpoint = new DaemonEndpoint("pipe", "review-fixture", 1, "2026-12-23T00:00:00Z", estate.Root, ApiVersion.Current);
        Directory.CreateDirectory(Path.GetDirectoryName(publication)!);
        File.WriteAllText(publication, JsonSerializer.Serialize(endpoint, ProtocolJson.Options));
        Assert.Equal(endpoint, DaemonConnection.ReadPublication(alias));

        ReviewTestConnection? active = null;
        using var shell = NewShell(root =>
        {
            active = new ReviewTestConnection(root);
            active.Intercept = (method, _, call) => method == nameof(IEstateApi.NewRecordAsync)
                ? StoreThenLoseReplyAsync((Task<WriteOutcome>)call()!)
                : call();
            return active;
        }, estate.Operator);

        await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
        MainWindow window = await ShowReconnectWindowAsync(shell, width, height, dark);
        try
        {
            await SendReviewWithLostReplyAsync(shell, window, estate.Result, active!);
            await fixture.UiAsync(() => shell.OpenEstateAsync(alias, Token));
            if (failAtReopen)
            {
                active!.Intercept = (method, arguments, call) =>
                {
                    if (method == nameof(IEstateApi.RecordsAsync) && Equals(arguments[0], "review") && !File.Exists(moved))
                        return HideAfterReadAsync((Task<IReadOnlyList<RecordResponse>>)call()!);
                    return call();
                };
            }
            ReviewWorkspace reopened = Assert.IsType<ReviewWorkspace>(
                await fixture.UiAsync(() => shell.OpenReviewAsync(estate.Result, Token)));
            if (failAtReopen)
            {
                Assert.Throws<InvalidOperationException>(() => EstateLocations.EndpointFilePath(alias));
                File.Move(moved, manifest);
                active!.Intercept = null;
            }
            await RetryHeldReviewAsync(shell, window, reopened, active!);
            Assert.Same(reopened, Assert.Single(shell.Documents.OfType<ReviewWorkspace>()));
        }
        finally
        {
            if (File.Exists(moved)) File.Move(moved, manifest);
            await fixture.Ui(window.Close);
        }

        async Task<IReadOnlyList<RecordResponse>> HideAfterReadAsync(Task<IReadOnlyList<RecordResponse>> read)
        {
            IReadOnlyList<RecordResponse> records = await read;
            File.Move(manifest, moved);
            return records;
        }
    }

    [Fact]
    public async Task ANewConnectionWithoutCheckoutEvidenceKeepsAPossibleRetryHold()
    {
        Estate estate = SeedEstate(profile: "local-only");
        string alias = Path.Combine(Seed.Temp("wb-review-unconfirmed"), "alias");
        CreateCheckoutLink(alias, estate.Root);
        string manifest = Path.Combine(estate.Root, "estate", "manifest.json");
        string moved = manifest + ".held";
        ReviewTestConnection? active = null;
        bool obscureNewConnection = true;
        using var shell = NewShell(root =>
        {
            active = new ReviewTestConnection(root);
            if (root == alias && obscureNewConnection) File.Move(manifest, moved);
            active.Intercept = (method, _, call) =>
            {
                if (File.Exists(moved)) File.Move(moved, manifest);
                return method == nameof(IEstateApi.NewRecordAsync)
                    ? StoreThenLoseReplyAsync((Task<WriteOutcome>)call()!)
                    : call();
            };
            return active;
        }, estate.Operator);

        await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
        MainWindow window = await ShowReconnectWindowAsync(shell, 1200, 800, dark: false);
        try
        {
            await SendReviewWithLostReplyAsync(shell, window, estate.Result, active!);
            await fixture.UiAsync(() => shell.OpenEstateAsync(alias, Token));
            Assert.True(File.Exists(manifest));
            ReviewWorkspace unconfirmed = Assert.IsType<ReviewWorkspace>(
                await fixture.UiAsync(() => shell.OpenReviewAsync(estate.Result, Token)));
            await RetryHeldReviewAsync(shell, window, unconfirmed, active!, expectedDraft: "");

            obscureNewConnection = false;
            await fixture.UiAsync(() => shell.OpenEstateAsync(alias, Token));
            ReviewWorkspace confirmed = Assert.IsType<ReviewWorkspace>(
                await fixture.UiAsync(() => shell.OpenReviewAsync(estate.Result, Token)));
            await RetryHeldReviewAsync(shell, window, confirmed, active!);
        }
        finally
        {
            if (File.Exists(moved)) File.Move(moved, manifest);
            await fixture.Ui(window.Close);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TheSameResultKeepsSeparateDraftsForDifferentCheckoutsOrLiveStores(bool separateCheckout)
    {
        Estate estate = SeedEstate(profile: separateCheckout ? "local-only" : "repository-synced");
        string other = separateCheckout ? Seed.Temp("wb-review-local-copy") : estate.Root + Path.DirectorySeparatorChar;
        if (separateCheckout) CopyEstate(estate.Root, other);
        Assert.Equal(separateCheckout, EstateLocations.EndpointFilePath(estate.Root) == EstateLocations.EndpointFilePath(other));

        ReviewTestConnection? active = null;
        using var shell = NewShell(root =>
        {
            active = new ReviewTestConnection(root);
            active.Intercept = (method, _, call) => method == nameof(IEstateApi.NewRecordAsync)
                ? StoreThenLoseReplyAsync((Task<WriteOutcome>)call()!)
                : call();
            return active;
        }, estate.Operator);

        await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
        MainWindow window = await ShowReconnectWindowAsync(shell, 1200, 800, dark: false);
        try
        {
            await SendReviewWithLostReplyAsync(shell, window, estate.Result, active!);
            await fixture.UiAsync(() => shell.OpenEstateAsync(other, Token));
            ReviewWorkspace separate = Assert.IsType<ReviewWorkspace>(
                await fixture.UiAsync(() => shell.OpenReviewAsync(estate.Result, Token)));
            Assert.Empty(separate.ReviewSummary);
            Assert.True(separate.CanSubmit);
            Assert.Equal(2, shell.Documents.OfType<ReviewWorkspace>().Count());

            await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
            ReviewWorkspace original = Assert.IsType<ReviewWorkspace>(
                await fixture.UiAsync(() => shell.OpenReviewAsync(estate.Result, Token)));
            await RetryHeldReviewAsync(shell, window, original, active!);
        }
        finally { await fixture.Ui(window.Close); }
    }

    private async Task SendReviewWithLostReplyAsync(ShellViewModel shell, MainWindow window, string result,
        ReviewTestConnection connection)
    {
        ReviewWorkspace original = Assert.IsType<ReviewWorkspace>(
            await fixture.UiAsync(() => shell.OpenReviewAsync(result, Token)));
        await fixture.UiAsync(async () =>
        {
            Keys.Focus(window, "Review summary");
            Keys.Type(window, ReviewDraft, "Review summary");
            PressReviewSend(window);
            await shell.PendingOperation;
        });
        Assert.False(original.CanSubmit);
        Assert.Single(connection.Service.Records("review"));
    }

    private async Task RetryHeldReviewAsync(ShellViewModel shell, MainWindow window, ReviewWorkspace reopened,
        ReviewTestConnection connection, string expectedDraft = ReviewDraft)
    {
        (string draft, bool canSubmit, string status) = (reopened.ReviewSummary, reopened.CanSubmit, reopened.Status);
        await fixture.UiAsync(async () =>
        {
            Keys.Focus(window, "Review summary");
            if (draft.Length == 0) Keys.Type(window, ReviewDraft, "Review summary");
            PressReviewSend(window);
            await shell.PendingOperation;
        });
        Assert.Single(connection.Service.Records("review"));
        Assert.Equal((expectedDraft, false), (draft, canSubmit));
        Assert.Contains("outcome is unknown", status, StringComparison.OrdinalIgnoreCase);
    }

    private static void CreateCheckoutLink(string link, string target)
    {
        try { Directory.CreateSymbolicLink(link, target); }
        catch (Exception error) when (OperatingSystem.IsWindows()
            && (error is UnauthorizedAccessException || (error.HResult & 0xffff) == 1314))
        {
            Assert.Skip("Creating a symbolic link requires Windows Developer Mode or symbolic link privileges.");
        }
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
            Assert.Contains("was started or connected again since this tab was opened as Operator. Open the subject again.",
                original.Status, StringComparison.Ordinal);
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
