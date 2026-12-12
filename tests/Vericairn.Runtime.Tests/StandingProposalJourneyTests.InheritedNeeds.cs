// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Templates;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

public sealed partial class StandingProposalJourneyTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [Trait("Journey", "D07-A")]
    public void AStandingProposalPinningAnExtensionListsBaseNeedsBeforeItsOwn(bool draft)
    {
        using var estate = new TestEstate(recordFormat: 3);
        MonthlyResearcherRoster(estate, estate.OperatorId);
        JsonObject researcher = StandingFlows.Researcher();
        researcher["needs"] = JsonNode.Parse("""
            [
              {"effect":"Record research findings","grant":"local-engineering"},
              {"effect":"Publish approved findings","operatorRequest":"Approve publication of the findings"}
            ]
            """);
        TemplateDefinition baseFlow = FlowFixture.Install(estate, researcher);
        TemplateDefinition extension = FlowFixture.Install(estate, new JsonObject
        {
            ["format"] = "vericairn.template/1", ["kind"] = "flow", ["id"] = "example/researcher-extended",
            ["version"] = "1.0.0", ["purpose"] = "Research a subject and share an approved summary.",
            ["extends"] = FlowFixture.Pin(baseFlow),
            ["needs"] = new JsonArray(new JsonObject
            {
                ["effect"] = "Share the approved research summary",
                ["operatorRequest"] = "Approve sharing the research summary",
            }),
        });
        JsonElement body = ProposalBody(estate, extension);
        using var service = EstateService.Open(estate.Root);
        service.FlowClock = new WorkerClock(PreviewTime);
        string? goal = draft ? null : RunEstate.Ok(service.GoalPropose(new GoalProposeRequest(estate.OperatorId, body))).Id;

        JsonElement preview = goal is null ? ProposalCheck(service, estate, body) : service.GoalDue(goal)!.Json;

        Assert.Collection(preview.GetProperty("needs").EnumerateArray(),
            need => AssertNeed(need, "Record research findings", "local-engineering", "missing", null),
            need => AssertNeed(need, "Publish approved findings", null, null, "Approve publication of the findings"),
            need => AssertNeed(need, "Share the approved research summary", null, null, "Approve sharing the research summary"));
    }
}
