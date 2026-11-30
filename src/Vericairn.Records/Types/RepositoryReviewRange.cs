// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Records.Types;

/// <summary>The commit range named by a repository review. A baseline has no base and pins the repository's origin and root.</summary>
public sealed record RepositoryReviewRange(string? Base, string Head, string? Remote, string? Root)
{
    /// <summary>Reads the optional format-3 range on an already validated review.</summary>
    public static RepositoryReviewRange? Of(RecordEnvelope review)
    {
        if (review.Format < 3 || review.Type != "review" || !review.Body.TryGetProperty("range", out JsonElement range)
            || range.ValueKind != JsonValueKind.Object || !range.TryGetProperty("head", out JsonElement head)
            || head.ValueKind != JsonValueKind.String) return null;
        return new(Text("base"), head.GetString()!, Text("remote"), Text("root"));

        string? Text(string key) => range.TryGetProperty(key, out JsonElement property) && property.ValueKind == JsonValueKind.String
            ? property.GetString() : null;
    }

    internal static void Validate(ValidationContext context, RecordEnvelope? subject)
    {
        BodyReader body = context.Body;
        if (!body.Since(3, "range") || body.Nested("range", false) is not BodyReader range) return;
        string? @base = range.Text("base", false, 64, Patterns.GitObjectId, "a lower-case Git commit id");
        range.Text("head", true, 64, Patterns.GitObjectId, "a lower-case Git commit id");
        string? remote = range.Text("remote", false, 2000);
        string? root = range.Text("root", @base is null, 64, Patterns.GitObjectId, "a lower-case Git commit id");
        range.NoOtherKeys();
        if (subject is not { Type: "resource" } || EstateModel.BodyString(subject, "kind") != "repository")
        {
            context.Error("review.range", "A commit range review has a repository resource as its subject.");
            return;
        }

        if (context.Principal(context.Record.By) is not RecordEnvelope reviewer || EstateModel.BodyString(reviewer, "kind") != "human")
            context.Error("review.range", "A commit range review is given by a person.");
        if (@base is not null)
        {
            if (remote is not null || root is not null)
                context.Error("review.range", "Only the repository baseline supplies a remote and root.");
            return;
        }

        string? declaredRemote = RemoteOf(subject);
        if (remote is not null && (!Uri.TryCreate(remote, UriKind.Absolute, out Uri? uri) || uri.Scheme != Uri.UriSchemeHttps
            || uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0))
            context.Error("review.range", "A baseline remote is an HTTPS repository address with no credentials, query or fragment.");
        if (NormalizeRemote(remote) != declaredRemote || RootOf(subject) is string declaredRoot && root != declaredRoot)
            context.Error("review.range", "The baseline's origin and root must match the repository resource's declared identity.");
        if (EstateModel.BodyString(context.Record, "outcome") != "pass")
            context.Error("review.range", "The one repository baseline accepts its history with a passing verdict.");

        if (root is not null && context.Model.OfType("review").Where(other => GoalRules.Before(other, context.Record)).Any(other =>
            Of(other) is { Base: null } previous && previous.Root == root && NormalizeRemote(previous.Remote) == declaredRemote))
        {
            context.Error("review.range-baseline", "A repository's remote and root already have a baseline; register a range with its base for any later review.");
        }
    }

    /// <summary>The repository resource's canonical origin, absent for a local repository.</summary>
    public static string? RemoteOf(RecordEnvelope repository)
    {
        if (!repository.Body.TryGetProperty("location", out JsonElement location) || location.ValueKind != JsonValueKind.Object) return null;
        if (location.TryGetProperty("github", out JsonElement github) && github.ValueKind == JsonValueKind.String)
            return NormalizeRemote("https://github.com/" + github.GetString());
        return location.TryGetProperty("url", out JsonElement url) && url.ValueKind == JsonValueKind.String ? NormalizeRemote(url.GetString()) : null;
    }

    /// <summary>The root identity of a local repository resource, when declared.</summary>
    public static string? RootOf(RecordEnvelope repository) => repository.Body.TryGetProperty("location", out JsonElement location)
        && location.ValueKind == JsonValueKind.Object && location.TryGetProperty("rootCommit", out JsonElement root)
        && root.ValueKind == JsonValueKind.String ? root.GetString() : null;

    /// <summary>Normalizes HTTPS and SSH forms of a repository origin without preserving credentials.</summary>
    public static string? NormalizeRemote(string? remote)
    {
        if (remote is null) return null;
        if (remote.StartsWith("git@", StringComparison.Ordinal) && remote.IndexOf(':', StringComparison.Ordinal) is > 4 and int colon)
            remote = "ssh://" + remote[..colon] + "/" + remote[(colon + 1)..];
        if (!Uri.TryCreate(remote, UriKind.Absolute, out Uri? uri) || uri.Scheme is not ("https" or "ssh") || uri.Host.Length == 0)
            return null;
        string path = uri.AbsolutePath.TrimEnd('/');
        if (path.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) path = path[..^4];
        if (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase)) path = path.ToLowerInvariant();
        string authority = uri.IdnHost.ToLowerInvariant() + (uri.IsDefaultPort ? string.Empty : ":" + uri.Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        return "https://" + authority + path;
    }
}
