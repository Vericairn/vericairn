// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net.Http;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Presentation;
using Vericairn.Sdk;

namespace Vericairn.Workbench;

public sealed partial class ShellViewModel
{
    private CancellationTokenSource? currentRequest;
    private bool isBusy;
    private bool actingRefreshPending;
    private string requestState = "idle";
    private ClientFailure? lastFailure;
    private readonly List<string> uncertainOutcomes = [];
    private readonly Dictionary<(object? Target, string Kind, string Identity), ClientFailure> uncertainDrafts = [];

    /// <summary>Whether an application command is waiting for the runtime. Editing and cancellation remain available.</summary>
    public bool IsBusy { get => isBusy; private set { if (Set(ref isBusy, value)) { RefreshCommand.NotifyCanExecuteChanged(); CancelCommand.NotifyCanExecuteChanged(); } } }

    /// <summary>idle, busy, cancelled, timed-out, unavailable or refused; separate from the runtime's last observed state.</summary>
    public string RequestState { get => requestState; private set => Set(ref requestState, value); }

    /// <summary>The last interrupted observation, retaining its cause and whether an effect is uncertain.</summary>
    public ClientFailure? LastFailure { get => lastFailure; private set => Set(ref lastFailure, value); }

    private string progressPollFailure = string.Empty;

    /// <summary>The most recent failed progress poll's explanation beside the retained refusal.</summary>
    public string ProgressPollFailure { get => progressPollFailure; private set => Set(ref progressPollFailure, value); }

    /// <summary>Persistent uncertainty from this session. A successful read never silently clears an unknown effect.</summary>
    public string UncertaintyNotice => string.Join("\n", uncertainOutcomes);

    /// <summary>Whether an effect still needs reconciliation.</summary>
    public bool HasUncertainOutcomes => uncertainOutcomes.Count != 0;

    /// <summary>The active application command, including commands started by selection or keyboard events.</summary>
    public Task PendingOperation { get; private set; } = Task.CompletedTask;

    /// <summary>Refreshes through the asynchronous API and is disabled while another command is running.</summary>
    public AsyncCommand RefreshCommand { get; }

    /// <summary>Cancels the current observation. This never claims to undo a runtime effect.</summary>
    public AsyncCommand CancelCommand { get; }

    /// <summary>Requests cancellation of the active application command.</summary>
    public void CancelCurrentRequest() => currentRequest?.Cancel();

    /// <summary>From 0.9.5 (FIX-164): an exception a command did not expect is shown in the status line and logged; Workbench stays open.</summary>
    private void Unexpected(Exception exception)
    {
        Status = $"The last command stopped on an unexpected error ({exception.GetType().Name}): {exception.Message}";
        Log($"unexpected {exception.GetType().Name}: {exception.Message}");
    }

    /// <summary>The failures a command catches and names in the status; any other error leaves the command.</summary>
    private static bool StopsCommand(Exception exception) =>
        exception is OperationCanceledException or TimeoutException or HttpRequestException or IOException or UnauthorizedAccessException or InvalidOperationException or JsonException or ArgumentException;

    private Task<bool> RunCommandAsync(string label, Func<CancellationToken, Task> action, CancellationToken cancellationToken = default) =>
        RunCommandAsync(label, action, null, cancellationToken);

    /// <summary>A command whose own handler also sees a failure the command caught, after the status names it.</summary>
    private Task<bool> RunCommandAsync(string label, Func<CancellationToken, Task> action, Action<ClientFailure>? stopped,
        CancellationToken cancellationToken, bool publishStatus = true) =>
        RunCommandAsync<bool>(label, async token => { await action(token).ConfigureAwait(true); return true; }, stopped, cancellationToken, publishStatus);

    private Task<T?> RunCommandAsync<T>(string label, Func<CancellationToken, Task<T>> action, CancellationToken cancellationToken = default) =>
        RunCommandAsync<T>(label, action, null, cancellationToken);

    private Task<T?> RunCommandAsync<T>(string label, Func<CancellationToken, Task<T>> action, Action<ClientFailure>? stopped,
        CancellationToken cancellationToken, bool publishStatus = true)
    {
        if (IsBusy) return Task.FromResult<T?>(default);
        var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        currentRequest = source;
        IsBusy = true;
        RequestState = "busy";
        LastFailure = null;
        if (publishStatus) Status = label + "…";
        Task<T?> pending = ExecuteAsync();
        PendingOperation = pending;
        return pending;

        async Task<T?> ExecuteAsync()
        {
            try
            {
                source.Token.ThrowIfCancellationRequested();
                return await action(source.Token).ConfigureAwait(true);
            }
            catch (Exception exception) when (StopsCommand(exception))
            {
                ClientFailure failure = ClientFailure.FromException(exception) ?? new("unavailable", "The runtime did not answer: " + exception.Message, false, 1);
                LastFailure = failure;
                if (failure.Code == ConnectionStates.Unavailable && connection is PairedEstateConnection paired)
                {
                    paired.Unavailable();
                    Raise(nameof(RuntimeMode));
                    Raise(nameof(RuntimeLabel));
                }
                RequestState = failure.Code;
                if (publishStatus) Status = failure.Message;
                stopped?.Invoke(failure);
                Freshness = "cached";
                foreach (HandoffDocument page in Documents.OfType<HandoffDocument>()) page.Unavailable();
                InvalidateCompanions();
                if (failure.OutcomeUnknown)
                {
                    uncertainOutcomes.Add(EstateName + ": " + label + ". " + failure.Message);
                    Raise(nameof(UncertaintyNotice));
                    Raise(nameof(HasUncertainOutcomes));
                }
                Log(label + ": " + failure.Message);
                return default;
            }
            finally
            {
                while (actingRefreshPending)
                {
                    actingRefreshPending = false;
                    // Renew the acting line even when the command's own read was canceled.
                    try { await DescribeActingAsync(CancellationToken.None).ConfigureAwait(true); }
                    catch (Exception exception) when (ReviewWorkspace.IsReadFailure(exception))
                    {
                        Log("Read acting principal: " + (ClientFailure.FromException(exception)?.Message ?? exception.Message));
                    }
                }

                currentRequest = null;
                source.Dispose();
                if (RequestState == "busy") RequestState = "idle";
                IsBusy = false;
                // From 0.9.7 (FIX-205) the picker's visibility is announced with the estate, so the window never shows one without the other.
                Raise(nameof(HasEstate));
                Raise(nameof(ShowEstatePicker));
            }
        }
    }

    private Task<bool> SelectRegionAsync(Region region) => RunCommandAsync("Open " + region.Name, token => ShowRegionAsync(region, token));

    private Task<bool> RefreshActingAsync() => RunCommandAsync("Read acting principal", ReadActingAsync);

    private async Task ReadActingAsync(CancellationToken token)
    {
        await DescribeActingAsync(token).ConfigureAwait(true);
        await RefreshCommunicationAsync(token).ConfigureAwait(true);
        foreach (HandoffDocument page in Documents.OfType<HandoffDocument>())
            await page.ReadRemoteHandoffsAsync(token).ConfigureAwait(true);
    }

    private Task<bool> RefreshCommunicationCommandAsync() => RunCommandAsync("Read communication settings", token => RefreshCommunicationAsync(token));

    /// <summary>Open Estate through a cancellable application command.</summary>
    public Task OpenEstateAsync(string root, CancellationToken cancellationToken = default) =>
        RunCommandAsync("Open Estate", token => OpenEstateCoreAsync(root, token), failure => EstateOpenStopped(root, failure), cancellationToken);

    /// <summary>Open a connection already paired on this machine.</summary>
    public Task OpenPairedEstateAsync(string id, CancellationToken cancellationToken = default) =>
        RunCommandAsync("Open paired estate", token => OpenPairedEstateCoreAsync(id, token), cancellationToken);

    /// <summary>Refresh through a cancellable application command.</summary>
    public Task RefreshAsync() => RefreshAsync(CancellationToken.None);

    /// <summary>Refresh with caller cancellation.</summary>
    public Task RefreshAsync(CancellationToken cancellationToken) => RunCommandAsync("Refresh", token => RefreshCoreAsync(cancellationToken: token), cancellationToken);

    /// <summary>Start Runtime through a cancellable application command.</summary>
    public Task StartRuntimeAsync() => StartRuntimeAsync(CancellationToken.None);

    /// <summary>Start Runtime with caller cancellation.</summary>
    public Task StartRuntimeAsync(CancellationToken cancellationToken) => RunCommandAsync("Start Runtime", StartRuntimeCoreAsync, cancellationToken);

    /// <summary>Stop Runtime through a cancellable application command.</summary>
    public Task StopRuntimeAsync() => StopRuntimeAsync(CancellationToken.None);

    /// <summary>Stop Runtime with caller cancellation.</summary>
    public Task StopRuntimeAsync(CancellationToken cancellationToken) => RunCommandAsync("Stop Runtime", token => StopRuntimeCoreAsync(token), cancellationToken);

    /// <summary>Show Install Plan through a cancellable application command.</summary>
    public Task ShowInstallPlanAsync() => ShowInstallPlanAsync(CancellationToken.None);

    /// <summary>Show Install Plan with caller cancellation.</summary>
    public Task ShowInstallPlanAsync(CancellationToken cancellationToken) => RunCommandAsync("Show Install Plan", token => ShowInstallPlanCoreAsync(token), cancellationToken);

    /// <summary>Install Runtime through a cancellable application command.</summary>
    public Task InstallRuntimeAsync() => InstallRuntimeAsync(CancellationToken.None);

    /// <summary>Install Runtime with caller cancellation.</summary>
    public Task InstallRuntimeAsync(CancellationToken cancellationToken) => RunCommandAsync("Install Runtime", token => InstallRuntimeCoreAsync(token), cancellationToken);

    /// <summary>Uninstall Runtime through a cancellable application command.</summary>
    public Task UninstallRuntimeAsync() => UninstallRuntimeAsync(CancellationToken.None);

    /// <summary>Uninstall Runtime with caller cancellation.</summary>
    public Task UninstallRuntimeAsync(CancellationToken cancellationToken) => RunCommandAsync("Uninstall Runtime", token => UninstallRuntimeCoreAsync(token), cancellationToken);

    /// <summary>Open Runtime through a cancellable application command.</summary>
    public Task<RuntimeDocument?> OpenRuntimeAsync() => OpenRuntimeAsync(CancellationToken.None);

    /// <summary>Open Runtime with caller cancellation.</summary>
    public Task<RuntimeDocument?> OpenRuntimeAsync(CancellationToken cancellationToken) => RunCommandAsync("Open Runtime", token => OpenRuntimeCoreAsync(token), cancellationToken);

    /// <summary>Open Progress through a cancellable application command.</summary>
    public Task<ProgressDocument?> OpenProgressAsync() => OpenProgressAsync(CancellationToken.None);

    /// <summary>Open Progress with caller cancellation.</summary>
    public Task<ProgressDocument?> OpenProgressAsync(CancellationToken cancellationToken) => RunCommandAsync("Open Progress", token => OpenProgressCoreAsync(token), cancellationToken);

    /// <summary>Refresh Progress through a cancellable application command.</summary>
    public Task RefreshProgressAsync() => RefreshProgressAsync(CancellationToken.None);

    /// <summary>Refresh Progress with caller cancellation while an existing refusal retains its notice and focus.</summary>
    public Task RefreshProgressAsync(CancellationToken cancellationToken) =>
        RunCommandAsync("Refresh Progress", async token =>
        {
            try
            {
                await RefreshProgressCoreAsync(token).ConfigureAwait(true);
            }
            catch (Exception exception) when (!StopsCommand(exception))
            {
                // An error the command does not catch ends the poll too, and an earlier poll's reason must not outlive it.
                ProgressPollFailure = string.Empty;
                throw;
            }
        }, failure =>
        {
            if (StatusIsRefusal) ProgressPollFailure = "Progress refresh stopped. " + failure.Message;
        }, cancellationToken, publishStatus: !StatusIsRefusal);

    /// <summary>Open Handoff through a cancellable application command.</summary>
    public Task<HandoffDocument?> OpenHandoffAsync() => OpenHandoffAsync(CancellationToken.None);

    /// <summary>Open Handoff with caller cancellation.</summary>
    public Task<HandoffDocument?> OpenHandoffAsync(CancellationToken cancellationToken) => RunCommandAsync("Open Handoff", token => OpenHandoffCoreAsync(token), cancellationToken);

    /// <summary>Observe Estate through a cancellable application command.</summary>
    public Task ObserveEstateAsync() => ObserveEstateAsync(CancellationToken.None);

    /// <summary>Observe Estate with caller cancellation.</summary>
    public Task ObserveEstateAsync(CancellationToken cancellationToken) => RunCommandAsync("Observe Estate", token => ObserveEstateCoreAsync(token), cancellationToken);

    /// <summary>Open Goals through a cancellable application command.</summary>
    public Task<GoalsWorkspace?> OpenGoalsAsync(string? goal = null, CancellationToken cancellationToken = default) => RunCommandAsync("Open Goals", token => OpenGoalsCoreAsync(goal, token), cancellationToken);

    /// <summary>Open Living Documents through a cancellable application command.</summary>
    public Task<LivingDocumentsWorkspace?> OpenLivingDocumentsAsync() => OpenLivingDocumentsAsync(CancellationToken.None);

    /// <summary>Open Living Documents with caller cancellation.</summary>
    public Task<LivingDocumentsWorkspace?> OpenLivingDocumentsAsync(CancellationToken cancellationToken) => RunCommandAsync("Open Living Documents", token => OpenLivingDocumentsCoreAsync(token), cancellationToken);

    /// <summary>Open Release through a cancellable application command.</summary>
    public Task<ReleaseWorkspace?> OpenReleaseAsync() => OpenReleaseAsync(CancellationToken.None);

    /// <summary>Open Release with caller cancellation.</summary>
    public Task<ReleaseWorkspace?> OpenReleaseAsync(CancellationToken cancellationToken) => RunCommandAsync("Open Release", token => OpenReleaseCoreAsync(token), cancellationToken);

    /// <summary>Open Attention through a cancellable application command.</summary>
    public Task OpenAttentionAsync(AttentionItem item, CancellationToken cancellationToken = default) => RunCommandAsync("Open Attention", token => OpenAttentionCoreAsync(item, token), cancellationToken);

    /// <summary>Open Work Order through a cancellable application command.</summary>
    public Task OpenWorkOrderAsync(string keyOrId, CancellationToken cancellationToken = default) => RunCommandAsync("Open Work Order", token => OpenWorkOrderCoreAsync(keyOrId, token), cancellationToken);

    /// <summary>Open Assignment through a cancellable application command.</summary>
    public Task<AssignmentDocument?> OpenAssignmentAsync(string assignmentId, CancellationToken cancellationToken = default) => RunCommandAsync("Open Assignment", token => OpenAssignmentCoreAsync(assignmentId, token), cancellationToken);

    /// <summary>Open Composer through a cancellable application command.</summary>
    public Task<AssignmentComposer?> OpenComposerAsync(string workOrderKey, CancellationToken cancellationToken = default) => RunCommandAsync("Open Composer", token => OpenComposerCoreAsync(workOrderKey, token), cancellationToken);

    /// <summary>Open Review through a cancellable application command.</summary>
    public Task<ReviewWorkspace?> OpenReviewAsync(string recordId, CancellationToken cancellationToken = default) => RunCommandAsync("Open Review", token => OpenReviewCoreAsync(recordId, token), cancellationToken);

    /// <summary>Open Products through a cancellable application command.</summary>
    public Task OpenProductsAsync() => OpenProductsAsync(CancellationToken.None);

    /// <summary>Open Products with caller cancellation.</summary>
    public Task OpenProductsAsync(CancellationToken cancellationToken) => RunCommandAsync("Open Products", token => OpenProductsCoreAsync(token), cancellationToken);

    /// <summary>Open Comparison through a cancellable application command.</summary>
    public Task OpenComparisonAsync(string rightId, string? leftId = null, CancellationToken cancellationToken = default) => RunCommandAsync("Open Comparison", token => OpenComparisonCoreAsync(rightId, leftId, token), cancellationToken);

    /// <summary>Open Record through a cancellable application command.</summary>
    public Task OpenRecordAsync(string id, CancellationToken cancellationToken = default) => RunCommandAsync("Open Record", token => OpenRecordCoreAsync(id, token), cancellationToken);

    /// <summary>Open Communication through a cancellable application command.</summary>
    public Task<CommunicationDocument?> OpenCommunicationAsync() => OpenCommunicationAsync(CancellationToken.None);

    /// <summary>Open Communication with caller cancellation.</summary>
    public Task<CommunicationDocument?> OpenCommunicationAsync(CancellationToken cancellationToken) => RunCommandAsync("Open Communication", token => OpenCommunicationCoreAsync(token), cancellationToken);

    private Task DocumentCommandAsync(Document? page, string label, Func<CancellationToken, Task> action, bool refresh = true,
        bool submission = false, bool signs = false, bool followPresence = true, Func<bool>? refreshWhenWritten = null,
        CancellationToken cancellationToken = default)
    {
        if (page is null) return Task.CompletedTask;
        return RunCommandAsync(label, async token =>
        {
            if (submission && page.UncertainEffect is ClientFailure unresolved)
            {
                LastFailure = unresolved;
                RequestState = unresolved.Code;
                Status = unresolved.Message;
                return;
            }
            try
            {
                if (followPresence) await WithPresenceAsync(submission || signs ? Api : null, action, token).ConfigureAwait(true);
                else await action(token).ConfigureAwait(true);
            }
            catch (Exception exception) when (ClientFailure.FromException(exception) is ClientFailure)
            {
                ClientFailure failure = ClientFailure.FromException(exception)!;
                if (failure.OutcomeUnknown)
                {
                    page.UncertainEffect = failure;
                    if (page.IsBoundDraft) uncertainDrafts[DraftIdentity(page)] = failure;
                }
                switch (page)
                {
                    case AssignmentComposer composer: composer.ShowNotice(composer.UncertainEffect is not null ? composer.UncertainNotice : failure.Message); break;
                    case ReviewWorkspace review: review.ShowNotice(review.UncertainEffect is not null ? review.UncertainNotice : failure.Message); break;
                    case ReleaseWorkspace release: release.Status = failure.Message; break;
                    case LivingDocumentsWorkspace document: document.Status = failure.Message; break;
                    case CommunicationDocument communicationPage: communicationPage.Note = failure.Message; break;
                    case OperatorActDocument act: act.Note = failure.Message; break;
                }
                throw;
            }
            string outcome = page switch
            {
                AssignmentComposer composer => composer.Status,
                ReviewWorkspace review => review.Status,
                ReleaseWorkspace release => release.Status,
                LivingDocumentsWorkspace document => document.Status,
                CommunicationDocument communicationPage => communicationPage.Note,
                HandoffDocument handoff => handoff.Note,
                OperatorActDocument act => act.Note,
                _ => string.Empty,
            };
            Status = outcome;
            // The assignment and review tabs keep their receipt or refusal in view.
            if (refresh && (refreshWhenWritten?.Invoke() ?? true))
                await RefreshCoreAsync(showRegion: refreshWhenWritten is null, cancellationToken: token).ConfigureAwait(true);
            Status = outcome;
        }, cancellationToken);
    }

    private IEstateApi AvailableApi => Api ?? throw new HttpRequestException("The runtime is unavailable.");

    /// <summary>
    /// The last presence notice of the submission in flight (FIX-124): before an operator action's first prompt, every record it will
    /// sign; at each prompt, "Signature k of n" with what it signs; and how many it signed. Empty when it signs nothing with presence.
    /// </summary>
    public string PresencePrompt { get => presencePrompt; private set => Set(ref presencePrompt, value); }

    private string presencePrompt = string.Empty;

    /// <summary>
    /// Runs a submission while following the runtime's presence notices (FIX-124): each is written to the activity log, a prompt's
    /// "Signature k of n" line to the status, and the last to <see cref="PresencePrompt"/>. A runtime that keeps none is not followed.
    /// From 0.9.4 (CODE-80) a presence session's list is shown from its terms with the runtime's descriptions labeled as its own, the
    /// fingerprint its check's dialog shows is computed here and shown in the status, and so is each signature under the session.
    /// </summary>
    private async Task WithPresenceAsync(IEstateApi? api, Func<CancellationToken, Task> action, CancellationToken token,
        Func<CancellationToken, Task<bool>>? preflight = null)
    {
        long? start = null;
        if (api is not null)
        {
            try
            {
                PresencePromptsResponse head = await api.PresencePromptsAsync(new PresencePromptsRequest(null, 0), token).ConfigureAwait(true);
                start = head.Problem is null ? head.Cursor : null;
            }
            catch (Exception exception) when (exception is not OperationCanceledException || !token.IsCancellationRequested)
            {
                start = null;
            }
        }

        PresencePrompt = string.Empty;
        if (preflight is not null && !await preflight(token).ConfigureAwait(true)) return;
        if (start is not long position)
        {
            await action(token).ConfigureAwait(true);
            return;
        }

        long cursor = position;
        var reader = new PresenceNoticeReader();
        using var following = CancellationTokenSource.CreateLinkedTokenSource(token);
        // A review's preflight ends with the review list. Dispatch before the first presence poll.
        Task? dispatched = preflight is not null ? action(token) : null;
        Task follow = FollowAsync(following.Token);
        try
        {
            await (dispatched ?? action(token)).ConfigureAwait(true);
        }
        finally
        {
            following.Cancel();
            await follow.ConfigureAwait(true);
            try { Show((await api!.PresencePromptsAsync(new PresencePromptsRequest(cursor, 0), CancellationToken.None).ConfigureAwait(true)).Notices); }
            catch (Exception exception) when (exception is not OutOfMemoryException) { }
        }

        async Task FollowAsync(CancellationToken stop)
        {
            while (!stop.IsCancellationRequested)
            {
                PresencePromptsResponse response;
                try { response = await api!.PresencePromptsAsync(new PresencePromptsRequest(cursor, 20), stop).ConfigureAwait(true); }
                catch (Exception exception) when (exception is not OutOfMemoryException) { return; }
                if (response.Problem is not null) return;
                Show(response.Notices);
                // A runtime answers an empty read only after its wait; one that answers at once is not asked again at once.
                if (response.Notices.Count == 0)
                {
                    try { await Task.Delay(TimeSpan.FromMilliseconds(250), stop).ConfigureAwait(true); }
                    catch (OperationCanceledException) { return; }
                }
            }
        }

        // From 0.9.4 (CODE-80) one read's notices are one batch for the reader, which shows a session's list from its terms, computes the
        // fingerprint only from terms an earlier read brought, and names each signature as it is made.
        void Show(IReadOnlyList<PresenceNotice> notices)
        {
            List<PresenceNotice> batch = [.. notices.Where(n => n.Sequence > cursor)];
            if (batch.Count == 0) return;
            cursor = batch[^1].Sequence;
            foreach (PresenceLine shown in reader.Read(batch))
            {
                // Each line keeps its mark: a line the runtime wrote begins with it, and the log and status show it in the runtime's style.
                string[] lines = shown.Text.Split('\n');
                foreach (string line in lines) Log(line);
                if (shown.Status) Status = lines[0];
                PresencePrompt = shown.Text;
            }
        }
    }

    /// <summary>Sends an assignment and refreshes the views, preserving the composer's result.</summary>
    public Task SubmitAssignmentAsync(AssignmentComposer? page, CancellationToken cancellationToken = default)
    {
        if (page is null || IsBusy || (page.UncertainEffect is null && !page.CanSubmit)) return Task.CompletedTask;
        IEstateApi? api = Api;
        string? author = page.OpenedPrincipal;
        AssignmentComposer.Submission submission = page.Capture(author);
        string? lastReceipt = page.WrittenId;
        IEstateConnection? target = page.OpenedConnection;
        string? refusal = null;
        return DocumentCommandAsync(page, "Send assignment for " + page.WorkOrderKey, async token =>
        {
            if (Matches()) await WithPresenceAsync(api, t => Matches() ? page.SendAsync(api!, submission, t) : Task.CompletedTask,
                token).ConfigureAwait(true);
            if (refusal is not null) ShowShellRefusal(refusal);
        }, submission: true, followPresence: false, refreshWhenWritten: () => lastReceipt != page.WrittenId, cancellationToken: cancellationToken);

        bool Matches()
        {
            refusal = DraftMismatch(page, target, api, author);
            if (refusal is null) return true;
            page.ShowNotice(refusal);
            return false;
        }
    }

    /// <summary>Sends a review after rechecking its pinned subject.</summary>
    public Task SubmitReviewAsync(ReviewWorkspace? page, CancellationToken cancellationToken = default) =>
        SubmitReviewDraftAsync(page, "review", cancellationToken);

    /// <summary>Sends an acceptance after rechecking its pinned subject.</summary>
    public Task SubmitAcceptanceAsync(ReviewWorkspace? page, CancellationToken cancellationToken = default) =>
        SubmitReviewDraftAsync(page, "acceptance", cancellationToken);

    private Task SubmitReviewDraftAsync(ReviewWorkspace? page, string type, CancellationToken cancellationToken)
    {
        if (page is null || IsBusy || (page.UncertainEffect is null && !page.CanSend(type))) return Task.CompletedTask;
        IEstateApi? api = Api;
        ReviewWorkspace.Submission? submission = api is null ? null : page.Capture(api, type);
        string? lastReceipt = page.WrittenId;
        string? mismatch = null;
        return DocumentCommandAsync(page, "Send " + type, async token =>
        {
            if (Matches())
                await WithPresenceAsync(api, t => Matches() ? page.SendAsync(submission!, t) : Task.CompletedTask,
                    token, t => page.CheckSubmissionAsync(submission!, t)).ConfigureAwait(true);
            if (mismatch is not null)
            {
                page.ShowNotice(mismatch);
                ShowShellRefusal(mismatch);
            }
        }, submission: true, followPresence: false, refreshWhenWritten: () => lastReceipt != page.WrittenId, cancellationToken: cancellationToken);

        bool Matches()
        {
            mismatch = DraftMismatch(page, submission?.Connection, api, submission?.Record.By);
            return mismatch is null;
        }
    }

    private string? DraftMismatch(Document page, IEstateConnection? target, IEstateApi? api, string? author)
    {
        string? currentAuthor = ActingPrincipalId;
        IEstateApi? currentApi = Api;
        if (target is not null && ReferenceEquals(target, connection) && api is not null && ReferenceEquals(api, currentApi)
            && Equals(page.OpenedRuntime, RuntimeIdentity(connection, api))
            && (author ?? string.Empty) == (currentAuthor ?? string.Empty)) return null;
        string openedRuntime = page.OpenedConnection?.Root ?? "no runtime";
        string currentRuntime = connection is null ? "unavailable"
            : currentApi is null ? $"{connection.Root} (unavailable)" : connection.Root;
        string openedAs = page.OpenedPrincipalName ?? ActingName(page.OpenedPrincipal);
        string currentAs = ActingName(currentAuthor);
        string kept = page.UncertainEffect is null ? "Your draft is kept and nothing was sent." : "Your draft is kept.";
        if (openedRuntime == currentRuntime && openedAs == currentAs && page.OpenedPrincipal == currentAuthor)
            return $"The runtime at {openedRuntime} was started or connected again since this tab was opened as {openedAs}. Open the subject again. {kept}";
        return $"This tab was opened over {openedRuntime} as {openedAs}. The current runtime is {currentRuntime} and the acting principal is {currentAs}. Return to the intended runtime, select the intended principal and reopen the subject. {kept}";
    }

    /// <summary>Rechecks a prepared subject without sending its draft.</summary>
    public Task CheckPreparedAsync(ReviewWorkspace? page, CancellationToken cancellationToken = default) =>
        RunCommandAsync("Check prepared subject", async token =>
        {
            if (page is null) return;
            IEstateApi? api = Api;
            string? mismatch = DraftMismatch(page, page.OpenedConnection, api, page.ActingPrincipal);
            if (mismatch is not null)
            {
                if (page.UncertainEffect is not null)
                {
                    page.ShowCheckResult(mismatch);
                    Status = string.Empty;
                }
                else
                {
                    page.ShowNotice(mismatch);
                    ShowShellRefusal(mismatch);
                }

                return;
            }

            await page.CheckPreparedAsync(api!, token).ConfigureAwait(true);
            Status = page.UncertainEffect is null ? page.PreparedState : string.Empty;
        }, cancellationToken);

    /// <summary>Checks a release form without submitting or requiring signing presence.</summary>
    public Task CheckReleaseAsync(ReleaseWorkspace? page, CancellationToken cancellationToken = default) =>
        DocumentCommandAsync(page, "Check release " + page?.Version, token => page!.CheckAsync(AvailableApi, ActingPrincipalId, token), refresh: false, cancellationToken: cancellationToken);

    /// <summary>Submits a release intent; an interrupted response stays uncertain.</summary>
    public Task SubmitReleaseAsync(ReleaseWorkspace? page, CancellationToken cancellationToken = default) =>
        DocumentCommandAsync(page, "Submit release " + page?.Version, token => page!.SubmitAsync(AvailableApi, ActingPrincipalId, token), cancellationToken: cancellationToken, submission: true);

    /// <summary>
    /// Observes the original release identity; it does not resubmit a release. The command shown earlier is removed here, because the
    /// request can stop before the page's method runs; a request that another command keeps from starting removes nothing.
    /// </summary>
    public Task ObserveReleaseAsync(ReleaseWorkspace? page, CancellationToken cancellationToken = default)
    {
        if (!IsBusy) page?.ClearPublication();
        return DocumentCommandAsync(page, "Observe release " + page?.Version, token => page!.ObserveAsync(AvailableApi, ActingPrincipalId, token), cancellationToken: cancellationToken, signs: true);
    }

    /// <summary>Opens the selected release recovery's exact rendering without writing or dispatching.</summary>
    public Task PreviewReleaseRecoveryAsync(ReleaseWorkspace? page, CancellationToken cancellationToken = default) =>
        DocumentCommandAsync(page, "Read exact release recovery", async token =>
        {
            string? by = ActingPrincipalId;
            (DeviceRequestSigner? signer, string? restriction) = HeldPreviewAccess(by);
            page!.ClearRecoveryPreview();
            page.Status = restriction ?? string.Empty;
            if (restriction is not null) return;

            IEstateApi api = AvailableApi;
            using VericairnClient? signed = api is VericairnClient runtime && signer is not null
                ? DaemonConnection.Signing(runtime, signer) : null;
            await page.PreviewRecoveryAsync(signed ?? api, by, token).ConfigureAwait(true);
        }, refresh: false, cancellationToken: cancellationToken);

    /// <summary>Submits one checked resume request to the local runtime.</summary>
    public Task ResumeReleaseAsync(ReleaseWorkspace? page, CancellationToken cancellationToken = default) =>
        DocumentCommandAsync(page, "Resume approved release", token => page!.ResumeReleaseAsync(AvailableApi, ActingPrincipalId, token),
            cancellationToken: cancellationToken, signs: true);

    /// <summary>Reconciles the original provider identity of the selected release.</summary>
    public Task ReconcileReleaseAsync(ReleaseWorkspace? page, CancellationToken cancellationToken = default) =>
        DocumentCommandAsync(page, "Reconcile the original release", token => page!.ReconcileReleaseAsync(AvailableApi, ActingPrincipalId, token),
            cancellationToken: cancellationToken, signs: true);

    /// <summary>Submits a living document's review through the runtime.</summary>
    public Task SubmitDocumentReviewAsync(LivingDocumentsWorkspace? page, CancellationToken cancellationToken = default) =>
        DocumentCommandAsync(page, "Review document", token => page!.SubmitAsync(AvailableApi, ActingPrincipalId, token), cancellationToken: cancellationToken, submission: true);

    /// <summary>Reads communication settings without changing a profile.</summary>
    public Task RefreshCommunicationDocumentAsync(CommunicationDocument? page, CancellationToken cancellationToken = default) =>
        DocumentCommandAsync(page, "Read communication settings", token => page!.RefreshAsync(token), false, cancellationToken: cancellationToken);

    /// <summary>Saves the profile draft with its expected prior revision.</summary>
    public Task SaveCommunicationAsync(CommunicationDocument? page, CancellationToken cancellationToken = default) =>
        DocumentCommandAsync(page, "Save communication settings", token => page!.SaveAsync(token), false, cancellationToken: cancellationToken, submission: true);

    /// <summary>Resets the profile to inheritance.</summary>
    public Task ResetCommunicationAsync(CommunicationDocument? page, CancellationToken cancellationToken = default) =>
        DocumentCommandAsync(page, "Reset communication settings", token => page!.ResetAsync(token), false, cancellationToken: cancellationToken, submission: true);

    /// <summary>Prepares a hand-over while retaining the previous package until a complete response arrives.</summary>
    public Task PrepareHandoffAsync(HandoffDocument? page, CancellationToken cancellationToken = default) =>
        DocumentCommandAsync(page, "Prepare hand-over", token => page!.PrepareAsync(token), false, cancellationToken: cancellationToken);

    /// <summary>Refreshes handoffs prepared for the acting person in Remote.</summary>
    public Task ReadRemoteHandoffsAsync(HandoffDocument? page, CancellationToken cancellationToken = default) =>
        DocumentCommandAsync(page, "Refresh handoffs from Remote", token => page!.ReadRemoteHandoffsAsync(token), false, cancellationToken: cancellationToken);

    /// <summary>Opens the selected Remote handoff at its retained context.</summary>
    public Task OpenRemoteHandoffAsync(HandoffDocument? page, CancellationToken cancellationToken = default) =>
        DocumentCommandAsync(page, "Open handoff from Remote", token => page!.OpenRemoteHandoffAsync(token), false, cancellationToken: cancellationToken, submission: true);

    /// <summary>Removes the selected Remote handoff from this runtime.</summary>
    public Task RemoveRemoteHandoffAsync(HandoffDocument? page, CancellationToken cancellationToken = default) =>
        DocumentCommandAsync(page, "Remove handoff from Remote", token => page!.RemoveRemoteHandoffAsync(token), false, cancellationToken: cancellationToken, submission: true);

    /// <summary>Compares the retained package without replacing its original basis.</summary>
    public Task CompareHandoffAsync(HandoffDocument? page, CancellationToken cancellationToken = default) =>
        DocumentCommandAsync(page, "Compare hand-over", token => page!.CompareAsync(token), false, cancellationToken: cancellationToken);

    /// <summary>Reads and validates a saved hand-over through the runtime.</summary>
    public Task LoadHandoffAsync(HandoffDocument? page, string path, CancellationToken cancellationToken = default) =>
        DocumentCommandAsync(page, "Load hand-over", async token =>
            await page!.LoadAsync(await File.ReadAllTextAsync(path, token).ConfigureAwait(true), token).ConfigureAwait(true), false, cancellationToken: cancellationToken);
    /// <summary>Saves the retained package without blocking the UI while writing its bytes.</summary>
    public Task SaveHandoffAsync(HandoffDocument? page, string path, CancellationToken cancellationToken = default) =>
        DocumentCommandAsync(page, "Save hand-over", async token => await page!.SaveAsync(path, token).ConfigureAwait(true), false, cancellationToken: cancellationToken);

}
