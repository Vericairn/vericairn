// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Types;

namespace Vericairn.Runtime.Providers;

/// <summary>A pre-push refusal that can be printed without revealing a commit's message or contents.</summary>
internal sealed class GuardRefusedException(string code, string message, Exception? cause = null) : Exception(message, cause)
{
    /// <summary>The stable refusal code printed by the guard.</summary>
    public string Code { get; } = code;
}

/// <summary>A branch update proposed by Git's pre-push protocol.</summary>
internal sealed class GuardRefUpdate
{
    private const int MaxLineLength = 4096;
    private const int MaxUpdates = 4096;
    private const string BranchPrefix = "refs/heads/";

    private GuardRefUpdate(string reference, string? head, string? remoteHead)
    {
        Reference = reference;
        Branch = reference[BranchPrefix.Length..];
        Head = head;
        RemoteHead = remoteHead;
    }

    /// <summary>The explicit destination ref.</summary>
    public string Reference { get; }

    /// <summary>The destination branch's name.</summary>
    public string Branch { get; }

    /// <summary>The proposed object id, or null for a deletion.</summary>
    public string? Head { get; }

    /// <summary>The current remote head Git saw, or null when the branch did not exist.</summary>
    public string? RemoteHead { get; }

    /// <summary>Reads every proposed update, refusing malformed, duplicate or unsupported refs before any judgment passes.</summary>
    public static IReadOnlyList<GuardRefUpdate> Read(TextReader input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var updates = new List<GuardRefUpdate>();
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
            GuardRefUpdate update = ParseLine(new string(line, 0, contentLength));
            if (!seen.Add(update.Reference)) throw InvalidLine();
            updates.Add(update);
            length = 0;
        }
        if (length != 0) throw InvalidLine();
        return updates;
    }

    private static GuardRefUpdate ParseLine(string line)
    {
        string[] fields = line.Split(' ');
        if (fields.Length != 4 || fields.Any(field => field.Length == 0 || field.Any(char.IsControl))
            || !Patterns.GitObjectId.IsMatch(fields[1]) || !Patterns.GitObjectId.IsMatch(fields[3]) || fields[1].Length != fields[3].Length)
            throw InvalidLine();

        string reference = fields[2];
        if (reference.StartsWith("refs/tags/", StringComparison.Ordinal))
            throw new GuardRefusedException("guard.tag", "Tag updates are refused by the push guard.");
        if (!reference.StartsWith(BranchPrefix, StringComparison.Ordinal) || reference.Length == BranchPrefix.Length)
            throw new GuardRefusedException("guard.ref", "Only branch updates are allowed. Select a destination under refs/heads/.");

        string? head = fields[1].All(character => character == '0') ? null : fields[1];
        string? remoteHead = fields[3].All(character => character == '0') ? null : fields[3];
        if ((fields[0] == "(delete)") != (head is null) || head is null && remoteHead is null) throw InvalidLine();
        return new(reference, head, remoteHead);
    }

    private static GuardRefusedException InvalidLine() =>
        new("guard.ref", "Git supplied an incomplete or invalid pre-push ref update. Retry with an explicit branch ref.");
}
