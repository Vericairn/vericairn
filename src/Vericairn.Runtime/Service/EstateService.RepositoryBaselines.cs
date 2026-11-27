// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Upgrade;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private List<RepositoryObservation> RepositoryHeadsAtExposureAdoption(EstateModel model, UpgradePlan plan)
    {
        if (!HasExposure(plan.ToPin) || HasExposure(plan.FromPin) || Providers.Source("git") is not { } source)
            return [];
        var snapshots = new List<RepositoryObservation>();
        IReadOnlyDictionary<string, string> clones;
        try { clones = RepositoryClones.All(session.Manifest.Estate); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return [];
        }
        foreach (RecordEnvelope repository in model.Current("resource").Where(r => EstateModel.BodyString(r, "kind") == "repository"))
        {
            string? clone = model.Chain(repository).Reverse().Select(clones.GetValueOrDefault).FirstOrDefault(path => path is not null);
            clone ??= session.Root;
            try
            {
                RepositoryObservation snapshot = source.Inspect(clone);
                if (RepositoryBaselines.NamesRepository(repository, snapshot)) snapshots.Add(snapshot);
            }
            catch (Exception exception) when (exception is ProviderRefusedException or IOException or UnauthorizedAccessException)
            {
                // A repository that cannot be inventoried at adoption has no adoption baseline.
            }
        }
        return snapshots;
    }

    private static bool HasExposure(string pin) => pin.StartsWith("release ", StringComparison.Ordinal)
        && System.Version.TryParse(pin["release ".Length..].Split(' ', 2)[0], out System.Version? release) && release >= new System.Version(0, 9, 5);
}
