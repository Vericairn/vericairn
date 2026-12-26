// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Vericairn.Protocol;
using Vericairn.Runtime.Service;

namespace Vericairn.Workbench.Tests;

[Collection("workbench")]
public sealed class AssignmentSubmissionTests(HeadlessFixture fixture)
{
    private const string KeyAtSend = "W-SEND";
    private const string OtherKey = "W-OTHER";
    private const string Order = """{"key":"W-SEND","kind":"ordinary","title":"Prepare the manuscript","intent":"Prepare the manuscript for a reader.","scope":["manuscript"],"exitQuestion":"Is the manuscript ready to read?","inputs":[],"deliverables":["manuscript"]}""";
    private static readonly string[] PermittedAtSend = ["Manuscript at Send.", "Appendix at Send."];
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(1200, 800)]
    [InlineData(720, 480)]
    public async Task AssignmentUsesTheFormAndTargetAtSendThroughEachWait(int width, int height)
    {
        string root = Seed.Temp("assignment-submission"), inputs = Seed.Temp("assignment-submission-inputs");
        string actor = Seed.Init(root);
        string device = Seed.Id(Seed.Cli("--estate", root, "--json", "devices", "create",
            "--principal", actor, "--name", "Assignment test device", "--custody", "file"));
        Seed.Cli("--estate", root, "--json", "devices", "admit", device, "--by", actor, "--note", "A Workbench test device.");
        string writer = Seed.Admit(root, actor, inputs, "Writer", "agent", "contributor");
        string editor = Seed.Admit(root, actor, inputs, "Editor", "agent", "contributor");
        string reader = Seed.Admit(root, actor, inputs, "Reader", "agent", "contributor");
        using var connection = new ReviewTestConnection(root);
        WriteOutcome order = connection.Service.NewRecord(new("work-order", actor, Seed.Json(Order)));
        Assert.True(order.Ok, order.Problem?.Message);
        Assert.True(connection.Service.NewRecord(new("work-order", actor, Seed.Json(Order.Replace(KeyAtSend, OtherKey, StringComparison.Ordinal)))).Ok);

        using var shell = new ShellViewModel(_ => connection, new FakeRuntimeManager(), new Preferences(Seed.Temp("assignment-submission-preferences")))
        {
            ActingOverride = actor,
        };
        await fixture.UiAsync(() => shell.OpenEstateAsync(root, Token));
        AssignmentComposer other = Assert.IsType<AssignmentComposer>(await fixture.UiAsync(() => shell.OpenComposerAsync(OtherKey, Token)));
        AssignmentComposer page = Assert.IsType<AssignmentComposer>(await fixture.UiAsync(() => shell.OpenComposerAsync(KeyAtSend, Token)));
        MainWindow window = await fixture.Ui(() =>
        {
            var view = new MainWindow(shell) { Width = width, Height = height };
            view.Show();
            view.UpdateLayout();
            Assert.Equal(new Size(width, height), view.ClientSize);
            return view;
        });

        var presenceHead = new ReplyGate();
        var presenceFollow = new ReplyGate();
        var writeReply = new ReplyGate();
        var presenceTail = new ReplyGate();
        var refresh = new ReplyGate();
        var requests = new List<AssignRequest>();
        connection.Intercept = (method, args, call) =>
        {
            if (method == nameof(IEstateApi.PresencePromptsAsync))
            {
                return (PresencePromptsRequest)args[0]! switch
                {
                    { After: null, Wait: 0 } => presenceHead.Hold((Task<PresencePromptsResponse>)call()!),
                    { Wait: > 0 } => presenceFollow.Hold(Task.FromResult(new PresencePromptsResponse([], 0))),
                    _ => presenceTail.Hold((Task<PresencePromptsResponse>)call()!),
                };
            }

            if (method == nameof(IEstateApi.AssignAsync))
            {
                requests.Add(Assert.IsType<AssignRequest>(args[0]));
                return writeReply.Hold((Task<WriteOutcome>)call()!);
            }

            return method == nameof(IEstateApi.StatusAsync) ? refresh.Hold((Task<StatusResponse>)call()!) : call();
        };

        try
        {
            await fixture.UiAsync(async () =>
            {
                Fill(page, writer, "at Send");
                Fill(other, editor, "on another page");
                Keys.Focus(window, "Outcome");
                window.KeyPress(Avalonia.Input.Key.Enter, RawInputModifiers.Control, PhysicalKey.Enter, null);
                Task send = shell.PendingOperation;
                try
                {
                    await presenceHead.Entered.WaitAsync(TestTiming.HangTimeout, Token);
                    Fill(page, editor, "during the first presence read");
                    // Type in the bound field as a person would, then switch to the other work order.
                    TextBox box = Assert.Single(window.GetVisualDescendants().OfType<TextBox>(), control =>
                        control.IsFocused && AutomationProperties.GetName(control) == "Outcome");
                    box.SelectAll();
                    Keys.Type(window, "Outcome edited during the first presence read.", "Outcome");
                    Assert.Equal("Outcome edited during the first presence read.", page.Outcome);
                    shell.SelectedDocument = other;
                    presenceHead.Release();

                    await EditWhileWaiting(presenceFollow, reader, "during the presence poll");
                    await EditWhileWaiting(writeReply, editor, "while awaiting the assignment receipt");
                    await EditWhileWaiting(presenceTail, reader, "during the final presence read");
                    await EditWhileWaiting(refresh, editor, "during refresh");
                }
                finally
                {
                    presenceHead.Release();
                    presenceFollow.Release();
                    writeReply.Release();
                    presenceTail.Release();
                    refresh.Release();
                }

                await send.WaitAsync(TestTiming.HangTimeout, Token);
                return;

                async Task EditWhileWaiting(ReplyGate gate, string contributor, string stage)
                {
                    await gate.Entered.WaitAsync(TestTiming.HangTimeout, Token);
                    Fill(page, contributor, stage);
                    gate.Release();
                }
            });
        }
        finally
        {
            connection.Intercept = null;
            await fixture.Ui(window.Close);
        }

        AssignRequest sent = Assert.Single(requests);
        Assert.Equal(KeyAtSend, sent.WorkOrder);
        Assert.Equal(actor, sent.By);
        Assert.Equal(writer, sent.Contributor);
        Assert.Equal("Note at Send.", sent.Note);
        AssertBrief(sent.Brief);

        using var storedEstate = EstateService.Open(root);
        RecordResponse stored = Assert.Single(storedEstate.Records("assignment"));
        Assert.Equal(stored.Id, page.WrittenId);
        Assert.StartsWith($"Written: assignment {stored.Id}", page.Status, StringComparison.Ordinal);
        Assert.Null(other.WrittenId);
        Assert.Equal(actor, stored.Envelope.GetProperty("by").GetString());
        JsonElement subject = stored.Envelope.GetProperty("subject");
        Assert.Equal("work-order", subject.GetProperty("type").GetString());
        Assert.Equal(order.Written!.Id, subject.GetProperty("id").GetString());
        Assert.Equal(order.Written.Hash, subject.GetProperty("hash").GetString());
        Assert.NotEmpty(stored.Envelope.GetProperty("signatures").EnumerateArray());
        JsonElement body = stored.Envelope.GetProperty("body");
        Assert.Equal(writer, body.GetProperty("contributor").GetString());
        Assert.Equal("Note at Send.", body.GetProperty("note").GetString());
        AssertBrief(body.GetProperty("brief"));
        Assert.Equal("Outcome during refresh.", page.Outcome);
    }

    private static void Fill(AssignmentComposer page, string contributor, string stage)
    {
        page.Contributor = Assert.Single(page.Contributors, candidate => candidate.Id == contributor);
        page.Outcome = $"Outcome {stage}.";
        page.PermittedChanges = $"Manuscript {stage}.\nAppendix {stage}.";
        page.ProhibitedEffects = $"No publication {stage}.";
        page.Workspace = $"Draft workspace {stage}.";
        page.Limits = $"One pass {stage}.";
        page.ExpectedOutputs = $"Draft copy {stage}.";
        page.ReviewCriteria = $"Check chapters {stage}.";
        page.Recovery = $"Save a draft {stage}.";
        page.Note = $"Note {stage}.";
    }

    private static void AssertBrief(JsonElement brief)
    {
        Assert.Equal("Outcome at Send.", brief.GetProperty("outcome").GetString());
        Assert.Empty(brief.GetProperty("sources").EnumerateArray());
        Assert.Equal(PermittedAtSend,
            brief.GetProperty("permittedChanges").EnumerateArray().Select(value => value.GetString()));
        Assert.Equal("No publication at Send.", Assert.Single(brief.GetProperty("prohibitedEffects").EnumerateArray()).GetString());
        Assert.Equal("Draft workspace at Send.", Assert.Single(brief.GetProperty("workspace").EnumerateArray()).GetString());
        Assert.Equal("One pass at Send.", Assert.Single(brief.GetProperty("limits").EnumerateArray()).GetString());
        Assert.Equal("Draft copy at Send.", Assert.Single(brief.GetProperty("expectedOutputs").EnumerateArray()).GetString());
        Assert.Equal("Check chapters at Send.", Assert.Single(brief.GetProperty("reviewCriteria").EnumerateArray()).GetString());
        Assert.Equal("Save a draft at Send.", brief.GetProperty("recovery").GetString());
    }

    private sealed class ReplyGate
    {
        private readonly TaskCompletionSource entered = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource released = new(TaskCreationOptions.RunContinuationsAsynchronously);

        internal Task Entered => entered.Task;
        internal void Release() => released.TrySetResult();

        internal async Task<T> Hold<T>(Task<T> answer)
        {
            T result = await answer;
            entered.TrySetResult();
            await released.Task;
            return result;
        }
    }
}
