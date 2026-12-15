// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Runtime.Workers;

internal static class EffectStopIdentity
{
    internal static string Replacement(string identity, string earlierId) => identity + ":exposure:" + earlierId;

    internal static string Base(RecordEnvelope stopped)
    {
        string identity = EstateModel.BodyString(stopped, "identity")!;
        int replacement = identity.IndexOf(":exposure:", StringComparison.Ordinal);
        return replacement < 0 ? identity : identity[..replacement];
    }

    internal static bool IsCurrentUndispatched(EstateModel model, RecordEnvelope stopped)
    {
        RecordEnvelope current = model.Latest(stopped);
        return EstateModel.BodyString(current, "status") is "not-started" or "known-failure"
            && EstateModel.BodyString(current, "dispatchedAt") is null
            && Latest(model, Base(stopped), stopped).Reference == stopped.Reference;
    }

    internal static RecordEnvelope Latest(EstateModel model, string identity, RecordEnvelope stopped)
    {
        var stops = model.OfType("operation").Where(candidate => OutwardExposure.IsStop(candidate)
            && EstateModel.BodyString(candidate, "identity")?.StartsWith(Replacement(identity, ""), StringComparison.Ordinal) == true)
            .ToLookup(candidate => EstateModel.BodyString(candidate, "identity"));
        // Signed operation identities are unique. Bound the walk when inspecting invalid imported records.
        var visited = new HashSet<string>(StringComparer.Ordinal) { stopped.Id };
        while (stops[Replacement(identity, stopped.Id)].FirstOrDefault(next => visited.Add(next.Id)) is { } next)
            stopped = next;
        return stopped;
    }
}
