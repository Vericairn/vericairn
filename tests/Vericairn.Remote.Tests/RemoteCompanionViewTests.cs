// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.VisualTree;
using Vericairn.Records.Tests;
using Vericairn.Remote;
using Vericairn.Sdk;

namespace Vericairn.Remote.Tests;

public sealed class RemoteCompanionViewTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData("catalog")]
    [InlineData("collection")]
    [InlineData("item")]
    [InlineData("paged item")]
    [InlineData("moved item")]
    [InlineData("withdrawn item")]
    [InlineData("handoff")]
    public async Task RenderedBackRestoresTheCompanionActionAndItsViewport(string destination)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true, WithoutPresenceKey = true };
        RemoteCompanionItem? item = null;
        bool snapshotChanged = false;
        bool withdrawn = destination == "withdrawn item";
        bool paged = withdrawn || destination is "paged item" or "moved item";
        if (destination == "handoff") connections.CompanionRenditionUnavailable = request => request.Revision is not null;
        if (paged)
        {
            // Supply two fixture pages without generating a quarter megabyte of record text.
            connections.MapCompanionRenditionRequest = request => request with { Page = 1 };
            connections.TransformCompanionRendition = (request, response) => request.Revision is not null ? response
                : response with
                {
                    Page = response.Page! with
                    {
                        Number = request.Page,
                        Total = 2,
                        Items = request.Page == (snapshotChanged ? 2 : 1) || snapshotChanged && withdrawn
                            ? [.. response.Page.Items.Where(row => row.Revision != (item?.Source.Id ?? response.Page.Items[^1].Revision))]
                            : response.Page.Items,
                    },
                };
        }
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = RemoteViewModel.ProductsArea;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            Action<Control>? previous = RemoteApp.FocusAccessibilityElement;
            Control? focused = null;
            RemoteApp.FocusAccessibilityElement = control => focused = control;
            try
            {
                window.Width = 393;
                window.Height = 300;
                var companion = view.GetControl<ScrollViewer>("CompanionScroll");
                var origin = view.GetControl<ScrollViewer>("ProductScroll");
                string label = "Readable companions";
                RemoteCompanionCollectionRow? collection = null;
                if (destination != "catalog")
                {
                    await model.OpenCompanionsCommand.ExecuteAsync();
                    model.SelectedCompanionCollection = collection = Assert.Single(model.CompanionCollections, row => row.Name == "Estate records");
                    origin = companion;
                    label = "Open collection";
                }
                if (paged || destination is "item" or "handoff")
                {
                    await model.OpenCompanionCollectionCommand.ExecuteAsync();
                    if (paged)
                    {
                        RemotePhoneLayoutTests.Settle(window);
                        Button next = FindAction(companion, "Next page");
                        next.BringIntoView();
                        RemotePhoneLayoutTests.Settle(window);
                        Assert.True(companion.Offset.Y > 0);
                        await InvokeAndWait(next);
                        Assert.Equal(0, companion.Offset.Y);
                        Assert.Equal("Estate records", Assert.IsAssignableFrom<TextBlock>(focused).Text);
                        Assert.Contains("Page 2 of 2", model.CompanionFreshness, StringComparison.Ordinal);
                    }
                    model.SelectedCompanionItem = item = model.CompanionItems[^1];
                    label = "Read selected item";
                    if (destination == "handoff")
                    {
                        await model.OpenCompanionItemCommand.ExecuteAsync();
                        label = "Continue in Workbench";
                    }
                }

                RemotePhoneLayoutTests.Settle(window);
                var opener = FindAction(origin, label);
                opener.BringIntoView();
                RemotePhoneLayoutTests.Settle(window);
                var offset = origin.Offset;
                if (paged || destination == "item") Assert.True(offset.Y > 0);

                await InvokeAndWait(opener);
                ScrollViewer opened = destination == "handoff" ? view.GetControl<ScrollViewer>("HandoffFormScroll") : companion;
                Assert.True(opened.IsEffectivelyVisible);
                Assert.Equal(0, opened.Offset.Y);
                Assert.IsAssignableFrom<TextBlock>(focused);
                Assert.Equal(1, AutomationProperties.GetHeadingLevel(focused!));

                if (withdrawn || destination == "moved item")
                {
                    RemoteDecisionSeed.Ask(estate);
                    snapshotChanged = true;
                }
                await InvokeAndWait(view.GetControl<Button>("BackButton"));
                Assert.True(origin.IsEffectivelyVisible);
                if (withdrawn)
                {
                    Assert.Null(model.SelectedCompanionItem);
                    Assert.Contains("The original item revision could not be restored.", model.CompanionMessage, StringComparison.Ordinal);
                    Assert.Equal("Estate records", Assert.IsAssignableFrom<TextBlock>(focused).Text);
                    Assert.Same(focused, window.FocusManager!.GetFocusedElement());
                    Assert.Equal(default, companion.Offset);
                    return true;
                }
                Assert.Same(opener, focused);
                Assert.Same(opener, window.FocusManager!.GetFocusedElement());
                Assert.Equal(offset, origin.Offset);
                if (destination == "collection") Assert.Equal(collection?.Generator.Id, model.SelectedCompanionCollection?.Generator.Id);
                if (paged || destination == "item") Assert.Equal(item?.Source, model.SelectedCompanionItem?.Source);
                if (destination == "moved item")
                    Assert.Contains("Page 1 of 2", model.CompanionFreshness, StringComparison.Ordinal);
                if (destination == "paged item")
                {
                    Assert.Contains("Page 2 of 2", model.CompanionFreshness, StringComparison.Ordinal);
                    await InvokeAndWait(FindAction(companion, "Previous page"));
                    Assert.Contains("Page 1 of 2", model.CompanionFreshness, StringComparison.Ordinal);
                    Assert.Equal(0, companion.Offset.Y);
                    Assert.Equal("Estate records", Assert.IsAssignableFrom<TextBlock>(focused).Text);
                }
                return true;
            }
            finally
            {
                RemoteApp.FocusAccessibilityElement = previous;
                window.Close();
            }

            async Task InvokeAndWait(Button button)
            {
                var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void Observe(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
                {
                    if (args.PropertyName == nameof(model.Busy) && !model.Busy) idle.TrySetResult();
                }
                model.PropertyChanged += Observe;
                try
                {
                    Assert.IsAssignableFrom<IInvokeProvider>(RemotePhoneLayoutTests.Peer(button)).Invoke();
                    RemotePhoneLayoutTests.Settle(window);
                    if (model.Busy) await idle.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                    RemotePhoneLayoutTests.Settle(window);
                }
                finally { model.PropertyChanged -= Observe; }
            }
        });
    }

    [Fact]
    public async Task AResumeRecheckThatLosesTheCompanionClosesItsDesktopHandoffForm()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true, WithoutPresenceKey = true };
        connections.CompanionRenditionUnavailable = request => request.Revision is not null;
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            model.SelectedArea = RemoteViewModel.ProductsArea;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            Action<Control>? previous = RemoteApp.FocusAccessibilityElement;
            Control? focused = null;
            RemoteApp.FocusAccessibilityElement = control => focused = control;
            try
            {
                window.Width = 393;
                window.Height = 300;
                await model.OpenCompanionsCommand.ExecuteAsync();
                model.SelectedCompanionCollection = Assert.Single(model.CompanionCollections, row => row.Name == "Estate records");
                await model.OpenCompanionCollectionCommand.ExecuteAsync();
                model.SelectedCompanionItem = model.CompanionItems[^1];
                await model.OpenCompanionItemCommand.ExecuteAsync();
                RemotePhoneLayoutTests.Settle(window);
                var companion = view.GetControl<ScrollViewer>("CompanionScroll");
                Button compose = FindAction(companion, "Continue in Workbench");
                compose.BringIntoView();
                RemotePhoneLayoutTests.Settle(window);
                Assert.IsAssignableFrom<IInvokeProvider>(RemotePhoneLayoutTests.Peer(compose)).Invoke();
                RemotePhoneLayoutTests.Settle(window);
                Assert.True(model.HasHandoffForm);
                var form = view.GetControl<ScrollViewer>("HandoffFormScroll");
                Assert.True(form.IsEffectivelyVisible);
                model.HandoffReason = "Read the exact item on the desktop.";

                // Returning to the foreground rechecks the connection; the runtime no longer answers.
                connections.Checks.Enqueue((ConnectionStates.Unavailable, "The paired runtime did not answer."));
                model.ResumeConnection();
                RemotePhoneLayoutTests.Settle(window);
                var idle = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                void Observe(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
                {
                    if (args.PropertyName == nameof(model.Busy) && !model.Busy) idle.TrySetResult();
                }
                model.PropertyChanged += Observe;
                if (model.Busy) await idle.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                model.PropertyChanged -= Observe;
                RemotePhoneLayoutTests.Settle(window);

                // The form closes without preparing anything and the companion shows why it is unavailable, from its heading.
                Assert.False(model.HasHandoffForm);
                Assert.False(form.IsEffectivelyVisible);
                Assert.True(companion.IsEffectivelyVisible);
                Assert.Equal(0, companion.Offset.Y);
                Assert.Equal("The readable companion is unavailable. Refresh to check access and its source.", model.CompanionMessage);
                TextBlock heading = Assert.IsAssignableFrom<TextBlock>(focused);
                Assert.Equal(1, AutomationProperties.GetHeadingLevel(heading));
                Assert.Equal(model.CompanionHeading, heading.Text);
                Assert.Same(heading, window.FocusManager!.GetFocusedElement());
                Assert.Equal("Back to Estate records", RemotePhoneLayoutTests.Peer(view.GetControl<Button>("BackButton")).GetName());
                Assert.Empty(connections.Service.DesktopHandoffs(estate.OperatorId).Handoffs);
                return true;
            }
            finally
            {
                RemoteApp.FocusAccessibilityElement = previous;
                window.Close();
            }
        });
    }

    private static Button FindAction(ScrollViewer origin, string label) => Assert.Single(origin.GetVisualDescendants().OfType<Button>(),
        button => Equals(button.Content, label) && button.IsEffectivelyVisible);

    [Fact]
    public async Task CompanionItemRowsShowAndAnnounceTheirLabels()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var connections = new FakeConnections(estate.Root) { EnableSignedWrites = true, WithoutPresenceKey = true };
        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            try
            {
                model.SelectedArea = 2;
                await model.OpenCompanionsCommand.ExecuteAsync();
                model.SelectedCompanionCollection = Assert.Single(model.CompanionCollections, collection => collection.Name == "Estate records");
                await model.OpenCompanionCollectionCommand.ExecuteAsync();
                window.UpdateLayout();

                ListBox list = Assert.Single(view.GetVisualDescendants().OfType<ListBox>(),
                    candidate => AutomationProperties.GetName(candidate) == "Items on this page");
                TextBlock[] rows = list.GetVisualDescendants().OfType<TextBlock>()
                    .Where(text => text.IsEffectivelyVisible && text.DataContext is RemoteCompanionItem).ToArray();
                Assert.NotEmpty(rows);
                Assert.All(rows, row =>
                {
                    var item = Assert.IsType<RemoteCompanionItem>(row.DataContext);
                    Assert.NotEqual(item.Name, item.Label);
                    Assert.Equal(item.Label, row.Text);
                    Assert.Equal(item.Label, AutomationProperties.GetName(row));
                });

                var back = RemotePhoneLayoutTests.Peer(view.GetControl<Button>("BackButton"));
                Assert.Equal("Back to Readable collections", back.GetName());
                model.SelectedCompanionItem = Assert.IsType<RemoteCompanionItem>(rows[0].DataContext);
                await model.OpenCompanionItemCommand.ExecuteAsync();
                Assert.Equal("Back to Estate records", back.GetName());

                await model.BackCompanionCommand.ExecuteAsync();
                Assert.True(model.ShowCompanionItems);
                Assert.Equal("Back to Readable collections", back.GetName());
                await model.BackCompanionCommand.ExecuteAsync();
                Assert.True(model.ShowCompanionCollections);
                Assert.Equal("Back to Products", back.GetName());
                await model.BackCompanionCommand.ExecuteAsync();
                Assert.True(view.GetControl<ScrollViewer>("ProductScroll").IsEffectivelyVisible);
            }
            finally
            {
                window.Close();
            }

            return true;
        });
    }
}
