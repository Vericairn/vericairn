// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using Vericairn.Adapters.Git;

namespace Vericairn.Runtime.Tests;

/// <summary>The parts that the secret scanner reads of a line that names a person. The scanner's own rows are in the history tests.</summary>
public sealed class GitPersonLinesTests
{
    [Theory]
    [InlineData("author Jane Doe <jane@example.invalid> 1790000000 +0000", "Jane Doe|jane@example.invalid|jane|example.invalid|1790000000 +0000")]
    [InlineData("committer Jane <value> 1790000000 +0000 trailing", "Jane|value|1790000000 +0000 trailing")]
    [InlineData("tagger <a@b@c> 1 +0000", "a@b@c|a|b|c|1 +0000")]
    [InlineData(" tagger Jane@home <jane> 1 +0000", "Jane@home|Jane|home|jane|1 +0000")]
    [InlineData("author Jane<x>y<z> 1 +0000", "Jane|x|y|z|1 +0000")]
    [InlineData("Co-authored-by: Jane Doe <jane@example.invalid>", "Jane Doe|jane@example.invalid|jane|example.invalid")]
    [InlineData("signed-off-BY : Jane <@jane>\r", "Jane|@jane|jane")]
    [InlineData(" Reviewed-by:\t<jane>", "jane")]
    [InlineData("Cc: Jane <jane>", "Jane|jane")]
    // Other lines keep to the text, also where a message speaks of code.
    [InlineData("fix: return Cache<ApiKey, SomeLongOptionsName1234>", null)]
    [InlineData("See List<string> and Co-authored-by: Jane <jane>", null)]
    [InlineData("Co-authored-by: Jane Doe", null)]
    [InlineData("-by: Jane <jane>", null)]
    [InlineData("author", null)]
    public void EachPartStandsOnALineOfItsOwn(string line, string? parts)
    {
        foreach (string text in new[] { line, "First line\n\n" + line, line + "\nAnother <line>\n" })
        {
            GitPersonLines? people = GitPersonLines.Read(Encoding.UTF8.GetBytes(text), out byte[] added);

            string scanned = text + Encoding.UTF8.GetString(added);
            Assert.StartsWith(text, scanned, StringComparison.Ordinal);
            if (parts is null)
            {
                Assert.Null(people);
                Assert.Empty(added);
                continue;
            }
            string[] own = text.TrimEnd('\n').Split('\n');
            string[] lines = scanned.TrimEnd('\n').Split('\n');
            string[] expected = parts.Split('|');
            Assert.Equal(own.Length + 2 * expected.Length, lines.Length);
            for (int index = 0; index < expected.Length; index++)
            {
                int number = own.Length + 2 * index + 2;
                Assert.Equal("#", lines[number - 2]);
                Assert.Equal(expected[index], lines[number - 1]);
                Assert.Null(people!.Origin(number - 1, 1, 1));
                // The first and the last character of the part lead back to the same characters of the text.
                (int at, int first, int last) = people.Origin(number, 1, expected[index].Length)!.Value;
                Assert.Equal(expected[index], own[at - 1][(first - 1)..last]);
            }
            Assert.Null(people!.Origin(own.Length, 1, 1));
            Assert.Null(people.Origin(lines.Length + 2, 1, 1));
        }
    }
}
