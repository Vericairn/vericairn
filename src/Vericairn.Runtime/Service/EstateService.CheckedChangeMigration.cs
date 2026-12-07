// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Types;
using Vericairn.Runtime.Upgrade;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private static Problem? RefuseCheckedChangePinMove(EstateModel model, UpgradePlan plan, UpgradeRequest request)
    {
        if (CheckedChangeUpgrade.ReadsList(plan.FromPin) || !CheckedChangeUpgrade.ReadsList(plan.ToPin)) return null;
        string? by = request.Check ? request.By ?? model.RootOperator : request.By;
        if (CheckedChangeUpgrade.IsRootInventoryAuthor(model, by)) return null;
        const string message = "The upgrade that enables checked-change lists must be signed by the root operator. Nothing changed.";
        if (by is not null && (model.HasRole(by, Roles.Operator) || model.HasScope(by, Scopes.LocalEngineering)))
            return CheckedChangeConversionProblem(message);
        return new Problem("refused", message, [new("error", "migration.author", "migration", message)]);
    }
}
