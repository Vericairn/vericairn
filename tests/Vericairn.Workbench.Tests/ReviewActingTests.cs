// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Runtime.Service;

namespace Vericairn.Workbench.Tests;

public sealed partial class ReviewTabTests
{
    [Theory]
    [InlineData(1200, 800, false)]
    [InlineData(1200, 800, true)]
    [InlineData(720, 480, false)]
    [InlineData(720, 480, true)]
    public async Task SigningPolicyTimeoutKeepsTheVerifiedOperatorReviewRole(int width, int height, bool dark)
    {
        Estate estate = SeedEstate();
        var connection = new ReviewTestConnection(estate.Root);
        using var shell = NewShell(_ => connection, estate.Operator);
        MainWindow window = await ShowTargetWindowAsync(shell, width, height, dark);
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
            await fixture.UiAsync(async () =>
            {
                Assert.Null(shell.SelectedActing);
                int timeouts = 0;
                connection.Intercept = (name, arguments, call) =>
                {
                    if (name == nameof(IEstateApi.RecordsAsync) && Equals(arguments[0], "estate"))
                    {
                        timeouts++;
                        throw new ClientTimeoutException(outcomeUnknown: false);
                    }
                    return call();
                };

                await RefreshFromKeyboardAsync(window, shell);
                Assert.Equal(1, timeouts);
                connection.Intercept = null;

                ReviewWorkspace reopened = Assert.IsType<ReviewWorkspace>(await shell.OpenReviewAsync(estate.Result, Token));
                Assert.Contains("independence 'operator'", reopened.Declaration, StringComparison.Ordinal);
                Keys.Focus(window, "Review summary");
                Keys.Type(window, ReviewDraft, "Review summary");
                await SendReviewFromKeyboardAsync(window, shell);

                RecordResponse stored = Assert.Single(connection.Service.Records("review"));
                Assert.Equal(estate.Operator, stored.Envelope.GetProperty("by").GetString());
                Assert.Equal("operator", stored.Envelope.GetProperty("body").GetProperty("independence").GetString());
            });
        }
        finally { await fixture.Ui(window.Close); }
    }

    [Theory]
    [InlineData(1200, 800, false)]
    [InlineData(1200, 800, true)]
    [InlineData(720, 480, false)]
    [InlineData(720, 480, true)]
    public async Task PrincipalReadErrorKeepsTheUnsignedPolicyDisclosure(int width, int height, bool dark)
    {
        Estate estate = SeedEstate();
        var connection = new ReviewTestConnection(estate.Root);
        using var shell = NewShell(_ => connection, estate.Operator);
        MainWindow window = await ShowTargetWindowAsync(shell, width, height, dark);
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
            await fixture.UiAsync(async () =>
            {
                Assert.Null(shell.SelectedActing);
                int failures = 0;
                connection.Intercept = (name, arguments, call) =>
                {
                    if (name == nameof(IEstateApi.RecordsAsync) && Equals(arguments[0], "principal") && failures == 0)
                    {
                        failures++;
                        throw new IOException("The acting principal list could not be read.");
                    }
                    return call();
                };

                await RefreshFromKeyboardAsync(window, shell);
                Assert.Equal(1, failures);
                Assert.Equal(estate.Operator, shell.ActingPrincipalId);
                SelectableTextBlock acting = window.FindControl<SelectableTextBlock>("ActingText")!;
                Assert.True(acting.IsEffectivelyVisible);
                Assert.Contains("writes will be unsigned", acting.Text, StringComparison.Ordinal);
            });
        }
        finally { await fixture.Ui(window.Close); }
    }

    [Theory]
    [InlineData(1200, 800, false, false, false, false)]
    [InlineData(1200, 800, true, false, true, false)]
    [InlineData(720, 480, false, false, false, true)]
    [InlineData(720, 480, true, false, true, true)]
    [InlineData(720, 480, true, true, false, false)]
    [InlineData(720, 480, false, true, true, false)]
    [InlineData(1200, 800, true, true, false, true)]
    [InlineData(1200, 800, false, true, true, true)]
    public async Task ActingLineReportsOnlyThePolicyAndRoleItCouldRead(
        int width, int height, bool dark, bool signaturesRequired, bool failPrincipal, bool failPolicy)
    {
        Estate estate = SeedEstate();
        if (signaturesRequired)
        {
            AddDevice(estate.Root, estate.Operator, estate.Operator, "Operator device");
            using var service = EstateService.Open(estate.Root);
            RecordResponse charter = Assert.Single(service.Records("estate"));
            JsonNode body = JsonNode.Parse(charter.Envelope.GetProperty("body").GetRawText())!;
            body["policies"]!["signatures"] = "required";
            WriteOutcome revision = service.NewRecord(new("estate", estate.Operator,
                Seed.Json(body.ToJsonString()), Supersedes: charter.Id));
            Assert.True(revision.Ok, revision.Problem?.Message);
        }

        var connection = new ReviewTestConnection(estate.Root);
        using var shell = NewShell(_ => connection, estate.Reviewer);
        MainWindow window = await ShowTargetWindowAsync(shell, width, height, dark);
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
            await fixture.UiAsync(async () =>
            {
                const string refused = "writes will be refused";
                const string unsigned = "writes will be unsigned";
                const string policyUnavailable = "signing policy details unavailable";
                string disposition = signaturesRequired ? refused : unsigned;
                Assert.Equal(estate.Reviewer, shell.ActingPrincipalId);
                Assert.Null(shell.SelectedActing);
                Assert.Contains(disposition, shell.ActingPrincipal, StringComparison.Ordinal);

                int principalReads = 0;
                int policyReads = 0;
                connection.Intercept = (name, arguments, call) =>
                {
                    if (name == nameof(IEstateApi.RecordsAsync))
                    {
                        if (Equals(arguments[0], "principal"))
                        {
                            principalReads++;
                            if (failPrincipal) throw new IOException("The acting principal list could not be read.");
                        }
                        if (Equals(arguments[0], "estate"))
                        {
                            policyReads++;
                            if (failPolicy) throw new IOException("The estate policy could not be read.");
                        }
                    }
                    return call();
                };

                await RefreshFromKeyboardAsync(window, shell);
                connection.Intercept = null;
                Assert.Equal(1, principalReads);
                Assert.Equal(1, policyReads);
                SelectableTextBlock acting = window.FindControl<SelectableTextBlock>("ActingText")!;
                Assert.True(acting.IsEffectivelyVisible);
                if (failPolicy)
                {
                    Assert.Contains(policyUnavailable, acting.Text, StringComparison.Ordinal);
                    Assert.DoesNotContain(refused, acting.Text, StringComparison.Ordinal);
                    Assert.DoesNotContain(unsigned, acting.Text, StringComparison.Ordinal);
                }
                else
                {
                    Assert.Contains(disposition, acting.Text, StringComparison.Ordinal);
                    Assert.DoesNotContain(policyUnavailable, acting.Text, StringComparison.Ordinal);
                }

                ReviewWorkspace review = Assert.IsType<ReviewWorkspace>(await shell.OpenReviewAsync(estate.Result, Token));
                if (failPrincipal)
                {
                    Assert.Contains("role details unavailable", acting.Text, StringComparison.Ordinal);
                    Assert.Null(review.Independence);
                }
                else
                {
                    Assert.Contains("Reviewer One", acting.Text, StringComparison.Ordinal);
                    Assert.DoesNotContain("role details unavailable", acting.Text, StringComparison.Ordinal);
                    Assert.Equal("independent-agent", review.Independence);
                }
            });
        }
        finally { await fixture.Ui(window.Close); }
    }

    [Theory]
    [InlineData(1200, 800, false)]
    [InlineData(1200, 800, true)]
    [InlineData(720, 480, false)]
    [InlineData(720, 480, true)]
    public async Task UnavailableRoleDefersNonSelfReviewUntilRefreshAndReopen(int width, int height, bool dark)
    {
        Estate estate = SeedEstate();
        var connection = new ReviewTestConnection(estate.Root);
        using var shell = NewShell(_ => connection, estate.Operator);
        MainWindow window = await ShowTargetWindowAsync(shell, width, height, dark);
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
            await fixture.UiAsync(async () =>
            {
                int timeouts = 0;
                int writes = 0;
                connection.Intercept = (name, arguments, call) =>
                {
                    if (name == nameof(IEstateApi.RecordsAsync) && Equals(arguments[0], "principal") && timeouts == 0)
                    {
                        timeouts++;
                        throw new ClientTimeoutException(outcomeUnknown: false);
                    }
                    if (name == nameof(IEstateApi.NewRecordAsync)) writes++;
                    return call();
                };

                await RefreshFromKeyboardAsync(window, shell);
                Assert.Equal(1, timeouts);
                ReviewWorkspace opened = Assert.IsType<ReviewWorkspace>(await shell.OpenReviewAsync(estate.Result, Token));
                window.UpdateLayout();
                var declaration = Assert.Single(window.GetVisualDescendants().OfType<TextBlock>(),
                    text => text.IsEffectivelyVisible && text.Text == opened.Declaration);
                Assert.Contains("role", declaration.Text, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("unavailable", declaration.Text, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("refresh", declaration.Text, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("independent-agent", declaration.Text, StringComparison.Ordinal);

                Keys.Focus(window, "Review summary");
                Keys.Type(window, ReviewDraft, "Review summary");
                await SendReviewFromKeyboardAsync(window, shell);
                Assert.Equal(0, writes);
                Assert.Equal(ReviewDraft, opened.ReviewSummary);

                await RefreshFromKeyboardAsync(window, shell);
                ReviewWorkspace reopened = Assert.IsType<ReviewWorkspace>(await shell.OpenReviewAsync(estate.Result, Token));
                Assert.Equal(ReviewDraft, reopened.ReviewSummary);
                Assert.Contains("independence 'operator'", reopened.Declaration, StringComparison.Ordinal);
                await SendReviewFromKeyboardAsync(window, shell);

                Assert.Equal(1, writes);
                RecordResponse stored = Assert.Single(connection.Service.Records("review"));
                Assert.Equal(estate.Operator, stored.Envelope.GetProperty("by").GetString());
                Assert.Equal("operator", stored.Envelope.GetProperty("body").GetProperty("independence").GetString());
            });
        }
        finally { await fixture.Ui(window.Close); }
    }

    [Fact]
    public async Task ReleaseRecoveryFollowsTheDeviceChosenAlsoWhileACommandRuns()
    {
        Estate estate = SeedEstate(addDevices: true);
        var connection = new ReviewTestConnection(estate.Root);
        using var shell = NewShell(_ => connection, estate.Operator);
        await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
        ReleaseWorkspace page = Assert.IsType<ReleaseWorkspace>(await fixture.UiAsync(() => shell.OpenReleaseAsync(Token)));
        string stop = Ulid.NewUlid().Value;
        var recovery = new ReleaseRecovery(stop, null, "verified-non-dispatch", "resume");
        await fixture.UiAsync(async () =>
        {
            page.Selected = new("fixture:destination:v0.9.7", "0.9.7", "destination", stop, "not-started", null, null, null,
                "intent recorded", "held", "none", "no candidate recorded", "fixture", "product")
            {
                ExposureStop = new("Held release", "The original release holds.") { Recovery = recovery },
            };

            // The first choice also replaces the principal named with --as. Every later one is the device alone.
            Choose(estate.Reviewer);
            await shell.PendingOperation.WaitAsync(TestTiming.HangTimeout, Token);
            Assert.False(page.CanResumeRelease);
            // A role that is already at hand is read within the choice itself, after the earlier recovery was closed.
            connection.Intercept = (name, arguments, call) => name == nameof(IEstateApi.RecordsAsync) && Equals(arguments[0], "principal")
                ? Task.FromResult(connection.Service.Records("principal")) : call();
            Choose(estate.Operator);
            await shell.PendingOperation.WaitAsync(TestTiming.HangTimeout, Token);
            Assert.True(page.CanResumeRelease);

            connection.Intercept = (name, _, call) => name == nameof(IEstateApi.ReleaseObserveAsync)
                ? Task.FromResult(new ReleaseResponse("fixture:destination:v0.9.7", "not-started", "Held.", true) { Recovery = recovery })
                : call();
            await page.PreviewRecoveryAsync(connection.Api, estate.Operator, Token);
            Assert.NotEmpty(page.RecoveryPreview);

            await ChooseDuringACommandAsync(estate.Reviewer);
            Assert.Equal("Reviewer One (device Reviewer device)", shell.ActingPrincipal);
            Assert.False(page.CanResumeRelease);
            Assert.True(page.NeedsRecoveryHandoff);

            await ChooseDuringACommandAsync(estate.Operator);
            Assert.Equal("Operator (device Operator device)", shell.ActingPrincipal);
            Assert.True(page.CanResumeRelease);
        });

        void Choose(string principal) => shell.SelectedActing = shell.ActingCandidates.Single(device => device.Principal == principal);

        async Task ChooseDuringACommandAsync(string principal)
        {
            var entered = TestTiming.Signal();
            var release = TestTiming.Signal();
            connection.Intercept = (name, _, call) => name == nameof(IEstateApi.ProgressAsync) && !entered.Task.IsCompleted
                ? HoldAsync((Task<ProgressResponse>)call()!) : call();
            Task command = shell.RefreshProgressAsync(Token);
            try
            {
                await entered.Task.WaitAsync(TestTiming.HangTimeout, Token);
                Choose(principal);
                Assert.True(shell.IsBusy);
                Assert.Empty(page.RecoveryPreview);
                Assert.False(page.CanResumeRelease);
            }
            finally { release.TrySetResult(); }
            await command.WaitAsync(TestTiming.HangTimeout, Token);

            async Task<ProgressResponse> HoldAsync(Task<ProgressResponse> answer)
            {
                entered.TrySetResult();
                await release.Task.WaitAsync(Token);
                return await answer;
            }
        }
    }

    private static async Task RefreshFromKeyboardAsync(MainWindow window, ShellViewModel shell)
    {
        window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        await shell.PendingOperation.WaitAsync(TestTiming.HangTimeout, Token);
    }

    private static async Task SendReviewFromKeyboardAsync(MainWindow window, ShellViewModel shell)
    {
        window.KeyPress(Key.Enter, OperatingSystem.IsMacOS() ? RawInputModifiers.Meta : RawInputModifiers.Control,
            PhysicalKey.Enter, null);
        await shell.PendingOperation.WaitAsync(TestTiming.HangTimeout, Token);
    }
}
