// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Net;
using System.Net.Http.Json;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Sdk;

namespace Vericairn.Runtime.Tests;

public sealed class SdkOperationsTests
{
    [Theory]
    [InlineData("transport")]
    [InlineData("response")]
    [InlineData("cancelled")]
    [InlineData("json")]
    [InlineData("io")]
    public void EverySynchronousRequestPreservesTheOriginalException(string kind)
    {
        Exception original = kind switch
        {
            "transport" => new HttpRequestException("connection failed"),
            "response" => new HttpRequestException("runtime refused the request", null, HttpStatusCode.ServiceUnavailable),
            "cancelled" => new TaskCanceledException("legacy timeout"),
            "json" => new JsonException("unreadable response"),
            _ => new IOException("response ended"),
        };
        int calls = 0;
        using var client = Client((_, _) => { calls++; throw original; }, TimeSpan.Zero);
        MethodInfo[] methods = typeof(VericairnClient).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly)
            .Where(method => !method.IsSpecialName && !method.Name.EndsWith("Async", StringComparison.Ordinal) && method.Name != "Dispose").ToArray();
        foreach (MethodInfo method in methods)
        {
            object?[] arguments = method.GetParameters().Select(parameter => parameter.HasDefaultValue ? parameter.DefaultValue :
                parameter.ParameterType == typeof(string) ? (object)"argument" : parameter.ParameterType == typeof(byte[]) ? new byte[] { 1 } : null).ToArray();
            TargetInvocationException reflected = Assert.Throws<TargetInvocationException>(() => method.Invoke(client, arguments));
            Assert.Same(original, reflected.InnerException);
        }
        Assert.Equal(methods.Length, calls);
    }

    [Fact]
    public async Task CheckedChangeClientsSendTheSelectedKeyPushWorktreeAndAuditBaseline()
    {
        string worktree = Path.Combine(Path.GetTempPath(), "linked");
        string baseline = new('a', 40);
        var calls = new List<string>();
        using var client = Client(async (request, token) =>
        {
            Uri address = request.RequestUri!;
            string action = address.Segments[^1];
            using JsonDocument body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            Assert.Equal("tools", body.RootElement.GetProperty("repository").GetString());
            Assert.Equal(action == "push", body.RootElement.TryGetProperty("worktree", out JsonElement checkout));
            if (action == "push") Assert.Equal(worktree, checkout.GetString());
            Assert.Equal(action == "audit", body.RootElement.TryGetProperty("from", out JsonElement from));
            if (action == "audit")
            {
                Assert.Equal(HttpMethod.Post, request.Method);
                Assert.Equal("/v1/changes/audit", address.AbsolutePath);
                Assert.Equal(baseline, from.GetString());
            }
            calls.Add(action);
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = JsonContent.Create(new ChangeResponse("operation", "observed-success", "Recorded.", true), options: ProtocolJson.Options),
            };
        });
        CancellationToken token = TestContext.Current.CancellationToken;
        Assert.True(client.ChangesPush(new("product", "branch", "head", "operator") { Repository = "tools", Worktree = worktree }).Ok);
        Assert.True((await client.ChangesOpenAsync(new("product", "branch", "head", "Title", "Body", "operator") { Repository = "tools" }, token)).Ok);
        Assert.True((await client.ChangesMergeAsync(new("product", "12", "head", "operator") { Repository = "tools" }, token)).Ok);
        var audit = new ChangesAuditRequest("product", "operator") { Repository = "tools", From = baseline };
        Assert.True(client.ChangesAudit(audit).Ok);
        Assert.True((await client.ChangesAuditAsync(audit, token)).Ok);
        Assert.True((await client.ChangesScanAsync(new("product", "operator", "tools"), token)).Ok);
        Assert.Equal(["push", "open", "merge", "audit", "audit", "scan"], calls);
    }

    [Fact]
    public async Task CancellationClientsPostTheExactActionOperatorAndReason()
    {
        var expected = new OperatorAbandonRequest("operator", "operator-record:" + new string('a', 64), "The underlying decision changed.");
        var disposition = new OperatorRecordResponse(expected.Expected, "canceled", "The action was canceled.", true, "Start the next action.");
        int calls = 0;
        using var client = Client(async (request, token) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/v1/operator/unfinished/abandon", request.RequestUri!.AbsolutePath);
            Assert.Equal(expected, await request.Content!.ReadFromJsonAsync<OperatorAbandonRequest>(ProtocolJson.Options, token));
            calls++;
            return Json(disposition);
        });
        CancellationToken cancellation = TestContext.Current.CancellationToken;

        Assert.Equal(disposition, client.OperatorAbandon(expected));
        Assert.Equal(disposition, await client.OperatorAbandonAsync(expected, cancellation));
        Assert.Equal(disposition, new CancellationBoundApi(client, cancellation).OperatorAbandon(expected));
        Assert.Equal(3, calls);
    }

    [Fact]
    public async Task LegacyNullResultsRemainNullWhileAnAsyncWriteWithoutAResultIsUncertain()
    {
        using var client = Client((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("null") }));
        Assert.Null(client.Health());
        Assert.Null(client.Attempt(new("assignment", "contributor", "workspace", "note")));
        Assert.True((await Assert.ThrowsAsync<ClientUnavailableException>(() =>
            client.AttemptAsync(new("assignment", "contributor", "workspace", "note"), TestContext.Current.CancellationToken))).OutcomeUnknown);
    }

    [Fact]
    public async Task ARemoteBacklogFrameCarriesCountsAndTheSafeResumeCursor()
    {
        const string frames = "id: held-cursor\nevent: remote-backlog\ndata: {\"ordinary\":7,\"breakthrough\":512}\n\nid: next-cursor\n\n";
        using var client = Client((_, _) =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent(frames, Encoding.UTF8, EventVocabulary.StreamMediaType),
            };
            response.Headers.Add("Vericairn-Event-Delivery", "remote");
            return Task.FromResult(response);
        });
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TestTiming.HangTimeout);
        await using IAsyncEnumerator<EventStreamItem> stream = client.WatchRemoteNotificationsAsync(null, "person", ["incident", "information"], deadline.Token)
            .GetAsyncEnumerator(deadline.Token);

        Assert.True(await stream.MoveNextAsync());
        Assert.Equal("held-cursor", stream.Current.Cursor);
        Assert.Equal(new RemoteNotificationBacklog(7, 512), stream.Current.NotificationBacklog);
        Assert.Null(stream.Current.Event);
        Assert.False(stream.Current.Reset);
        Assert.True(await stream.MoveNextAsync());
        Assert.Equal("next-cursor", stream.Current.Cursor);
        Assert.Null(stream.Current.NotificationBacklog);
    }

    [Fact]
    public async Task AnAbsentReleaseBasisIsNullAcrossSynchronousAsyncAndBoundClients()
    {
        using var client = Client((request, _) =>
        {
            Assert.Equal("/v1/release-bases/missing", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        Assert.Null(client.ReleaseBasis("missing"));
        Assert.Null(await client.ReleaseBasisAsync("missing", TestContext.Current.CancellationToken));
        Assert.Null(new CancellationBoundApi(client, TestContext.Current.CancellationToken).ReleaseBasis("missing"));
    }

    [Theory]
    [InlineData("kinds")]
    [InlineData("evaluate")]
    [InlineData("access")]
    [InlineData("hash")]
    public async Task PolicyKeysCannotCollideWithNamedReadRoutes(string key)
    {
        using var client = Client((request, _) =>
        {
            Assert.Equal("/v1/estate-policies/" + key + "/view", request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        });
        Assert.Null(client.Policy(key));
        Assert.Null(await client.PolicyAsync(key, TestContext.Current.CancellationToken));
        Assert.Null(new CancellationBoundApi(client, TestContext.Current.CancellationToken).Policy(key));
    }

    [Fact]
    public async Task InterruptedPolicyHashIsAReadWithNoUncertainEffect()
    {
        using var client = Client((request, _) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/v1/estate-policies/hash", request.RequestUri!.AbsolutePath);
            throw new HttpRequestException("The fixture transport is unavailable.");
        });
        var body = new PolicyHashRequest(JsonSerializer.SerializeToElement(new { }));
        ClientUnavailableException failure = await Assert.ThrowsAsync<ClientUnavailableException>(() =>
            client.PolicyHashAsync(body, TestContext.Current.CancellationToken));
        Assert.False(failure.OutcomeUnknown);
        Assert.False(Assert.Throws<ClientUnavailableException>(() =>
            new CancellationBoundApi(client, TestContext.Current.CancellationToken).PolicyHash(body)).OutcomeUnknown);
    }

    [Fact]
    public async Task InterruptedReleaseCheckIsAReadWithNoUncertainEffect()
    {
        using var client = Client((request, _) =>
        {
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("/v1/releases/check", request.RequestUri!.AbsolutePath);
            throw new HttpRequestException("The fixture transport is unavailable.");
        });
        var request = new ReleaseSubmitRequest("product", "1.0.0", null, "principal");
        ClientUnavailableException failure = await Assert.ThrowsAsync<ClientUnavailableException>(() =>
            client.ReleaseCheckAsync(request, TestContext.Current.CancellationToken));
        Assert.False(failure.OutcomeUnknown);
        Assert.False(Assert.Throws<ClientUnavailableException>(() =>
            new CancellationBoundApi(client, TestContext.Current.CancellationToken).ReleaseCheck(request)).OutcomeUnknown);
    }

    [Theory]
    [InlineData("check", false)]
    [InlineData("resume", false)]
    [InlineData("reconcile", false)]
    [InlineData("check", true)]
    [InlineData("resume", true)]
    [InlineData("reconcile", true)]
    public async Task ReleaseRecoveryCannotBecomeAnObservationOnAnOlderRuntime(string mode, bool problemBody)
    {
        const string version = "1.0.0";
        const string repository = "fixture/widget";
        const string by = "operator";
        int records = 0, signatures = 0, dispatches = 0;
        var requests = new List<string>();
        using var client = Client(async (request, cancellationToken) =>
        {
            string path = request.RequestUri!.AbsolutePath;
            requests.Add(path);
            switch (path)
            {
                case "/v1/health":
                    return Json(new HealthResponse(ApiVersion.Current, "0.9.6", by, "fixture", "repository-synced", 3, "now", 1));
                case "/v1/releases/observe":
                    // The old service binds only the ordinary observation fields and records a finished release.
                    Assert.Equal(new LegacyReleaseObservation(version, repository, by),
                        await request.Content!.ReadFromJsonAsync<LegacyReleaseObservation>(ProtocolJson.Options, cancellationToken));
                    records += 2;
                    signatures += 2;
                    return Json(new ReleaseResponse("fixture:widget:v" + version, "candidate", "Candidate recorded.", true));
                case "/v1/releases/submit":
                    dispatches++;
                    return Json(new ReleaseResponse("fixture:widget:v" + version, "started", "Dispatch started.", true));
                default:
                    HttpResponseMessage missing = problemBody
                        ? Json(new Problem("not-found", "No route.", []), HttpStatusCode.NotFound)
                        : new HttpResponseMessage(HttpStatusCode.NotFound);
                    missing.RequestMessage = request;
                    return missing;
            }
        });
        var observation = new ReleaseObserveRequest(version, repository, by)
        {
            PreviewRecovery = mode == "check",
            Resume = mode == "resume" ? "fixture-stop" : null,
            Reconcile = mode == "reconcile",
        };
        CancellationToken cancellation = TestContext.Current.CancellationToken;
        Exception? sync = Record.Exception(() => client.ReleaseObserve(observation));
        Exception? asyncFailure = await Record.ExceptionAsync(() => client.ReleaseObserveAsync(observation, cancellation));
        Exception? bound = Record.Exception(() => new CancellationBoundApi(client, cancellation).ReleaseObserve(observation));

        Assert.Equal(0, records);
        Assert.Equal(0, signatures);
        Assert.Equal(0, dispatches);
        Assert.Equal(3, requests.Count(path => path == "/v1/releases/recover"));
        Assert.All(new[] { sync, asyncFailure, bound }, failure =>
        {
            ClientRefusedException refused = Assert.IsType<ClientRefusedException>(failure);
            Assert.Equal(HttpStatusCode.NotFound, refused.StatusCode);
            Assert.False(refused.OutcomeUnknown);
            Assert.Contains("0.9.6", refused.Message, StringComparison.Ordinal);
            Assert.Contains("vericairn runtime stop", refused.Message, StringComparison.Ordinal);
            Assert.Contains("vericairn runtime start", refused.Message, StringComparison.Ordinal);
        });
    }

    private sealed record LegacyReleaseObservation(string Version, string Repository, string By);

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task ADefiniteRuntimeRefusalIsNeverUnavailableOrUncertain(HttpStatusCode status)
    {
        const string message = "The runtime cannot keep which paired device asks for this write, so it writes nothing.";
        using var client = Client((_, _) => Task.FromResult(Json(new Problem("refused", message, []), status)));
        ClientRefusedException refused = await Assert.ThrowsAsync<ClientRefusedException>(() =>
            client.NewRecordAsync(null!, TestContext.Current.CancellationToken));
        Assert.Equal(status, refused.StatusCode);
        Assert.False(refused.OutcomeUnknown);
        Assert.Equal(new ClientFailure("refused", message, false, 2), ClientFailure.FromException(refused));
        // The synchronous method still exposes HttpClient's exact status exception and message.
        using var response = new HttpResponseMessage(status);
        HttpRequestException original = Assert.Throws<HttpRequestException>(() => response.EnsureSuccessStatusCode());
        HttpRequestException legacy = Assert.Throws<HttpRequestException>(() => client.NewRecord(null!));
        Assert.Equal(original.Message, legacy.Message);
        Assert.Equal(original.StatusCode, legacy.StatusCode);
    }

    [Fact]
    public async Task ATlsRefusalRetainsItsDiagnosticWithoutImplyingAnEffect()
    {
        var original = new HttpRequestException(HttpRequestError.SecureConnectionError, "TLS peer refused", new System.Security.Authentication.AuthenticationException("The certificate was refused."));
        using var client = Client((_, _) => throw original);
        Assert.Same(original, Assert.Throws<HttpRequestException>(() => client.NewRecord(null!)));
        ClientRefusedException refused = await Assert.ThrowsAsync<ClientRefusedException>(() => client.NewRecordAsync(null!, TestContext.Current.CancellationToken));
        Assert.False(refused.OutcomeUnknown);
        Assert.Equal("refused", ClientFailure.FromException(refused)!.Code);
        Assert.DoesNotContain("unknown", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpRequestError.NameResolutionError)]
    [InlineData(HttpRequestError.ConnectionError)]
    public async Task AConnectionThatNeverOpenedHasNoUncertainWrite(HttpRequestError error)
    {
        using var client = Client((_, _) => throw new HttpRequestException(error, "connection failed"));
        Assert.False((await Assert.ThrowsAsync<ClientUnavailableException>(() => client.NewRecordAsync(null!, TestContext.Current.CancellationToken))).OutcomeUnknown);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AStagedOperationBecomesUncertainOnlyWhenItsEffectBegins(bool confirm)
    {
        var prepared = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var proceed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        bool dispatched = false;
        using var stop = new CancellationTokenSource();
        Task<bool> pending = ClientOperation.RunAsync("Pair", async token =>
        {
            prepared.SetResult();
            await proceed.Task.WaitAsync(token);
            Volatile.Write(ref dispatched, true);
            sent.SetResult();
            await TestTiming.UntilCancelled(token);
            return true;
        }, () => Volatile.Read(ref dispatched), cancellationToken: stop.Token);
        await prepared.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        if (confirm)
        {
            proceed.SetResult();
            await sent.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        }
        stop.Cancel();
        ClientCancelledException failure = await Assert.ThrowsAsync<ClientCancelledException>(() => pending);
        Assert.Equal(confirm, failure.OutcomeUnknown);
    }

    [Fact]
    public async Task CancelledPairingAndConnectionProbeStopBeforeOpeningAConnection()
    {
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        ClientCancelledException pairing = await Assert.ThrowsAsync<ClientCancelledException>(() =>
            RuntimePairing.PairAsync("unused", "unused", new PairingOptions("Test device"), stop.Token));
        Assert.False(pairing.OutcomeUnknown);
        string testHome = Path.Combine(Path.GetTempPath(), "vericairn-pre-cancelled-" + Guid.NewGuid().ToString("N"));
        var connection = new RuntimeConnection("unused", "unused", "unused", null, "unused", "unused", "unused", "unused", null, [], "2026-10-18T00:00:00Z");
        ClientCancelledException probe = await Assert.ThrowsAsync<ClientCancelledException>(() =>
            new RuntimeConnections(testHome).ProbeAsync(connection, cancellationToken: stop.Token));
        Assert.False(probe.OutcomeUnknown);
        Assert.False(Directory.Exists(testHome));
    }

    [Fact]
    public void EverySynchronousApiOperationHasATypedCancellableCounterpart()
    {
        MethodInfo[] synchronous = typeof(IEstateApi).GetMethods().Where(m => !m.Name.EndsWith("Async", StringComparison.Ordinal)).ToArray();
        Assert.Equal(183, synchronous.Length);
        // From 0.9.4 (ID-11) presence leases, each with its default and its cancellable counterpart.
        foreach (string name in new[] { nameof(IEstateApi.PresenceRegister), nameof(IEstateApi.PresenceHeartbeat), nameof(IEstateApi.PresenceRelease), nameof(IEstateApi.Presence) })
        {
            Assert.Single(synchronous, method => method.Name == name);
            Assert.False(typeof(IEstateApi).GetMethod(name)!.IsAbstract);
            Assert.False(typeof(IEstateApi).GetMethod(name + "Async")!.IsAbstract);
        }

        // From 0.9.4 (OPS-21) the timed stop drill, with its default and its cancellable counterpart.
        Assert.Single(synchronous, method => method.Name == nameof(IEstateApi.StopDrill));
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.StopDrill))!.IsAbstract);
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.StopDrillAsync))!.IsAbstract);
        // From 0.9.4 (OPS-20) the observers declared on this machine, with their defaults and cancellable counterparts.
        foreach (string name in new[] { nameof(IEstateApi.Observers), nameof(IEstateApi.ObserverDeclare), nameof(IEstateApi.ObserverReport), nameof(IEstateApi.ObserverWithdraw) })
        {
            Assert.Single(synchronous, method => method.Name == name);
            Assert.False(typeof(IEstateApi).GetMethod(name)!.IsAbstract);
            Assert.False(typeof(IEstateApi).GetMethod(name + "Async")!.IsAbstract);
        }

        // From 0.9.4 answering asks with their recommendations in one act (OPS-16) and one reviewed act over every ready item (OPS-24), each
        // with its default and its cancellable counterpart.
        foreach (string name in new[] { nameof(IEstateApi.OperatorAnswerCandidates), nameof(IEstateApi.OperatorAnswer), nameof(IEstateApi.OperatorAnswerCandidatesAsync), nameof(IEstateApi.OperatorAnswerAsync),
            nameof(IEstateApi.OperatorAct), nameof(IEstateApi.OperatorActAsync) })
            Assert.False(typeof(IEstateApi).GetMethod(name)!.IsAbstract);

        // CODE-177 gives the existing listing operation an explicit command-bearing overload.
        Assert.Equal(2, synchronous.Count(method => method.Name == nameof(IEstateApi.OperatorActItems)));
        foreach (Type[] parameters in new[] { new[] { typeof(string) }, new[] { typeof(string), typeof(bool) } })
        {
            Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.OperatorActItems), parameters)!.IsAbstract);
            Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.OperatorActItemsAsync), [.. parameters, typeof(CancellationToken)])!.IsAbstract);
        }
        // From 0.9.4 (GOAL-08) a standing agent's outputs, with its default and its cancellable counterpart.
        Assert.Single(synchronous, method => method.Name == nameof(IEstateApi.StandingOutput));
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.StandingOutput))!.IsAbstract);
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.StandingOutputAsync))!.IsAbstract);
        // From 0.9.4 (GOAL-07) a standing agent's occurrences, with its default and its cancellable counterpart.
        Assert.Single(synchronous, method => method.Name == nameof(IEstateApi.GoalDue));
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.GoalDue))!.IsAbstract);
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.GoalDueAsync))!.IsAbstract);
        // From 0.9.4 (CODE-73) the overlap check's view and a draft brief's preview, with their defaults and cancellable counterparts.
        foreach (string name in new[] { nameof(IEstateApi.WorkOverlap), nameof(IEstateApi.WorkOverlapPreview) })
        {
            Assert.Single(synchronous, method => method.Name == name);
            Assert.False(typeof(IEstateApi).GetMethod(name)!.IsAbstract);
            Assert.False(typeof(IEstateApi).GetMethod(name + "Async")!.IsAbstract);
        }

        // From 0.9.4 (FIX-143) closing a goal's run, with its default and its cancellable counterpart.
        Assert.Single(synchronous, method => method.Name == nameof(IEstateApi.GoalClose));
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.GoalClose))!.IsAbstract);
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.GoalCloseAsync))!.IsAbstract);
        // From 0.9.4 (PROC-19) deciding a run's decision step, with its default and its cancellable counterpart.
        Assert.Single(synchronous, method => method.Name == nameof(IEstateApi.GoalDecide));
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.GoalDecide))!.IsAbstract);
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.GoalDecideAsync))!.IsAbstract);
        // From 0.9.3 (CODE-72) naming the estate's first authority, with its default and its cancellable counterpart.
        Assert.Single(synchronous, method => method.Name == nameof(IEstateApi.FirstAuthority));
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.FirstAuthority))!.IsAbstract);
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.FirstAuthorityAsync))!.IsAbstract);
        // From 0.9.3 (FIX-124) the presence notices' long poll, with its default and its cancellable counterpart.
        Assert.Single(synchronous, method => method.Name == nameof(IEstateApi.PresencePrompts));
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.PresencePrompts))!.IsAbstract);
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.PresencePromptsAsync))!.IsAbstract);
        // From 0.9.2 (MCP-05) the selecting long poll, with its default and its cancellable counterpart.
        Assert.Single(synchronous, method => method.Name == nameof(IEstateApi.EventsSelect));
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.EventsSelect))!.IsAbstract);
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.EventsSelectAsync))!.IsAbstract);
        foreach (string name in new[] { nameof(IEstateApi.Search), nameof(IEstateApi.SearchIndex), nameof(IEstateApi.SearchReplay), nameof(IEstateApi.SecurityReportsPoll), nameof(IEstateApi.SecurityReportsTriage), nameof(IEstateApi.HistoryCheckpoint) })
        {
            Assert.Single(synchronous, method => method.Name == name);
            Assert.False(typeof(IEstateApi).GetMethods().Single(method => method.Name == name).IsAbstract);
            Assert.False(typeof(IEstateApi).GetMethods().Single(method => method.Name == name + "Async").IsAbstract);
        }
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.Context), [typeof(ContextRequest)])!.IsAbstract);
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.BriefContext), [typeof(BriefContextRequest)])!.IsAbstract);
        Assert.Single(synchronous, method => method.Name == nameof(IEstateApi.DecisionBasis));
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.DecisionBasis))!.IsAbstract);
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.DecisionBasisAsync))!.IsAbstract);
        Assert.Single(synchronous, method => method.Name == nameof(IEstateApi.WorkProgressGet));
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.WorkProgressGet))!.IsAbstract);
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.WorkProgressGetAsync))!.IsAbstract);
        Assert.Single(synchronous, method => method.Name == nameof(IEstateApi.Resources));
        Assert.Single(synchronous, method => method.Name == nameof(IEstateApi.ResourceRead));
        foreach (string name in new[] { nameof(IEstateApi.Resources), nameof(IEstateApi.ResourceRead), nameof(IEstateApi.ResourcesAsync), nameof(IEstateApi.ResourceReadAsync) })
            Assert.False(typeof(IEstateApi).GetMethods().Single(method => method.Name == name).IsAbstract);
        Assert.Single(synchronous, method => method.Name == nameof(IEstateApi.WorkNew));
        Assert.Single(synchronous, method => method.Name == nameof(IEstateApi.DecisionFromAsk));
        foreach (string prompt in new[] { nameof(IEstateApi.Prompts), nameof(IEstateApi.PromptSave), nameof(IEstateApi.PromptPreference), nameof(IEstateApi.PromptCopy), nameof(IEstateApi.PromptUse) })
            Assert.Single(synchronous, method => method.Name == prompt);
        Assert.Single(synchronous, method => method.Name == nameof(IEstateApi.ReleaseCheck));
        Assert.Single(synchronous, method => method.Name == nameof(IEstateApi.RunReconcile));
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.RunReconcile))!.IsAbstract);
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.RunReconcileAsync))!.IsAbstract);
        Assert.Single(synchronous, method => method.Name == nameof(IEstateApi.RunSettle));
        Assert.Single(synchronous, method => method.Name == nameof(IEstateApi.RunPrepare));
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.RunPrepare))!.IsAbstract);
        Assert.False(typeof(IEstateApi).GetMethod(nameof(IEstateApi.RunPrepareAsync))!.IsAbstract);
        foreach (string name in new[] { nameof(IEstateApi.OperatorUnfinished), nameof(IEstateApi.OperatorFinish), nameof(IEstateApi.OperatorAbandon) })
        {
            Assert.Single(synchronous, method => method.Name == name);
            Assert.False(typeof(IEstateApi).GetMethods().Single(method => method.Name == name).IsAbstract);
            Assert.False(typeof(IEstateApi).GetMethods().Single(method => method.Name == name + "Async").IsAbstract);
        }
        Assert.Single(synchronous, method => method.Name == nameof(IEstateApi.OperatorCloseCandidates));
        Assert.Single(synchronous, method => method.Name == nameof(IEstateApi.OperatorClose));
        Assert.Single(synchronous, method => method.Name == nameof(IEstateApi.ReleaseReviewBrief));
        Assert.Single(synchronous, method => method.Name == nameof(IEstateApi.ReleaseReviewAssign));
        foreach (string name in new[] { nameof(IEstateApi.OperatorRequests), nameof(IEstateApi.OperatorRequestWrite), nameof(IEstateApi.OperatorRequestCarry), nameof(IEstateApi.OperatorRequestDone), nameof(IEstateApi.OperatorRequestDismiss) })
        {
            Assert.Single(synchronous, method => method.Name == name);
            Assert.False(typeof(IEstateApi).GetMethods().Single(method => method.Name == name).IsAbstract);
            Assert.False(typeof(IEstateApi).GetMethods().Single(method => method.Name == name + "Async").IsAbstract);
        }
        Assert.Single(synchronous, method => method.Name == nameof(IEstateApi.DocumentPass));
        Assert.Single(synchronous, method => method.Name == nameof(IEstateApi.DocumentPassAssign));
        foreach (string name in new[] { nameof(IEstateApi.OperatorCloseCandidates), nameof(IEstateApi.OperatorClose), nameof(IEstateApi.OperatorCloseCandidatesAsync), nameof(IEstateApi.OperatorCloseAsync) })
            Assert.False(typeof(IEstateApi).GetMethods().Single(method => method.Name == name).IsAbstract);
        foreach (string name in new[] { nameof(IEstateApi.Templates), nameof(IEstateApi.DocumentSections), nameof(IEstateApi.SectionBrief), nameof(IEstateApi.DocumentNew) })
            Assert.Single(synchronous, method => method.Name == name);
        foreach (MethodInfo method in synchronous)
        {
            Type[] parameters = [.. method.GetParameters().Select(p => p.ParameterType), typeof(CancellationToken)];
            MethodInfo? counterpart = typeof(IEstateApi).GetMethod(method.Name + "Async", parameters);
            Assert.NotNull(counterpart);
            Assert.Equal(typeof(Task<>).MakeGenericType(method.ReturnType), counterpart.ReturnType);
            Assert.NotNull(typeof(VericairnClient).GetMethod(counterpart.Name, parameters));
            Assert.Equal(method.GetParameters().Select(p => p.DefaultValue), counterpart.GetParameters().SkipLast(1).Select(p => p.DefaultValue));
        }

        foreach (MethodInfo method in typeof(VericairnClient).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
            .Where(method => !method.IsSpecialName && !method.Name.EndsWith("Async", StringComparison.Ordinal) && method.Name is not ("Dispose" or "Loopback" or "LocalNetwork" or "ViaRelay")))
        {
            MethodInfo? counterpart = typeof(VericairnClient).GetMethod(method.Name + "Async", [.. method.GetParameters().Select(p => p.ParameterType), typeof(CancellationToken)]);
            Assert.NotNull(counterpart);
            Assert.Equal(method.ReturnType == typeof(void) ? typeof(Task) : typeof(Task<>).MakeGenericType(method.ReturnType), counterpart.ReturnType);
        }
    }

    [Fact]
    public async Task SlowReadYieldsAndCallerCancellationReachesTheTransport()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var interrupted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = Client(async (_, token) =>
        {
            entered.SetResult();
            try { await TestTiming.UntilCancelled(token); }
            finally { interrupted.TrySetResult(); }
            return Json(new { });
        });
        using var stop = new CancellationTokenSource();
        Task<HealthResponse> request = client.HealthAsync(stop.Token);
        await entered.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        Assert.False(request.IsCompleted);
        stop.Cancel();
        ClientCancelledException failure = await Assert.ThrowsAsync<ClientCancelledException>(() => request);
        Assert.False(failure.OutcomeUnknown);
        Assert.Equal(stop.Token, failure.CancellationToken);
        await interrupted.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        Assert.Equal("cancelled", ClientFailure.FromException(failure)?.Code);
    }

    [Fact]
    public async Task DeadlineIsDistinctFromCallerCancellation()
    {
        var clock = new ClientClock();
        var entered = TestTiming.Signal();
        using var client = Client(async (_, token) =>
        {
            entered.TrySetResult();
            await TestTiming.UntilCancelled(token);
            return Json(new { });
        }, TimeSpan.FromSeconds(30), clock);
        Task<HealthResponse> request = client.HealthAsync(TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        Assert.False(request.IsCompleted);
        clock.Elapse(TimeSpan.FromSeconds(30));
        ClientTimeoutException failure = await Assert.ThrowsAsync<ClientTimeoutException>(() => request);
        Assert.False(failure.OutcomeUnknown);
        Assert.Equal("timed-out", ClientFailure.FromException(failure)?.Code);
    }

    [Fact]
    public async Task DeadlineCoversAResponseBodyThatStallsAfterHeaders()
    {
        var clock = new ClientClock();
        using var body = new StalledStream();
        using var client = Client((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(body) }), TimeSpan.FromSeconds(30), clock);
        Task<HealthResponse> request = client.HealthAsync(TestContext.Current.CancellationToken);
        await body.Entered.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        Assert.False(request.IsCompleted);
        clock.Elapse(TimeSpan.FromSeconds(30));
        await Assert.ThrowsAsync<ClientTimeoutException>(() => request);
        await body.Interrupted.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptedWriteKeepsTheEffectUncertainAndIsNeverRetried(bool cancel)
    {
        var clock = new ClientClock();
        int effects = 0;
        var effected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var client = Client(async (_, token) =>
        {
            Interlocked.Increment(ref effects);
            effected.SetResult();
            await TestTiming.UntilCancelled(token);
            return Json(new { });
        }, TimeSpan.FromSeconds(30), clock);
        using var stop = new CancellationTokenSource();
        Task<WriteOutcome> request = client.AttemptAsync(new("assignment", "contributor", "workspace", "note"), stop.Token);
        await effected.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        if (cancel) stop.Cancel();
        else clock.Elapse(TimeSpan.FromSeconds(30));
        Exception failure = cancel
            ? await Assert.ThrowsAsync<ClientCancelledException>(() => request)
            : await Assert.ThrowsAsync<ClientTimeoutException>(() => request);
        Assert.True(((IClientOperationFailure)failure).OutcomeUnknown);
        Assert.Contains("reconcile", ClientFailure.FromException(failure)!.Message, StringComparison.Ordinal);
        Assert.Equal(1, effects);
    }

    [Fact]
    public async Task AlreadyCancelledWriteDoesNotReachTheTransport()
    {
        int calls = 0;
        using var client = Client((_, _) => { calls++; return Task.FromResult(Json(new { })); });
        using var stop = new CancellationTokenSource();
        stop.Cancel();
        ClientCancelledException failure = await Assert.ThrowsAsync<ClientCancelledException>(() => client.AttemptAsync(new("assignment", "contributor", "workspace", "note"), stop.Token));
        Assert.False(failure.OutcomeUnknown);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task LostWriteResponseIsUncertainButAReadOnlyPostIsNotAnEffect()
    {
        using var client = Client((_, _) => throw new HttpRequestException("connection ended"));
        ClientUnavailableException write = await Assert.ThrowsAsync<ClientUnavailableException>(() => client.ObjectPutAsync([1], TestContext.Current.CancellationToken));
        Assert.True(write.OutcomeUnknown);
        ClientUnavailableException read = await Assert.ThrowsAsync<ClientUnavailableException>(() => client.ResumeHandoffAsync(null!, TestContext.Current.CancellationToken));
        Assert.False(read.OutcomeUnknown);
    }

    [Theory]
    [InlineData("invalid-json")]
    [InlineData("null")]
    [InlineData("empty-outcome")]
    [InlineData("conflicting-outcome")]
    [InlineData("body-lost")]
    [InlineData("server-error")]
    public async Task AnUnusableWriteResponseNeverBecomesAKnownFailure(string response)
    {
        int effects = 0;
        using var client = Client((_, _) =>
        {
            effects++;
            if (response == "body-lost") throw new IOException("response ended after the effect");
            return Task.FromResult(new HttpResponseMessage(response == "server-error" ? HttpStatusCode.InternalServerError : HttpStatusCode.OK)
            {
                Content = new StringContent(response switch
                {
                    "null" => "null",
                    "empty-outcome" => "{}",
                    "conflicting-outcome" => """{"written":{"path":"record.json","id":"record","hash":"hash"},"problem":{"code":"refused","message":"refused","findings":[]}}""",
                    _ => "incomplete response",
                }),
            });
        });
        ClientUnavailableException failure = await Assert.ThrowsAsync<ClientUnavailableException>(() =>
            client.AttemptAsync(new("assignment", "contributor", "workspace", "note"), TestContext.Current.CancellationToken));
        Assert.True(failure.OutcomeUnknown);
        Assert.Equal(1, effects);
        Assert.Contains("reconcile", failure.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.UnprocessableEntity)]
    [InlineData(HttpStatusCode.Conflict)]
    public async Task AnUnreadableRejectionCannotBecomeAnUncertainWrite(HttpStatusCode status)
    {
        using var client = Client((_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("incomplete response") }));
        ClientRefusedException failure = await Assert.ThrowsAsync<ClientRefusedException>(() =>
            client.AttemptAsync(new("assignment", "contributor", "workspace", "note"), TestContext.Current.CancellationToken));
        Assert.False(failure.OutcomeUnknown);
        Assert.Equal(status, failure.StatusCode);
        Assert.Equal("refused", ClientFailure.FromException(failure)!.Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ALongOperationCanFinishBeyondTheInteractiveDeadline(bool deliverDeadlineFirst)
    {
        var clock = new ClientClock();
        var checkEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var healthEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var respond = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var http = new HttpClient(new Handler(async (request, token) =>
        {
            (request.RequestUri!.AbsolutePath == "/v1/check" ? checkEntered : healthEntered).SetResult();
            await respond.Task.WaitAsync(token);
            return Json(new FindingsResponse("clean", 0, 0, []));
        })) { BaseAddress = new Uri("http://localhost/") };
        using var client = new VericairnClient(http)
        {
            OperationClock = clock,
            OperationTimeout = operation => operation == nameof(IEstateApi.Check) ? TimeSpan.FromSeconds(5) : TimeSpan.FromMilliseconds(30),
        };
        Assert.Equal(Timeout.InfiniteTimeSpan, http.Timeout);
        Task<FindingsResponse> check = client.CheckAsync(TestContext.Current.CancellationToken);
        Task<HealthResponse> health = client.HealthAsync(TestContext.Current.CancellationToken);
        try
        {
            await Task.WhenAll(checkEntered.Task, healthEntered.Task).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            // Both requests have started. Force either callback order at the old handler's response time.
            clock.Advance(TimeSpan.FromMilliseconds(150));
            if (deliverDeadlineFirst) clock.FireDueTimers();
            respond.SetResult();
            await Assert.ThrowsAsync<ClientTimeoutException>(() => health);
            Assert.Equal("clean", (await check).Summary);
        }
        finally { respond.TrySetResult(); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task ACompletedOperationCannotWinAgainstItsDeadline(bool deliverDeadlineFirst, bool mayHaveEffect)
    {
        var clock = new ClientClock();
        TimeSpan timeout = TimeSpan.FromMilliseconds(30);
        int calls = 0;
        Task<int> request = ClientOperation.RunAsync("Attempt", _ =>
        {
            calls++;
            clock.Advance(timeout);
            if (deliverDeadlineFirst) clock.FireDueTimers();
            // WaitAsync accepts an already completed task even when its token is cancelled.
            return Task.FromResult(1);
        }, () => mayHaveEffect, timeout, clock, TestContext.Current.CancellationToken);

        ClientTimeoutException failure = await Assert.ThrowsAsync<ClientTimeoutException>(() => request);
        Assert.Equal(mayHaveEffect, failure.OutcomeUnknown);
        Assert.Equal("timed-out", ClientFailure.FromException(failure)?.Code);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AResponseBeforeItsDeadlineOrWithoutADeadlineStillSucceeds(bool infinite)
    {
        var clock = new ClientClock();
        int result = await ClientOperation.RunAsync("Health", _ =>
        {
            clock.Advance(infinite ? TimeSpan.FromDays(1) : TimeSpan.FromMilliseconds(29));
            clock.FireDueTimers();
            return Task.FromResult(1);
        }, () => false, infinite ? Timeout.InfiniteTimeSpan : TimeSpan.FromMilliseconds(30), clock, TestContext.Current.CancellationToken);
        Assert.Equal(1, result);
    }

    [Fact]
    public async Task CallerCancellationKeepsItsIdentityWhenACompletedResponseAndDeadlineAlsoArrive()
    {
        var clock = new ClientClock();
        using var stop = new CancellationTokenSource();
        Task<int> request = ClientOperation.RunAsync("Attempt", _ =>
        {
            clock.Advance(TimeSpan.FromMilliseconds(30));
            clock.FireDueTimers();
            stop.Cancel();
            return Task.FromResult(1);
        }, () => true, TimeSpan.FromMilliseconds(30), clock, stop.Token);

        ClientCancelledException failure = await Assert.ThrowsAsync<ClientCancelledException>(() => request);
        Assert.True(failure.OutcomeUnknown);
        Assert.Equal(stop.Token, failure.CancellationToken);
        Assert.Equal("cancelled", ClientFailure.FromException(failure)?.Code);
    }

    [Fact]
    public async Task ATransportCancellationWithoutACallerOrDeadlineIsUnavailable()
    {
        using var client = Client((_, _) => throw new TaskCanceledException("transport stopped independently"));
        ClientUnavailableException failure = await Assert.ThrowsAsync<ClientUnavailableException>(() => client.HealthAsync(TestContext.Current.CancellationToken));
        Assert.False(failure.OutcomeUnknown);
        Assert.Equal("unavailable", ClientFailure.FromException(failure)?.Code);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ATransportTimeoutKeepsItsCauseWhenWrappedByHttpOrCancellation(bool http)
    {
        var timeout = new TimeoutException("transport deadline elapsed");
        Exception original = http ? new HttpRequestException("request ended", timeout) : new TaskCanceledException("request ended", timeout);
        using var client = Client((_, _) => throw original);
        Exception? legacy = Record.Exception(() => client.Attempt(new("assignment", "contributor", "workspace", "note")));
        Assert.Same(original, legacy);
        ClientTimeoutException failure = await Assert.ThrowsAsync<ClientTimeoutException>(() =>
            client.AttemptAsync(new("assignment", "contributor", "workspace", "note"), TestContext.Current.CancellationToken));
        Assert.True(failure.OutcomeUnknown);
        Assert.Equal("timed-out", ClientFailure.FromException(original)!.Code);
        Assert.Equal("timed-out", ClientFailure.FromException(failure)!.Code);
        Assert.Equal("cancelled", ClientFailure.FromException(new ClientCancelledException(true, default, timeout))!.Code);
    }

    [Fact]
    public async Task ExistingResponseShapesAndSynchronousCallsStillWork()
    {
        using var client = Client((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath switch
        {
            "/v1/health" => Json(new HealthResponse("1", "test", "estate", "root", "repository-synced", 2, "now", 1)),
            "/v1/objects/missing" => new HttpResponseMessage(HttpStatusCode.NotFound),
            _ => Json(WriteOutcome.Fail(new Problem("refused", "deliberate refusal", [])), HttpStatusCode.UnprocessableEntity),
        }));
        Assert.Equal("estate", client.Health().Estate);
        Assert.Null(await client.ObjectGetAsync("missing", TestContext.Current.CancellationToken));
        WriteOutcome refused = await client.AttemptAsync(new("assignment", "contributor", "workspace", "note"), TestContext.Current.CancellationToken);
        Assert.False(refused.Ok);
        Assert.Equal("refused", refused.Problem?.Code);
        Assert.True(ClientOperation.Deadline("RunStart") > TimeSpan.FromMinutes(5));
        Assert.True(ClientOperation.Deadline("Health") < TimeSpan.FromMinutes(5));
    }

    [Theory]
    [InlineData(HttpStatusCode.OK)]
    [InlineData(HttpStatusCode.UnprocessableEntity)]
    public async Task AStoredRecordRetainsItsCompanionRecoveryProblemIncludingFromAnOlderDaemon(HttpStatusCode status)
    {
        var expected = new WriteOutcome(new("records/attempt/record.json", "record", "sha256:" + new string('a', 64)),
            new("reconcile-required", "Record record was stored. Recover its pending companion outputs; never repeat the record write.", []));
        using var client = Client((_, _) => Task.FromResult(Json(expected, status)));
        var request = new AttemptRequest("assignment", "contributor", "workspace", "note");
        WriteOutcome legacy = client.Attempt(request);
        WriteOutcome asynchronous = await client.AttemptAsync(request, TestContext.Current.CancellationToken);
        WriteOutcome bound = new CancellationBoundApi(client, TestContext.Current.CancellationToken).Attempt(request);
        foreach (WriteOutcome actual in new[] { legacy, asynchronous, bound })
        {
            Assert.False(actual.Ok);
            Assert.Equal(expected.Written, actual.Written);
            Assert.Equal(JsonSerializer.Serialize(expected.Problem), JsonSerializer.Serialize(actual.Problem));
        }
    }

    [Theory]
    [InlineData("refused", HttpStatusCode.UnprocessableEntity)]
    [InlineData("rejected", HttpStatusCode.UnprocessableEntity)]
    [InlineData("generated-refused", HttpStatusCode.UnprocessableEntity)]
    [InlineData("reconcile-required", HttpStatusCode.UnprocessableEntity)]
    [InlineData("not-found", HttpStatusCode.NotFound)]
    [InlineData("conflict", HttpStatusCode.Conflict)]
    public async Task AStructuredRefusalStillHasNoWrittenReceipt(string code, HttpStatusCode status)
    {
        var expected = WriteOutcome.Fail(new(code, "Nothing was written.", []));
        using var client = Client((_, _) => Task.FromResult(Json(expected, status)));
        WriteOutcome actual = await client.AttemptAsync(new("assignment", "contributor", "workspace", "note"), TestContext.Current.CancellationToken);
        Assert.False(actual.Ok);
        Assert.Null(actual.Written);
        Assert.Equal(JsonSerializer.Serialize(expected), JsonSerializer.Serialize(actual));
    }

    [Fact]
    public async Task AStoredDocumentPinRetainsItsRevisionAndCompanionRecoveryProblem()
    {
        var expected = new DocumentPinResponse(new("records/document-revision/pin.json", "pin", "sha256:" + new string('a', 64)), 2,
            new("reconcile-required", "The pin was stored; recover its pending companions before retrying.", []));
        using var client = Client((_, _) => Task.FromResult(Json(expected)));
        var request = new DocumentPinRequest("docs/guide.md", "author", "Next revision.");
        DocumentPinResponse synchronous = client.DocumentPin(request);
        DocumentPinResponse asynchronous = await client.DocumentPinAsync(request, TestContext.Current.CancellationToken);
        DocumentPinResponse bound = new CancellationBoundApi(client, TestContext.Current.CancellationToken).DocumentPin(request);
        foreach (DocumentPinResponse actual in new[] { synchronous, asynchronous, bound })
        {
            Assert.False(actual.Ok);
            Assert.Equal(expected.Written, actual.Written);
            Assert.Equal(expected.Revision, actual.Revision);
            Assert.Equal(JsonSerializer.Serialize(expected.Problem), JsonSerializer.Serialize(actual.Problem));
        }
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("missing-revision")]
    [InlineData("invalid-revision")]
    [InlineData("missing-receipt")]
    [InlineData("contradictory")]
    public async Task AnIncompleteDocumentPinResponseIsUncertainAndNeverRetried(string shape)
    {
        RecordWritten receipt = new("records/document-revision/pin.json", "pin", "sha256:" + new string('a', 64));
        DocumentPinResponse response = shape switch
        {
            "empty" => new(null, null, null),
            "missing-revision" => new(receipt, null, null),
            "invalid-revision" => new(receipt, 0, null),
            "missing-receipt" => new(null, 2, new("refused", "Nothing written.", [])),
            _ => new(receipt, 2, new("refused", "Nothing written.", [])),
        };
        int calls = 0;
        using var client = Client((_, _) => { calls++; return Task.FromResult(Json(response)); });
        ClientUnavailableException failure = await Assert.ThrowsAsync<ClientUnavailableException>(() =>
            client.DocumentPinAsync(new("docs/guide.md", "author", "Next revision."), TestContext.Current.CancellationToken));
        Assert.True(failure.OutcomeUnknown);
        Assert.Equal(1, calls);
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"written\":null}")]
    [InlineData("{\"written\":[]}")]
    [InlineData("{\"written\":[null]}")]
    [InlineData("{\"written\":[{}]}")]
    [InlineData("{\"written\":[{\"path\":\"acceptance.json\",\"id\":\"acceptance\",\"hash\":\"hash\"}],\"problem\":{\"code\":\"refused\",\"message\":\"Not written.\",\"findings\":[]}}")]
    public async Task AnIncompleteOperatorCloseResponseIsUncertainAndNeverRetried(string shape)
    {
        int requests = 0;
        using var client = Client((_, _) =>
        {
            requests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(shape) });
        });
        var request = new OperatorCloseRequest("operator", [new("STEP-1", new("order", "hash"), new("result", "hash"), [new("review", "hash")])]);
        ClientUnavailableException failure = await Assert.ThrowsAsync<ClientUnavailableException>(() => client.OperatorCloseAsync(request, TestContext.Current.CancellationToken));
        Assert.True(failure.OutcomeUnknown);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task OperatorClosePreservesReceiptsThatNeedBatchReconciliation()
    {
        var receipt = new RecordWritten("acceptance.json", "acceptance", "hash");
        var response = new OperatorCloseResponse([receipt], new("reconcile-required", "Inspect the original batch.", []));
        using var client = Client((_, _) => Task.FromResult(Json(response)));
        var request = new OperatorCloseRequest("operator", [
            new("STEP-1", new("order", "hash"), new("result", "hash"), [new("review", "hash")]),
            new("STEP-2", new("other-order", "hash"), new("other-result", "hash"), [new("other-review", "hash")]),
        ]);
        OperatorCloseResponse synchronous = client.OperatorClose(request);
        OperatorCloseResponse asynchronous = await client.OperatorCloseAsync(request, TestContext.Current.CancellationToken);
        Assert.False(synchronous.Ok);
        Assert.False(asynchronous.Ok);
        Assert.Equal(receipt, Assert.Single(synchronous.Written));
        Assert.Equal(receipt, Assert.Single(asynchronous.Written));
        Assert.Equal("reconcile-required", asynchronous.Problem!.Code);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.Conflict)]
    public async Task AnUnreadableOperatorCloseRejectionDoesNotClaimAnUncertainWrite(HttpStatusCode status)
    {
        using var client = Client((_, _) => Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent("{}") }));
        var request = new OperatorCloseRequest("operator", []);
        ClientRefusedException failure = await Assert.ThrowsAsync<ClientRefusedException>(() => client.OperatorCloseAsync(request, TestContext.Current.CancellationToken));
        Assert.False(failure.OutcomeUnknown);
    }

    [Fact]
    public async Task EmbeddedEffectMayFinishAfterCancellationWithoutBeingCalledAgain()
    {
        using var finish = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var effected = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var stop = new CancellationTokenSource();
        Task<int> request = ClientOperation.RunSynchronousAsync("Attempt", () =>
        {
            entered.SetResult();
            finish.Wait(TestTiming.HangTimeout);
            effected.SetResult();
            return 1;
        }, true, stop.Token);
        await entered.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
        stop.Cancel();
        Assert.True((await Assert.ThrowsAsync<ClientCancelledException>(() => request)).OutcomeUnknown);
        finish.Set();
        await effected.Task.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
    }

    private static VericairnClient Client(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond, TimeSpan? timeout = null, TimeProvider? clock = null) =>
        new(new HttpClient(new Handler(respond)) { BaseAddress = new Uri("http://localhost/") }) { OperationTimeout = _ => timeout, OperationClock = clock ?? new ClientClock() };

    private static HttpResponseMessage Json<T>(T value, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = JsonContent.Create(value, options: ProtocolJson.Options) };

    private sealed class Handler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) => respond(request, cancellationToken);
    }

    private sealed class StalledStream : Stream
    {
        public TaskCompletionSource Entered { get; } = TestTiming.Signal();
        public TaskCompletionSource Interrupted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => throw new NotSupportedException();
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            Entered.TrySetResult();
            try { await TestTiming.UntilCancelled(cancellationToken); }
            finally { Interrupted.TrySetResult(); }
            return 0;
        }
    }
}
