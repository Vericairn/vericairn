// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Security.Cryptography;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// Made-up credentials for the secret scan's rows, one for each of several rules. All but the last rule accept a credential only before a
/// quote, a space, a semicolon or the line's end. Git closes an address with a bracket. Each value is made here, so that no file holds one.
/// </summary>
internal static class MadeUpCredentials
{
    private static readonly (string Rule, string Prefix, string Characters, int Length, string End)[] Kinds =
    [
        ("npm-access-token", "np" + "m_", "abcdefghijklmnopqrstuvwxyz0123456789", 36, ""),
        ("stripe-access-token", "sk" + "_live_", "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789", 32, ""),
        ("gcp-api-key", "AI" + "za", "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789", 35, ""),
        ("anthropic-api-key", "sk-" + "ant-ap" + "i03-", "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789", 93, "AA"),
        ("openai-api-key", "s" + "k-", "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789", 20, "T3Blbk" + "FJ"),
        ("digitalocean-pat", "do" + "p_v1_", "0123456789abcdef", 64, ""),
        ("rubygems-api-token", "ruby" + "gems_", "0123456789abcdef", 48, ""),
        ("github-pat", "gh" + "p_", "ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789", 36, ""),
    ];

    internal static IEnumerable<(string Rule, string Value)> OfEveryKind()
    {
        foreach ((string rule, string prefix, string characters, int length, string end) in Kinds)
            yield return (rule, prefix + RandomNumberGenerator.GetString(characters, length) + end
                + (rule == "openai-api-key" ? RandomNumberGenerator.GetString(characters, length) : ""));
    }

    /// <summary>
    /// FIX-277: a private key, a token of a fixed form and a generic key, each with one of the words true, false and null at the beginning,
    /// inside and at the end of what varies in it: the rule that finds it, the word and its place, and a text that holds it. The other
    /// characters are fixed, so that exactly this rule finds it each time.
    /// </summary>
    internal static IEnumerable<(string Rule, string Case, string Text)> HoldingAWord()
    {
        const string letters = "hwqmvrdkzbtnyjcpxsgfHWQMVRDKZBTNYJCPXSGF";
        const string mixed = "h7wq2mvr9dkz4btn6yjc3pxs8gfh5wqm";
        foreach ((string rule, string word, string at) in new[]
        {
            ("private-key", "false", "beginning"), ("private-key", "False", "inside"), ("private-key", "FALSE", "end"),
            ("github-pat", "false", "beginning"), ("github-pat", "False", "inside"), ("github-pat", "null", "end"),
            ("generic-api-key", "true", "beginning"), ("generic-api-key", "false", "inside"), ("generic-api-key", "NULL", "end"),
        })
        {
            string text = rule switch
            {
                "private-key" => "-----BEGIN RSA PRIVATE" + " KEY-----\n"
                    + string.Concat(With(string.Concat(Enumerable.Repeat(letters, 8))).Chunk(64).Select(line => new string(line) + "\n"))
                    + "-----END RSA PRIVATE" + " KEY-----",
                "github-pat" => "Use " + "gh" + "p_" + With(letters[..36]),
                _ => "widget_token = \"" + With(mixed) + "\"",
            };
            yield return (rule, word + " at " + at, text);

            string With(string characters)
            {
                int start = at switch { "beginning" => 0, "inside" => (characters.Length - word.Length) / 2, _ => characters.Length - word.Length };
                return characters[..start] + word + characters[(start + word.Length)..];
            }
        }
    }
}
