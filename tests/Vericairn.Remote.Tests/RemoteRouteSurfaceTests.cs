// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Sdk;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteRouteSurfaceTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData("R02", false)]
    [InlineData("R05", true)]
    public async Task SuccessfulPairingOpensTheNewAccountsHome(string route, bool additional)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            var clock = new InspectionClock();
            var model = additional ? await RemoteInspectionSeed.Pair(connections, clock) : new RemoteViewModel(connections, clock);
            using var screen = new RouteScreen(model);
            if (additional)
            {
                screen.Viewport("Home").ScrollToEnd();
                Settle(screen.Window);
                Assert.True(screen.Viewport("Home").Offset.Y > 0, route);
                await screen.OpenDrawer("Preferences");
                Button add = screen.ConnectionAdd("Preferences");
                await screen.Invoke(add, () => model.Pairing);
            }

            screen.AssertEntry("Pairing");
            model.Address = additional ? "192.168.1.21:7443" : "192.168.1.20:7443";
            model.Code = "fixture";
            Assert.Same(model.PairCommand, screen.View.GetControl<Button>("PairButton").Command);
            await model.PairCommand.ExecuteAsync();
            Settle(screen.Window);

            screen.AssertEntry("Home");
            Assert.Equal(model.Address, model.Selected!.Connection.Address);
            Assert.False(model.NavigateBack());
            return true;
        });
    }

    [Theory]
    [InlineData("R06", "Attention")]
    [InlineData("R07", "Work")]
    [InlineData("R08", "Products")]
    [InlineData("R09", "Nodes")]
    [InlineData("R10", "Handoffs")]
    public async Task AHomeAreaReturnsToItsExactButtonAndOffset(string route, string area)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            using var screen = new RouteScreen(model);
            screen.Window.Height = 185;
            Settle(screen.Window);
            Button button = screen.FindButton("Home", area);
            Vector offset = screen.Reveal("Home", button);
            Assert.True(offset.Y > 0, route);
            await screen.Invoke(button, () => screen.Viewport(area).IsEffectivelyVisible);
            screen.AssertEntry(area);
            screen.AssertReturn("Home", button, offset);
            return true;
        });
    }

    [Theory]
    [InlineData("R12", "Home")]
    [InlineData("R13", "Attention")]
    [InlineData("R14", "Work")]
    [InlineData("R15", "Products")]
    [InlineData("R16", "Nodes")]
    [InlineData("R17", "Handoffs")]
    public async Task DrawerRoutesOpenAtTheHeadingAndHaveHomeAsTheirRoot(string route, string area)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            using var screen = new RouteScreen(model);
            if (area != "Home")
            {
                await screen.Invoke(screen.FindButton("Home", area), () => screen.Viewport(area).IsEffectivelyVisible);
                await screen.OpenDrawer(area == "Work" ? "Attention" : "Work");
            }
            else
            {
                screen.Viewport("Home").ScrollToEnd();
                Settle(screen.Window);
                Assert.True(screen.Viewport("Home").Offset.Y > 0, route);
                await screen.Invoke(screen.FindButton("Home", "Work"), () => screen.Viewport("Work").IsEffectivelyVisible);
            }

            await screen.OpenDrawer(area);
            screen.AssertEntry(area);
            if (area != "Home")
            {
                Assert.True(screen.Back());
                screen.AssertEntry("Home");
            }
            Assert.False(screen.Back());
            return true;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DrawerWorkOpensTheRootAfterAResultReview(bool fromExactApproval)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope result = RemoteDecisionSeed.Result(estate);
        using var connections = new FakeConnections(estate.Root)
        {
            EnableSignedWrites = true,
            RenderPreparedCut = RemoteCutReviewSeed.Render,
        };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = RemoteViewModel.AttentionArea;
            await RemoteDecisionSeed.Open(model, result);
            Assert.NotNull(model.WorkDetail);
            using var screen = new RouteScreen(model);
            Task? finished = null;
            if (fromExactApproval)
            {
                RemoteDecisionSeed.Ready(model, "Accept the result after reviewing the material.");
                var sign = screen.View.GetControl<Button>("SignDecision");
                screen.Reveal("Decision", sign);
                finished = await screen.OpenExactApproval(sign);
            }
            else
            {
                Assert.True(screen.Back());
                Assert.True(screen.Viewport("Attention").IsEffectivelyVisible);
            }
            await screen.OpenDrawer("Work");
            if (finished is not null) await finished.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            Settle(screen.Window);

            screen.AssertEntry("Work");
            Assert.False(screen.Viewport("WorkDetail").IsEffectivelyVisible);
            Assert.True(screen.Back());
            screen.AssertEntry("Home");
            Assert.False(screen.Back());
            Assert.Equal(0, connections.PresenceSignatures);
            Assert.Equal(0, connections.SignedWrites);
            return true;
        });
    }

    [Theory]
    [InlineData("R20", "Home", "ask")]
    [InlineData("R21", "Attention", "ask")]
    [InlineData("R22", "Home", "policy")]
    [InlineData("R23", "Attention", "policy")]
    [InlineData("R22", "Home", "policy-unavailable")]
    [InlineData("R23", "Attention", "policy-unavailable")]
    [InlineData("R24", "Home", "work")]
    [InlineData("R25", "Attention", "work")]
    [InlineData("R26", "Home", "unavailable")]
    [InlineData("R26", "Attention", "unavailable")]
    [InlineData("R49", "Home", "release")]
    [InlineData("R50", "Attention", "release")]
    [InlineData("R51", "Home", "result")]
    [InlineData("R52", "Attention", "result")]
    [InlineData("R53", "Home", "result-fallback")]
    [InlineData("R54", "Attention", "result-fallback")]
    public async Task OpenSubjectUsesItsCheckedRouteAndRestoresTheOriginalCard(string route, string origin, string kind)
    {
        bool policyCondition = kind is "policy" or "policy-unavailable";
        using var policy = policyCondition ? new PolicyFixture() : null;
        using TestEstate? ordinary = policy is null ? RemoteFixtures.Seeded(3) : null;
        TestEstate estate = ordinary ?? policy!.Estate;
        RecordEnvelope subject = kind switch
        {
            "policy" or "policy-unavailable" => new RemotePolicySeed(policy!).Missed,
            "work" => SubmittedWork(estate),
            "release" => estate.Add("release", estate.OperatorId, RemoteReleaseDecisionTests.Candidate,
                estate.Load().Current("product").Single().Reference),
            "result" or "result-fallback" => RemoteDecisionSeed.Result(estate),
            _ => RemoteDecisionSeed.Ask(estate),
        };
        using var connections = new FakeConnections(estate.Root);
        var clock = new InspectionClock();
        connections.Service.WorkerOptions = connections.Service.WorkerOptions with { Clock = clock };
        var attention = connections.Service.AttentionGet(estate.OperatorId);
        connections.NotificationAttention = attention with
        {
            Items = attention.Items.OrderByDescending(item => policyCondition
                ? item.Policy?.Finding.Policy.Id == subject.Id : item.SubjectId == subject.Id).ToList(),
        };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, clock);
            if (origin == "Attention") model.SelectedArea = RemoteViewModel.AttentionArea;
            using var screen = new RouteScreen(model);
            Button OpenSubject() => Assert.Single(screen.Viewport(origin).GetVisualDescendants().OfType<Button>(), button =>
                button.IsEffectivelyVisible && Equals(button.Content, "Open subject") && button.CommandParameter is AttentionItem item &&
                (policyCondition ? item.Notice?.Policy?.Finding.Policy.Id == subject.Id : item.SubjectId == subject.Id));
            Button open = OpenSubject();
            Assert.True(open.Focus());
            Vector offset = screen.Reveal(origin, open);
            Assert.True(offset.Y > 0, route);
            if (kind == "unavailable")
            {
                connections.FailRecordRead = true;
                await screen.Invoke(open, () => !model.Busy && model.AttentionOpenFailure is not null);
                Button restored = OpenSubject();
                Assert.Same(restored, screen.Focused);
                Assert.Same(restored, screen.Window.FocusManager!.GetFocusedElement());
                Assert.True(screen.Viewport(origin).IsEffectivelyVisible);
            }
            else
            {
                if (kind == "result-fallback")
                {
                    connections.BeforeApiCall = name =>
                    {
                        if (name == nameof(IEstateApi.StatusAsync)) throw new HttpRequestException("The decision status could not be read.");
                    };
                }
                if (kind == "policy-unavailable")
                {
                    connections.BeforeApiCall = name =>
                    {
                        if (name == nameof(IEstateApi.PolicyAsync)) throw new HttpRequestException("The policy could not be read.");
                    };
                }
                string destination = kind switch
                {
                    "policy" or "policy-unavailable" => "Policy",
                    "work" or "result-fallback" => "WorkDetail",
                    _ => "Decision",
                };
                await screen.Invoke(open, () => !model.Busy && screen.Viewport(destination).IsEffectivelyVisible,
                    multipleReads: kind is "result" or "result-fallback");
                screen.AssertEntry(destination);
                if (kind is "release" or "result")
                    Assert.Equal(subject.Id, model.Decision?.Review.Subject.Id);
                else if (kind == "policy-unavailable")
                {
                    // A failed policy read explains its currentness in Policy review beside the original condition.
                    Assert.Null(model.AttentionOpenFailure);
                    Assert.Equal(subject.Id, model.PolicyDetail?.Notice.Policy?.Finding.Policy.Id);
                    Assert.Contains("Current policy, authority or handoff material is unavailable", model.PolicyOpenMessage, StringComparison.Ordinal);
                    connections.BeforeApiCall = null;
                }
                else if (kind == "result-fallback")
                {
                    Assert.Null(model.Decision);
                    Assert.Contains("complete review", model.AttentionOpenFailure?.Message, StringComparison.Ordinal);
                    Assert.Equal(estate.Load().Current("work-order").Single().Id, model.WorkDetail?.Id);
                }
                Assert.True(screen.Back());
                Assert.True(screen.Viewport(origin).IsEffectivelyVisible, $"{route} Back left {destination} open.");
                screen.AssertRestored(origin, OpenSubject(), offset);
            }
            return true;
        });
    }

    // From 0.9.5 (REMOTE-16): a confirmed batch review that another page replaces is revoked once that page has opened, with its
    // reason beside the cleared confirmation, and Back still restores the original card and offset.
    [Fact]
    public async Task OpeningASubjectRevokesAConfirmedBatchAndBackRestoresTheCard()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope subject = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        var clock = new InspectionClock();
        connections.Service.WorkerOptions = connections.Service.WorkerOptions with { Clock = clock };
        var attention = connections.Service.AttentionGet(estate.OperatorId);
        connections.NotificationAttention = attention with
        {
            Items = attention.Items.OrderByDescending(item => item.SubjectId == subject.Id).ToList(),
        };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, clock);
            model.SelectedArea = RemoteViewModel.AttentionArea;
            await model.ReadActCommand.ExecuteAsync();
            model.ActReviewed = true;
            Assert.True(model.ActReviewed);
            using var screen = new RouteScreen(model);
            Button OpenSubject() => Assert.Single(screen.Viewport("Attention").GetVisualDescendants().OfType<Button>(), button =>
                button.IsEffectivelyVisible && Equals(button.Content, "Open subject") && button.CommandParameter is AttentionItem item &&
                item.SubjectId == subject.Id);
            Button open = OpenSubject();
            Assert.True(open.Focus());
            Vector offset = screen.Reveal("Attention", open);
            await screen.Invoke(open, () => !model.Busy && screen.Viewport("Decision").IsEffectivelyVisible);
            screen.AssertEntry("Decision");
            Assert.False(model.ActReviewed);
            Assert.Equal("Remote left this review. Review it and confirm again before signing.", model.ActReviewReset);
            Assert.True(screen.Back());
            Assert.True(screen.Viewport("Attention").IsEffectivelyVisible);
            screen.AssertRestored("Attention", OpenSubject(), offset);
            Assert.False(model.SignActCommand.CanExecute(null));
            return true;
        });
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData("Answer asks with their recommendations", false)]
    [InlineData("Ready items: one reviewed act", false)]
    [InlineData(null, true)]
    public async Task PreferencesFromExactApprovalReturnsToItsOriginalAction(string? batchSection, bool changeAccount)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root)
        {
            EnableSignedWrites = true,
            RenderPreparedCut = RemoteCutReviewSeed.Render,
        };
        const string draft = "Keep this reviewed statement when opening Preferences.";
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            string origin = batchSection is null ? "Decision" : "Attention";
            if (batchSection is null)
            {
                await RemoteDecisionSeed.Open(model, ask);
                RemoteDecisionSeed.Ready(model, draft);
            }
            else
            {
                model.SelectedArea = RemoteViewModel.AttentionArea;
                if (batchSection.StartsWith("Answer", StringComparison.Ordinal))
                {
                    await model.ReadAnswersCommand.ExecuteAsync();
                    model.AnswersReviewed = true;
                }
                else
                {
                    await model.ReadActCommand.ExecuteAsync();
                    model.ActReviewed = true;
                }
            }
            using var screen = new RouteScreen(model);
            Button action;
            if (batchSection is not null)
            {
                var batch = Assert.Single(screen.Viewport(origin).GetVisualDescendants().OfType<Expander>(),
                    expander => Equals(expander.Header, batchSection));
                batch.IsExpanded = true;
                Settle(screen.Window);
                action = Assert.Single(batch.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "Sign the act"));
            }
            else
            {
                action = screen.View.GetControl<Button>("SignDecision");
            }
            Vector offset = screen.Reveal(origin, action);
            Assert.True(offset.Y > 0);
            Task finished = await screen.OpenExactApproval(action);
            await screen.OpenDrawer("Preferences");
            await finished.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            Settle(screen.Window);
            screen.AssertEntry("Preferences");
            string backName = batchSection is null ? "Decision review" : "Attention";
            Assert.Equal("Back to " + backName, Peer(screen.View.GetControl<Button>("BackButton")).GetName());
            Assert.False(model.HasCutReview);
            Assert.False(model.ConfirmCutReviewCommand.CanExecute(null));
            Assert.Equal(0, connections.PresenceSignatures);
            Assert.Equal(0, connections.SignedWrites);

            if (changeAccount)
            {
                var current = model.Selected!.Connection;
                var alternate = new RemoteEstate(current with { Id = Vericairn.Records.Identity.Ulid.NewUlid().Value, Principal = estate.BuilderId });
                model.Estates.Add(alternate);
                model.Selected = alternate;
                Settle(screen.Window);
                Assert.True(screen.Back());
                Assert.True(screen.Viewport("Home").IsEffectivelyVisible);
                Assert.Null(model.Decision);
                return true;
            }
            Assert.True(screen.Back());
            Assert.True(screen.Viewport(origin).IsEffectivelyVisible);
            Assert.Same(action, screen.Focused);
            double restored = Math.Min(offset.Y, screen.Viewport(origin).ScrollBarMaximum.Y);
            Assert.InRange(screen.Viewport(origin).Offset.Y, restored - 1, restored + 1);
            if (batchSection is null)
            {
                Assert.Equal(draft, model.DecisionStatement);
                Assert.False(model.MaterialReviewed);
            }
            return true;
        });
    }

    [Fact]
    public async Task OpeningAnOriginalDraftReturnsToItsAttentionAction()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = RemoteViewModel.AttentionArea;
            await RemoteDecisionSeed.Open(model, ask);
            model.DecisionStatement = "Retain these exact words.";
            await model.CloseDecisionCommand.ExecuteAsync();
            model.SelectedDraft = Assert.Single(model.DecisionDrafts);
            using var screen = new RouteScreen(model);

            Button open = screen.FindButton("Attention", "Open retained draft or submission");
            Vector offset = screen.Reveal("Attention", open);
            Assert.True(offset.Y > 0, "R27");
            await screen.Invoke(open, () => !model.Busy && model.HasDecisionReview);
            screen.AssertEntry("Decision");
            Assert.Equal("Retain these exact words.", model.DecisionStatement);
            screen.AssertReturn("Attention", open, offset);
            return true;
        });
    }

    [Theory]
    [InlineData("R34", "Review pause")]
    [InlineData("R35", "Review stop")]
    [InlineData("R36", "Review containment")]
    public async Task EachInterventionReviewReturnsToItsOwnWorkDetailAction(string route, string action)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RemoteInspectionSeed.Run(estate, RemoteInspectionSeed.Assign(estate));
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedAssignment = Assert.Single(model.Assignments);
            await model.OpenAssignmentCommand.ExecuteAsync();
            model.InterventionTarget = Assert.Single(model.InterventionTargets);
            using var screen = new RouteScreen(model);
            var disclosure = Assert.Single(screen.Viewport("WorkDetail").GetVisualDescendants().OfType<Expander>(),
                expander => Equals(expander.Header, "Intervene on a run"));
            disclosure.IsExpanded = true;
            Settle(screen.Window);
            Button review = screen.FindButton("WorkDetail", action);
            Vector offset = screen.Reveal("WorkDetail", review);
            Assert.True(offset.Y > 0, route);
            await screen.Invoke(review, () => !model.Busy && model.ShowInterventionReview);
            screen.AssertEntry("Intervention");
            screen.AssertReturn("WorkDetail", review, offset);
            return true;
        });
    }

    [Theory]
    [InlineData("R41", "WorkDetail", "Continue in Workbench")]
    [InlineData("R42", "Decision", "Continue in Workbench")]
    [InlineData("R43", "Policy", "Send task to Workbench")]
    [InlineData("R44", "Products", "Continue in Workbench")]
    public async Task EachDesktopHandoffOpenerRestoresItsOwnFocusAndOffset(string route, string origin, string action)
    {
        using var policy = origin == "Policy" ? new PolicyFixture() : null;
        using TestEstate? ordinary = policy is null ? RemoteFixtures.Seeded(3) : null;
        TestEstate estate = ordinary ?? policy!.Estate;
        var seed = policy is null ? null : new RemotePolicySeed(policy);
        RecordEnvelope? ask = origin == "Decision" ? RemoteDecisionSeed.Ask(estate) : null;
        if (origin == "WorkDetail") RemoteInspectionSeed.Assign(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            if (seed is not null)
            {
                model.SelectedAttention = Assert.Single(model.Attention, row => row.Notice?.Policy?.Finding.Policy.Id == seed.Missed.Id);
                await model.OpenAttentionCommand.ExecuteAsync();
            }
            else if (ask is not null)
            {
                await RemoteDecisionSeed.Open(model, ask);
                model.DecisionStatement = "Keep this draft when leaving the handoff.";
            }
            else if (origin == "WorkDetail")
            {
                model.SelectedAssignment = Assert.Single(model.Assignments);
                await model.OpenAssignmentCommand.ExecuteAsync();
            }
            else
            {
                model.SelectedArea = RemoteViewModel.ProductsArea;
                model.SelectedProduct = Assert.Single(model.Products);
            }
            using var screen = new RouteScreen(model);
            Button compose = screen.FindButton(origin, action);
            Vector offset = screen.Reveal(origin, compose);
            Assert.True(offset.Y > 0, route);
            await screen.Invoke(compose, () => !model.Busy && model.HasHandoffForm);
            screen.AssertEntry("HandoffForm");
            screen.AssertReturn(origin, compose, offset);
            if (ask is not null) Assert.Equal("Keep this draft when leaving the handoff.", model.DecisionStatement);
            return true;
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PreparationShowsTheCheckedDesktopTaskOrRetainsTheOriginalForm(bool lostResponse)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RemoteInspectionSeed.Assign(estate);
        using var connections = new FakeConnections(estate.Root) { LoseDesktopHandoffResponse = lostResponse };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            using var screen = new RouteScreen(model);
            Button work = screen.FindButton("Home", "Work");
            Assert.True(screen.Reveal("Home", work).Y > 0);
            await screen.Invoke(work, () => model.IsWorkArea);
            model.SelectedAssignment = Assert.Single(model.Assignments);
            await model.OpenAssignmentCommand.ExecuteAsync();
            Settle(screen.Window);
            Button compose = screen.FindButton("WorkDetail", "Continue in Workbench");
            Vector offset = screen.Reveal("WorkDetail", compose);
            await screen.Invoke(compose, () => !model.Busy && model.HasHandoffForm);
            Button prepare = screen.FindButton("HandoffForm", "Prepare for Workbench");
            await screen.Invoke(prepare, () => !model.Busy && model.HandoffPreparationMessage.Length > 0);
            if (lostResponse)
            {
                Assert.Contains("uncertain", model.HandoffPreparationMessage, StringComparison.Ordinal);
                Assert.Equal("Check original preparation", Peer(prepare).GetName());
                screen.AssertReturn("WorkDetail", compose, offset);
            }
            else
            {
                Assert.Single(model.Handoffs);
                screen.AssertEntry("Handoffs");
                Assert.True(screen.Back());
                screen.AssertEntry("Home");
            }
            return true;
        });
    }

    [Theory]
    [InlineData("refresh")]
    [InlineData("check original")]
    [InlineData("unobserved")]
    public async Task RetainedHandoffRecoveryUsesItsOriginalAndShowsTheCheckedDestination(string recovery)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root) { LoseDesktopHandoffResponse = true };
        bool unobserved = recovery == "unobserved";
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            using var screen = new RouteScreen(model);
            Button products = screen.FindButton("Home", "Products");
            Assert.True(screen.Reveal("Home", products).Y > 0);
            await screen.Invoke(products, () => model.IsProductsArea);
            model.SelectedProduct = Assert.Single(model.Products);
            Button compose = screen.FindButton("Products", "Continue in Workbench");
            Vector productOffset = screen.Reveal("Products", compose);
            await screen.Invoke(compose, () => model.HasHandoffForm);
            model.HandoffDraft = "Retain the original draft.";
            int sends = 0;
            connections.BeforeApiCall = name =>
            {
                if (name != nameof(IEstateApi.PrepareDesktopHandoffAsync)) return;
                sends++;
                if (unobserved) throw new HttpRequestException("The outcome is unavailable.");
            };
            await screen.Invoke(screen.FindButton("HandoffForm", "Prepare for Workbench"),
                () => model.HandoffPreparationMessage.Contains("uncertain", StringComparison.Ordinal));
            RuntimeConnection connection = Assert.Single(connections.Kept);
            DesktopHandoffRequest original = Assert.Single(connections.LoadPendingHandoffs(connection));
            Assert.Equal(1, sends);

            screen.AssertReturn("Products", compose, productOffset);
            await screen.Invoke(compose, () => model.HasHandoffForm);
            screen.AssertEntry("HandoffForm");
            Assert.False(model.HandoffEditable);
            Assert.Equal(original.Task, model.HandoffTask);
            Assert.Equal(original.Reason, model.HandoffReason);
            Assert.Equal(original.Draft, model.HandoffDraft);
            Button recover = recovery == "check original"
                ? screen.FindButton("HandoffForm", "Check original preparation")
                : screen.View.GetControl<Button>("RefreshHandoffFormAction");
            Vector offset = screen.Reveal("HandoffForm", recover);
            Assert.True(recover.Focus());
            connections.LoseDesktopHandoffResponse = false;
            await screen.Invoke(recover, () => unobserved ? model.HandoffRefreshMessage.Contains("uncertain", StringComparison.Ordinal) : model.IsHandoffsArea);
            if (unobserved)
            {
                ScrollViewer form = screen.Viewport("HandoffForm");
                Assert.True(form.IsEffectivelyVisible);
                Assert.Same(recover, screen.Window.FocusManager!.GetFocusedElement());
                Assert.Same(recover, screen.Focused);
                // The refresh replaces the preparation's outcome above the action with its own below it, so the form can end
                // shorter: the viewport stays where it was, or rests at the new end, and never moves to show anything else.
                Assert.Equal(new Vector(0, Math.Min(offset.Y, form.Extent.Height - form.Viewport.Height)), form.Offset);
                TextBlock outcome = screen.View.GetControl<TextBlock>("HandoffFormRefreshOutcome");
                Assert.Contains("uncertain", outcome.Text, StringComparison.Ordinal);
                Assert.InRange(outcome.TranslatePoint(default, recover)!.Value.Y - recover.Bounds.Height, 0, 9);
                AssertInViewport(recover, form);
                AssertInViewport(outcome, form);
                Assert.Equal(original.RequestId, Assert.Single(connections.LoadPendingHandoffs(connection)).RequestId);
                Assert.Equal(1, sends);
                return true;
            }

            Assert.Equal(recovery == "check original" ? 2 : 1, sends);
            Assert.Equal(original.RequestId, Assert.Single(connections.Service.DesktopHandoffs(estate.OperatorId).Handoffs).Id);
            Assert.Empty(connections.LoadPendingHandoffs(connection));
            screen.AssertEntry("Handoffs");
            Assert.True(screen.Back());
            screen.AssertEntry("Home");
            return true;
        });
    }

    [Fact]
    public async Task RefreshingTheHandoffsAreaKeepsItsOwnViewport()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root) { LoseDesktopHandoffResponse = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = RemoteViewModel.ProductsArea;
            model.SelectedProduct = Assert.Single(model.Products);
            using var screen = new RouteScreen(model);
            await screen.Invoke(screen.FindButton("Products", "Continue in Workbench"), () => model.HasHandoffForm);
            await screen.Invoke(screen.FindButton("HandoffForm", "Prepare for Workbench"),
                () => model.HandoffPreparationMessage.Contains("uncertain", StringComparison.Ordinal));
            RuntimeConnection connection = Assert.Single(connections.Kept);
            DesktopHandoffRequest original = Assert.Single(connections.LoadPendingHandoffs(connection));
            Assert.True(screen.Back());
            await screen.OpenDrawer("Handoffs");
            Button refresh = screen.View.GetControl<Button>("RefreshHandoffsAction");
            Vector offset = screen.Reveal("Handoffs", refresh);
            Assert.True(refresh.Focus());
            await screen.Invoke(refresh, () => model.Handoffs.Count == 1);
            Assert.True(screen.Viewport("Handoffs").IsEffectivelyVisible);
            Assert.Same(refresh, screen.Window.FocusManager!.GetFocusedElement());
            Assert.Same(refresh, screen.Focused);
            Assert.Equal(offset, screen.Viewport("Handoffs").Offset);
            Assert.Equal(original.Task, Assert.Single(model.Handoffs).Task);
            Assert.Empty(connections.LoadPendingHandoffs(connection));
            Assert.True(screen.Back());
            screen.AssertEntry("Home");
            return true;
        });
    }

    private static RecordEnvelope SubmittedWork(TestEstate estate)
    {
        RecordEnvelope order = estate.Load().Current("work-order").Single();
        estate.Add("work-status", estate.OperatorId, """{"status":"submitted","note":"Ready for acceptance."}""", order.Reference);
        return order;
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public async Task SwitchingAccountsFromWorkDetailOpensTheNewAccountsWorkAtItsHeading(bool native, bool retained)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope assignment = RemoteInspectionSeed.Assign(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            await connections.PairAsync("192.168.1.21:7443", "fixture", "Test phone", TestContext.Current.CancellationToken);
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            RemoteEstate original = model.Selected!;
            RemoteEstate other = Assert.Single(model.Estates, account => account != original);
            if (retained)
            {
                model.Selected = other;
                await model.RefreshCommand.ExecuteAsync();
                model.SelectedAssignment = Assert.Single(model.Assignments);
                await model.OpenAssignmentCommand.ExecuteAsync();
                Assert.Equal(assignment.Id, model.WorkDetail?.Assignment);
                model.Selected = original;
                await model.RefreshCommand.ExecuteAsync();
            }
            model.SelectedArea = RemoteViewModel.HomeArea;
            using var screen = new RouteScreen(model);
            screen.ConnectionAdd("Home");
            await screen.Invoke(screen.FindButton("Home", "Work"), () => model.IsWorkArea);
            screen.ConnectionAdd("Work");
            ScrollViewer work = screen.Viewport("Work");
            work.ScrollToEnd();
            Settle(screen.Window);
            Assert.True(work.Offset.Y > 0);
            Button openWork = Assert.Single(work.GetVisualDescendants().OfType<Button>(), button => Equals(button.Content, "Open work"));
            await screen.Invoke(openWork, () => model.HasWorkDetail);
            Assert.Null(model.WorkDetail?.Assignment);

            screen.ConnectionAdd("WorkDetail");
            ScrollViewer detail = screen.Viewport("WorkDetail");
            var picker = Assert.Single(detail.GetVisualDescendants().OfType<RemoteComboBox>(), combo =>
                AutomationProperties.GetAutomationId(combo) == "Remote.Connection.EstateSelector");
            Assert.True(picker.Focus());
            Vector offset = screen.Reveal("WorkDetail", picker);
            Assert.True(offset.Y > 0);
            OpenPicker();
            if (native) RemotePickerPresentation.CloseNative(picker);
            else Assert.True(screen.Back());
            Settle(screen.Window);
            Assert.Same(original, model.Selected);
            screen.AssertRestored("WorkDetail", picker, offset);

            RemotePickerPresentation? presentation = OpenPicker();
            if (native)
            {
                RemotePickerPresentation.Select(picker, Assert.Single(presentation!.Choices, choice => choice.Item == other));
                RemotePickerPresentation.CloseNative(picker);
            }
            else
            {
                var choice = Assert.IsAssignableFrom<ComboBoxItem>(picker.ContainerFromIndex(picker.Items.IndexOf(other)));
                Assert.IsAssignableFrom<ISelectionItemProvider>(Peer(choice).GetProvider<ISelectionItemProvider>()).Select();
            }
            Settle(screen.Window);
            Assert.Same(other, model.Selected);
            if (retained)
            {
                AssertVisibleHeading("WorkDetail");
                Assert.Equal(assignment.Id, model.WorkDetail?.Assignment);
                Assert.True(screen.Back());
            }
            AssertVisibleHeading("Work");
            Assert.True(screen.Back());
            AssertVisibleHeading("Home");
            Assert.Same(other, model.Selected);
            Assert.False(screen.Back());
            return true;

            void AssertVisibleHeading(string destination)
            {
                screen.AssertEntry(destination);
                AssertInViewport(Assert.IsAssignableFrom<Control>(screen.Focused), screen.Viewport(destination));
            }

            RemotePickerPresentation? OpenPicker()
            {
                Assert.IsAssignableFrom<IInvokeProvider>(picker.CreateBridgePeer(voiceOver: native).GetProvider<IInvokeProvider>()).Invoke();
                Settle(screen.Window);
                Assert.True(picker.IsDropDownOpen);
                return native ? Assert.IsType<RemotePickerPresentation>(RemotePickerPresentation.OpenNative(picker)) : null;
            }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SwitchingFromTheWorkListIntoARetainedDetailStartsAtTheSelectedAccountsHeading(bool native)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        _ = RemoteInspectionSeed.Assign(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            await connections.PairAsync("192.168.1.21:7443", "fixture", "Test phone", TestContext.Current.CancellationToken);
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            RemoteEstate original = model.Selected!;
            RemoteEstate other = Assert.Single(model.Estates, account => account != original);
            // The original account retains its Work details; the other account has none and opens at its Work list.
            model.SelectedArea = RemoteViewModel.WorkArea;
            model.SelectedWork = Assert.Single(model.Work);
            await model.OpenWorkCommand.ExecuteAsync();
            Assert.True(model.HasWorkDetail);
            model.Selected = other;
            await model.RefreshCommand.ExecuteAsync();
            Assert.True(model.IsWorkArea);
            Assert.False(model.HasWorkDetail);

            using var screen = new RouteScreen(model);
            screen.ConnectionAdd("Work");
            ScrollViewer work = screen.Viewport("Work");
            var picker = Assert.Single(work.GetVisualDescendants().OfType<RemoteComboBox>(), combo =>
                AutomationProperties.GetAutomationId(combo) == "Remote.Connection.EstateSelector");
            Assert.True(picker.Focus());
            work.ScrollToEnd();
            Settle(screen.Window);
            Assert.True(work.Offset.Y > 0);

            Assert.IsAssignableFrom<IInvokeProvider>(picker.CreateBridgePeer(voiceOver: native).GetProvider<IInvokeProvider>()).Invoke();
            Settle(screen.Window);
            Assert.True(picker.IsDropDownOpen);
            if (native)
            {
                RemotePickerPresentation presentation = Assert.IsType<RemotePickerPresentation>(RemotePickerPresentation.OpenNative(picker));
                RemotePickerPresentation.Select(picker, Assert.Single(presentation.Choices, choice => choice.Item == original));
                RemotePickerPresentation.CloseNative(picker);
            }
            else
            {
                var choice = Assert.IsAssignableFrom<ComboBoxItem>(picker.ContainerFromIndex(picker.Items.IndexOf(original)));
                Assert.IsAssignableFrom<ISelectionItemProvider>(Peer(choice).GetProvider<ISelectionItemProvider>()).Select();
            }
            Settle(screen.Window);
            Assert.Same(original, model.Selected);
            Assert.True(model.HasWorkDetail);
            AssertVisibleHeading("WorkDetail");

            // Back from the retained detail opens this account's Work list at its heading and top, never the other account's offset.
            Assert.True(screen.Back());
            AssertVisibleHeading("Work");
            Assert.True(screen.Back());
            AssertVisibleHeading("Home");
            Assert.Same(original, model.Selected);
            return true;

            void AssertVisibleHeading(string destination)
            {
                screen.AssertEntry(destination);
                AssertInViewport(Assert.IsAssignableFrom<Control>(screen.Focused), screen.Viewport(destination));
            }
        });
    }

    [Theory]
    [InlineData("Preferences", "Preferences and access")]
    [InlineData("Pairing", "Shared phone")]
    public async Task ReviewSignOutStaysInPlaceThenSuccessReturnsToFirstPairing(string origin, string section)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            using var screen = new RouteScreen(model);
            if (origin == "Pairing") await screen.Invoke(screen.ConnectionAdd("Home"), () => model.Pairing);
            else await screen.OpenDrawer(origin);
            var disclosure = Assert.Single(screen.Viewport(origin).GetVisualDescendants().OfType<Expander>(),
                expander => Equals(expander.Header, section));
            disclosure.IsExpanded = true;
            Settle(screen.Window);
            Button review = screen.FindButton(origin, "Review sign-out");
            await screen.Invoke(review, () => model.SignOutReviewed);
            Assert.True(screen.Viewport(origin).IsEffectivelyVisible);
            Assert.NotEmpty(model.Estates);
            Button back = screen.View.GetControl<Button>("BackButton");
            Assert.True(back.IsEffectivelyVisible);
            model.ConfirmSignOut = true;
            await screen.Invoke(screen.FindButton(origin, "Sign out of this phone"), () => model.Pairing && !model.Busy);
            Assert.Empty(model.Estates);
            Assert.True(screen.Viewport("Pairing").IsEffectivelyVisible);
            Assert.False(back.IsEffectivelyVisible);
            Assert.False(screen.View.GetControl<Button>("CancelPairingAction").IsEffectivelyVisible);
            Assert.True(screen.Back());
            Assert.True(model.Pairing);
            return true;
        });
    }

    [Fact]
    public async Task BackDismissesTheKeyboardBeforeLeavingTheReview()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope ask = RemoteDecisionSeed.Ask(estate);
        using var connections = new FakeConnections(estate.Root);
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = RemoteViewModel.AttentionArea;
            await RemoteDecisionSeed.Open(model, ask);
            model.DecisionStatement = "Keep the reviewed statement.";
            using var screen = new RouteScreen(model);
            var field = screen.View.GetControl<TextBox>("DecisionStatement");
            Assert.True(field.Focus());
            screen.View.SetKeyboardHeight(70);
            Settle(screen.Window);
            Assert.True(screen.Back());
            Assert.True(model.HasDecisionReview);
            Assert.False(field.IsFocused);
            Assert.Equal("Keep the reviewed statement.", model.DecisionStatement);
            screen.View.SetKeyboardHeight(0);
            Assert.True(screen.Back());
            Assert.True(screen.Viewport("Attention").IsEffectivelyVisible);
            return true;
        });
    }

    private sealed class RouteScreen : IDisposable
    {
        private readonly Action<Control>? previous = RemoteApp.FocusAccessibilityElement;
        private readonly RemoteViewModel model;

        internal RouteScreen(RemoteViewModel model)
        {
            this.model = model;
            RemoteApp.FocusAccessibilityElement = target => Focused = target;
            (Window, View) = RemoteFixtures.Show(model);
            Window.Width = 393;
            Window.Height = 240;
            Settle(Window);
        }

        internal Window Window { get; }
        internal RemoteView View { get; }
        internal Control? Focused { get; private set; }

        internal ScrollViewer Viewport(string page) => View.GetControl<ScrollViewer>((page == "Products" ? "Product" : page) + "Scroll");

        internal Button FindButton(string page, string label) =>
            Assert.Single(Viewport(page).GetVisualDescendants().OfType<Button>(), button =>
                button.IsEffectivelyVisible && Peer(button).GetName() == label);

        internal Button ConnectionAdd(string page)
        {
            var disclosure = Assert.Single(Viewport(page).GetVisualDescendants().OfType<RemoteExpander>(),
                expander => expander.Name == "ConnectionDisclosure");
            disclosure.IsExpanded = true;
            Settle(Window);
            return FindButton(page, "Add, pair with another estate");
        }

        internal async Task OpenDrawer(string area)
        {
            await RemoteDrawerTests.Tap(Window, View.GetControl<Button>(model.HasCutReview ? "CutReviewMenuButton" : "MenuButton"));
            if (area == "Home")
            {
                Button home = Assert.Single(View.GetControl<Grid>("NavigationDrawer").GetVisualDescendants().OfType<Button>(),
                    button => AutomationProperties.GetAutomationId(button) == "Remote.Menu.Home");
                await RemoteDrawerTests.Tap(Window, home);
                return;
            }
            ListBoxItem destination = Assert.Single(View.GetControl<ListBox>("DrawerAreas").GetVisualDescendants().OfType<ListBoxItem>(),
                row => Peer(row).GetName() == area);
            Assert.IsAssignableFrom<ISelectionItemProvider>(Peer(destination).GetProvider<ISelectionItemProvider>()).Select();
            Settle(Window);
        }

        internal async Task<Task> OpenExactApproval(Button action)
        {
            var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(RemoteViewModel.HasCutReview) && model.HasCutReview) entered.TrySetResult();
                if (args.PropertyName == nameof(RemoteViewModel.Busy) && !model.Busy)
                {
                    model.PropertyChanged -= Changed;
                    finished.TrySetResult();
                }
            }
            model.PropertyChanged += Changed;
            Assert.True(action.IsEffectivelyEnabled, Peer(action).GetName());
            Assert.IsAssignableFrom<IInvokeProvider>(Peer(action).GetProvider<IInvokeProvider>()).Invoke();
            Task outcome = await Task.WhenAny(entered.Task, finished.Task)
                .WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            Assert.Same(entered.Task, outcome);
            Settle(Window);
            AssertEntry("CutReview");
            return finished.Task;
        }

        internal Vector Reveal(string page, Control control)
        {
            control.BringIntoView();
            Settle(Window);
            return Viewport(page).Offset;
        }

        internal async Task Invoke(Button button, Func<bool> completed, bool multipleReads = false)
        {
            Assert.True(button.IsEffectivelyEnabled, Peer(button).GetName());
            var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bool observedBusy = false;
            void Changed(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
            {
                if (args.PropertyName == nameof(RemoteViewModel.Busy))
                {
                    observedBusy |= model.Busy;
                    if (!multipleReads && !model.Busy) done.TrySetResult();
                }
                if (multipleReads && args.PropertyName is nameof(RemoteViewModel.Busy) or nameof(RemoteViewModel.SelectedArea))
                {
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        if (!model.Busy && completed()) done.TrySetResult();
                    }, Avalonia.Threading.DispatcherPriority.Background);
                }
            }
            model.PropertyChanged += Changed;
            try
            {
                Assert.IsAssignableFrom<IInvokeProvider>(Peer(button).GetProvider<IInvokeProvider>()).Invoke();
                Settle(Window);
                if (model.Busy || multipleReads && observedBusy && !completed())
                    await done.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                Settle(Window);
                Assert.True(completed(), $"{Peer(button).GetName()} did not reach its destination.");
            }
            finally { model.PropertyChanged -= Changed; }
        }

        internal bool Back()
        {
            var args = new RoutedEventArgs(TopLevel.BackRequestedEvent);
            Window.RaiseEvent(args);
            Settle(Window);
            return args.Handled;
        }

        internal void AssertEntry(string page)
        {
            ScrollViewer scroll = Viewport(page);
            Assert.True(scroll.IsEffectivelyVisible, page);
            Assert.Equal(default, scroll.Offset);
            Control heading = scroll.GetVisualDescendants().OfType<TextBlock>().First(text =>
                text.IsEffectivelyVisible && AutomationProperties.GetHeadingLevel(text) == 1);
            Assert.Same(heading, Focused);
            Assert.Same(heading, Window.FocusManager!.GetFocusedElement());
        }

        internal void AssertReturn(string page, Control origin, Vector offset)
        {
            Assert.True(Back());
            AssertRestored(page, origin, offset);
        }

        internal void AssertRestored(string page, Control origin, Vector offset)
        {
            Assert.True(Viewport(page).IsEffectivelyVisible, page);
            Assert.Same(origin, Focused);
            Assert.Same(origin, Window.FocusManager!.GetFocusedElement());
            Assert.InRange(Viewport(page).Offset.Y, offset.Y - 1, offset.Y + 1);
        }

        public void Dispose()
        {
            RemoteApp.FocusAccessibilityElement = previous;
            Window.Close();
        }
    }
}
