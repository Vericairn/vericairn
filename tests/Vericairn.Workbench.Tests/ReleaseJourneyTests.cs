// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Vericairn.Protocol;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Workbench.Tests;

/// <summary>The release flow and the runtime workspace, keyboard only, and the theme's roles.</summary>
[Collection("workbench")]
public partial class ReleaseJourneyTests(HeadlessFixture fixture)
{
    // The product declares its provider and one setting; the repository is left for the form, as a person would type it.
    private const string Product = """{"name":"Widget","slug":"widget","summary":"A widget.","editions":[{"name":"Community","slug":"community","summary":"Free.","license":"Apache-2.0"}],"surfaces":[{"name":"CLI","slug":"cli","summary":"The command line."}],"release":{"destination":{"provider":"github-releases","settings":{"workflow":"release.yml"}}}}""";

    [Fact]
    public async Task TheReleaseFlowKeyboardOnlyFromIntentToObservedPublication()
    {
        string root = Seed.Temp("wb-release");
        string scratch = Seed.Temp("wb-release-scratch");
        string op = Seed.Init(root);
        string builder = Seed.Admit(root, op, scratch, "Builder", "agent", "builder");
        string decision = Seed.Id(Seed.Cli("--estate", root, "--json", "records", "new", "decision", "--by", builder, "--body", Seed.Write(scratch, "decision.json", $$"""{"title":"Delegate","stake":"low","notAuthorized":[],"statement":"Engineer.","summary":"Delegation.","synthesis":"Standing delegation.","effects":["builder engineers"],"affects":[],"decidedBy":"{{op}}","decidedAt":"2026-10-13T12:00:00Z"}""")));
        Seed.Cli("--estate", root, "--json", "records", "new", "authority", "--by", op, "--body", Seed.Write(scratch, "authority.json", $$"""{"grantee":"{{builder}}","scope":["local-engineering"],"reserved":["publication"],"conditions":["label self-review"],"basis":"{{decision}}"}"""));
        Seed.Cli("--estate", root, "--json", "records", "new", "product", "--by", op, "--body", Seed.Write(scratch, "product.json", Product));
        foreach ((string principal, string name) in new[] { (op, "Release operator"), (builder, "Release builder") })
        {
            string device = Seed.Id(Seed.Cli("--estate", root, "--json", "devices", "create", "--principal", principal, "--name", name, "--custody", "file"));
            Seed.Cli("--estate", root, "--json", "devices", "admit", device, "--by", op, "--note", "Admitted for the release journey.");
        }

        var provider = new FakeReleaseProvider();
        IReleaseProvider? previous = ProviderRegistry.Current.Register(provider);
        ServiceConnection? connection = null;
        // The operator's device submits and accepts. The builder's device records the provider observations.
        var shell = new ShellViewModel(r => connection = new ServiceConnection(r), new FakeRuntimeManager(), new Preferences(Seed.Temp("wb-prefs-release"))) { ActingOverride = op };
        MainWindow window = await fixture.Ui(() => { var w = new MainWindow(shell); w.Show(); return w; });
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(root, cancellationToken: TestContext.Current.CancellationToken));
            Assert.Same(provider, connection!.Service!.Providers.Release("github-releases"));
            connection.Service.Providers = new ProviderRegistry();
            connection.Service.Providers.Register(provider);
            Vericairn.Cli.Composition.Register(connection.Service.Providers);
            ReleaseGateSource.Prepare(connection.Service, "Example/widget", provider.HeadSha);

            // Ctrl+Shift+E opens the release workspace with the keyboard in its first field; the form is typed, Ctrl+Enter submits.
            await fixture.UiAsync(async () =>
            {
                window.Focus(); window.KeyPress(Key.E, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.E, null);
                await shell.PendingOperation;
            });
            ReleaseWorkspace workspace = Assert.IsType<ReleaseWorkspace>(shell.SelectedDocument);
            Assert.Equal("Widget", workspace.Product?.Name);
            Assert.Equal("github-releases", workspace.SelectedProvider?.Provider);
            Assert.Equal(["repository", "workflow", "ref", "checksums"], workspace.Settings.Select(s => s.Name));
            Assert.Equal("release.yml", workspace.Settings.Single(s => s.Name == "workflow").Value);
            Assert.Equal("ref (default main when empty)", workspace.Settings.Single(s => s.Name == "ref").Label);
            // The keyboard lands in the first field of the workspace.
            Assert.True(await fixture.Ui(() => window.DocumentTabs.IsKeyboardFocusWithin && window.GetVisualDescendants().OfType<TextBox>().Any(b => b.IsFocused && AutomationProperties.GetName(b) == "Version")), await fixture.Ui(() => "focused: " + string.Join("; ", window.GetVisualDescendants().OfType<InputElement>().Where(i => i.IsFocused).Select(i => i.GetType().Name + "/" + AutomationProperties.GetName(i)))));
            await fixture.Ui(() => Keys.Type(window, "0.9.0"));
            Assert.Equal("0.9.0", workspace.Version);
            // Tab order is the platform's traversal, which the headless harness does not reproduce from a focused control; the next field is focused by name.
            await fixture.Ui(() => Keys.Focus(window, "repository"));
            await fixture.Ui(() => Keys.Type(window, "Example/widget", "repository"));
            Assert.Equal("Example/widget", workspace.Settings.Single(s => s.Name == "repository").Value);
            // An unprepared commit refuses without an intent or a provider call; the form carries the exact preparation next.
            await fixture.UiAsync(async () =>
            {
                window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
                await shell.PendingOperation;
            });
            Assert.Contains("release.commit", workspace.Status, StringComparison.Ordinal);
            Assert.Empty(provider.Dispatches);
            Assert.Empty(shell.Api!.Records("operation"));
            await fixture.Ui(() => Keys.Focus(window, "Commit"));
            await fixture.Ui(() => Keys.Type(window, provider.HeadSha, "Commit"));
            Assert.Equal(provider.HeadSha, workspace.Commit);
            Assert.Equal(shell.Api.Record(workspace.Product!.Id)!.Hash, workspace.Product.Hash);
            await fixture.UiAsync(async () =>
            {
                Button check = window.GetVisualDescendants().OfType<Button>().Single(b => Equals(b.Content, "Check submission (nothing recorded)"));
                check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await shell.PendingOperation;
            });
            Assert.True(workspace.LastResponse!.Ok, workspace.Status);
            Assert.Equal("checked", workspace.LastResponse.Status);
            Assert.Equal(provider.HeadSha, workspace.LastResponse.Check!.Commit);
            Assert.Contains("nothing retained", workspace.Status, StringComparison.Ordinal);
            Assert.Empty(provider.Dispatches);
            Assert.Empty(shell.Api.Records("operation"));
            await fixture.UiAsync(async () =>
            {
                window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
                await shell.PendingOperation;
            });
            Assert.True(workspace.Status.Contains("intent was recorded before the dispatch", StringComparison.Ordinal), workspace.Status);
            Assert.Equal("dispatched", workspace.LastResponse!.Status);
            Assert.Contains("Basis sha256:", workspace.Status, StringComparison.Ordinal);
            Assert.NotEmpty(workspace.LastResponse.BasisEvidence!);
            string run = workspace.LastResponse.Run!;
            DestinationRow destination = Assert.Single(workspace.Destinations);
            Assert.Equal("intent recorded", destination.Preparation);
            Assert.Equal($"run {run} dispatched", destination.Submission);
            Assert.Equal("run outcome not yet observed", destination.ExternalReview);
            Assert.Equal("no candidate recorded", destination.Availability);
            Assert.Single(provider.Dispatches);

            // A second submission under the same identity is refused the same way the command line refuses it; nothing is dispatched.
            await fixture.UiAsync(async () =>
            {
                window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
                await shell.PendingOperation;
            });
            Assert.Contains("observe and reconcile", workspace.Status, StringComparison.Ordinal);
            Assert.Single(provider.Dispatches);
            Assert.Equal(2, Seed.Run("--estate", root, "release", "submit", "--product", workspace.Product!.Id, "--version", "0.9.0", "--repository", "Example/widget", "--by", op));
            Assert.Single(provider.Dispatches);

            // Observing while the run is in progress records nothing; after the run succeeds the draft becomes a candidate with its hash.
            shell.ActingOverride = builder;
            await fixture.UiAsync(() => shell.RefreshAsync(cancellationToken: TestContext.Current.CancellationToken));
            await ObserveWithKeyboardAsync(workspace);
            Assert.Contains("pending", workspace.Status, StringComparison.Ordinal);
            Assert.Empty(shell.Api!.Records("release"));
            provider.CompleteRun("Example/widget", run, true, "0.9.0");
            workspace.Qualified = "linux-x64";
            workspace.Limitations = "Nothing signed.";
            await ObserveWithKeyboardAsync(workspace);
            Assert.Equal("observed-success", workspace.LastResponse!.Status);
            Assert.NotNull(workspace.LastResponse.Candidate);
            Assert.Contains("--draft=false", workspace.Publish, StringComparison.Ordinal);
            destination = Assert.Single(workspace.Destinations);
            Assert.Equal("run succeeded and the draft was observed", destination.ExternalReview);
            Assert.Equal("draft observed; candidate recorded, not published", destination.Availability);
            Assert.Equal(workspace.LastResponse.Candidate!.Id, destination.ReleaseId);

            // The operator acts now: Enter on the destination opens the candidate in the review workspace; the acceptance is typed and sent with Ctrl+Shift+Enter.
            shell.ActingOverride = op;
            await fixture.UiAsync(() => shell.RefreshAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal("Operator (device Release operator)", shell.ActingPrincipal);
            await fixture.UiAsync(async () =>
            {
                window.UpdateLayout();
                ListBox list = window.GetVisualDescendants().OfType<ListBox>().First(l => l.DataContext is ReleaseWorkspace && l.ItemsSource is System.Collections.ObjectModel.ObservableCollection<DestinationRow>);
                list.SelectedIndex = 0;
                (list.ContainerFromIndex(0) as Control)?.Focus();
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                await shell.PendingOperation;
            });
            ReviewWorkspace review = Assert.IsType<ReviewWorkspace>(shell.SelectedDocument);
            Assert.Equal(destination.ReleaseId, review.SubjectId);
            Assert.Equal("operator", review.Independence);
            Assert.False(review.SelfAcceptance);
            await fixture.UiAsync(async () =>
            {
                window.UpdateLayout();
                Keys.Focus(window, "Acceptance statement");
                Keys.Type(window, "Accepted 0.9.0 from the recorded evidence.", "Acceptance statement");
                window.KeyPress(Key.Enter, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.Enter, null);
                await shell.PendingOperation;
            });
            Assert.StartsWith("Written: acceptance", review.Status, StringComparison.Ordinal);

            // The operator publishes by hand; the builder observes again and the publication is recorded. Workbench published nothing itself.
            shell.ActingOverride = builder;
            await fixture.UiAsync(() => shell.RefreshAsync(cancellationToken: TestContext.Current.CancellationToken));
            await fixture.UiAsync(async () =>
            {
                CancellationToken cancellationToken = TestContext.Current.CancellationToken;
                await WaitForCommandSlotAsync(cancellationToken);
                window.Focus();

                // Reproduce a progress refresh taking the slot just before the release shortcut.
                Task progress = shell.RefreshProgressAsync(cancellationToken);
                Assert.True(shell.IsBusy);
                Assert.Same(progress, shell.PendingOperation);
                await WaitForCommandSlotAsync(cancellationToken);

                Task previousOperation = shell.PendingOperation;
                window.KeyPress(Key.E, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.E, null);
                Task reopen = shell.PendingOperation;
                Assert.NotSame(previousOperation, reopen);
                await reopen.WaitAsync(TestTiming.HangTimeout, cancellationToken);
            });
            Assert.Same(workspace, shell.SelectedDocument);
            await ObserveWithKeyboardAsync(workspace);
            Assert.Contains("a draft", workspace.Status, StringComparison.Ordinal);
            Assert.Equal("candidate", workspace.LastResponse!.Status);
            Assert.Equal(destination.ReleaseId, workspace.LastResponse.ReleaseId);
            provider.Publish("Example/widget", "v0.9.0");
            await ObserveWithKeyboardAsync(workspace);
            Assert.Equal("published", workspace.LastResponse!.Status);
            Assert.NotNull(workspace.LastResponse.Release);
            destination = Assert.Single(workspace.Destinations);
            Assert.Equal("published, observed", destination.Availability);
            Assert.Contains(workspace.Releases, r => r.Version == "0.9.0" && r.Status == "published");
            Assert.Equal(0, Seed.Run("--estate", root, "estate", "check"));
        }
        finally
        {
            if (previous is null)
            {
                ProviderRegistry.Current.RemoveRelease("github-releases");
            }
            else
            {
                ProviderRegistry.Current.Register(previous);
            }

            await fixture.Ui(window.Close);
        }

        Task ObserveWithKeyboardAsync(ReleaseWorkspace workspace) => fixture.UiAsync(async () =>
        {
            CancellationToken cancellationToken = TestContext.Current.CancellationToken;
            await WaitForCommandSlotAsync(cancellationToken);

            Task previousOperation = shell.PendingOperation;
            ReleaseResponse? previousResponse = workspace.LastResponse;
            window.KeyPress(Key.Enter, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.Enter, null);
            Task observation = shell.PendingOperation;
            Assert.NotSame(previousOperation, observation);
            await observation.WaitAsync(TestTiming.HangTimeout, cancellationToken);
            Assert.NotNull(workspace.LastResponse);
            Assert.NotSame(previousResponse, workspace.LastResponse);
        });

        // The progress timer shares the command slot with keyboard commands.
        async Task WaitForCommandSlotAsync(CancellationToken cancellationToken)
        {
            while (shell.IsBusy)
            {
                await shell.PendingOperation.WaitAsync(TestTiming.HangTimeout, cancellationToken);
            }
        }
    }

    [Fact]
    public async Task SwitchingToAProductWithoutAReachableProviderClearsTheProviderAndItsSettings()
    {
        // In 0.5.2 the provider an earlier product declared, or the person chose, stayed selected when the person switched to a
        // product that declares none, and a submission would have gone through it.
        string root = Seed.Temp("wb-release-switch");
        string scratch = Seed.Temp("wb-release-switch-scratch");
        string op = Seed.Init(root);
        Seed.Cli("--estate", root, "--json", "records", "new", "product", "--by", op, "--body", Seed.Write(scratch, "widget.json", Product));
        Seed.Cli("--estate", root, "--json", "records", "new", "product", "--by", op, "--body", Seed.Write(scratch, "gadget.json", """{"name":"Gadget","slug":"gadget","summary":"A gadget.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"The command line."}]}"""));
        Seed.Cli("--estate", root, "--json", "records", "new", "product", "--by", op, "--body", Seed.Write(scratch, "gizmo.json", """{"name":"Gizmo","slug":"gizmo","summary":"A gizmo.","editions":[{"name":"Community","slug":"community","summary":"Free."}],"surfaces":[{"name":"CLI","slug":"cli","summary":"The command line."}],"release":{"destination":{"provider":"elsewhere-releases","settings":{"workflow":"ship.yml"}}}}"""));

        var provider = new FakeReleaseProvider();
        IReleaseProvider? previous = ProviderRegistry.Current.Register(provider);
        var shell = new ShellViewModel(r => new ServiceConnection(r), new FakeRuntimeManager(), new Preferences(Seed.Temp("wb-prefs-release-switch"))) { ActingOverride = op };
        MainWindow window = await fixture.Ui(() => { var w = new MainWindow(shell); w.Show(); return w; });
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(root, cancellationToken: TestContext.Current.CancellationToken));
            await fixture.UiAsync(async () =>
            {
                window.Focus(); window.KeyPress(Key.E, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.E, null);
                await shell.PendingOperation;
            });
            ReleaseWorkspace workspace = Assert.IsType<ReleaseWorkspace>(shell.SelectedDocument);
            Assert.Equal("Widget", workspace.Product?.Name);
            Assert.Equal("github-releases", workspace.SelectedProvider?.Provider);
            Assert.Equal("release.yml", workspace.Settings.Single(s => s.Name == "workflow").Value);
            ComboBox products = await fixture.Ui(() => Combo(window, "Product"));
            ComboBox providers = await fixture.Ui(() => Combo(window, "Provider"));

            // A product that declares no provider: nothing is selected and no setting field is left from the earlier product.
            await fixture.UiAsync(async () =>
            {
                products.SelectedItem = workspace.Products.Single(p => p.Name == "Gadget");
                await shell.PendingOperation;
            });
            Assert.Equal("Gadget", workspace.Product?.Name);
            Assert.Null(workspace.SelectedProvider);
            Assert.Null(await fixture.Ui(() => providers.SelectedItem));
            Assert.Empty(workspace.Settings);
            Assert.False(await fixture.Ui(() => SettingFieldShown(window, "repository")));
            await fixture.UiAsync(async () =>
            {
                workspace.Version = "1.0.0"; window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
                await shell.PendingOperation;
            });
            Assert.StartsWith("Choose the provider the release goes through; the product declares none", workspace.Status, StringComparison.Ordinal);
            Assert.Empty(provider.Dispatches);

            // The person's own choice for that product holds until the product changes again.
            await fixture.UiAsync(async () =>
            {
                providers.SelectedItem = workspace.Providers.Single(p => p.Provider == "github-releases");
                await shell.PendingOperation;
            });
            Assert.Equal(["repository", "workflow", "ref", "checksums"], workspace.Settings.Select(s => s.Name));
            Assert.Equal(string.Empty, workspace.Settings.Single(s => s.Name == "workflow").Value);
            Assert.True(await fixture.Ui(() => SettingFieldShown(window, "repository")));

            // A product whose declared provider the runtime cannot reach selects nothing either, and the refusal names that provider.
            await fixture.UiAsync(async () =>
            {
                products.SelectedItem = workspace.Products.Single(p => p.Name == "Gizmo");
                await shell.PendingOperation;
            });
            Assert.Null(workspace.SelectedProvider);
            Assert.Null(await fixture.Ui(() => providers.SelectedItem));
            Assert.Empty(workspace.Settings);
            Assert.False(await fixture.Ui(() => SettingFieldShown(window, "repository")));
            await fixture.UiAsync(async () =>
            {
                window.KeyPress(Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
                await shell.PendingOperation;
            });
            Assert.StartsWith("Choose the provider the release goes through; the product declares elsewhere-releases, which the runtime cannot reach", workspace.Status, StringComparison.Ordinal);
            Assert.Empty(provider.Dispatches);

            // Back on the product that declares one, its provider and declared values are selected again.
            await fixture.UiAsync(async () =>
            {
                products.SelectedItem = workspace.Products.Single(p => p.Name == "Widget");
                await shell.PendingOperation;
            });
            Assert.Equal("github-releases", workspace.SelectedProvider?.Provider);
            Assert.Same(workspace.SelectedProvider, await fixture.Ui(() => providers.SelectedItem));
            Assert.Equal("release.yml", workspace.Settings.Single(s => s.Name == "workflow").Value);
        }
        finally
        {
            if (previous is null)
            {
                ProviderRegistry.Current.RemoveRelease("github-releases");
            }
            else
            {
                ProviderRegistry.Current.Register(previous);
            }

            await fixture.Ui(window.Close);
        }
    }

    [Fact]
    public async Task TheRuntimeWorkspaceShowsThePlanBeforeInstallOrUninstall()
    {
        string root = Seed.Temp("wb-runtime-ws");
        Seed.Init(root);
        var runtime = new FakeRuntimeManager();
        var shell = new ShellViewModel(r => new ServiceConnection(r), runtime, new Preferences(Seed.Temp("wb-prefs-runtime-ws")));
        MainWindow window = await fixture.Ui(() => { var w = new MainWindow(shell); w.Show(); return w; });
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(root, cancellationToken: TestContext.Current.CancellationToken));
            await fixture.UiAsync(async () =>
            {
                window.Focus(); window.KeyPress(Key.U, RawInputModifiers.Control | RawInputModifiers.Shift, PhysicalKey.U, null);
                await shell.PendingOperation;
            });
            RuntimeDocument page = Assert.IsType<RuntimeDocument>(shell.SelectedDocument);
            Assert.Contains("API 1", page.Health, StringComparison.Ordinal);
            Assert.False(page.PlanShown);

            await fixture.UiAsync(shell.InstallRuntimeAsync);
            Assert.DoesNotContain("install", runtime.Calls);
            Assert.StartsWith("Show the install plan first", page.Output, StringComparison.Ordinal);

            await fixture.UiAsync(shell.ShowInstallPlanAsync);
            Assert.True(page.PlanShown);
            Assert.Equal("unit: example", page.Plan);
            await fixture.UiAsync(shell.InstallRuntimeAsync);
            await fixture.UiAsync(shell.UninstallRuntimeAsync);
            Assert.Equal(["plan", "install", "uninstall"], runtime.Calls);
            Assert.Equal("removed: example", page.Output);
        }
        finally
        {
            await fixture.Ui(window.Close);
        }
    }

    [Fact]
    public async Task TheThemeBindsEveryRoleOfTheTokenContractInBothVariants()
    {
        string[] colors = ["BrandSurface", "BrandSurfaceRaised", "BrandText", "BrandTextMuted", "BrandAccent", "BrandAccentText", "BrandAttention", "BrandOutline"];
        string[] others = ["BrandTitleFont", "BrandHeadingFont", "BrandBodyFont", "BrandMonoFont", "BrandScaleCompact", "BrandScaleComfortable", "BrandScaleLarge", "BrandMotionRevealMilliseconds", "BrandMotionSettleMilliseconds"];
        await fixture.Ui(() =>
        {
            Application app = Application.Current!;
            foreach (string key in colors)
            {
                Assert.True(app.TryGetResource(key, ThemeVariant.Light, out object? light) && light is Avalonia.Media.IBrush, key + " light");
                Assert.True(app.TryGetResource(key, ThemeVariant.Dark, out object? dark) && dark is Avalonia.Media.IBrush, key + " dark");
                Assert.NotEqual(light!.ToString(), dark!.ToString());
            }

            foreach (string key in others)
            {
                Assert.True(app.TryGetResource(key, ThemeVariant.Default, out object? value) && value is not null, key);
            }

            // The first values: the bundled faces resolve by family name, and every pair the roles form meets its minimum in both variants.
            Assert.True(app.TryGetResource("BrandMonoFont", ThemeVariant.Default, out object? mono) && mono is Avalonia.Media.FontFamily monoFamily && monoFamily.Name == "JetBrains Mono", "mono face");
            Assert.True(app.TryGetResource("BrandBodyFont", ThemeVariant.Default, out object? body) && body is Avalonia.Media.FontFamily bodyFamily && bodyFamily.Name == "Inter", "body face");
            IReadOnlyList<ContrastPair> contrast = Probe.Contrast(app);
            Assert.Equal(16, contrast.Count);
            Assert.All(contrast, c => Assert.True(c.Meets, $"{c.Variant}: {c.Foreground} on {c.Background} is {c.Ratio}, minimum {c.Minimum}"));
        });
    }

    private static ComboBox Combo(Window window, string automationName)
    {
        window.UpdateLayout();
        return window.GetVisualDescendants().OfType<ComboBox>().First(c => c.DataContext is ReleaseWorkspace && AutomationProperties.GetName(c) == automationName);
    }

    private static bool SettingFieldShown(Window window, string name)
    {
        window.UpdateLayout();
        return window.GetVisualDescendants().OfType<TextBox>().Any(b => b.DataContext is SettingField && AutomationProperties.GetName(b) == name && b.IsEffectivelyVisible);
    }
}
