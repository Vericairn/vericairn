// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Concurrent;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Remote;
using Vericairn.Sdk;

namespace Vericairn.Remote.Tests;

/// <summary> Finding 6: the inputs a batch confirmation names cannot change under its attempt.</summary>
public sealed partial class RemoteSigningInvariantTests
{
    // Finding 6: a batch input changed after confirmation, while preflight is reading, stops the act; nothing reads the live input.
    [Theory]
    [InlineData("recommendations", "stake")]
    [InlineData("recommendations", "selection")]
    [InlineData("act", "stake")]
    [InlineData("act", "choice")]
    [InlineData("act", "confirmation")]
    public async Task ABatchInputChangedDuringPreflightStopsTheAct(string path, string change)
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        RecordEnvelope subject = RemoteDecisionSeed.Ask(estate);
        RemoteDecisionSeed.Ask(estate);
        var reading = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int armed = 0;
        using var connections = new FakeConnections(estate.Root)
        {
            EnableSignedWrites = true,
            WaitBeforeOperatorListReply = () =>
            {
                if (Interlocked.Exchange(ref armed, 0) == 0) return Task.CompletedTask;
                reading.TrySetResult();
                return resume.Task;
            },
        };

        await fixture.UiAsync(async () =>
        {
            RemoteViewModel model = await RemoteInspectionSeed.Pair(connections, new InspectionClock());
            AsyncCommand command = await RemoteSigningProgressTests.PrepareAsync(model, subject, path);
            if (path is "recommendations" or "act") model.SelectedArea = RemoteViewModel.AttentionArea;
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            window.Width = 393;
            window.Height = 852;
            RemoteExpander disclosure = BatchDisclosure(view, path);
            disclosure.IsExpanded = true;
            Dispatcher.UIThread.RunJobs();
            int signatures = connections.PresenceKeys.Signatures;
            Volatile.Write(ref armed, 1);
            string[] editable = [];
            Task signing = command.ExecuteAsync();
            try
            {
                Task first = await Task.WhenAny(reading.Task, signing).WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                Assert.Same(reading.Task, first);
                Dispatcher.UIThread.RunJobs();
                editable = [.. BatchInputs(disclosure).Where(input => input.IsEffectivelyEnabled).Select(input => input.GetType().Name)];
                switch (change)
                {
                    case "stake" when path == "act":
                        model.ActStake = "high";
                        break;
                    case "stake":
                        model.AnswerStake = "high";
                        break;
                    case "selection":
                        model.AnswerChoices[0].Selected = false;
                        break;
                    case "choice":
                        model.ActChoices.First(c => c.Choice == "sign").Choice = "wait";
                        break;
                    case "confirmation":
                        model.ActReviewed = false;
                        break;
                }
                resume.TrySetResult();
                await signing.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
            }
            finally
            {
                resume.TrySetResult();
                await signing.WaitAsync(TestTiming.HangTimeout, TestContext.Current.CancellationToken);
                window.Close();
            }

            Assert.Equal(signatures, connections.PresenceKeys.Signatures);
            Assert.Equal(0, connections.SignedWrites);
            Assert.Empty(path == "act" ? model.ActReceipts : model.AnswerReceipts);
            Assert.Contains("confirmed review changed", path == "act" ? model.ActMessage : model.AnswerMessage, StringComparison.Ordinal);
            // While signing, the batch's inputs cannot be edited on screen.
            Assert.Empty(editable);
            return true;
        });
    }


    private static Control[] BatchInputs(RemoteExpander disclosure)
    {
        Control[] inputs = [.. disclosure.GetVisualDescendants().OfType<Control>()
            .Where(control => control is ComboBox or TextBox || control is CheckBox { Content: "Answer this ask with its recommendation" })];
        Assert.NotEmpty(inputs);
        return inputs;
    }
}
