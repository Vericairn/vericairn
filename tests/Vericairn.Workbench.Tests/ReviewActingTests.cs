// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Vericairn.Protocol;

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
