// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Adapters.Git;

/// <summary>One Git destination, with its full verified protocol name for disclosure judgment.</summary>
internal sealed record GitGuardUpdate(string Destination, string? Head, string? RemoteHead, bool IsTag)
    : GuardUpdate(Destination, Head, RemoteHead)
{
    internal string Reference => (IsTag ? GitPrePushUpdates.TagPrefix : GitPrePushUpdates.BranchPrefix) + Destination;
}

/// <summary>Converts Git's pre-push input into the destinations and revisions judged by the guard.</summary>
internal static class GitPrePushUpdates
{
    private const int MaxLineLength = 4096;
    private const int MaxUpdates = 4096;
    internal const string BranchPrefix = "refs/heads/";
    internal const string TagPrefix = "refs/tags/";

    /// <summary>Reads every proposed update, refusing malformed, duplicate or unsupported refs before any judgment passes.</summary>
    public static IReadOnlyList<GitGuardUpdate> Read(TextReader input, bool includeTags = false)
    {
        ArgumentNullException.ThrowIfNull(input);
        var updates = new List<GitGuardUpdate>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var line = new char[MaxLineLength];
        int length = 0;
        for (int character; (character = input.Read()) != -1;)
        {
            if (character != '\n')
            {
                if (length == line.Length) throw InvalidLine();
                line[length++] = (char)character;
                continue;
            }

            // Git's protocol is line terminated. Accept CRLF for the same hook on all platforms.
            int contentLength = length > 0 && line[length - 1] == '\r' ? length - 1 : length;
            if (updates.Count == MaxUpdates) throw InvalidLine();
            GitGuardUpdate update = ParseLine(new string(line, 0, contentLength), includeTags);
            if (!seen.Add(update.Reference)) throw InvalidLine();
            updates.Add(update);
            length = 0;
        }
        if (length != 0) throw InvalidLine();
        return updates;
    }

    private static GitGuardUpdate ParseLine(string line, bool includeTags)
    {
        string[] fields = line.Split(' ');
        if (fields.Length != 4 || fields.Any(field => field.Length == 0 || field.Any(char.IsControl))
            || !Patterns.GitObjectId.IsMatch(fields[1]) || !Patterns.GitObjectId.IsMatch(fields[3]) || fields[1].Length != fields[3].Length)
            throw InvalidLine();

        string reference = fields[2];
        bool isTag = reference.StartsWith(TagPrefix, StringComparison.Ordinal);
        if (isTag && !includeTags)
            throw new GuardRefusedException("guard.tag", "Tag updates are refused by the push guard (guard.tags).");
        if (isTag ? reference.Length == TagPrefix.Length
            : !reference.StartsWith(BranchPrefix, StringComparison.Ordinal) || reference.Length == BranchPrefix.Length)
            throw new GuardRefusedException("guard.ref", "Select an explicit branch or allowed tag destination.");

        string? head = fields[1].All(character => character == '0') ? null : fields[1];
        string? remoteHead = fields[3].All(character => character == '0') ? null : fields[3];
        if ((fields[0] == "(delete)") != (head is null) || head is null && remoteHead is null) throw InvalidLine();
        return new(reference[(isTag ? TagPrefix.Length : BranchPrefix.Length)..], head, remoteHead, isTag);
    }

    private static GuardRefusedException InvalidLine() =>
        new("guard.ref", "Git supplied an incomplete or invalid pre-push ref update. Retry with an explicit branch or allowed tag ref.");
}
