// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    private sealed record UpgradeRepository(string Commit, bool? Clean);

    private Problem? CheckUpgradePin(EstateModel model, out string? commit)
    {
        commit = null;
        if (model.Manifest is not { Profile: "repository-synced" } manifest) return null;

        ISourceAdapter? source = Providers.Source("git");
        if (source is not ISourceHeadFiles committedFiles)
        {
            for (DirectoryInfo? directory = new(session.Root); directory is not null; directory = directory.Parent)
            {
                string marker = Path.Combine(directory.FullName, ".git");
                if (File.Exists(marker) || Directory.Exists(marker))
                    return Unreadable("The installed Git adapter cannot read the checked-out pin");
            }
            return null;
        }

        var paths = new List<string> { EstateLayout.ManifestPath };
        if (manifest.Release is { } release && model.ById.TryGetValue(release.Id, out RecordEnvelope? observation))
            paths.Add(observation.ExpectedPath);

        SourceHeadFiles? head;
        try
        {
            try
            {
                head = committedFiles.ReadFilesAtHead(session.Root, paths);
            }
            catch (ProviderRefusedException error) when (error.InnerException is FileNotFoundException or DirectoryNotFoundException)
            {
                // Git's background maintenance can pack objects while they are read, and a folder of them is gone. They are all in the pack.
                head = committedFiles.ReadFilesAtHead(session.Root, paths);
            }
            if (head is null) return null;
            if (head.Commit is null) return Commit(EstateLayout.ManifestPath);

            // Compare with the exact commit the restore point will name. A separate working-tree observation supplies only the warning.
            foreach (string path in paths)
            {
                if (!head.Files.TryGetValue(path, out byte[]? saved)) return Commit(path);
                byte[]? current = EstateFiles.TryReadAllBytes(session.Root, path, exactCase: true);
                if (current is null) return Unreadable($"The working file {path} is absent");
                if (!current.AsSpan().SequenceEqual(saved)) return Commit(path);
            }
        }
        catch (Exception error) when (error is ProviderRefusedException or IOException or UnauthorizedAccessException)
        {
            return Unreadable(error.Message.TrimEnd('.'));
        }

        commit = head.Commit;
        return null;

        static Problem Commit(string path) => new("refused",
            $"The present release pin must be committed before upgrading. Commit {path}, then run the upgrade again. Nothing changed.", []);

        static Problem Unreadable(string reason) => new("refused",
            $"Could not verify the present release pin before upgrading. {reason}. Correct that, or upgrade in an independent clone of the repository (git clone --no-local), then run the upgrade again. Nothing changed.", []);
    }
}
