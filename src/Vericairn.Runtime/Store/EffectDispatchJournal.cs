// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Processes;
using Vericairn.Records.Signing;

namespace Vericairn.Runtime.Store;

internal enum EffectDispatchEvidence { Unavailable, NeverDispatched, PossibleDispatch }

/// <summary>Clone-scoped evidence written by the effect route under the working-tree write lock.</summary>
internal sealed class EffectDispatchJournal(EstateSession session)
{
    private string DirectoryPath => Path.Combine(Path.GetDirectoryName(
        EstateLocations.LiveStorePath(session.Root, session.Manifest.Estate, session.Manifest.Profile, session.Home))!, "effect-dispatch");

    private string PathFor(string kind, RecordEnvelope attempt) => Path.Combine(DirectoryPath, kind + "-" + attempt.Id);

    internal EffectDispatchEvidence Read(RecordEnvelope attempt)
    {
        if (HasClaim(attempt)) return EffectDispatchEvidence.PossibleDispatch;
        return Matches(PathFor("held", attempt), attempt)
            ? EffectDispatchEvidence.NeverDispatched : EffectDispatchEvidence.Unavailable;
    }

    internal bool RecordNeverDispatched(RecordEnvelope attempt) =>
        !HasClaim(attempt) && Record("held", attempt);

    internal bool RecordClaim(RecordEnvelope attempt) => Record("claimed", attempt);

    // The claim can reserve a possible dispatch without proving it. Handoff is positive evidence for an exact dispatch revision.
    internal bool RecordHandoff(RecordEnvelope dispatch) => Record("handoff", dispatch);

    internal bool HasHandoff(RecordEnvelope dispatch) => Matches(PathFor("handoff", dispatch), dispatch);

    // The checked route writes this after observing the original provider's outcome.
    internal bool RecordObservedSuccess(RecordEnvelope outcome) => Record("observed", outcome);

    internal bool HasObservedSuccess(RecordEnvelope outcome) => Matches(PathFor("observed", outcome), outcome);

    private bool HasClaim(RecordEnvelope attempt)
    {
        try
        {
            // A partial or unreadable claim still reserves the attempt.
            _ = File.GetAttributes(PathFor("claimed", attempt));
            return true;
        }
        catch (FileNotFoundException) { return false; }
        catch (DirectoryNotFoundException) { return false; }
        catch (Exception error) when (HistoryMemory.Unavailable(error)) { return true; }
    }

    private bool Record(string kind, RecordEnvelope attempt)
    {
        if (session.WriteLock is not { Held: true }) return false;
        string relative = Path.GetRelativePath(session.Root, DirectoryPath);
        if (!Path.IsPathRooted(relative) && !relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            return false;

        string path = PathFor(kind, attempt);
        try
        {
            OwnerOnlyState.CreateDirectory(DirectoryPath, session.Home);
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = OwnerOnlyState.FileMode;
            using var stream = new FileStream(path, options);
            stream.Write(Encoding.ASCII.GetBytes(attempt.ComputedHash));
            stream.Flush(flushToDisk: true);
            return true;
        }
        catch (IOException) { return Matches(path, attempt); }
        catch (Exception error) when (HistoryMemory.Unavailable(error)) { return false; }
    }

    private static bool Matches(string path, RecordEnvelope attempt)
    {
        try
        {
            if (OwnerOnlyState.IsOwnRegularFile(path) == false
                || !OperatingSystem.IsWindows() && File.GetUnixFileMode(path) != OwnerOnlyState.FileMode)
                return false;
            using var stream = new FileStream(RegularFileHandle.Open(path), FileAccess.Read);
            byte[] hash = Encoding.ASCII.GetBytes(attempt.ComputedHash);
            if (stream.Length != hash.Length) return false;
            Span<byte> bytes = stackalloc byte[hash.Length];
            stream.ReadExactly(bytes);
            return bytes.SequenceEqual(hash) && stream.ReadByte() == -1;
        }
        catch (Exception error) when (HistoryMemory.Unavailable(error)) { return false; }
    }
}
