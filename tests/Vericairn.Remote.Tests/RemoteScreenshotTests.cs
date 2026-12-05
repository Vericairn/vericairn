// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Rendering.Composition;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Objects;
using static Vericairn.Remote.Tests.RemotePhoneLayoutTests;

namespace Vericairn.Remote.Tests;

public sealed class RemoteScreenshotTests(HeadlessFixture fixture)
{
    private const string Question = "Turn on the faster build cache?";
    private static readonly string[] Options = ["Turn the cache on.", "Keep it off."];

    // Opt in with VERICAIRN_REMOTE_SCREENSHOTS pointing at the approved layout comparison's built directory.
    [Theory]
    [InlineData("galaxy-a16", 412, 915, false)]
    [InlineData("galaxy-a16", 412, 915, true)]
    [InlineData("iphone", 393, 852, false)]
    [InlineData("iphone", 393, 852, true)]
    public async Task CaptureTheApprovedPhoneScreens(string phone, int width, int height, bool dark)
    {
        string? root = Environment.GetEnvironmentVariable("VERICAIRN_REMOTE_SCREENSHOTS");
        if (string.IsNullOrWhiteSpace(root)) return;
        string folder = Path.Combine(root, phone, dark ? "dark" : "light");
        Directory.CreateDirectory(folder);

        using var estate = new TestEstate(3);
        estate.Add("product", estate.OperatorId, """{"name":"Example","slug":"example","summary":"Scratch build tools.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"Command line."}]}""");
        estate.Add("work-order", estate.OperatorId, """{"key":"PHONE-REVIEW","kind":"ordinary","title":"Check the faster build cache","intent":"Compare clean scratch builds with and without the cache.","scope":["Build the scratch project with the same source and inputs."],"exitQuestion":"Do both builds match?","inputs":[],"deliverables":["Cache check"]}""");
        byte[] bytes = Encoding.UTF8.GetBytes("Cache check\nTarget: PHONE-REVIEW scratch build.\nObserved: both builds passed. The build using the cache reused independent outputs.\nLimit: test on the scratch estate only.\nRecovery: turn the cache off and rebuild from clean inputs.");
        string hash = new FileObjectStore(Path.Combine(estate.Root, "objects")).Put(bytes);
        RecordEnvelope result = RemoteDecisionSeed.Result(estate,
            JsonSerializer.Serialize(new[] { new { summary = "Cache check", hash } }));
        RecordEnvelope ask = estate.Add("ask", estate.BuilderId, JsonSerializer.Serialize(new
        {
            to = estate.OperatorId,
            question = Question,
            recommendation = "Turn the cache on.",
            consequence = "The current build path stays in use until this decision is recorded.",
            options = Options,
            state = "open",
        }), result.Reference);
        estate.Add("review", estate.OperatorId,
            """{"independence":"operator","outcome":"findings","summary":"Reviewed the scratch cache check and its scope.","findings":[{"severity":"info","summary":"Shared and production builds were outside the check."}]}""",
            ask.Reference);
        RecordEnvelope assignment = estate.Load().Current("assignment").Single();
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true, ConnectionPath = "direct" };

        await fixture.UiAsync(async () =>
        {
            var clock = new InspectionClock();
            RemoteViewModel initial = await RemoteInspectionSeed.Pair(connections, clock);
            connections.Kept[0] = connections.Kept[0] with { EstateName = "Remote 0.9.5 Scratch" };
            var attention = connections.Service.AttentionGet(estate.OperatorId);
            // Put the ask first in the example, as in the approved Home and Attention mockups.
            connections.NotificationAttention = attention with
            {
                Items = attention.Items.OrderByDescending(item => item.SubjectId == ask.Id).ToArray(),
            };
            var presenter = new PermissionPreviewPresenter();
            var model = new RemoteViewModel(connections, clock, presenter);
            await model.RefreshCommand.ExecuteAsync();
            initial.Selected = null;
            clock.Advance(TimeSpan.FromSeconds(49));
            model.RefreshFreshness();
            var view = new RemoteView { DataContext = model };
            var surface = new Grid { Children = { view } };
            var window = new Window
            {
                Content = surface, Width = width, Height = height,
                RequestedThemeVariant = dark ? ThemeVariant.Dark : ThemeVariant.Light,
            };
            window.Show();
            try
            {
                await Capture("home");
                var connection = Assert.Single(view.GetVisualDescendants().OfType<Expander>(),
                    disclosure => disclosure.Name == "ConnectionDisclosure" && disclosure.IsEffectivelyVisible);
                connection.IsExpanded = true;
                await Capture("home-connection-expanded");
                connection.IsExpanded = false;
                model.SelectedArea = 0;
                await Capture("attention");
                await RemoteDrawerTests.Tap(window, view.GetControl<Button>("MenuButton"));
                await Capture("drawer-open");
                await RemoteDrawerTests.Tap(window, view.GetControl<Button>("CloseMenuButton"));

                var unreadableNotice = Assert.IsType<AttentionNotice>(model.HomeAttention?.Notice);
                Assert.Equal(ask.Id, unreadableNotice.SubjectId);
                connections.FailRecordRead = true;
                foreach ((int area, string file, string scrollName) in new[]
                {
                    (RemoteViewModel.HomeArea, "home-review-unavailable", "HomeScroll"),
                    (0, "attention-review-unavailable", "AttentionScroll"),
                })
                {
                    model.SelectedArea = area;
                    Settle(window);
                    var scroll = view.GetControl<ScrollViewer>(scrollName);
                    var open = Assert.Single(scroll.GetVisualDescendants().OfType<Button>(), button =>
                        Equals(button.Content, "Open subject") && button.CommandParameter is AttentionItem item &&
                        item.Notice?.Key == unreadableNotice.Key);
                    model.SelectedAttention = (AttentionItem)open.CommandParameter!;
                    await model.OpenAttentionCommand.ExecuteAsync();
                    Assert.False(model.HasDecisionReview);
                    await Capture(file, open);
                }
                connections.FailRecordRead = false;

                var workNotice = unreadableNotice with
                {
                    SubjectType = "work-order",
                    SubjectId = estate.Load().Current("work-order").Single().Id,
                    Subject = "Check the faster build cache",
                    Why = "Work ready for review.",
                    NextAction = "Open the reviewed work.",
                    Ask = null,
                    Target = null,
                };
                connections.NotificationAttention = attention with
                {
                    Items = [unreadableNotice, workNotice],
                };
                await model.RefreshCommand.ExecuteAsync();
                Settle(window);
                var attentionScroll = view.GetControl<ScrollViewer>("AttentionScroll");
                var openWorkNotice = Assert.Single(attentionScroll.GetVisualDescendants().OfType<Button>(), button =>
                    Equals(button.Content, "Open subject") && button.CommandParameter is AttentionItem item &&
                    item.Notice?.Key == workNotice.Key);
                openWorkNotice.BringIntoView();
                Settle(window);
                model.SelectedAttention = (AttentionItem)openWorkNotice.CommandParameter!;
                connections.BeforeApiCall = operation =>
                {
                    if (operation == nameof(IEstateApi.ObserveAsync)) throw new HttpRequestException("Work detail read failed.");
                };
                await model.OpenAttentionCommand.ExecuteAsync();
                connections.BeforeApiCall = null;
                Assert.Equal(workNotice.Key, model.AttentionOpenFailure?.NoticeKey);
                await Capture("attention-work-unavailable");

                connections.NotificationAttention = null;
                RemoteInspectionSeed.Run(estate, assignment);
                await model.RefreshCommand.ExecuteAsync();
                model.SelectedArea = 1;
                await Capture("work");
                model.SelectedAssignment = Assert.Single(model.Assignments);
                await model.OpenAssignmentCommand.ExecuteAsync();
                await Capture("work-detail");
                model.InterventionTarget = Assert.Single(model.InterventionTargets);
                Expander intervention = Assert.Single(view.GetVisualDescendants().OfType<Expander>(),
                    expander => Equals(expander.Header, "Intervene on a run"));
                intervention.IsExpanded = true;
                await Capture("intervention-run-picker", intervention);
                intervention.IsExpanded = false;
                await model.ReviewPauseCommand.ExecuteAsync();
                Assert.True(model.ShowInterventionReview);
                await Capture("pause-review");
                await model.CloseInterventionReviewCommand.ExecuteAsync();
                await model.ReviewCancelCommand.ExecuteAsync();
                Assert.True(model.ShowInterventionReview);
                await Capture("stop-review");
                connections.DispatchSignedIntervention = _ => throw new HttpRequestException("The submission response was lost.");
                await model.SubmitInterventionCommand.ExecuteAsync();
                Assert.Equal("uncertain", Assert.Single(model.Interventions).State);
                connections.DispatchSignedIntervention = null;
                connections.BeforeApiCall = operation =>
                {
                    if (operation is nameof(IEstateApi.RecordAsync) or nameof(IEstateApi.RecordsAsync))
                        throw new HttpRequestException("The reconciliation response was lost.");
                };
                await model.ReconcileInterventionCommand.ExecuteAsync();
                connections.BeforeApiCall = null;
                await Capture("stop-reconcile-retained-observation", view.GetControl<Button>("InterventionReconcileAction"));
                await model.CloseInterventionReviewCommand.ExecuteAsync();
                await model.BackToWorkCommand.ExecuteAsync();

                foreach ((int area, string file) in new[] { (2, "products"), (3, "nodes"), (4, "handoffs"), (5, "preferences") })
                {
                    model.SelectedArea = area;
                    await Capture(file);
                }

                var enableNotifications = Assert.Single(view.GetVisualDescendants().OfType<Button>(), button =>
                    AutomationProperties.GetAutomationId(button) == "Remote.Preferences.EnableNotifications" && button.IsEffectivelyVisible);
                Assert.Equal(0, presenter.Requests);
                await RemoteDrawerTests.Tap(window, enableNotifications);
                Assert.Equal(1, presenter.Requests);
                Assert.False(presenter.CanShow);
                Assert.True(presenter.PermissionRequestPending);
                Assert.Empty(model.NotificationPermissionMessage);
                Control permission = RemoteScreenshotSystemOverlays.Permission(window, phone == "iphone");
                surface.Children.Add(permission);
                await Capture("notifications-permission");
                surface.Children.Remove(permission);
                presenter.PermissionRequestPending = false;
                model.NotificationPermissionChanged();
                var saveNotifications = Assert.Single(view.GetVisualDescendants().OfType<Button>(), button =>
                    AutomationProperties.GetAutomationId(button) == "Remote.Preferences.SaveNotifications" && button.IsEffectivelyVisible);
                saveNotifications.BringIntoView();
                Settle(window);
                await RemoteDrawerTests.Tap(window, saveNotifications);
                await Capture("notifications-saved-permission-blocked", saveNotifications);

                model.SelectedArea = 0;
                await RemoteDecisionSeed.Open(model, ask);
                Assert.Contains(model.Decision!.Review.Evidence, evidence => evidence.Hash == hash);
                RemoteDecisionSeed.Ready(model, "Turn the cache on.");
                await Capture("decision-review");
                await Capture("decision-review-evidence", view.GetControl<TextBlock>("DecisionEvidenceHeading"));
                await Capture("decision-review-sign", view.GetControl<TextBlock>("DecisionSignHeading"));
                await Capture("decision-review-answer", view.GetControl<GroupBox>("DecisionOptions"));

                RemoteApp.ApplyTextScale(Application.Current!.Resources, 2);
                view.GetControl<ScrollViewer>("DecisionScroll").Offset = default;
                await Capture("decision-review-200-top");
                await Capture("decision-review-200-evidence", view.GetControl<TextBlock>("DecisionEvidenceHeading"));
                await Capture("decision-review-200-sign", view.GetControl<TextBlock>("DecisionSignHeading"));
                model.DecisionStatement = """
                    Keep the existing limit.
                    Compare the cold builds.
                    Record both results.
                    Preserve the recovery path.
                    Review the evidence again.
                    """;
                await Capture("decision-review-200-draft", view.GetControl<TextBlock>("DecisionStatementLabel"));
                RemoteApp.ApplyTextScale(Application.Current.Resources, 1);

                const string EvidenceTitle = "Résumé.txt";
                connections.RenderPreparedCut = draft => RemoteCutReviewSeed.Render(draft, ask, EvidenceTitle, "Re\u0301sume\u0301.txt");
                RemoteDecisionSeed.Ready(model, "Turn the cache on.");
                var exactReviewReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                model.PropertyChanged += (_, change) =>
                {
                    if (change.PropertyName == nameof(model.HasCutReview) && model.HasCutReview)
                        exactReviewReady.TrySetResult();
                };
                Task signing = model.SubmitDecisionCommand.ExecuteAsync();
                try
                {
                    Task first = await Task.WhenAny(exactReviewReady.Task, signing)
                        .WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                    Assert.Same(exactReviewReady.Task, first);
                    var exactReview = view.GetControl<ScrollViewer>("CutReviewScroll");
                    var confirm = view.GetControl<Button>("ConfirmCutReviewAction");
                    await Capture("cut-review");
                    await Capture("cut-review-actions", confirm);
                    RemoteApp.ApplyTextScale(Application.Current.Resources, 2);
                    exactReview.Offset = default;
                    await Capture("cut-review-200-top");
                    var evidence = Assert.Single(view.GetControl<ItemsControl>("CutReviewMaterials").GetVisualDescendants().OfType<RemoteHeading>(),
                        heading => heading.Text == $"Evidence 1 · {EvidenceTitle}");
                    await Capture("cut-review-200-material", evidence);
                    await Capture("cut-review-200-actions", confirm);
                }
                finally
                {
                    model.CancelCutReview();
                    await signing.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                    RemoteApp.ApplyTextScale(Application.Current.Resources, 1);
                }

                await Capture("decision-review-approval-closed", view.GetControl<CheckBox>("DecisionConfirmation"));

                connections.RenderPreparedCut = null;
                connections.PresenceKeys.Decline = true;
                await model.CloseDecisionCommand.ExecuteAsync();
                await RemoteDecisionSeed.Open(model, ask);
                RemoteDecisionSeed.Ready(model, "Turn the cache on.");
                RemoteApp.ApplyTextScale(Application.Current.Resources, 2);
                Settle(window);
                Assert.True(model.SubmitDecisionCommand.CanExecute(null));
                var sign = view.GetControl<Button>("SignDecision");
                sign.BringIntoView();
                Settle(window);
                await model.SubmitDecisionCommand.ExecuteAsync();
                Settle(window);
                AssertInViewport(sign, view.GetControl<ScrollViewer>("DecisionScroll"));
                Assert.StartsWith("Nothing was signed or sent:", view.GetControl<TextBlock>("DecisionOutcome").Text, StringComparison.Ordinal);
                await Capture("decision-review-200-declined");
                RemoteApp.ApplyTextScale(Application.Current.Resources, 1);

                await model.CloseDecisionCommand.ExecuteAsync();

                await model.AddEstateCommand.ExecuteAsync();
                bool ios = phone == "iphone";
                model.Address = "192.0.2.20:7443";
                model.DeviceName = ios ? "iPhone" : "Galaxy A16";
                Settle(window);
                var name = view.GetControl<TextBox>("NameBox");
                int keyboardHeight = ios ? 276 : 256;
                Assert.True(name.Focus());
                view.SetKeyboardHeight(keyboardHeight);
                Settle(window);
                var pairing = view.GetControl<ScrollViewer>("PairingScroll");
                AssertInViewport(name, pairing);
                AssertInViewport(view.GetControl<Button>("PairButton"), pairing);
                AssertInViewport(view.GetControl<Expander>("SharedPhoneDisclosure"), pairing);
                pairing.Offset = new Vector(0, pairing.ScrollBarMaximum.Y);
                surface.Children.Add(RemoteScreenshotSystemOverlays.Keyboard(window, ios, keyboardHeight));
                await Capture("pairing-keyboard");
            }
            finally
            {
                window.Close();
                RemoteApp.ApplyTextScale(Application.Current!.Resources, 1);
                model.Selected = null;
            }

            return true;

            async Task Capture(string name, Control? anchor = null)
            {
                Settle(window);
                if (anchor is not null)
                {
                    var scroll = anchor.GetVisualAncestors().OfType<ScrollViewer>().First();
                    // Leave the heading at the top of the captured viewport, as in the rendered mockups.
                    double top = anchor.TranslatePoint(default, scroll)!.Value.Y + scroll.Offset.Y;
                    scroll.Offset = new Vector(0, Math.Max(0, top - 16));
                    Settle(window);
                }

                var composition = Assert.IsAssignableFrom<CompositionVisual>(ElementComposition.GetElementVisual(view));
                await composition.Compositor.RequestCompositionBatchCommitAsync().Rendered
                    .WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                using Bitmap bitmap = Assert.IsAssignableFrom<Bitmap>(window.CaptureRenderedFrame());
                Assert.Equal(new PixelSize(width, height), bitmap.PixelSize);
                bitmap.Save(Path.Combine(folder, name + ".png"), PngBitmapEncoderOptions.Default);
            }
        });
    }

    private sealed class PermissionPreviewPresenter : IRemoteNotificationPresenter
    {
        public int Requests { get; private set; }
        public bool CanShow => false;
        public bool PermissionRequestPending { get; set; }
        public string PermissionBlockedMessage => "Permission required to show notifications on this phone.";
        public void RequestPermission()
        {
            Requests++;
            PermissionRequestPending = Requests == 1;
        }
        public void Show(RemoteNotificationTap tap) { }
        public void Clear() { }
    }
}
