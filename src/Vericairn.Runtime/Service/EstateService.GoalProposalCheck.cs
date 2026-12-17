// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Templates;
using Vericairn.Runtime.Workers;
using static Vericairn.Runtime.Service.EstateServiceValues;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    /// <inheritdoc />
    public GoalProposeCheckResponse GoalProposeCheck(GoalProposeCheckRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Repository is not null && !Ulid.IsValid(request.Repository))
            return Failed(InspectionProblem("The repository is named by a ULID."));

        using IDisposable stage = ClientOperationActivity.Stage("waiting to check the goal proposal");
        lock (gate)
        {
            if (McpActive)
                return Failed(new Problem("mcp.record-reach", "Goal proposal checks are available through the local runtime API.", []));

            ClientOperationActivity.Report("validating the proposed goal");
            EstateModel model = session.Load();
            var proposal = new GoalProposeRequest(request.By, request.Body, request.Supersedes) { FromRun = request.FromRun };
            (RecordDraft? draft, Problem? problem) = GoalProposalDraft(model, proposal);
            if (draft is null) return Failed(problem!);

            (AuthoredRecord? unsigned, problem) = AuthorUnsignedLocked(draft, model);
            if (unsigned is null) return Failed(problem!);

            RecordEnvelope goal = unsigned.Envelope;
            var check = new GoalStepRequest(request.By, request.Repository, Branch: request.Branch,
                Base: request.Base, Configuration: request.Configuration) { Check = true };
            var custody = new Lazy<MachineDeviceInventory>(() => MachineDeviceInventory.Read(session.Home));
            Lazy<RecordEnvelope?> estateRepository = runAdmission.PreviewEstateRepository(model);
            ClientOperationActivity.Report("checking the proposed goal's reachable steps and their exposure");
            Routing.Machine machine = Machine(model, custody, attributePresenceWrites: false);
            StandingAgents.Agent? standing = StandingAgents.IsStanding(goal)
                ? StandingAgents.Derive(model, goal, machine.Now, Duties(model, goal, machine.Now)) : null;
            GoalStepResponse[] steps = ProposalSteps(model, goal, machine, standing).Select(Inspect).ToArray();
            ClientOperationActivity.Report("checking the proposed goal's input exposure");
            RunExposure inputs = runAdmission.ProposalInputs(model, goal, estateRepository.Value);
            problem = inputs.Refusal ?? steps.Select(step => step.Problem).FirstOrDefault(refusal => refusal is not null);
            string message = steps.Length == 0
                ? "Checked the proposal's inputs. It has no reachable steps to check now. Nothing was recorded or dispatched."
                : "Checked the proposal's inputs and reachable steps. Nothing was recorded or dispatched.";
            return new GoalProposeCheckResponse(message, problem is null, Element(inputs.Document), steps, problem)
            {
                Needs = standing is null ? null : StandingProposalNeeds(model, model, standing, () => machine, machine.Now),
            };

            GoalStepResponse Inspect(Taken step)
            {
                FlowStep? declaration = step.Step?.Step ?? step.Standing?.Step;
                IReadOnlyList<string>? permitted = null;
                Problem? refusal = declaration is not null && step.Route.State is "agent" or "person" or "reserved"
                    ? StepPathProblem(model, goal, step, declaration, out permitted) : null;
                StepInspection inspection = InspectStep(model, goal, check, step, includeBasis: false, custody: custody, proposal: true, previewEstateRepository: estateRepository);
                refusal ??= inspection.Problem;
                return inspection.Report(new GoalStepResponse(goal.Id, "check", refusal?.Message ?? step.Route.Reason,
                    refusal is null, step.Key, step.Route.State, step.Route.Principal, Problem: refusal), permitted);
            }
        }

        static GoalProposeCheckResponse Failed(Problem problem) => new(problem.Message, false, Problem: problem);
    }

    private IEnumerable<Taken> ProposalSteps(EstateModel model, RecordEnvelope goal, Routing.Machine machine, StandingAgents.Agent? standing)
    {
        if (standing is not null)
        {
            return StandingCardSteps(NextEligible.Standing(model, standing, machine, proposal: true));
        }

        if (FlowRuns.IsRun(goal))
        {
            NextEligible.FlowRunRoutes flow = NextEligible.FlowRoutes(model, goal, machine);
            if (flow.Position.Work is not { } order) return [];

            return flow.Steps.Select(PreviewRoute).OfType<Taken>();

            Taken? PreviewRoute(NextEligible.FlowStepRoute step)
            {
                NextEligible.Route? route = step.Route;
                FlowStep declaration = step.Step.Step;
                if (route is null && !step.Step.Waiting && step.Step is { State: "stopped", Stop: "person" }
                    && declaration.Kind is "effect" or "exchange")
                {
                    route = new NextEligible.Route(declaration.Role, declaration.Reserved, new Routing.Source(null, "the flow"),
                        [], "effect", step.Step.Principal, null, null, null, null, [], [], string.Join(" ", step.Step.Reasons));
                }

                return route is null ? null : new Taken(order, step.Name, declaration.Title, route, flow.Position, step.Step, step.Review, step.Attention);
            }
        }

        return NextEligible.Routes(model, goal, machine).Eligible.Select(step =>
        {
            string key = EstateModel.BodyString(step.Order, "key") ?? step.Order.Id;
            return new Taken(step.Order, key, EstateModel.BodyString(step.Order, "title") ?? key, step.Route!);
        });
    }
}
