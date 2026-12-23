// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Model;

namespace Vericairn.Records.Estate;

/// <summary>Evidence of the reserved act against the exact published release.</summary>
internal static class ReleasePublicationObservations
{
    internal const string Event = "publication-reobserved";

    // Prefer the original signed act, then the first re-observation that can settle this step.
    // Flow derivation can keep a lapsed act to explain why the step is still stopped.
    internal static RecordEnvelope? Find(EstateModel model, RecordEnvelope release, DateTimeOffset at,
        DateTimeOffset? dueAt = null, bool includeLapsed = false)
    {
        if (release.Type != "release" || EstateModel.BodyString(release, "status") != "published")
            return null;

        RecordEnvelope? lapsed = null;
        if (FlowPosition.IsReservedAct(model, release))
        {
            if (!FlowPosition.ReservedActLapsed(model, release, at, dueAt))
                return release;
            lapsed = release;
        }

        foreach (RecordEnvelope observation in model.About(release.Id, "observation").Where(observation =>
            observation.AtTime >= release.AtTime && observation.AtTime <= at && model.IsCurrent(observation)
            && observation.Subject == release.Reference && EstateModel.BodyString(observation, "kind") == "release"
            && GoalPredicates.FieldString(observation, "facts.event") == Event
            && GoalPredicates.FieldString(observation, "facts.publishedAt") == EstateModel.BodyString(release, "publishedAt")
            && GoalPredicates.FieldString(observation, "facts.url") == EstateModel.BodyString(release, "url")
            && FlowPosition.IsReservedAct(model, observation)))
        {
            if (!FlowPosition.ReservedActLapsed(model, observation, at, dueAt))
                return observation;
            lapsed ??= observation;
        }

        return includeLapsed ? lapsed : null;
    }
}
