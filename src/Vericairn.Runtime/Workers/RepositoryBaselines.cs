// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Workers;

/// <summary>The exact head this machine saw when a repository was registered or when the estate adopted run exposure.</summary>
internal static class RepositoryBaselines
{
    internal static bool Remember(string estate, RepositoryObservation observation)
    {
        if (!Ulid.IsValid(estate) || !Patterns.GitObjectId.IsMatch(observation.RootCommit) || !Patterns.GitObjectId.IsMatch(observation.Commit))
            return false;
        string path = PathFor(estate, RepositoryReviewRange.NormalizeRemote(observation.Remote), observation.RootCommit);
        try
        {
            if (File.Exists(path)) return true;
            OwnerOnlyState.CreateDirectory(Path.GetDirectoryName(path)!, VericairnHome.Path());
            string temporary = path + "." + Guid.NewGuid().ToString("N");
            try
            {
                OwnerOnlyState.WriteAllBytes(temporary, Encoding.ASCII.GetBytes(observation.Commit));
                File.Move(temporary, path);
                return true;
            }
            catch (IOException) when (File.Exists(path))
            {
                return true;
            }
            finally
            {
                File.Delete(temporary);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    internal static bool Matches(string? estate, RepositoryReviewRange range) =>
        range is { Base: null, Root: string root }
        && CapturedHead(estate, range.Remote, root) is string captured && captured == range.Head;

    internal static string? CapturedHead(string? estate, string? remote, string root)
    {
        if (estate is null || !Ulid.IsValid(estate) || !Patterns.GitObjectId.IsMatch(root)) return null;
        string path = PathFor(estate, RepositoryReviewRange.NormalizeRemote(remote), root);
        try
        {
            if (!File.Exists(path) || OwnerOnlyState.IsOwnRegularFile(path) == false
                || new DirectoryInfo(Path.GetDirectoryName(path)!).LinkTarget is not null) return null;
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            Span<byte> recorded = stackalloc byte[65];
            int size = stream.ReadAtLeast(recorded, recorded.Length, throwOnEndOfStream: false);
            string head = Encoding.ASCII.GetString(recorded[..size]);
            return Patterns.GitObjectId.IsMatch(head) ? head : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static bool NamesRepository(RecordEnvelope resource, RepositoryObservation observation) =>
        EstateModel.BodyString(resource, "kind") == "repository"
        && RepositoryReviewRange.RemoteOf(resource) == RepositoryReviewRange.NormalizeRemote(observation.Remote)
        && (RepositoryReviewRange.RootOf(resource) is not string root || root == observation.RootCommit);

    private static string PathFor(string estate, string? remote, string root)
    {
        string identity = ContentHash.Sha256(Encoding.UTF8.GetBytes((remote ?? string.Empty) + "\n" + root))["sha256:".Length..];
        return Path.Combine(VericairnHome.Path(), "estates", estate, "repository-baselines", identity);
    }
}
