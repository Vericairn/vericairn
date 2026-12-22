// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Model;

namespace Vericairn.Records.Estate;

/// <summary>Evidence of the reserved act when publication was already recorded by another principal.</summary>
internal static class ReleasePublicationObservations
{
    internal const string Event = "publication-reobserved";

    internal static RecordEnvelope? Find(EstateModel model, RecordEnvelope release, DateTimeOffset at)
    {
        if (release.Type != "release" || EstateModel.BodyString(release, "status") != "published")
            return null;

        return model.About(release.Id, "observation").FirstOrDefault(observation =>
            observation.AtTime >= release.AtTime && observation.AtTime <= at && model.IsCurrent(observation)
            && observation.Subject == release.Reference && EstateModel.BodyString(observation, "kind") == "release"
            && GoalPredicates.FieldString(observation, "facts.event") == Event
            && GoalPredicates.FieldString(observation, "facts.publishedAt") == EstateModel.BodyString(release, "publishedAt")
            && GoalPredicates.FieldString(observation, "facts.url") == EstateModel.BodyString(release, "url")
            && FlowPosition.IsReservedAct(model, observation)
            && !FlowPosition.IsReservedAct(model, release));
    }
}
