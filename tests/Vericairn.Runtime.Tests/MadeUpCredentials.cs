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
}
