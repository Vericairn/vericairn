// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.LogicalTree;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Vericairn.Presentation;

namespace Vericairn.Workbench;

/// <summary>The shell window: regions, keyboard alternatives for every pointer arrangement, and the handlers that call the view model.</summary>
public partial class MainWindow : Window
{
    // Two 24-unit scroll buttons leave a 72-unit viewport for the title, padding and 24-unit close control.
    private const double MinimumCenterWidth = 120;
    private const double SideSplitterWidth = 4;
    // Beside Home, two thirds of 60 units leaves 40 for the 38-unit strip and its document.
    private const double MinimumCenterHeight = 60;
    private const double MinimumPickerHeight = 72;
    private const double BottomSplitterHeight = 4;

    private readonly ShellViewModel shell;
    private readonly DispatcherTimer progressTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private readonly DispatcherTimer updatesTimer = new() { Interval = TimeSpan.FromHours(1) };
    private ScrollViewer? documentTabScroll;
    private double appliedLeftWidth;
    private double appliedRightWidth;
    private double appliedBottomHeight;
    private bool? appliedHasEstate;
    private bool? appliedShowPicker;
    private bool rememberingPaneSizes;

    internal DispatcherTimer TicketTimer { get; } = new() { Interval = TimeSpan.FromMinutes(15) };

    /// <summary>The shell over the production connection and runtime manager.</summary>
    public MainWindow() : this(new ShellViewModel(root => new DaemonConnection(root), new CliRuntimeManager(), new Preferences()))
    {
    }

    /// <summary>The shell over a given view model (tests inject their own connection).</summary>
    public MainWindow(ShellViewModel shell)
    {
        this.shell = shell;
        DataContext = shell;
        InitializeComponent();
        DocumentTabs.TemplateApplied += OnDocumentTabsTemplateApplied;
        // From 0.9.7 (FIX-205) the menus name the key the shortcuts take on this platform: Cmd on macOS, Ctrl elsewhere.
        ShowCommandKey(OperatingSystem.IsMacOS() ? KeyModifiers.Meta : KeyModifiers.Control);
        // Enter on a list or a box acts before the control's own key handling can swallow it.
        RecordIdBox.AddHandler(KeyDownEvent, OnRecordIdKeyDown, RoutingStrategies.Tunnel);
        EstatePathBox.AddHandler(KeyDownEvent, OnEstatePathKeyDown, RoutingStrategies.Tunnel);
        RecentList.AddHandler(KeyDownEvent, OnRecentKeyDown, RoutingStrategies.Tunnel);
        AttentionList.AddHandler(KeyDownEvent, OnAttentionKeyDown, RoutingStrategies.Tunnel);
        ProgressList.AddHandler(KeyDownEvent, OnProgressKeyDown, RoutingStrategies.Tunnel);
        // Lists inside documents are templated, so Enter for them is caught at the window before any list sees it.
        AddHandler(KeyDownEvent, OnWindowTunnelKeyDown, RoutingStrategies.Tunnel);
        shell.PropertyChanged += OnShellChanged;
        shell.Documents.CollectionChanged += (_, _) => ApplyCenter();
        TargetBar.SizeChanged += OnTargetBarSized;
        Body.ColumnDefinitions[2].MinWidth = MinimumCenterWidth;
        SizeChanged += (_, change) =>
        {
            if (change.WidthChanged)
            {
                ApplySideWidths();
            }
        };
        // The surrounding status and update text can also change the height available to the body.
        Body.SizeChanged += (_, change) =>
        {
            if (change.HeightChanged)
            {
                ApplyActivityHeight();
            }
        };
        LeftSplitter.DragCompleted += OnPaneSplitterDragCompleted;
        RightSplitter.DragCompleted += OnPaneSplitterDragCompleted;
        BottomSplitter.DragCompleted += OnPaneSplitterDragCompleted;
        LeftSplitter.AddHandler(KeyDownEvent, OnSideSplitterKeyDown, handledEventsToo: true);
        RightSplitter.AddHandler(KeyDownEvent, OnSideSplitterKeyDown, handledEventsToo: true);
        BottomSplitter.AddHandler(KeyDownEvent, OnBottomSplitterKeyDown, handledEventsToo: true);
        ApplySideWidths();
        ApplyEstatePickerLayout();
        ApplyCenter();
        // Home's lists sit in a scroll viewer from 0.9.7 (FIX-205); its content joins the visual tree when its template is applied, so apply it
        // now, and Home's lists can take the keyboard as soon as an estate opens, before the first layout pass reaches them.
        HomeScroll.ApplyTemplate();
        (HomeScroll.Presenter as ContentPresenter)?.UpdateChild();
        Closing += OnClosing;
        progressTimer.Tick += (_, _) => _ = shell.RefreshProgressAsync();
        TicketTimer.Tick += (_, _) => { if (shell.RelayRefreshDue) _ = shell.RefreshAsync(); };
        updatesTimer.Tick += async (_, _) => await shell.RefreshUpdatesAsync().ConfigureAwait(true);
        Opened += async (_, _) =>
        {
            progressTimer.Start();
            updatesTimer.Start();
            TicketTimer.Start();
            await shell.RefreshUpdatesAsync().ConfigureAwait(true);
        };
        Closed += (_, _) => { progressTimer.Stop(); TicketTimer.Stop(); updatesTimer.Stop(); shell.Dispose(); };
    }

    /// <summary>The view model.</summary>
    public ShellViewModel Shell => shell;

    /// <summary>
    /// Shows each menu shortcut with the platform's command key in place of Ctrl, as the shortcuts are pressed there: the window takes
    /// Ctrl or Cmd alike, and the menus and the Workbench guide name Cmd on macOS.
    /// </summary>
    internal void ShowCommandKey(KeyModifiers command)
    {
        foreach (MenuItem item in MainMenu.GetLogicalDescendants().OfType<MenuItem>())
        {
            if (item.InputGesture is KeyGesture gesture && (gesture.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0)
            {
                item.InputGesture = new KeyGesture(gesture.Key, (gesture.KeyModifiers & ~(KeyModifiers.Control | KeyModifiers.Meta)) | command);
            }
        }
    }

    /// <inheritdoc />
    protected override void OnKeyDown(KeyEventArgs e)
    {
        ArgumentNullException.ThrowIfNull(e);
        bool command = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool handled = true;
        if (e.Key == Key.F5)
        {
            _ = shell.RefreshAsync();
        }
        else if (command && shift && e.Key == Key.L)
        {
            shell.ToggleLeft();
        }
        else if (command && shift && e.Key == Key.R)
        {
            shell.ToggleRight();
        }
        else if (command && shift && e.Key == Key.B)
        {
            shell.ToggleBottom();
        }
        else if (command && shift && e.Key == Key.D0)
        {
            shell.ResetLayout();
        }
        else if (command && e.Key == Key.D1)
        {
            FocusRegion(Navigation);
        }
        else if (command && e.Key == Key.D2)
        {
            // From 0.9.7 (FIX-205) a tab open beside Home's summary is what Focus documents reaches; Home's attention list otherwise.
            FocusRegion(shell.HomeSelected && shell.HasEstate && shell.Documents.Count == 0 ? AttentionList : DocumentTabs);
        }
        else if (command && e.Key == Key.D3)
        {
            FocusRegion(InspectorText);
        }
        else if (command && e.Key == Key.D4)
        {
            FocusRegion(ActivityList);
        }
        else if (command && e.Key == Key.O)
        {
            FocusOpenEstate();
        }
        else if (command && !shift && e.Key == Key.G)
        {
            FocusRegion(RecordIdBox);
        }
        else if (command && !shift && e.Key == Key.W)
        {
            CloseOpenTab();
        }
        else if (command && e.Key == Key.I)
        {
            shell.OpenInbox();
            FocusRegion(DocumentTabs);
        }
        else if (command && shift && e.Key == Key.E)
        {
            _ = OpenAndFocusAsync(shell.OpenReleaseAsync());
        }
        else if (command && shift && e.Key == Key.D)
        {
            _ = OpenAndFocusAsync(shell.OpenLivingDocumentsAsync());
        }
        else if (command && shift && e.Key == Key.V)
        {
            _ = OpenAndFocusAsync(shell.OpenCompanionCatalogAsync());
        }
        else if (command && shift && e.Key == Key.P)
        {
            _ = OpenAndFocusAsync(shell.OpenProgressAsync());
        }
        else if (command && shift && e.Key == Key.H)
        {
            _ = OpenAndFocusAsync(shell.OpenHandoffAsync());
        }
        else if (command && shift && e.Key == Key.G)
        {
            _ = OpenAndFocusAsync(shell.OpenGoalsAsync());
        }
        else if (command && shift && e.Key == Key.U)
        {
            _ = OpenAndFocusAsync(shell.OpenRuntimeAsync());
        }
        else if (command && shift && e.Key == Key.A)
        {
            OnOpenComposer(null, new RoutedEventArgs());
            FocusDocument();
        }
        else if (e.Key == Key.Escape)
        {
            if (shell.IsBusy) shell.CancelCurrentRequest();
            else FocusRegion(Navigation, NavigationMethod.Tab);
        }
        else if (e.Key == Key.Enter && ReferenceEquals(e.Source, this))
        {
            // Some platforms deliver keys to the window rather than to the focused element; Enter then acts on the focused region.
            handled = EnterOnFocusedRegion();
        }
        else
        {
            handled = false;
        }

        e.Handled = handled;
        if (!handled)
        {
            base.OnKeyDown(e);
        }
    }

    private void OnWindowTunnelKeyDown(object? sender, KeyEventArgs e)
    {
        bool command = e.KeyModifiers.HasFlag(KeyModifiers.Control) || e.KeyModifiers.HasFlag(KeyModifiers.Meta);
        if (e.Key == Key.Enter && e.KeyModifiers == KeyModifiers.None && EnterOnDocumentList())
        {
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && command)
        {
            // Ctrl+Enter sends the open document's request, Ctrl+Shift+Enter its second one, before any text box can take the key.
            if (e.KeyModifiers.HasFlag(KeyModifiers.Shift))
            {
                OnSecondarySend(null, new RoutedEventArgs());
            }
            else
            {
                OnPrimarySend(null, new RoutedEventArgs());
            }

            e.Handled = true;
        }
    }

    /// <summary>Focuses the first focusable control inside the open document, so a keyboard user lands in the form rather than on the tab strip.</summary>
    private void FocusDocument(bool retry = true)
    {
        DocumentTabs.UpdateLayout();
        Document? selected = shell.SelectedDocument;
        InputElement? first = selected is null ? null : DocumentTabs.GetVisualDescendants().OfType<InputElement>()
            .FirstOrDefault(i => i is not TabItem && i is not ScrollViewer && i.Focusable && i.IsEffectivelyEnabled && ReferenceEquals(i.DataContext, selected) && i.FindAncestorOfType<TabItem>() is null);
        if (first is not null)
        {
            first.Focus();
        }
        else if (retry)
        {
            // The tab's content is realized by the next layout pass; try once more after it.
            Avalonia.Threading.Dispatcher.UIThread.Post(() => FocusDocument(false), Avalonia.Threading.DispatcherPriority.Loaded);
        }
        else
        {
            FocusRegion(DocumentTabs);
        }
    }

    /// <summary>Enter on a document list, including an inbox result or the selected attempt's result.</summary>
    private bool EnterOnDocumentList()
    {
        if (FocusManager?.GetFocusedElement() is not Visual focused)
        {
            return false;
        }

        ListBox? list = focused as ListBox ?? focused.FindAncestorOfType<ListBox>();
        if (list?.DataContext is CompanionDocument && list.SelectedItem is CompanionSourceRow source && source.Source.Kind == "record")
        {
            _ = OpenAndFocusAsync(shell.OpenCompanionAsync(source.Source.Identity));
            return true;
        }
        if (list?.DataContext is CompanionCatalogDocument catalog)
        {
            _ = OpenAndFocusAsync(shell.OpenCompanionCollectionAsync(catalog));
            return true;
        }
        if (list?.DataContext is ResultInboxDocument && list.SelectedItem is InboxRow row)
        {
            _ = shell.OpenReviewAsync(row.ResultId);
            return true;
        }

        if (list?.DataContext is WorkOrderDocument && list.SelectedItem is AssignmentView assignment)
        {
            _ = shell.OpenAssignmentAsync(assignment.Id);
            return true;
        }

        if (list?.DataContext is AssignmentDocument && list.SelectedItem is AttemptView attempt)
        {
            return OpenAttemptResult(attempt);
        }

        if (list?.DataContext is ReleaseWorkspace workspace && list.SelectedItem is DestinationRow destination)
        {
            workspace.Selected = destination;
            if (destination.IsHistorical)
            {
                _ = shell.OpenRecordAsync(destination.ReleaseId ?? destination.OperationId);
            }
            else if (destination.ExposureStop?.Recovery is not null)
            {
                _ = shell.PreviewReleaseRecoveryAsync(workspace);
            }
            else if (destination.ReleaseId is not null)
            {
                _ = shell.OpenReviewAsync(destination.ReleaseId);
            }
            else
            {
                shell.Status = "No candidate is recorded for this destination yet; observe the run and the draft first.";
            }

            return true;
        }

        if (list?.DataContext is ReleaseWorkspace releases && list.SelectedItem is ReleaseRowView release)
        {
            _ = releases.Destinations.Any(row => row.IsHistorical && row.ReleaseId == release.Id)
                ? shell.OpenRecordAsync(release.Id)
                : shell.OpenReviewAsync(release.Id);
            return true;
        }

        return false;
    }

    private bool EnterOnFocusedRegion()
    {
        if (EnterOnDocumentList())
        {
            return true;
        }

        if (AttentionList.IsKeyboardFocusWithin && AttentionList.SelectedItem is AttentionItem item)
        {
            _ = shell.OpenAttentionAsync(item);
            return true;
        }

        if (ProgressList.IsKeyboardFocusWithin && ProgressList.SelectedItem is ProgressRow)
        {
            _ = shell.OpenProgressAsync();
            return true;
        }

        if (RecentList.IsKeyboardFocusWithin && RecentList.SelectedItem is string root)
        {
            _ = shell.OpenEstateAsync(root);
            return true;
        }

        if (EstatePathBox.IsKeyboardFocusWithin)
        {
            _ = shell.OpenEstateAsync(EstatePathBox.Text ?? string.Empty);
            return true;
        }

        if (RecordIdBox.IsKeyboardFocusWithin && !string.IsNullOrWhiteSpace(RecordIdBox.Text))
        {
            _ = shell.OpenRecordAsync(RecordIdBox.Text.Trim());
            return true;
        }

        return false;
    }

    private static void FocusRegion(Control control, NavigationMethod method = NavigationMethod.Unspecified)
    {
        if (!control.IsEffectivelyVisible)
        {
            return;
        }

        if (control is SelectingItemsControl items && items.ItemCount > 0)
        {
            if (items.SelectedIndex < 0)
            {
                items.SelectedIndex = 0;
            }

            if (items.ContainerFromIndex(items.SelectedIndex) is Control container && container.Focusable)
            {
                container.Focus(method);
                return;
            }
        }

        control.Focus(method);
    }

    private void ApplyLayout()
    {
        ApplySideWidths();
        ApplyActivityHeight();
    }

    private void ApplyActivityHeight()
    {
        ShellLayout layout = shell.Layout;
        double splitter = layout.BottomVisible ? BottomSplitterHeight : 0;
        double available = Math.Max(0, Body.Bounds.Height - Body.RowDefinitions[0].MinHeight - splitter);
        appliedBottomHeight = layout.BottomVisible ? Math.Clamp(layout.BottomHeight, 0, available) : 0;
        Body.RowDefinitions[1].Height = new GridLength(splitter);
        Body.RowDefinitions[2].Height = new GridLength(appliedBottomHeight);
    }

    private void ApplySideWidths()
    {
        ShellLayout layout = shell.Layout;
        double leftSplitter = layout.LeftVisible ? SideSplitterWidth : 0;
        double rightSplitter = layout.RightVisible ? SideSplitterWidth : 0;
        double available = Math.Max(MinWidth, ClientSize.Width) - MinimumCenterWidth - leftSplitter - rightSplitter;
        double left = layout.LeftVisible ? Math.Max(0, layout.LeftWidth) : 0;
        double right = layout.RightVisible ? Math.Max(0, layout.RightWidth) : 0;
        if (left + right > available)
        {
            // Divide the available width in the ratio of the visible panes' preferences.
            double larger = Math.Max(left, right);
            left = available * (left / larger) / (left / larger + right / larger);
            right = available - left;
        }

        appliedLeftWidth = left;
        appliedRightWidth = right;
        Body.ColumnDefinitions[0].Width = new GridLength(left);
        Body.ColumnDefinitions[1].Width = new GridLength(leftSplitter);
        Body.ColumnDefinitions[3].Width = new GridLength(rightSplitter);
        Body.ColumnDefinitions[4].Width = new GridLength(right);
    }

    /// <summary>
    /// From 0.9.7 (FIX-205), the center's share between Home's summary and the documents: Home alone fills it; a tab open beside Home
    /// takes two thirds, with Home's summary scrolling in the top third, rather than whatever Home's summary left, which was nothing in a
    /// busy estate; without Home the documents fill it.
    /// </summary>
    private void ApplyCenter()
    {
        bool home = shell.HomeSelected, documents = shell.Documents.Count > 0;
        Center.RowDefinitions[0].Height = home ? new GridLength(1, GridUnitType.Star) : new GridLength(0);
        Center.RowDefinitions[1].Height = !documents && home ? new GridLength(0) : new GridLength(home ? 2 : 1, GridUnitType.Star);
    }

    private void ApplyEstatePickerLayout()
    {
        bool hasEstate = shell.HasEstate;
        bool showPicker = shell.ShowEstatePicker;
        // Every command announces the estate when it ends. Lay out and fit Activity only when the estate or the picker changed, so a
        // background refresh never resets a splitter the person is dragging.
        if (appliedHasEstate == hasEstate && appliedShowPicker == showPicker)
        {
            return;
        }

        appliedHasEstate = hasEstate;
        appliedShowPicker = showPicker;
        double pickerReserve = hasEstate && showPicker ? MinimumPickerHeight : 0;
        EstateColumn.RowDefinitions[0].MinHeight = hasEstate ? MinimumCenterHeight : 0;
        EstateColumn.RowDefinitions[0].Height = new GridLength(hasEstate ? 1 : 0, GridUnitType.Star);
        EstateColumn.RowDefinitions[1].MinHeight = pickerReserve;
        EstateColumn.RowDefinitions[1].Height = new GridLength(showPicker ? 1 : 0, GridUnitType.Star);
        // Constrain Activity and its splitter with the same minimum that protects the picker and retained tabs.
        Body.RowDefinitions[0].MinHeight = MinimumCenterHeight + pickerReserve;
        ApplyActivityHeight();
    }

    private void OnShellChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ShellViewModel.Layout) && !rememberingPaneSizes)
        {
            ApplyLayout();
        }
        else if (e.PropertyName is nameof(ShellViewModel.HomeSelected))
        {
            ApplyCenter();
        }
        else if (e.PropertyName is nameof(ShellViewModel.ShowEstatePicker) or nameof(ShellViewModel.HasEstate))
        {
            // From 0.9.7 (FIX-205) an estate that opens, or stays open after an open stopped, gets the picker layout with it.
            ApplyEstatePickerLayout();
        }
        else if (e.PropertyName == nameof(ShellViewModel.StatusIsRefusal) && shell.StatusIsRefusal)
        {
            UpdateLayout();
            StatusRefusalNotice.Focus(NavigationMethod.Tab);
        }
    }

    private void OnPaneSplitterDragCompleted(object? sender, VectorEventArgs e) => RememberPaneSizes();

    private void OnSideSplitterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Left or Key.Right)
        {
            RememberPaneSizes();
        }
    }

    private void OnBottomSplitterKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key is Key.Up or Key.Down)
        {
            RememberPaneSizes();
        }
    }

    private void OnClosing(object? sender, WindowClosingEventArgs e) => RememberPaneSizes();

    private void RememberPaneSizes()
    {
        ShellLayout layout = shell.Layout;
        double left = Body.ColumnDefinitions[0].Width.Value;
        double right = Body.ColumnDefinitions[4].Width.Value;
        double bottom = Body.RowDefinitions[2].Height.Value;
        // Save positive sizes changed by a splitter. Fitting a pane leaves its preference available for a larger window.
        rememberingPaneSizes = true;
        try
        {
            shell.RememberSizes(left > 0 && left != appliedLeftWidth ? left : layout.LeftWidth,
                right > 0 && right != appliedRightWidth ? right : layout.RightWidth,
                bottom > 0 && bottom != appliedBottomHeight ? bottom : layout.BottomHeight);
        }
        finally
        {
            rememberingPaneSizes = false;
        }
        appliedLeftWidth = left;
        appliedRightWidth = right;
        appliedBottomHeight = bottom;
    }

    private async void OnOpenPairedEstate(object? sender, RoutedEventArgs e)
    {
        if (PairedEstatesBox.SelectedItem is PairedEstateTarget target)
            await shell.OpenPairedEstateAsync(target.Id).ConfigureAwait(true);
    }

    private async void OnOpenEstate(object? sender, RoutedEventArgs e) => await shell.OpenEstateAsync(shell.EstatePath).ConfigureAwait(true);

    private async void OnEstatePathKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            await shell.OpenEstateAsync(EstatePathBox.Text ?? string.Empty).ConfigureAwait(true);
        }
    }

    private async void OnRecentKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && RecentList.SelectedItem is string root)
        {
            e.Handled = true;
            await shell.OpenEstateAsync(root).ConfigureAwait(true);
        }
    }

    private async void OnRecentOpen(object? sender, RoutedEventArgs e)
    {
        if (RecentList.SelectedItem is string root)
        {
            await shell.OpenEstateAsync(root).ConfigureAwait(true);
        }
    }

    private void OnRecordIdKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && !string.IsNullOrWhiteSpace(RecordIdBox.Text))
        {
            e.Handled = true;
            _ = shell.OpenRecordAsync(RecordIdBox.Text.Trim());
            FocusRegion(DocumentTabs);
        }
    }

    private void OnAttentionKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && AttentionList.SelectedItem is AttentionItem item)
        {
            e.Handled = true;
            _ = shell.OpenAttentionAsync(item);
        }
    }

    private void OnAttentionOpen(object? sender, RoutedEventArgs e)
    {
        if (AttentionList.SelectedItem is AttentionItem item)
        {
            _ = shell.OpenAttentionAsync(item);
        }
    }

    private void OnAttentionSelected(object? sender, SelectionChangedEventArgs e)
    {
        if (AttentionList.SelectedItem is AttentionItem item)
        {
            shell.Inspect(item);
        }
    }

    private void OnProgressKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && ProgressList.SelectedItem is ProgressRow)
        {
            e.Handled = true;
            _ = OpenAndFocusAsync(shell.OpenProgressAsync());
        }
    }

    private void OnOpenCommunication(object? sender, RoutedEventArgs e)
    {
        _ = OpenAndFocusAsync(shell.OpenCommunicationAsync());
    }

    private async void OnRefreshCommunication(object? sender, RoutedEventArgs e) => await shell.RefreshCommunicationDocumentAsync(DocumentOf<CommunicationDocument>(sender)).ConfigureAwait(true);

    private void OnOpenCompanionCatalog(object? sender, RoutedEventArgs e) => _ = OpenAndFocusAsync(shell.OpenCompanionCatalogAsync());
    private void OnOpenCompanionCollection(object? sender, RoutedEventArgs e) => _ = OpenAndFocusAsync(shell.OpenCompanionCollectionAsync(DocumentOf<CompanionCatalogDocument>(sender)));
    private void OnRefreshCompanion(object? sender, RoutedEventArgs e) => _ = shell.RefreshCompanionAsync(DocumentOf<CompanionDocument>(sender));
    private void OnPreviousCompanionPage(object? sender, RoutedEventArgs e) => _ = shell.RefreshCompanionAsync(DocumentOf<CompanionDocument>(sender), -1);
    private void OnNextCompanionPage(object? sender, RoutedEventArgs e) => _ = shell.RefreshCompanionAsync(DocumentOf<CompanionDocument>(sender), 1);
    private void OnOpenDeclaredCompanion(object? sender, RoutedEventArgs e) => _ = OpenAndFocusAsync(shell.OpenDeclaredCompanionAsync(DocumentOf<LivingDocumentsWorkspace>(sender)));
    private void OnReadExactRecord(object? sender, RoutedEventArgs e)
    {
        string? revision = (sender as Control)?.DataContext switch
        {
            WorkOrderDocument work => work.Id,
            ReleaseRowView release => release.Id,
            ReviewWorkspace review => review.SubjectId,
            CompanionDocument page => page.SelectedSource?.Source.Kind == "record" ? page.SelectedSource.Source.Identity : null,
            _ => null,
        };
        if (revision is not null) _ = OpenAndFocusAsync(shell.OpenCompanionAsync(revision));
    }
    private async void OnSaveCommunication(object? sender, RoutedEventArgs e) => await shell.SaveCommunicationAsync(DocumentOf<CommunicationDocument>(sender)).ConfigureAwait(true);
    private async void OnResetCommunication(object? sender, RoutedEventArgs e) => await shell.ResetCommunicationAsync(DocumentOf<CommunicationDocument>(sender)).ConfigureAwait(true);

    private void OnOpenProgress(object? sender, RoutedEventArgs e)
    {
        _ = OpenAndFocusAsync(shell.OpenProgressAsync());
    }

    private void OnOpenOperatorAct(object? sender, RoutedEventArgs e) => _ = OpenAndFocusAsync(shell.OpenOperatorActAsync());

    private async void OnRefreshOperatorAct(object? sender, RoutedEventArgs e) => await shell.RefreshOperatorActAsync(DocumentOf<OperatorActDocument>(sender)).ConfigureAwait(true);

    private void OnOpenHeldEffect(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is OperatorEffectStopRow row)
            _ = OpenAndFocusAsync(shell.OpenHeldEffectAsync(row));
    }

    private async void OnSignOperatorAct(object? sender, RoutedEventArgs e) => await shell.SignOperatorActAsync(DocumentOf<OperatorActDocument>(sender)).ConfigureAwait(true);

    private void OnOpenHandoff(object? sender, RoutedEventArgs e)
    {
        _ = OpenAndFocusAsync(shell.OpenHandoffAsync());
    }

    private async void OnPrepareHandoff(object? sender, RoutedEventArgs e) => await shell.PrepareHandoffAsync(DocumentOf<HandoffDocument>(sender)).ConfigureAwait(true);

    private async void OnReadRemoteHandoffs(object? sender, RoutedEventArgs e) => await shell.ReadRemoteHandoffsAsync(DocumentOf<HandoffDocument>(sender)).ConfigureAwait(true);

    private async void OnOpenRemoteHandoff(object? sender, RoutedEventArgs e) => await shell.OpenRemoteHandoffAsync(DocumentOf<HandoffDocument>(sender)).ConfigureAwait(true);

    private async void OnRemoveRemoteHandoff(object? sender, RoutedEventArgs e) => await shell.RemoveRemoteHandoffAsync(DocumentOf<HandoffDocument>(sender)).ConfigureAwait(true);

    private async void OnResumeHandoff(object? sender, RoutedEventArgs e) => await shell.CompareHandoffAsync(DocumentOf<HandoffDocument>(sender)).ConfigureAwait(true);

    private void OnObserveEstate(object? sender, RoutedEventArgs e) => _ = shell.ObserveEstateAsync();

    private async void OnSaveHandoff(object? sender, RoutedEventArgs e)
    {
        if (DocumentOf<HandoffDocument>(sender) is not { HasPackage: true } page)
        {
            return;
        }

        IStorageFile? file = await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Save hand-over package in a new file",
            SuggestedFileName = "handoff.json",
            DefaultExtension = "json",
            FileTypeChoices = [new FilePickerFileType("Hand-over package") { Patterns = ["*.json"] }],
        }).ConfigureAwait(true);
        if (file?.TryGetLocalPath() is { } path)
        {
            await shell.SaveHandoffAsync(page, path).ConfigureAwait(true);
        }
    }

    private async void OnLoadHandoff(object? sender, RoutedEventArgs e)
    {
        HandoffDocument? page = DocumentOf<HandoffDocument>(sender) ?? await shell.OpenHandoffAsync().ConfigureAwait(true);
        if (page is null) return;
        IReadOnlyList<IStorageFile> files = await StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Open retained hand-over package",
            AllowMultiple = false,
            FileTypeFilter = [new FilePickerFileType("Hand-over package") { Patterns = ["*.json"] }],
        }).ConfigureAwait(true);
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path)
        {
            try
            {
                await shell.LoadHandoffAsync(page, path).ConfigureAwait(true);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                shell.Status = "The package could not be opened: " + exception.Message;
            }
        }
    }

    private void OnOpenGoals(object? sender, RoutedEventArgs e)
    {
        _ = OpenAndFocusAsync(shell.OpenGoalsAsync());
    }

    private void OnOpenInbox(object? sender, RoutedEventArgs e)
    {
        shell.OpenInbox();
        FocusRegion(DocumentTabs);
    }

    private void OnOpenProducts(object? sender, RoutedEventArgs e) => _ = shell.OpenProductsAsync();

    private void OnOpenLivingDocuments(object? sender, RoutedEventArgs e)
    {
        _ = OpenAndFocusAsync(shell.OpenLivingDocumentsAsync());
    }

    private async void OnSubmitDocumentReview(object? sender, RoutedEventArgs e) =>
        await shell.SubmitDocumentReviewAsync(DocumentOf<LivingDocumentsWorkspace>(sender)).ConfigureAwait(true);

    private void OnOpenComposer(object? sender, RoutedEventArgs e)
    {
        if (DocumentOf<WorkOrderDocument>(sender) is WorkOrderDocument order)
        {
            _ = shell.OpenComposerAsync(order.Key);
        }
        else
        {
            shell.Status = "Open a work order first; the composer assigns the open work order.";
        }
    }

    private void OnCompareOpen(object? sender, RoutedEventArgs e)
    {
        if (DocumentOf<WorkOrderDocument>(sender) is WorkOrderDocument order)
        {
            _ = shell.OpenComparisonAsync(order.Id);
        }
        else if (DocumentOf<ReviewWorkspace>(sender) is ReviewWorkspace workspace)
        {
            _ = shell.OpenComparisonAsync(workspace.SubjectId);
        }
        else if (DocumentOf<CompanionDocument>(sender)?.Request.Revision is { } revision)
        {
            _ = shell.OpenComparisonAsync(revision);
        }
        else if (!string.IsNullOrWhiteSpace(RecordIdBox.Text))
        {
            _ = shell.OpenComparisonAsync(RecordIdBox.Text.Trim());
        }
        else
        {
            shell.Status = "Open a work order or a review, or type a record id, to compare it with the revision it supersedes.";
        }
    }

    private void OnOpenSelectedAssignment(object? sender, RoutedEventArgs e)
    {
        if (DocumentOf<WorkOrderDocument>(sender) is WorkOrderDocument order)
        {
            if (order.SelectedAssignment is AssignmentView assignment)
            {
                _ = shell.OpenAssignmentAsync(assignment.Id);
            }
            else
            {
                shell.Status = "Select an assignment first.";
            }
        }
    }

    private void OnReviewLatestResult(object? sender, RoutedEventArgs e)
    {
        if (DocumentOf<AssignmentDocument>(sender) is AssignmentDocument page)
        {
            if (page.LatestResultId is string latest)
            {
                _ = shell.OpenReviewAsync(latest);
            }
            else
            {
                shell.Status = "This assignment has no result yet.";
            }
        }
    }

    private void OnReviewAttempt(object? sender, RoutedEventArgs e)
    {
        if (sender is ListBox { SelectedItem: AttemptView attempt })
        {
            e.Handled = OpenAttemptResult(attempt);
        }
    }

    private bool OpenAttemptResult(AttemptView attempt)
    {
        if (attempt.ResultId is not string result)
        {
            return false;
        }

        _ = shell.OpenReviewAsync(result);
        return true;
    }

    private void OnReviewSelectedAssignment(object? sender, RoutedEventArgs e)
    {
        if (DocumentOf<WorkOrderDocument>(sender) is WorkOrderDocument order)
        {
            if (order.SelectedAssignment?.LatestResultId is string result)
            {
                _ = shell.OpenReviewAsync(result);
            }
            else
            {
                shell.Status = "Select an assignment with a result first.";
            }
        }
    }

    private async void OnSubmitAssignment(object? sender, RoutedEventArgs e) =>
        await shell.SubmitAssignmentAsync(DocumentOf<AssignmentComposer>(sender)).ConfigureAwait(true);

    private void OnInboxOpen(object? sender, RoutedEventArgs e)
    {
        if (DocumentOf<ResultInboxDocument>(sender) is ResultInboxDocument inbox && inbox.Selected is InboxRow row)
        {
            _ = shell.OpenReviewAsync(row.ResultId);
        }
    }

    private async void OnSubmitReview(object? sender, RoutedEventArgs e)
    {
        if (shell.IsBusy || DocumentOf<ReviewWorkspace>(sender) is not { } page) return;
        await shell.SubmitReviewAsync(page).ConfigureAwait(true);
        FocusReviewNotice(page);
    }

    private async void OnSubmitAcceptance(object? sender, RoutedEventArgs e)
    {
        if (shell.IsBusy || DocumentOf<ReviewWorkspace>(sender) is not { } page) return;
        await shell.SubmitAcceptanceAsync(page).ConfigureAwait(true);
        FocusReviewNotice(page);
    }

    private async void OnCheckPrepared(object? sender, RoutedEventArgs e)
    {
        if (shell.IsBusy || DocumentOf<ReviewWorkspace>(sender) is not { } page) return;
        await shell.CheckPreparedAsync(page).ConfigureAwait(true);
        FocusReviewNotice(page);
    }

    /// <summary>A Send that turns off while it has the focus gives it to the receipt, or to the notice that the outcome is unknown.</summary>
    private void OnSendLostFocus(object? sender, FocusChangedEventArgs e)
    {
        if (sender is not Button { IsEffectivelyEnabled: false, DataContext: Document page }) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (FocusManager?.GetFocusedElement() is null) FocusNotice(page);
        });
    }

    private void FocusReviewNotice(ReviewWorkspace page)
    {
        if (page.NeedsAttention && !shell.StatusIsRefusal) FocusNotice(page);
    }

    private void FocusNotice(Document page)
    {
        if (!ReferenceEquals(shell.SelectedDocument, page)) return;
        DocumentTabs.UpdateLayout();
        var notice = DocumentTabs.GetVisualDescendants().OfType<SelectableTextBlock>().FirstOrDefault(text =>
            ReferenceEquals(text.DataContext, page) && AutomationProperties.GetAutomationId(text) is "ReviewStatus" or "AssignmentStatus");
        if (notice is null) return;
        notice.Focus(NavigationMethod.Tab);
        // A long refusal can extend below a compact viewport. Start at its first line.
        notice.BringIntoView(notice.TextLayout.HitTestTextPosition(0).Translate(new Vector(notice.Padding.Left, notice.Padding.Top)));
    }

    private void OnOpenRelease(object? sender, RoutedEventArgs e)
    {
        _ = OpenAndFocusAsync(shell.OpenReleaseAsync());
    }

    private void OnOpenRuntime(object? sender, RoutedEventArgs e)
    {
        _ = OpenAndFocusAsync(shell.OpenRuntimeAsync());
    }

    private async void OnInstallRuntime(object? sender, RoutedEventArgs e) => await shell.InstallRuntimeAsync().ConfigureAwait(true);

    private async void OnUninstallRuntime(object? sender, RoutedEventArgs e) => await shell.UninstallRuntimeAsync().ConfigureAwait(true);

    private async void OnCheckRelease(object? sender, RoutedEventArgs e) =>
        await shell.CheckReleaseAsync(DocumentOf<ReleaseWorkspace>(sender)).ConfigureAwait(true);

    private async void OnSubmitRelease(object? sender, RoutedEventArgs e) =>
        await shell.SubmitReleaseAsync(DocumentOf<ReleaseWorkspace>(sender)).ConfigureAwait(true);

    private async void OnObserveRelease(object? sender, RoutedEventArgs e) =>
        await shell.ObserveReleaseAsync(DocumentOf<ReleaseWorkspace>(sender)).ConfigureAwait(true);

    private async void OnPreviewReleaseRecovery(object? sender, RoutedEventArgs e) =>
        await shell.PreviewReleaseRecoveryAsync(DocumentOf<ReleaseWorkspace>(sender)).ConfigureAwait(true);

    private async void OnResumeRelease(object? sender, RoutedEventArgs e) =>
        await shell.ResumeReleaseAsync(DocumentOf<ReleaseWorkspace>(sender)).ConfigureAwait(true);

    private async void OnReconcileRelease(object? sender, RoutedEventArgs e) =>
        await shell.ReconcileReleaseAsync(DocumentOf<ReleaseWorkspace>(sender)).ConfigureAwait(true);

    private void OnAcceptCandidate(object? sender, RoutedEventArgs e)
    {
        if (DocumentOf<ReleaseWorkspace>(sender) is ReleaseWorkspace workspace)
        {
            if (workspace.Selected is { IsHistorical: true })
            {
                shell.Status = "The operator retired this edition. Its recorded evidence is available from the destination row.";
            }
            else if (workspace.Selected?.ReleaseId is string release)
            {
                _ = shell.OpenReviewAsync(release);
            }
            else
            {
                shell.Status = "Select a destination with a recorded candidate first.";
            }
        }
    }

    /// <summary>The open document's request: the composer sends the assignment, the review workspace the review, the release workspace the submission.</summary>
    private void OnPrimarySend(object? sender, RoutedEventArgs e)
    {
        switch (shell.SelectedDocument)
        {
            case AssignmentComposer:
                OnSubmitAssignment(null, e);
                break;
            case ReviewWorkspace:
                OnSubmitReview(null, e);
                break;
            case ReleaseWorkspace:
                OnSubmitRelease(null, e);
                break;
            case LivingDocumentsWorkspace:
                OnSubmitDocumentReview(null, e);
                break;
            default:
                shell.Status = "The open document has nothing to send.";
                break;
        }
    }

    /// <summary>The open document's second request: the review workspace sends the acceptance, the release workspace observes.</summary>
    private void OnSecondarySend(object? sender, RoutedEventArgs e)
    {
        switch (shell.SelectedDocument)
        {
            case ReviewWorkspace:
                OnSubmitAcceptance(null, e);
                break;
            case ReleaseWorkspace:
                OnObserveRelease(null, e);
                break;
            default:
                shell.Status = "The open document has no second request.";
                break;
        }
    }

    /// <summary>The document a handler acts on: the sender's data context when it is inside that document, else the selected document.</summary>
    private async Task OpenAndFocusAsync(Task operation)
    {
        await operation.ConfigureAwait(true);
        FocusDocument();
    }

    private T? DocumentOf<T>(object? sender) where T : Document => (sender as Control)?.DataContext as T ?? shell.SelectedDocument as T;

    private void OnFocusOpen(object? sender, RoutedEventArgs e) => FocusOpenEstate();

    private void FocusOpenEstate()
    {
        shell.ShowOpenEstate();
        // The path box joins the visual tree when the picker's scroll template is laid out.
        UpdateLayout();
        FocusRegion(EstatePathBox);
        EstatePathBox.BringIntoView();
    }

    private void OnRefresh(object? sender, RoutedEventArgs e) => _ = shell.RefreshAsync();

    private async void OnStartRuntime(object? sender, RoutedEventArgs e) => await shell.StartRuntimeAsync().ConfigureAwait(true);

    private async void OnStopRuntime(object? sender, RoutedEventArgs e) => await shell.StopRuntimeAsync().ConfigureAwait(true);

    private async void OnInstallPlan(object? sender, RoutedEventArgs e) => await shell.ShowInstallPlanAsync().ConfigureAwait(true);

    private void OnToggleLeft(object? sender, RoutedEventArgs e) => shell.ToggleLeft();

    private void OnToggleRight(object? sender, RoutedEventArgs e) => shell.ToggleRight();

    private void OnToggleBottom(object? sender, RoutedEventArgs e) => shell.ToggleBottom();

    private void OnResetLayout(object? sender, RoutedEventArgs e) => shell.ResetLayout();

    private void OnDocumentTabsTemplateApplied(object? sender, TemplateAppliedEventArgs e)
    {
        if (e.NameScope.Find<ScrollViewer>("DocumentTabScroll") is not ScrollViewer scroll ||
            e.NameScope.Find<Button>("PreviousDocumentTab") is not Button previous ||
            e.NameScope.Find<Button>("NextDocumentTab") is not Button next)
        {
            return;
        }

        documentTabScroll = scroll;
        scroll.AddHandler(PointerWheelChangedEvent, OnDocumentTabWheel, RoutingStrategies.Tunnel);
        scroll.ScrollChanged += (_, change) =>
        {
            previous.IsEnabled = scroll.Offset.X > 0;
            next.IsEnabled = scroll.Offset.X < scroll.ScrollBarMaximum.X;
            if (change.ViewportDelta.X != 0)
            {
                Dispatcher.UIThread.Post(RevealSelectedDocumentTab, DispatcherPriority.Loaded);
            }
        };
    }

    private void RevealSelectedDocumentTab()
    {
        if (DocumentTabs.SelectedIndex >= 0 && DocumentTabs.ContainerFromIndex(DocumentTabs.SelectedIndex) is TabItem tab)
        {
            tab.BringIntoView();
        }
    }

    private static void OnDocumentTabWheel(object? sender, PointerWheelEventArgs e)
    {
        // The scroll viewer handles horizontal trackpad input. A vertical mouse wheel can also move along this row.
        if (sender is ScrollViewer scroll && scroll.ScrollBarMaximum.X > 0 && e.Delta.X == 0 && e.Delta.Y != 0)
        {
            scroll.Offset = new Vector(scroll.Offset.X - e.Delta.Y * 48, 0);
            e.Handled = true;
        }
    }

    private void OnScrollToPreviousTab(object? sender, RoutedEventArgs e) => ScrollDocumentTabs(towardEnd: false);

    private void OnScrollToNextTab(object? sender, RoutedEventArgs e) => ScrollDocumentTabs(towardEnd: true);

    private void ScrollDocumentTabs(bool towardEnd)
    {
        if (documentTabScroll is not ScrollViewer scroll)
        {
            return;
        }

        IEnumerable<TabItem> tabs = DocumentTabs.GetRealizedContainers().OfType<TabItem>();
        foreach (TabItem tab in towardEnd ? tabs : tabs.Reverse())
        {
            if (tab.TranslatePoint(default, scroll) is Point start &&
                (towardEnd ? start.X + tab.Bounds.Width > scroll.Viewport.Width : start.X < 0))
            {
                tab.BringIntoView();
                return;
            }
        }
    }

    /// <summary>A tab's own close control closes that tab, whichever tab is open.</summary>
    private void OnCloseTab(object? sender, RoutedEventArgs e)
    {
        if ((sender as Control)?.DataContext is Document document)
        {
            e.Handled = true;
            CloseTab(document);
        }
    }

    private void OnCloseOpenTab(object? sender, RoutedEventArgs e) => CloseOpenTab();

    /// <summary>Cmd+W (Ctrl+W elsewhere) closes the open tab; with none open it does nothing.</summary>
    private void CloseOpenTab()
    {
        if (shell.SelectedDocument is Document document)
        {
            CloseTab(document);
        }
    }

    /// <summary>
    /// Closes a tab; the keyboard stays in the documents while one is open, also when the closed tab's own control had it, and returns to
    /// the navigation once none is.
    /// </summary>
    private void CloseTab(Document document)
    {
        shell.Close(document);
        if (shell.Documents.Count == 0)
        {
            FocusRegion(Navigation, NavigationMethod.Tab);
            return;
        }

        // Closing can move every following header. Lay out the remaining tabs before scrolling to the selection.
        DocumentTabs.UpdateLayout();
        // Show the focus adorner on the new target even when the close came from a pointer click.
        FocusRegion(DocumentTabs, NavigationMethod.Tab);
        RevealSelectedDocumentTab();
    }

    /// <summary>From 0.9.7 (FIX-205) the record box keeps 300 units in a wide window and 200 in a narrow one, leaving the context beside it room.</summary>
    private void OnTargetBarSized(object? sender, SizeChangedEventArgs e) => RecordIdBox.Width = e.NewSize.Width < 1000 ? 200 : 300;

    /// <summary>The acting line is a Tab stop: focused, it shows its whole text in the inspector, where a shortened line keeps nothing back.</summary>
    private void OnActingTextFocused(object? sender, FocusChangedEventArgs e) => shell.InspectActing();

    private void OnFocusNavigation(object? sender, RoutedEventArgs e) => FocusRegion(Navigation);

    private void OnFocusDocuments(object? sender, RoutedEventArgs e) => FocusRegion(DocumentTabs);

    private void OnFocusInspector(object? sender, RoutedEventArgs e) => FocusRegion(InspectorText);

    private void OnFocusActivity(object? sender, RoutedEventArgs e) => FocusRegion(ActivityList);
}
