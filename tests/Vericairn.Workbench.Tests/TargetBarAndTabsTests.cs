// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace Vericairn.Workbench.Tests;

/// <summary>
/// From 0.9.7 (FIX-205), what the operator's own Workbench run on macOS found: Cmd+G focused the record box but the target bar drew
/// it outside the window at the default width, and a center tab, once opened, could not be closed. The record box now keeps its width
/// at the right of the target bar, with the context in two rows beside it, in view at the default and the smallest window; every center
/// tab closes by its own control and by Cmd+W (Ctrl+W on Windows and Linux); and a tab opened from Home shares the center with it. The
/// menus and the Workbench guide name Cmd for every shortcut on macOS.
/// </summary>
[Collection("workbench")]
// A concurrent headless dispatch can replace the platform render timer while a pointer check is waiting for its scene.
[CollectionDefinition(nameof(TargetBarAndTabsTests), DisableParallelization = true)]
public sealed class TargetBarAndTabsTestGroup;

[Collection(nameof(TargetBarAndTabsTests))]
public class TargetBarAndTabsTests(HeadlessFixture fixture, ITestOutputHelper output)
{
    [Theory]
    [InlineData(1200, 800)]
    [InlineData(720, 480)]
    public async Task CommandGFocusesTheRecordBoxInsideTheWindowAndOpensTheRecordTyped(int width, int height)
    {
        string root = Seed.Temp("wb-target-bar");
        string scratch = Seed.Temp("wb-target-bar-scratch");
        string op = Seed.Init(root, "Example Services");
        // A principal named with --as whose device this machine does not hold: the target bar's longest acting line.
        string approver = Seed.Admit(root, op, scratch, "Sample Approver", "human", "contributor");
        // The view is dated at the time of day whose "current as of" line is widest in proportional figures, so the result never depends
        // on when the test runs.
        var shell = new ShellViewModel(r => new ServiceConnection(r), new FakeRuntimeManager(), new Preferences(Seed.Temp("wb-target-bar-prefs")))
        {
            ActingOverride = approver,
            Clock = new FixedClock(WidestTime),
        };
        MainWindow window = await fixture.Ui(() => { var w = new MainWindow(shell) { Width = width, Height = height }; w.Show(); return w; });
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(root, cancellationToken: TestContext.Current.CancellationToken));
            Assert.Contains("named with --as", shell.ActingPrincipal, StringComparison.Ordinal);
            Assert.Equal("current as of 2044-04-04T04:04:04Z", shell.Freshness);

            // Cmd+G, as on macOS, puts the keyboard in the record box, and the box and everything else in the target bar are in view.
            await fixture.Ui(() => { window.Focus(); window.KeyPress(Key.G, RawInputModifiers.Meta, PhysicalKey.G, null); });
            Assert.True(await fixture.Ui(() => window.RecordIdBox.IsKeyboardFocusWithin), "Cmd+G did not focus the record box.");
            await fixture.Ui(() =>
            {
                window.UpdateLayout();
                AssertInWindow(window, window.RecordIdBox);
                List<Control> parts = window.TargetBar.GetVisualDescendants().OfType<Control>()
                    .Where(c => c is TextBlock or ComboBox or TextBox && c.IsEffectivelyVisible && c.FindAncestorOfType<ComboBox>() is null && c.FindAncestorOfType<TextBox>() is null).ToList();
                Assert.True(parts.Count >= 6, $"the target bar shows {parts.Count} parts");
                Assert.All(parts, part => AssertInWindow(window, part));

                // Each tooltip binds the full text. At the default width these fixture labels fit beside the acting line.
                foreach (TextBlock text in new[] { window.EstateNameText, window.RuntimeText, window.PinText, window.FreshnessText, window.ActingText })
                {
                    Assert.Equal(text.Text, ToolTip.GetTip(text));
                    if (width >= 1200 && !ReferenceEquals(text, window.ActingText))
                    {
                        var whole = new TextBlock { Text = text.Text, FontFamily = text.FontFamily, FontSize = text.FontSize, FontWeight = text.FontWeight, FontFeatures = text.FontFeatures };
                        whole.Measure(Size.Infinity);
                        Assert.True(text.Bounds.Width >= whole.DesiredSize.Width - 0.5, $"{text.Name} is shortened at the default width: {text.Bounds.Width} of {whole.DesiredSize.Width}");
                    }
                }

                // The freshness takes the same width at every time of day, so the widest time pinned here stands for all of them.
                double Freshness(string at)
                {
                    var line = new TextBlock { Text = "current as of " + at, FontFamily = window.FreshnessText.FontFamily, FontSize = window.FreshnessText.FontSize, FontFeatures = window.FreshnessText.FontFeatures };
                    line.Measure(Size.Infinity);
                    return line.DesiredSize.Width;
                }
                Assert.Equal(Freshness("2044-04-04T04:04:04Z"), Freshness("2011-11-11T11:11:11Z"), 0.5);

                // The sample name and write disposition fit at both widths.
                string acting = window.ActingText.Text!;
                Assert.StartsWith("Sample Approver: ", acting, StringComparison.Ordinal);
                string consequence = acting[..acting.IndexOf(" (named with --as", StringComparison.Ordinal)];
                var lead = new TextBlock { Text = consequence, FontFamily = window.ActingText.FontFamily, FontSize = window.ActingText.FontSize };
                lead.Measure(Size.Infinity);
                Assert.True(window.ActingText.Bounds.Width >= lead.DesiredSize.Width - 0.5, $"the acting line is {window.ActingText.Bounds.Width} wide; '{consequence}' needs {lead.DesiredSize.Width}");
                Assert.Equal(acting, AutomationProperties.GetName(window.ActingText));

            });

            // Tab meets the acting chooser, then the acting line, then the record box, as the chooser came before the box at the base.
            Assert.Same(window.ActingText, await fixture.Ui(() => { window.ActingBox.Focus(); return window.FocusManager!.FindNextElement(NavigationDirection.Next, new FindNextElementOptions()); }));
            Assert.Same(window.RecordIdBox, await fixture.Ui(() => { window.ActingText.Focus(); return window.FocusManager!.FindNextElement(NavigationDirection.Next, new FindNextElementOptions()); }));

            // A keyboard user who reaches the acting line reads it whole in the inspector, however short the window made it.
            await fixture.Ui(() => window.ActingText.Focus());
            Assert.Contains(shell.ActingPrincipal, shell.Inspector, StringComparison.Ordinal);
            await fixture.Ui(() => { window.Focus(); window.KeyPress(Key.G, RawInputModifiers.Meta, PhysicalKey.G, null); });

            // What is typed there opens that record.
            await fixture.UiAsync(async () =>
            {
                Keys.Type(window, approver, "Open a record by id");
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                await shell.PendingOperation;
            });
            Assert.Equal(approver, await fixture.Ui(() => window.RecordIdBox.Text));
            Assert.Contains(shell.Documents, d => d.Title == "Readable " + approver);
        }
        finally
        {
            await fixture.Ui(window.Close);
        }
    }

    [Fact]
    public async Task TheGuideDescribesNarrowTargetBarTextAndPendingNativeAnnouncements()
    {
        string root = Seed.Temp("wb-target-long");
        string op = Seed.Init(root, "Example Services");
        string name = string.Join(" ", Enumerable.Repeat("Sample Approver", 10));
        string approver = Seed.Admit(root, op, Seed.Temp("wb-target-long-device"), name, "human", "contributor");
        var shell = new ShellViewModel(r => new ServiceConnection(r), new FakeRuntimeManager(), new Preferences(Seed.Temp("wb-target-long-prefs")))
        {
            ActingOverride = approver,
            Clock = new FixedClock(WidestTime),
        };
        await fixture.UiAsync(async () =>
        {
            var window = new MainWindow(shell) { Width = 720, Height = 480 };
            window.Show();
            try
            {
                await shell.OpenEstateAsync(root, cancellationToken: TestContext.Current.CancellationToken);
                SettleLayout(window);
                string acting = Assert.IsType<string>(window.ActingText.Text);
                Assert.StartsWith(name + ": writes will be ", acting, StringComparison.Ordinal);
                Assert.False(string.IsNullOrEmpty(window.FreshnessText.Text));
                Assert.Equal(0, window.FreshnessText.Bounds.Width);
                var nameOnly = new TextBlock { Text = name, FontFamily = window.ActingText.FontFamily, FontSize = window.ActingText.FontSize };
                nameOnly.Measure(Size.Infinity);
                Assert.True(nameOnly.DesiredSize.Width > window.ActingText.Bounds.Width);
                output.WriteLine($"Acting width {window.ActingText.Bounds.Width}, name width {nameOnly.DesiredSize.Width}, freshness width {window.FreshnessText.Bounds.Width}");
                Assert.Equal(acting, ToolTip.GetTip(window.ActingText));
                Assert.Equal(acting, AutomationProperties.GetName(window.ActingText));
                Assert.True(window.ActingText.Focus(NavigationMethod.Tab));
                Assert.Contains("Who acts: " + acting, shell.Inspector, StringComparison.Ordinal);
            }
            finally
            {
                window.Close();
            }
        });

        foreach (string path in new[] { "docs/workbench.md", "docs/changes/0.9.7/FIX-205.md" })
        {
            string document = File.ReadAllText(Path.Combine(RepositoryRoot(), path));
            Assert.Contains("retain a pointer target", document, StringComparison.Ordinal);
            Assert.Contains("write disposition can be clipped", document, StringComparison.Ordinal);
            Assert.Contains("acting line’s automation name", document, StringComparison.Ordinal);
            Assert.Contains("native macOS announcement check is pending", document, StringComparison.Ordinal);
        }
    }

    [Fact]
    public Task IdleEscapeReturnsToNavigationWithKeyboardFocusVisible() =>
        WithTabsBesideHome(720, 480, (window, shell, documents) =>
        {
            shell.Open(documents[0]);
            SettleLayout(window);
            window.KeyPress(Key.D2, RawInputModifiers.Meta, PhysicalKey.Digit2, null);
            Assert.True(window.DocumentTabs.IsKeyboardFocusWithin);
            Assert.False(shell.IsBusy);

            window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
            var home = Assert.IsType<ListBoxItem>(window.Navigation.ContainerFromIndex(0));
            Assert.True(home.IsFocused);
            Assert.True(home.Classes.Contains(":focus-visible"), "Idle Escape did not request the keyboard focus indicator.");

            window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
            Assert.Equal(1, window.Navigation.SelectedIndex);
            Assert.True(window.Navigation.IsKeyboardFocusWithin);
        });

    // In proportional figures 4 is the widest digit and 0 the next, so this is the widest time each field can show.
    private static readonly DateTimeOffset WidestTime = new(2044, 4, 4, 4, 4, 4, TimeSpan.Zero);

    private sealed class FixedClock(DateTimeOffset at) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => at;
    }

    [Fact]
    public async Task EveryCenterTabClosesByItsControlAndByCommandW()
    {
        string root = Seed.Temp("wb-tabs");
        Seed.Init(root);
        var shell = new ShellViewModel(r => new ServiceConnection(r), new FakeRuntimeManager(), new Preferences(Seed.Temp("wb-tabs-prefs")));
        MainWindow window = await fixture.Ui(() => { var w = new MainWindow(shell); w.Show(); return w; });
        try
        {
            await fixture.UiAsync(() => shell.OpenEstateAsync(root, cancellationToken: TestContext.Current.CancellationToken));

            // Goals, opened from Home by its shortcut as on macOS, shares the center with Home's summary and has the larger part of it, in
            // the window.
            await fixture.UiAsync(async () =>
            {
                window.Focus();
                window.KeyPress(Key.G, RawInputModifiers.Meta | RawInputModifiers.Shift, PhysicalKey.G, null);
                await shell.PendingOperation;
            });
            Assert.True(shell.HomeSelected);
            await fixture.Ui(() =>
            {
                window.UpdateLayout();
                Assert.True(window.HomePanel.IsEffectivelyVisible);
                Assert.True(window.DocumentTabs.Bounds.Height >= 2 * window.HomePanel.Bounds.Height - 1, $"the documents are {window.DocumentTabs.Bounds.Size} beside Home's {window.HomePanel.Bounds.Size}");
                AssertInWindow(window, window.DocumentTabs);
                AssertInWindow(window, window.HomePanel);
            });

            // From the navigation, Cmd+2, Focus documents, reaches the tab open beside Home rather than Home's attention list. (Headless, a
            // control focused earlier can keep its focused state, so the deciding check is that the attention list does not take the keyboard.)
            await fixture.Ui(() => window.KeyPress(Key.D1, RawInputModifiers.Meta, PhysicalKey.Digit1, null));
            Assert.True(await fixture.Ui(() => window.Navigation.IsKeyboardFocusWithin));
            await fixture.Ui(() => window.KeyPress(Key.D2, RawInputModifiers.Meta, PhysicalKey.Digit2, null));
            Assert.False(await fixture.Ui(() => window.AttentionList.IsKeyboardFocusWithin), "Cmd+2 went to Home's attention list, not the tab open beside Home");
            Assert.True(await fixture.Ui(() => window.DocumentTabs.IsKeyboardFocusWithin), "Cmd+2 did not reach the tab open beside Home");

            // More center tabs of several kinds, each opened by its shortcut, then Records from the navigation.
            foreach ((Key key, PhysicalKey physical, RawInputModifiers modifiers) in new[]
            {
                (Key.P, PhysicalKey.P, RawInputModifiers.Meta | RawInputModifiers.Shift),
                (Key.I, PhysicalKey.I, RawInputModifiers.Meta),
                (Key.H, PhysicalKey.H, RawInputModifiers.Meta | RawInputModifiers.Shift),
                (Key.U, PhysicalKey.U, RawInputModifiers.Meta | RawInputModifiers.Shift),
            })
            {
                await fixture.UiAsync(async () =>
                {
                    window.Focus();
                    window.KeyPress(key, modifiers, physical, null);
                    await shell.PendingOperation;
                });
            }

            await fixture.UiAsync(async () =>
            {
                shell.SelectedRegion = shell.Regions.First(r => r.Name == "Records");
                await shell.PendingOperation;
            });
            Assert.Equal(["Goals", "Progress", "Result inbox", "Hand-over and resume", "Runtime", "Records"], shell.Documents.Select(d => d.Title));

            // Every tab is announced by its title, and carries its own close control, named for the tab and of the compact minimum.
            await fixture.Ui(() =>
            {
                window.UpdateLayout();
                foreach (Document document in shell.Documents)
                {
                    TabItem tab = Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<TabItem>(), t => ReferenceEquals(t.DataContext, document));
                    Assert.Equal(document.Title, ControlAutomationPeer.CreatePeerForElement(tab).GetName());
                    Button close = CloseControl(window, document);
                    Assert.True(close.IsEffectivelyVisible, document.Title);
                    Assert.True(close.Bounds.Width >= 24 && close.Bounds.Height >= 24, $"{document.Title}: {close.Bounds.Size}");
                    Assert.Equal("Close " + document.Title, AutomationProperties.GetName(close));
                    Assert.Equal("Close " + document.Title, ControlAutomationPeer.CreatePeerForElement(close).GetName());
                }
            });

            // A tab's close control closes that tab even when another is open; the open one stays open and keeps the keyboard.
            Document goals = shell.Documents[0];
            Document open = shell.SelectedDocument!;
            await fixture.Ui(() => Click(CloseControl(window, goals)));
            Assert.DoesNotContain(goals, shell.Documents);
            Assert.Same(open, shell.SelectedDocument);
            Assert.True(await fixture.Ui(() => window.DocumentTabs.IsKeyboardFocusWithin), "the keyboard was left nowhere after a tab's own control closed it");

            // Cmd+W, as on macOS, closes the open tab, and the tab beside it opens.
            await fixture.UiAsync(async () =>
            {
                shell.SelectedDocument = shell.Documents[1];
                await Task.Yield();
            });
            Document closing = shell.SelectedDocument!;
            Document beside = shell.Documents[2];
            await fixture.Ui(() => window.KeyPress(Key.W, RawInputModifiers.Meta, PhysicalKey.W, null));
            Assert.DoesNotContain(closing, shell.Documents);
            Assert.Same(beside, shell.SelectedDocument);

            // View, then Close the open tab, does the same.
            closing = shell.SelectedDocument!;
            beside = shell.Documents[shell.Documents.IndexOf(closing) + 1];
            await fixture.Ui(() =>
            {
                MenuItem item = Assert.Single(window.MainMenu.GetLogicalDescendants().OfType<MenuItem>(), m => Equals(m.Header, "_Close the open tab"));
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Dispatcher.UIThread.RunJobs();
            });
            Assert.DoesNotContain(closing, shell.Documents);
            Assert.Same(beside, shell.SelectedDocument);

            // Ctrl+W, as on Windows and Linux, closes the rest one at a time, then the keyboard returns to the navigation.
            while (shell.Documents.Count > 0)
            {
                int before = shell.Documents.Count;
                await fixture.Ui(() => window.KeyPress(Key.W, RawInputModifiers.Control, PhysicalKey.W, null));
                Assert.Equal(before - 1, shell.Documents.Count);
            }

            Assert.Null(shell.SelectedDocument);
            Assert.True(shell.HomeSelected, "Home's summary did not return once no tab was left");
            Assert.True(await fixture.Ui(() => window.Navigation.IsKeyboardFocusWithin), "the keyboard did not return to the navigation");
            await fixture.UiAsync(() => shell.PendingOperation);
            await fixture.Ui(() => window.KeyPress(Key.W, RawInputModifiers.Control, PhysicalKey.W, null));
            Assert.Empty(shell.Documents);
        }
        finally
        {
            await fixture.Ui(window.Close);
        }
    }

    [Theory]
    [InlineData(720, 480)]
    [InlineData(1200, 800)]
    public Task ManyCenterTabsFitInOneRowAndEveryTabClosesByPointer(int width, int height) =>
        WithTabsBesideHome(width, height, (window, shell, documents) =>
        {
            shell.Open(documents[0]);
            SettleLayout(window);
            double oneTabHeight = VisibleTabStrip(window).Height;

            foreach (Document document in documents.Skip(1))
            {
                shell.Open(document);
            }

            SettleLayout(window);
            Rect strip = VisibleTabStrip(window);
            Rect[] headers = documents.Select(d => BoundsInWindow(window, TabHeader(window, d))).ToArray();
            Assert.True(headers.All(h => Math.Abs(h.Top - headers[0].Top) <= 0.5), "The tab headers wrap into separate rows.");
            Assert.Equal(oneTabHeight, strip.Height, 0.5);
            var documentHost = Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<ContentPresenter>(),
                p => p.Name == "PART_SelectedContentHost");
            Rect documentArea = BoundsInWindow(window, documentHost);
            Assert.True(documentArea.Height >= 24 && documentArea.Top >= strip.Bottom - 0.5,
                $"The document area {documentArea} has no usable height below the tab strip {strip}.");
            AssertInWindow(window, documentHost);

            // The selected last tab starts in view. Scroll to both ends by pointer and select their headers.
            Assert.False(strip.Inflate(0.5).Contains(headers[0]), "The fixture does not overflow the tab strip.");
            foreach (Document document in new[] { documents[0], documents[^1] })
            {
                BringTabIntoViewByPointer(window, document, documents.Length);
                ClickAt(window, TabTitle(window, document), TabHeader(window, document));
                Assert.Same(document, shell.SelectedDocument);
            }

            var remaining = documents.ToList();
            foreach (Document document in documents)
            {
                BringTabIntoViewByPointer(window, document, remaining.Count);
                TabItem tab = TabHeader(window, document);
                TextBlock title = TabTitle(window, document);
                Button close = CloseControl(window, document);
                Rect bounds = BoundsInWindow(window, close);
                strip = VisibleTabStrip(window);
                Assert.True(strip.Inflate(0.5).Contains(bounds),
                    $"The close control for {document.Title} at {bounds} leaves the visible strip {strip}.");
                Assert.True(BoundsInWindow(window, tab).Inflate(0.5).Contains(bounds), $"The close control leaves the header for {document.Title}.");
                AssertInWindow(window, close);
                Assert.True(bounds.Width >= 24 && bounds.Height >= 24, $"{document.Title}: {bounds.Size}");
                Assert.Equal(document.Title, ControlAutomationPeer.CreatePeerForElement(tab).GetName());
                Assert.Equal(document.Title, ToolTip.GetTip(title));
                Assert.Equal(TextTrimming.CharacterEllipsis, title.TextTrimming);
                Assert.Equal("Close " + document.Title, ControlAutomationPeer.CreatePeerForElement(close).GetName());
                Assert.NotNull(ToolTip.GetTip(close));

                ClickAt(window, close, close);
                Assert.True(remaining.Remove(document));
                Assert.Equal(remaining, shell.Documents.AsEnumerable());
                if (remaining.Count > 0)
                {
                    Assert.Same(documents[^1], shell.SelectedDocument);
                }
            }

            Assert.Null(shell.SelectedDocument);
            Assert.True(shell.HomeSelected);
            Assert.True(window.Navigation.IsKeyboardFocusWithin);
        });

    [Theory]
    [InlineData(720, 480)]
    [InlineData(1200, 800)]
    public Task OpeningNavigatingAndClosingTabsKeepsTheSelectionInView(int width, int height) =>
        WithTabsBesideHome(width, height, (window, shell, documents) =>
        {
            foreach (Document document in documents)
            {
                shell.Open(document);
                SettleLayout(window);
                AssertSelectedTabInView(window, shell, document);
            }

            window.KeyPress(Key.D1, RawInputModifiers.Meta, PhysicalKey.Digit1, null);
            window.KeyPress(Key.D2, RawInputModifiers.Meta, PhysicalKey.Digit2, null);
            SettleLayout(window);
            Assert.Same(TabHeader(window, documents[^1]), window.FocusManager?.GetFocusedElement());

            bool reachedAnOffScreenTab = false;
            for (int index = documents.Length - 2; index >= 0; index--)
            {
                Document document = documents[index];
                reachedAnOffScreenTab |= !VisibleTabStrip(window).Inflate(0.5).Contains(BoundsInWindow(window, TabHeader(window, document)));
                window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
                SettleLayout(window);
                AssertSelectedTabInView(window, shell, document);
            }

            Assert.True(reachedAnOffScreenTab, "The arrow keys never had to reach a tab beyond the visible strip.");
            window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
            SettleLayout(window);
            AssertSelectedTabInView(window, shell, documents[1]);

            // Closing the selected tab brings the tab beside it into view and keeps keyboard focus in the strip.
            window.KeyPress(Key.W, RawInputModifiers.Meta, PhysicalKey.W, null);
            SettleLayout(window);
            Assert.DoesNotContain(documents[1], shell.Documents);
            AssertSelectedTabInView(window, shell, documents[2]);
            Assert.True(window.DocumentTabs.IsKeyboardFocusWithin);

            // Closing a background neighbor leaves the selected tab in view.
            BringTabIntoViewByPointer(window, documents[0], documents.Length - 1);
            Button close = CloseControl(window, documents[0]);
            ClickAt(window, close, close);
            Assert.DoesNotContain(documents[0], shell.Documents);
            AssertSelectedTabInView(window, shell, documents[2]);
        });

    [Theory]
    [InlineData(260)]
    [InlineData(400)]
    public async Task SavedActivityHeightKeepsTheTabCloseTargetClickableWhenNarrowed(int height)
    {
        var preferences = new Preferences(Seed.Temp("wb-saved-activity"));
        ShellLayout saved = ShellLayout.Default with { BottomHeight = height };
        preferences.SaveLayout(saved);
        int unobstructedHits = 0;
        await WithTabsBesideHome(1200, 800, (window, shell, documents) =>
        {
            Document document = documents[2];
            shell.Open(document);
            SettleLayout(window);
            Assert.Equal(height, window.BottomPanel.Bounds.Height);
            Button wideClose = CloseControl(window, document);
            Rect wideTarget = BoundsInWindow(window, wideClose);
            unobstructedHits = CountPointerHits(window, wideClose, wideTarget);

            window.Width = 720;
            window.Height = 480;
            SettleLayout(window);
            Assert.Equal(new Size(720, 480), window.ClientSize);
            Assert.Equal(152, window.Center.Bounds.Width);
            AssertWholeCloseTargetAndClick(window, shell, document, unobstructedHits);

            window.Width = 1200;
            window.Height = 800;
            SettleLayout(window);
            Assert.Equal(height, window.BottomPanel.Bounds.Height);
        }, preferences);

        await WithTabsBesideHome(720, 480, (window, shell, documents) =>
        {
            shell.Open(documents[2]);
            SettleLayout(window);
            AssertWholeCloseTargetAndClick(window, shell, documents[2], unobstructedHits);
        }, preferences);
        Assert.Equal(saved, preferences.LoadLayout());
        await WithTabsBesideHome(1200, 800, (window, _, _) =>
        {
            SettleLayout(window);
            Assert.Equal(height, window.BottomPanel.Bounds.Height);
        }, preferences);
    }

    [Fact]
    public Task DraggingActivityUpKeepsTheTabStripReachable() =>
        WithTabsBesideHome(720, 480, (window, shell, documents) =>
        {
            foreach (Document document in documents)
            {
                shell.Open(document);
            }
            SettleLayout(window);
            GridSplitter splitter = window.BottomSplitter;
            Point start = BoundsInWindow(window, splitter).Center;
            Point end = start - new Vector(0, 150);
            window.MouseMove(start, RawInputModifiers.None);
            var hit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(start));
            Assert.Contains(splitter, hit.GetSelfAndVisualAncestors());
            window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
            window.MouseMove(end, RawInputModifiers.LeftMouseButton);
            SettleLayout(window);
            Rect duringDrag = BoundsInWindow(window, splitter);
            window.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
            SettleLayout(window);

            Assert.Equal(duringDrag, BoundsInWindow(window, splitter));
            Assert.True(window.Center.Bounds.Height >= 60, $"The center is {window.Center.Bounds.Height} units tall after dragging Activity up.");
            Assert.True(shell.Layout.BottomHeight > ShellLayout.Default.BottomHeight);
            Assert.Equal(shell.Layout.BottomHeight, window.BottomPanel.Bounds.Height);
            AssertSelectedTabInView(window, shell, documents[^1]);
            // The drag must also leave a working pointer route to tabs at both ends.
            foreach (Document document in documents)
            {
                BringTabIntoViewByPointer(window, document, shell.Documents.Count);
                ClickAt(window, CloseControl(window, document), CloseControl(window, document));
                Assert.DoesNotContain(document, shell.Documents);
            }
            Assert.Empty(shell.Documents);
        });

    [Fact]
    public Task OpeningTheEstatePickerKeepsTheProgressTabCloseTargetClickable() =>
        WithTabsBesideHomeAsync(720, 480, async (window, shell, _) =>
        {
            await shell.OpenProgressAsync(TestContext.Current.CancellationToken);
            var progress = Assert.IsType<ProgressDocument>(shell.SelectedDocument);
            SettleLayout(window);
            Button close = CloseControl(window, progress);
            Rect before = BoundsInWindow(window, close);
            int unobstructedHits = CountPointerHits(window, close, before);
            Assert.True(unobstructedHits > 0);
            output.WriteLine($"Picker closed: center {window.Center.Bounds.Size}, documents {window.DocumentTabs.Bounds.Size}, close {before}");

            window.KeyPress(Key.O, RawInputModifiers.Meta, PhysicalKey.O, null);
            SettleLayout(window);

            Assert.True(shell.ShowEstatePicker && window.FirstRun.IsEffectivelyVisible);
            Assert.True(window.EstatePathBox.IsKeyboardFocusWithin);
            Assert.True(shell.HomeSelected);
            output.WriteLine($"Picker open: picker {window.FirstRun.Bounds.Size}");
            AssertWholeCloseTargetAndClick(window, shell, progress, unobstructedHits);
            Assert.True(shell.ShowEstatePicker && window.FirstRun.IsEffectivelyVisible);
            Assert.True(window.Navigation.IsKeyboardFocusWithin);

            window.KeyPress(Key.O, RawInputModifiers.Meta, PhysicalKey.O, null);
            SettleLayout(window);
            Rect visiblePath = BoundsInWindow(window, window.EstatePathBox).Intersect(BoundsInWindow(window, window.FirstRun));
            Assert.True(visiblePath.Width >= 24 && visiblePath.Height >= 24, $"The focused path field exposes only {visiblePath} in the picker.");
            Assert.True(window.EstatePathBox.IsKeyboardFocusWithin);

            await shell.OpenEstateAsync(Assert.Single(shell.Recent), cancellationToken: TestContext.Current.CancellationToken);
            SettleLayout(window);
            Assert.False(shell.ShowEstatePicker || window.FirstRun.IsEffectivelyVisible);
            Assert.Equal(ShellLayout.Default.BottomHeight, window.BottomPanel.Bounds.Height);
        });

    [Theory]
    [InlineData(13)]
    [InlineData(26)]
    public Task LongRuntimeStatusKeepsTheProgressTabCloseTargetClickable(int lines) =>
        WithTabsBesideHome(720, 480, (window, shell, documents) =>
        {
            Document progress = documents[0];
            shell.Open(progress);
            SettleLayout(window);
            Button close = CloseControl(window, progress);
            int unobstructedHits = CountPointerHits(window, close, BoundsInWindow(window, close));
            Assert.True(unobstructedHits > 0);

            shell.Status = string.Join('\n', Enumerable.Repeat("runtime: status detail", lines));
            SettleLayout(window);
            AssertWholeCloseTargetAndClick(window, shell, progress, unobstructedHits);

            shell.Open(progress);
            window.KeyPress(Key.O, RawInputModifiers.Meta, PhysicalKey.O, null);
            SettleLayout(window);
            Assert.True(window.FirstRun.IsEffectivelyVisible);
            AssertWholeCloseTargetAndClick(window, shell, progress, unobstructedHits);
        });

    [Theory]
    [InlineData(350, 350, 260)]
    [InlineData(340, 330, 400)]
    public async Task TheEstatePickerPreservesSavedPanesAndPointerOverflow(int left, int right, int activity)
    {
        var preferences = new Preferences(Seed.Temp("wb-picker-saved-panes"));
        ShellLayout saved = ShellLayout.Default with { LeftWidth = left, RightWidth = right, BottomHeight = activity };
        preferences.SaveLayout(saved);
        await WithTabsBesideHome(720, 480, (window, shell, documents) =>
        {
            Document[] many = [.. documents, .. Enumerable.Range(1, 20)
                .Select(index => new TextDocument($"Additional record {index} from the annual service review", "A readable record", "record"))];
            foreach (Document document in many)
            {
                shell.Open(document);
            }
            Document middle = many[many.Length / 2];
            shell.SelectedDocument = middle;
            SettleLayout(window);
            window.KeyPress(Key.O, RawInputModifiers.Meta, PhysicalKey.O, null);
            SettleLayout(window);
            Assert.True(window.FirstRun.IsEffectivelyVisible);
            AssertSelectedTabInView(window, shell, middle);

            window.Width = 1200;
            window.Height = 800;
            SettleLayout(window);
            AssertPaneWidths(window, left, right);
            Assert.Equal(activity, window.BottomPanel.Bounds.Height);
            AssertSelectedTabInView(window, shell, middle);

            window.Width = 720;
            window.Height = 480;
            SettleLayout(window);
            Assert.Equal(120, window.Center.Bounds.Width, precision: 0);
            AssertSelectedTabInView(window, shell, middle);
            AssertTabsCloseByPointer(window, shell, many);
            Assert.True(window.FirstRun.IsEffectivelyVisible);
            Assert.Equal(saved, shell.Layout);
        }, preferences);
        Assert.Equal(saved, preferences.LoadLayout());
    }

    /// <summary>
    /// From 0.9.7 (FIX-205), a first open that is canceled with Escape, or that stops on a failure the command catches, leaves one state
    /// at every size: the estate it reached stays open with the picker open below it, both rows keep their reserves, and the status says
    /// what stopped the open and how to open it again. Revision 4 drew the center zero units tall there, so a tab opened then could not be
    /// closed by pointer, where main kept 180 units at 1200 by 800. Nothing the open started is left pending: its read has finished, its
    /// connection and the files that connection holds are released when the next open replaces it, and the runtime was asked only to start.
    /// </summary>
    [Theory]
    [InlineData(1200, 800, true)]
    [InlineData(720, 480, true)]
    [InlineData(1200, 800, false)]
    [InlineData(720, 480, false)]
    public async Task AStoppedFirstOpenKeepsTheCenterAndAClickableTabCloseTarget(int width, int height, bool canceled)
    {
        string root = Seed.Temp("wb-stopped-open");
        Seed.Init(root);
        var runtime = new FakeRuntimeManager();
        var connections = new List<IEstateConnection>();
        var shell = new ShellViewModel(r =>
        {
            IEstateConnection made = connections.Count == 0 ? new StoppingConnection(r, canceled) : new ServiceConnection(r);
            connections.Add(made);
            return made;
        }, runtime, new Preferences(Seed.Temp("wb-stopped-open-prefs")));
        CancellationToken cancel = TestContext.Current.CancellationToken;
        await fixture.UiAsync(async () =>
        {
            var window = new MainWindow(shell) { Width = width, Height = height };
            window.Show();
            try
            {
                SettleLayout(window);
                Task opening = shell.OpenEstateAsync(root, cancel);
                var stopping = Assert.IsType<StoppingConnection>(Assert.Single(connections));
                await stopping.Entered.Task.WaitAsync(TestTiming.HangTimeout, cancel);
                if (canceled)
                {
                    Assert.True(shell.IsBusy);
                    window.KeyPress(Key.Escape, RawInputModifiers.None, PhysicalKey.Escape, null);
                }

                await opening.WaitAsync(TestTiming.HangTimeout, cancel);
                SettleLayout(window);
                bool centerShown = window.Center.IsEffectivelyVisible, pickerShown = window.FirstRun.IsEffectivelyVisible;
                Size center = window.Center.Bounds.Size, picker = window.FirstRun.Bounds.Size, column = window.EstateColumn.Bounds.Size;
                string status = shell.Status;
                string stopped = $"center {center}, picker {picker}, column {column}, " +
                    $"Activity {window.BottomPanel.Bounds.Height}, status '{status}'";
                output.WriteLine($"Stopped open at {width} x {height}: {stopped}");
                Assert.False(shell.IsBusy);
                Assert.True(stopping.Stalled?.IsCompleted, "The stopped read is still pending.");
                Assert.Equal(canceled ? "cancelled" : "timed-out", shell.RequestState);

                // A tab opened now shares the reserved center with Home, and a real click on its close target's midpoint closes it.
                window.KeyPress(Key.P, RawInputModifiers.Meta | RawInputModifiers.Shift, PhysicalKey.P, null);
                await shell.PendingOperation.WaitAsync(TestTiming.HangTimeout, cancel);
                SettleLayout(window);
                var progress = Assert.IsType<ProgressDocument>(shell.SelectedDocument);
                (int stoppedHits, string layout) = CloseByMidpointClick(window, shell, progress);
                output.WriteLine($"Tab after the stopped open: {layout}");
                // The status naming the stop can take more than one line; the rows share what is left and keep their reserves either way.
                Assert.True(centerShown && center.Height >= 60 && pickerShown && picker.Height >= 72, stopped);
                Assert.Equal(column.Height, center.Height + picker.Height, 1.0);
                Assert.True(window.FirstRun.IsEffectivelyVisible && window.Center.Bounds.Height >= 60 && window.FirstRun.Bounds.Height >= 72, layout);
                Assert.Equal(window.EstateColumn.Bounds.Height, window.Center.Bounds.Height + window.FirstRun.Bounds.Height, 1.0);
                Assert.True(shell.HasEstate && shell.ShowEstatePicker, stopped);
                Assert.Equal($"Opening {root} stopped: {(canceled ? "The request was cancelled." : "The request timed out.")} " +
                    "The estate picker stays open with its path in Estate root: choose Open or press Enter there to open it again.", status);
                Assert.Equal(root, shell.EstatePath);
                Assert.Equal(["start"], runtime.Calls);

                // Cmd+O focuses the path the status names; Enter opens the estate again, which closes the picker and restores Activity.
                window.KeyPress(Key.O, RawInputModifiers.Meta, PhysicalKey.O, null);
                SettleLayout(window);
                Assert.True(window.EstatePathBox.IsKeyboardFocusWithin);
                Assert.Equal(root, window.EstatePathBox.Text);
                window.KeyPress(Key.Enter, RawInputModifiers.None, PhysicalKey.Enter, null);
                await shell.PendingOperation.WaitAsync(TestTiming.HangTimeout, cancel);
                SettleLayout(window);
                Assert.Equal(2, connections.Count);
                Assert.True(stopping.Disposed && stopping.Inner.Service is null, "The stopped open's connection still holds the estate.");
                Assert.Equal(["start"], runtime.Calls);
                Assert.True(shell.HasEstate && !shell.ShowEstatePicker && !window.FirstRun.IsEffectivelyVisible);
                Assert.Equal("idle", shell.RequestState);
                Assert.StartsWith("Example Estate: ", shell.Status, StringComparison.Ordinal);
                Assert.Equal(window.EstateColumn.Bounds.Height, window.Center.Bounds.Height, 1.0);
                Assert.Equal(ShellLayout.Default.BottomHeight, window.BottomPanel.Bounds.Height);

                // The same tab, now unobstructed, has the same pointer target as it had beside the picker.
                window.KeyPress(Key.P, RawInputModifiers.Meta | RawInputModifiers.Shift, PhysicalKey.P, null);
                await shell.PendingOperation.WaitAsync(TestTiming.HangTimeout, cancel);
                SettleLayout(window);
                (int reopenedHits, string reopened) = CloseByMidpointClick(window, shell, Assert.IsType<ProgressDocument>(shell.SelectedDocument));
                output.WriteLine($"Tab after the reopen: {reopened}");
                Assert.Equal(reopenedHits, stoppedHits);
            }
            finally
            {
                window.Close();
            }
        });
        Assert.Null(Assert.IsType<ServiceConnection>(connections[^1]).Service);
    }

    private static (int Hits, string Layout) CloseByMidpointClick(MainWindow window, ShellViewModel shell, Document document)
    {
        Button close = CloseControl(window, document);
        Rect target = BoundsInWindow(window, close);
        Rect strip = VisibleTabStrip(window).Intersect(BoundsInWindow(window, window.DocumentTabs));
        Rect header = BoundsInWindow(window, TabHeader(window, document));
        int hits = CountPointerHits(window, close, target);
        bool midpointHit = HitsControl(window, close, target.Center);
        string layout = $"center {window.Center.Bounds.Size}, picker {(window.FirstRun.IsEffectivelyVisible ? window.FirstRun.Bounds.Size : default)}, " +
            $"Home {window.HomePanel.Bounds.Height}, documents {window.DocumentTabs.Bounds.Size}, strip {strip}, close {target}, " +
            $"Activity {window.BottomPanel.Bounds.Height}, pointer hits {hits}/{target.Width * target.Height}, midpoint {midpointHit}";
        window.MouseDown(target.Center, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(target.Center, MouseButton.Left, RawInputModifiers.None);
        SettleLayout(window);
        Assert.True(strip.Contains(header) && strip.Contains(target) && hits > 0 && midpointHit && !shell.Documents.Contains(document), layout);
        return (hits, layout);
    }

    /// <summary>
    /// A connection to an estate whose daemon does not answer when it is opened, so the open starts the runtime. The open's next read then
    /// stops: it waits until the open is canceled, or it fails as a read that timed out. The embedded service stands in for the socket a
    /// daemon connection holds, and it is released only when the connection is disposed.
    /// </summary>
    private sealed class StoppingConnection(string root, bool waitForCancel) : IEstateConnection
    {
        private int reads;

        public ServiceConnection Inner { get; } = new(root);

        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task? Stalled { get; private set; }

        public bool Disposed { get; private set; }

        public string Root { get; } = root;

        public Vericairn.Protocol.IEstateApi? Api => null;

        public string Mode => "unavailable";

        public string Where => "no daemon answers for this estate";

        public void Refresh()
        {
        }

        public Task RefreshAsync(CancellationToken cancellationToken = default)
        {
            if (++reads == 1)
            {
                return Task.CompletedTask;
            }

            Stalled = waitForCancel ? Task.Delay(System.Threading.Timeout.InfiniteTimeSpan, cancellationToken)
                : Task.FromException(new TimeoutException("The daemon did not answer the read in time."));
            Entered.TrySetResult();
            return Stalled;
        }

        public void Dispose()
        {
            Disposed = true;
            Inner.Dispose();
        }
    }

    private void AssertWholeCloseTargetAndClick(MainWindow window, ShellViewModel shell, Document document, int unobstructedHits)
    {
        Button close = CloseControl(window, document);
        Rect target = BoundsInWindow(window, close);
        Rect strip = VisibleTabStrip(window).Intersect(BoundsInWindow(window, window.DocumentTabs));
        Rect header = BoundsInWindow(window, TabHeader(window, document));
        Assert.Same(document, shell.SelectedDocument);
        int hits = CountPointerHits(window, close, target);
        var layout = $"center {window.Center.Bounds.Size}, Home {window.HomePanel.Bounds.Height}, documents {window.DocumentTabs.Bounds.Size}, " +
            $"strip {strip}, close {target}, Activity {window.BottomPanel.Bounds.Height}, pointer hits {hits}/{target.Width * target.Height} (wide: {unobstructedHits})";
        output.WriteLine(layout);
        bool midpointHit = HitsControl(window, close, target.Center);
        window.MouseDown(target.Center, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(target.Center, MouseButton.Left, RawInputModifiers.None);
        SettleLayout(window);

        // The button template can miss at rounded corners. Compare to the same button with room for its entire target.
        Assert.True(strip.Contains(header) && strip.Contains(target) && hits == unobstructedHits && midpointHit && !shell.Documents.Contains(document), layout);
        Assert.Empty(shell.Documents);
    }

    private static int CountPointerHits(MainWindow window, Control control, Rect target)
    {
        window.MouseMove(target.Center, RawInputModifiers.None);
        int hits = 0;
        for (double y = target.Top + 0.5; y < target.Bottom; y++)
        {
            for (double x = target.Left + 0.5; x < target.Right; x++)
            {
                if (HitsControl(window, control, new Point(x, y)))
                {
                    hits++;
                }
            }
        }
        return hits;
    }

    private static bool HitsControl(MainWindow window, Control control, Point point) =>
        window.InputHitTest(point) is Visual hit && hit.GetSelfAndVisualAncestors().Contains(control);

    [Theory]
    [InlineData(332, 320)] // The former 60-unit center.
    [InlineData(350, 350)] // The selected close control was completely outside the 12-unit viewport.
    [InlineData(340, 330)] // Both scroll buttons had zero width beside the 42-unit viewport.
    public Task NarrowingTheWindowKeepsSavedPaneWidthsAndEveryTabReachable(int left, int right) =>
        WithTabsBesideHome(1200, 800, (window, shell, documents) =>
        {
            shell.RememberSizes(left, right, shell.Layout.BottomHeight);
            SettleLayout(window);
            AssertPaneWidths(window, left, right);

            window.Width = 720;
            window.Height = 480;
            SettleLayout(window);
            Assert.Equal(new Size(720, 480), window.ClientSize);
            AssertTabsCloseByPointer(window, shell, documents);
            Assert.Equal(120, window.Center.Bounds.Width, precision: 0);
            double expectedLeft = 592.0 * left / (left + right);
            AssertPaneWidths(window, expectedLeft, 592 - expectedLeft);

            window.Width = 1200;
            window.Height = 800;
            SettleLayout(window);
            AssertPaneWidths(window, left, right);
        });

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DraggingEitherSideSplitterPreservesTheTabStrip(bool left)
    {
        var preferences = new Preferences(Seed.Temp("wb-tabs-dragged-pane"));
        double leftWidth = left ? 272 : 240;
        double rightWidth = left ? 320 : 352;
        await WithTabsBesideHome(720, 480, (window, shell, documents) =>
        {
            GridSplitter splitter = left ? window.LeftSplitter : window.RightSplitter;
            double centerDuringDrag = DragSideSplitter(window, splitter, left ? 140 : -140);

            AssertTabsCloseByPointer(window, shell, documents);
            Assert.Equal(120, centerDuringDrag, precision: 0);
            Assert.Equal(120, window.Center.Bounds.Width, precision: 0);
            AssertPaneWidths(window, leftWidth, rightWidth);
            Assert.Equal(leftWidth, shell.Layout.LeftWidth);
            Assert.Equal(rightWidth, shell.Layout.RightWidth);

            // Collapsing by dragging leaves the last usable preference available on reopening.
            double start = BoundsInWindow(window, splitter).Center.X;
            double end = left ? 0 : window.ClientSize.Width - 1;
            DragSideSplitter(window, splitter, end - start);
            AssertPaneWidths(window, left ? 0 : leftWidth, left ? rightWidth : 0);
        }, preferences);

        ShellLayout saved = preferences.LoadLayout();
        Assert.Equal(leftWidth, saved.LeftWidth);
        Assert.Equal(rightWidth, saved.RightWidth);
        await WithTabsBesideHome(720, 480, (window, _, _) => AssertPaneWidths(window, leftWidth, rightWidth), preferences);
    }

    private static double DragSideSplitter(MainWindow window, GridSplitter splitter, double delta)
    {
        Point start = BoundsInWindow(window, splitter).Center;
        Point end = start + new Vector(delta, 0);
        window.MouseMove(start, RawInputModifiers.None);
        var hit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(start));
        Assert.Contains(splitter, hit.GetSelfAndVisualAncestors());
        window.MouseDown(start, MouseButton.Left, RawInputModifiers.None);
        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
        SettleLayout(window);
        double centerDuringDrag = window.Center.Bounds.Width;
        window.MouseUp(end, MouseButton.Left, RawInputModifiers.None);
        SettleLayout(window);
        return centerDuringDrag;
    }

    [Fact]
    public async Task OpeningAndClosingAtTheMinimumPreservesTheWiderSavedPanes()
    {
        var preferences = new Preferences(Seed.Temp("wb-tabs-saved-panes"));
        ShellLayout saved = ShellLayout.Default with { LeftWidth = 350, RightWidth = 350 };
        preferences.SaveLayout(saved);
        await WithTabsBesideHome(720, 480, (window, shell, documents) =>
        {
            Assert.Equal(saved, shell.Layout);
            AssertTabsCloseByPointer(window, shell, documents);
            AssertPaneWidths(window, 296, 296);
        }, preferences);
        Assert.Equal(saved, preferences.LoadLayout());
        await WithTabsBesideHome(1200, 800, (window, shell, _) =>
        {
            Assert.Equal(saved, shell.Layout);
            AssertPaneWidths(window, 350, 350);
        }, preferences);
    }

    private static void AssertPaneWidths(MainWindow window, double left, double right)
    {
        Assert.InRange(window.Body.ColumnDefinitions[0].ActualWidth, left - 0.5, left + 0.5);
        Assert.InRange(window.Body.ColumnDefinitions[4].ActualWidth, right - 0.5, right + 0.5);
    }

    private static void AssertTabsCloseByPointer(MainWindow window, ShellViewModel shell, Document[] documents)
    {
        foreach (Document document in documents)
        {
            shell.Open(document);
        }

        SettleLayout(window);
        Rect strip = VisibleTabStrip(window);
        Rect selectedClose = BoundsInWindow(window, CloseControl(window, documents[^1]));
        Assert.True(strip.Inflate(0.5).Contains(selectedClose),
            $"The selected close control {selectedClose} leaves the viewport {strip} in a {window.Center.Bounds.Width}-unit center.");
        AssertSelectedTabInView(window, shell, documents[^1]);

        foreach (string name in new[] { "PreviousDocumentTab", "NextDocumentTab" })
        {
            Button edge = Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<Button>(), button => button.Name == name);
            Assert.True(edge.Bounds.Width >= 24, $"{name} is {edge.Bounds.Width} units wide in a {window.Center.Bounds.Width}-unit center.");
            AssertInWindow(window, edge);
        }

        Assert.InRange(strip.Width, 71.5, 72.5);
        BringTabIntoViewByPointer(window, documents[0], documents.Length);
        BringTabIntoViewByPointer(window, documents[^1], documents.Length);
        // Keep the last tab selected so each background close returns to that end of the strip.
        for (int index = 0; index < documents.Length; index++)
        {
            Document document = documents[index];
            BringTabIntoViewByPointer(window, document, documents.Length - index);
            Button close = CloseControl(window, document);
            Rect bounds = BoundsInWindow(window, close);
            Assert.True(bounds.Width >= 24 && bounds.Height >= 24, $"The close target for {document.Title} is {bounds}.");
            Assert.True(VisibleTabStrip(window).Inflate(0.5).Contains(bounds),
                $"The close control for {document.Title} at {bounds} leaves the viewport {VisibleTabStrip(window)}.");
            AssertInWindow(window, close);
            ClickAt(window, close, close);
            Assert.Equal(documents.Skip(index + 1), shell.Documents.AsEnumerable());
            if (index < documents.Length - 1)
            {
                AssertSelectedTabInView(window, shell, documents[^1]);
                Assert.True(window.DocumentTabs.IsKeyboardFocusWithin);
            }
        }

        Assert.True(shell.HomeSelected);
        Assert.True(window.Navigation.IsKeyboardFocusWithin);
    }

    private Task WithTabsBesideHome(int width, int height, Action<MainWindow, ShellViewModel, Document[]> check, Preferences? preferences = null) =>
        WithTabsBesideHomeAsync(width, height, (window, shell, documents) =>
        {
            check(window, shell, documents);
            return Task.CompletedTask;
        }, preferences);

    private async Task WithTabsBesideHomeAsync(int width, int height, Func<MainWindow, ShellViewModel, Document[], Task> check, Preferences? preferences = null)
    {
        string root = Seed.Temp("wb-tabs-scroll");
        Seed.Init(root);
        var shell = new ShellViewModel(r => new ServiceConnection(r), new FakeRuntimeManager(),
            preferences ?? new Preferences(Seed.Temp("wb-tabs-scroll-prefs")));
        // Layout and pointer input must use the same headless application and compositor.
        await fixture.UiAsync(async () =>
        {
            var window = new MainWindow(shell) { Width = width, Height = height };
            window.Show();
            try
            {
                await shell.OpenEstateAsync(root, cancellationToken: TestContext.Current.CancellationToken);
                Assert.True(shell.HomeSelected);
                Assert.True(window.HomePanel.IsEffectivelyVisible && window.LeftPanel.IsEffectivelyVisible && window.RightPanel.IsEffectivelyVisible);
                Assert.Equal(new Size(width, height), window.ClientSize);
                Document[] documents =
                [
                    new ProgressDocument(),
                    new ResultInboxDocument([]),
                    .. Enumerable.Range(1, 10).Select<int, Document>(index => index % 2 == 0
                        ? new TextDocument($"Readable record {index} from the quarterly service review", "A readable record", "record")
                        : new ComparisonDocument($"Comparison {index} of revisions from the quarterly service review", "Earlier", "Old text", "Later", "New text")),
                ];
                await check(window, shell, documents);
            }
            finally
            {
                window.Close();
            }
        });
    }

    private static void BringTabIntoViewByPointer(MainWindow window, Document document, int tabCount)
    {
        for (int step = 0; step <= tabCount; step++)
        {
            Rect strip = VisibleTabStrip(window).Inflate(0.5);
            Rect header = BoundsInWindow(window, TabHeader(window, document));
            if (strip.Contains(header))
            {
                return;
            }

            Assert.True(header.Top >= strip.Top && header.Bottom <= strip.Bottom,
                $"The header for {document.Title} at {header} lies outside the strip {strip} vertically.");
            string buttonName = header.Left < strip.Left ? "PreviousDocumentTab" : "NextDocumentTab";
            Button scroll = Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<Button>(), b => b.Name == buttonName);
            ClickAt(window, scroll, scroll);
            Assert.NotEqual(header.X, BoundsInWindow(window, TabHeader(window, document)).X);
        }

        Assert.Fail($"The scroll controls could not bring the header for {document.Title} into view.");
    }

    private static void AssertSelectedTabInView(MainWindow window, ShellViewModel shell, Document document)
    {
        Assert.Same(document, shell.SelectedDocument);
        TabItem tab = TabHeader(window, document);
        Assert.True(tab.IsSelected);
        Rect header = BoundsInWindow(window, tab);
        Rect strip = VisibleTabStrip(window);
        Assert.True(strip.Inflate(0.5).Contains(header),
            $"The selected header for {document.Title} at {header} lies outside the visible strip {strip}.");
    }

    private static TabItem TabHeader(MainWindow window, Document document) =>
        Assert.IsType<TabItem>(window.DocumentTabs.ContainerFromItem(document));

    private static TextBlock TabTitle(MainWindow window, Document document) =>
        Assert.Single(TabHeader(window, document).GetVisualDescendants().OfType<TextBlock>(), t => t.Text == document.Title);

    private static Rect VisibleTabStrip(MainWindow window)
    {
        ScrollViewer? scroll = window.DocumentTabs.GetVisualDescendants().OfType<ScrollViewer>()
            .SingleOrDefault(s => s.Name == "DocumentTabScroll");
        if (scroll is not null)
        {
            return BoundsInWindow(window, Assert.Single(scroll.GetVisualDescendants().OfType<ScrollContentPresenter>()));
        }

        // The wrapping theme has no scroll viewport. Its arranged panel is visible only inside the TabControl.
        Visual panel = TabHeader(window, (Document)window.DocumentTabs.SelectedItem!).GetVisualParent()!;
        return BoundsInWindow(window, panel).Intersect(BoundsInWindow(window, window.DocumentTabs));
    }

    private static void ClickAt(MainWindow window, Control position, Control target)
    {
        Assert.True(target.IsEffectivelyEnabled && target.IsEffectivelyVisible, target.Name ?? target.GetType().Name);
        AssertInWindow(window, position);
        Point point = BoundsInWindow(window, position).Center;
        window.MouseMove(point, RawInputModifiers.None);
        var hit = Assert.IsAssignableFrom<Visual>(window.InputHitTest(point));
        Assert.Contains(target, hit.GetSelfAndVisualAncestors());
        window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
        window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        SettleLayout(window);
    }

    private static void SettleLayout(MainWindow window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    [Fact]
    public async Task TheMenusAndTheGuideNameCmdOnMacOSForEveryShortcut()
    {
        var shell = new ShellViewModel(r => new ServiceConnection(r), new FakeRuntimeManager(), new Preferences(Seed.Temp("wb-menu-keys-prefs")));
        MainWindow window = await fixture.Ui(() => { var w = new MainWindow(shell); w.Show(); return w; });
        try
        {
            List<(string Header, KeyGesture Gesture)> Gestures() => window.MainMenu.GetLogicalDescendants().OfType<MenuItem>()
                .Where(m => m.InputGesture is not null).Select(m => (m.Header?.ToString() ?? "?", m.InputGesture!)).ToList();

            // The window opens with the menus naming this platform's command key.
            KeyModifiers platform = OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control;
            List<(string Header, KeyGesture Gesture)> shown = await fixture.Ui(Gestures);
            Assert.Contains(shown, g => g.Header == "_Close the open tab" && g.Gesture.Key == Key.W && g.Gesture.KeyModifiers == platform);
            Assert.All(shown.Where(g => g.Gesture.Key != Key.F5), g => Assert.True(g.Gesture.KeyModifiers.HasFlag(platform), g.Header));

            // On macOS every menu shortcut names Cmd and none names Ctrl; elsewhere they name Ctrl.
            await fixture.Ui(() => window.ShowCommandKey(KeyModifiers.Meta));
            List<(string Header, KeyGesture Gesture)> mac = await fixture.Ui(Gestures);
            Assert.All(mac.Where(g => g.Gesture.Key != Key.F5), g => Assert.Equal(KeyModifiers.Meta, g.Gesture.KeyModifiers & (KeyModifiers.Meta | KeyModifiers.Control)));
            await fixture.Ui(() => window.ShowCommandKey(KeyModifiers.Control));
            List<(string Header, KeyGesture Gesture)> others = await fixture.Ui(Gestures);
            Assert.All(others.Where(g => g.Gesture.Key != Key.F5), g => Assert.Equal(KeyModifiers.Control, g.Gesture.KeyModifiers & (KeyModifiers.Meta | KeyModifiers.Control)));
            Assert.Equal(mac.Select(g => (g.Header, g.Gesture.Key)), others.Select(g => (g.Header, g.Gesture.Key)));

            // The Workbench guide gives each of them in both forms, and never names a Ctrl shortcut without its macOS form beside it.
            string guide = File.ReadAllText(Path.Combine(RepositoryRoot(), "docs", "workbench.md"));
            foreach ((string header, KeyGesture gesture) in others.Where(g => g.Gesture.Key != Key.F5))
            {
                string key = gesture.Key switch
                {
                    >= Key.D0 and <= Key.D9 => ((int)(gesture.Key - Key.D0)).ToString(System.Globalization.CultureInfo.InvariantCulture),
                    Key.Enter => "Enter",
                    _ => gesture.Key.ToString(),
                };
                string keys = (gesture.KeyModifiers.HasFlag(KeyModifiers.Shift) ? "Shift+" : string.Empty) + key;
                Assert.True(guide.Contains("Ctrl+" + keys, StringComparison.Ordinal) && guide.Contains("Cmd+" + keys, StringComparison.Ordinal), $"{header}: the guide lacks Ctrl+{keys} or Cmd+{keys}");
            }

            Assert.All(guide.Split('\n').Where(line => line.Contains("Ctrl", StringComparison.Ordinal)), line => Assert.Contains("Cmd", line, StringComparison.Ordinal));
        }
        finally
        {
            await fixture.Ui(window.Close);
        }
    }

    private static string RepositoryRoot()
    {
        string? root = AppContext.BaseDirectory;
        while (root is not null && !File.Exists(Path.Combine(root, "Vericairn.slnx")))
        {
            root = Path.GetDirectoryName(root);
        }

        return root ?? throw new InvalidOperationException("repository root not found");
    }

    private static Button CloseControl(MainWindow window, Document document) =>
        Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<TabItem>().Where(t => ReferenceEquals(t.DataContext, document))
            .SelectMany(t => t.GetVisualDescendants().OfType<Button>()), b => AutomationProperties.GetName(b)?.StartsWith("Close ", StringComparison.Ordinal) == true);

    /// <summary>
    /// Clicks a control as the repository's headless tests do, by its click event, since headless drawing renders no scene to hit-test;
    /// it takes the keyboard first, as a pointer press on it does.
    /// </summary>
    private static void Click(Button control)
    {
        Assert.True(control.IsEffectivelyEnabled && control.IsEffectivelyVisible);
        Assert.True(control.Focus(), "the control did not take the keyboard");
        control.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
    }

    private static Rect BoundsInWindow(Window window, Visual control) =>
        new Rect(control.Bounds.Size).TransformToAABB(control.TransformToVisual(window)!.Value);

    private static void AssertInWindow(Window window, Control control)
    {
        Rect bounds = BoundsInWindow(window, control);
        Assert.True(new Rect(window.ClientSize).Inflate(0.5).Contains(bounds),
            $"{(string.IsNullOrEmpty(control.Name) ? control.GetType().Name : control.Name)} at {bounds} is outside the window of {window.ClientSize}.");
    }
}
