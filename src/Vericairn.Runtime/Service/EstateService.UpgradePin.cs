// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private Problem? RefuseUncommittedUpgradePin(EstateModel model, RepositoryObservation? repository)
    {
        if (model.Manifest is not { Profile: "repository-synced" } manifest) return null;
        if (repository is null)
        {
            // The adapter observes repositories with a commit. An estate in an unborn repository still needs its pin committed.
            string metadata = Path.Combine(session.Root, ".git");
            return File.Exists(metadata) || Directory.Exists(metadata) ? Commit(EstateLayout.ManifestPath) : null;
        }

        ISourceAdapter? source = Providers.Source("git");
        if (!Committed(EstateLayout.ManifestPath)) return Commit(EstateLayout.ManifestPath);
        if (manifest.Release is { } release && model.ById.TryGetValue(release.Id, out RecordEnvelope? observation)
            && !Committed(observation.ExpectedPath)) return Commit(observation.ExpectedPath);
        return null;

        // Compare with the same commit the restore point will name. The index and other working files may contain separate work.
        bool Committed(string path) => source?.FileAtCommit(session.Root, repository.Commit, path) is { } committed
            && EstateFiles.TryReadAllBytes(session.Root, path, exactCase: true) is { } current
            && current.AsSpan().SequenceEqual(committed);

        static Problem Commit(string path) => new("refused",
            $"The present release pin must be committed before upgrading. Commit {path}, then run the upgrade again. Nothing changed.", []);
    }
}
