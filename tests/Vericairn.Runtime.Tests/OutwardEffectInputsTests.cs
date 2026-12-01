// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed class OutwardEffectInputsTests
{
    [Fact]
    public void EveryIntersectingRunContributesEvenWhenItsHeadIsNotCarried()
    {
        using var estate = new TestEstate(recordFormat: 3);
        string root = new('a', 40), shared = new('b', 40), effect = new('c', 40), other = new('d', 40), latest = new('e', 40);
        RecordEnvelope repository = estate.Add("resource", estate.OperatorId, $$$"""
            {"kind":"repository","name":"Fixture","role":"Source of a change.","location":{"rootCommit":"{{{root}}}"},"visibility":"public"}
            """);
        RecordEnvelope reader = RecordRun(root, other, "reads");
        RecordEnvelope holder = RecordRun(root, latest, "holds");
        RecordEnvelope outside = RecordRun(shared, latest, "holds");
        EstateModel model = estate.Load();

        var inputs = new OutwardEffectInputs
        {
            Repository = repository,
            Commits = [shared, effect],
            History = History(effect, (root, []), (shared, [root]), (effect, [shared])),
            HistoryOf = head => head == other
                ? History(other, (root, []), (shared, [root]), (other, [shared]))
                : History(latest, (root, []), (shared, [root]), (latest, [shared])),
        };
        var exposure = new RunExposure();
        exposure.Send("outward effect", "fixture");
        inputs.Charge(model, new ExposureOrigins(model, _ => null), exposure, privateEstate: false, bound: null);

        Assert.Equal("operation.exposure", exposure.OutwardEffect().Stop?.Code);
        var facts = exposure.Findings("fixture");
        Assert.Contains(facts, fact => fact.Location == reader.Reference + " at " + shared && fact.Message.Contains("reads", StringComparison.Ordinal));
        Assert.Contains(facts, fact => fact.Location == holder.Reference + " at " + shared && fact.Message.Contains("holds", StringComparison.Ordinal));
        Assert.DoesNotContain(facts, fact => fact.Location.StartsWith(outside.Reference.ToString(), StringComparison.Ordinal));

        RecordEnvelope RecordRun(string @base, string head, string kind)
        {
            RecordEnvelope intent = estate.Add("operation", estate.OperatorId, JsonSerializer.Serialize(new
            {
                action = "agent-run", status = "not-started", target = new { repository = repository.Id },
                execution = new { exposure = new { facts = new[] { new { kind, state = "present" } } } },
            }));
            estate.Add("operation", estate.OperatorId, $$$"""
                {"action":"agent-run","status":"observed-success","commits":{"base":"{{{@base}}}","head":"{{{head}}}"}}
                """, supersedes: intent.Id);
            return intent;
        }

        WorkspaceHistory History(string head, params (string Commit, IReadOnlyList<string> Parents)[] commits) =>
            new(head, commits.Select(commit => commit.Commit).ToArray(), [root], null)
            {
                Parents = commits.ToDictionary(commit => commit.Commit, commit => commit.Parents, StringComparer.Ordinal),
            };
    }

    [Fact]
    public void TheProducingStepChargesItsExactOutsideInput()
    {
        using var estate = new TestEstate(recordFormat: 3);
        RecordEnvelope outside = estate.Add("conversation", estate.OperatorId, "{}");
        RecordEnvelope order = estate.Add("work-order", estate.OperatorId, "{}");
        RecordEnvelope step = estate.Add("assignment", estate.OperatorId, $$$"""
            {"step":{"key":"notify","inputs":[{"type":"conversation","id":"{{{outside.Id}}}","hash":"{{{outside.ComputedHash}}}"}]}}
            """, order.Reference);
        EstateModel model = estate.Load();
        var inputs = new OutwardEffectInputs { Step = step.Reference };
        var exposure = new RunExposure();
        exposure.Send("outward effect", "fixture");
        inputs.Charge(model, new ExposureOrigins(model, _ => null), exposure, privateEstate: true, bound: null);

        Assert.Equal("operation.exposure", exposure.OutwardEffect().Stop?.Code);
        var facts = exposure.Findings("fixture");
        Assert.Contains(facts, fact => fact.Location == step.Reference.ToString() && fact.Message.Contains("producing step", StringComparison.Ordinal));
        Assert.Contains(facts, fact => fact.Location == outside.Reference.ToString() && fact.Message.Contains("outside text", StringComparison.Ordinal));
    }
}
