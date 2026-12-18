// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using Vericairn.Records.Canonical;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;

namespace Vericairn.Records.Types;

/// <summary>Shared source identities for software release checks and the evidence that answers them.</summary>
internal static class SoftwareVerificationSource
{
    internal static string? Repository(RecordEnvelope repository)
    {
        if (repository.Type != "resource" || EstateModel.BodyString(repository, "kind") != "repository") return null;
        string? identity = RepositoryReviewRange.RemoteOf(repository)
            ?? (RepositoryReviewRange.RootOf(repository) is string root ? LocalRepository(root) : null);
        return identity is { Length: <= 500 } ? identity : null;
    }

    internal static string LocalRepository(string root) => "root:" + root;

    // An argument vector has distinct argument boundaries even when two display strings look the same.
    internal static string Command(JsonElement argv) => ContentHash.Sha256(CanonicalJson.SerializeUtf8(argv));

    internal static bool IsGitHubId(string id) =>
        long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out long number)
        && number > 0 && id == number.ToString(CultureInfo.InvariantCulture);

    internal static string? GitHubRunRepository(string location, string runId)
    {
        if (!IsGitHubId(runId) || !Uri.TryCreate(location, UriKind.Absolute, out Uri? run)
            || run.Scheme != Uri.UriSchemeHttps || !run.IsDefaultPort || run.UserInfo.Length != 0
            || run.Query.Length != 0 || run.Fragment.Length != 0
            || !run.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string[] path = run.AbsolutePath.Split('/');
        if (path is not ["", var owner, var name, "actions", "runs", var reportedId] || reportedId != runId)
        {
            return null;
        }

        string repository = owner + "/" + name;
        return Patterns.GitHubRepository.IsMatch(repository) ? RepositoryReviewRange.NormalizeRemote("https://github.com/" + repository) : null;
    }
}
