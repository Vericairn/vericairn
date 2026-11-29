// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Security.Cryptography;
using System.Text.Json;
using Vericairn.Records.Estate;

namespace Vericairn.Records.Tests;

public sealed class ClaudeOutputRedactorTests
{
    [Theory]
    [InlineData("unicode-box")]
    [InlineData("ascii-box")]
    [InlineData("timestamp")]
    [InlineData("quote")]
    [InlineData("concatenated-json")]
    [InlineData("soft-break")]
    [InlineData("intervening-json")]
    [InlineData("/")]
    [InlineData(".")]
    [InlineData(",")]
    [InlineData("|")]
    [InlineData("…")]
    [InlineData("url-path")]
    [InlineData("body")]
    public void TheProvisionIsWithheldDespiteDecorationOrMissingPrefix(string form)
    {
        string token = Token();
        string[] input = form switch
        {
            "unicode-box" => Wrap(70, "│", "│"),
            "ascii-box" => Wrap(70, "|", "|"),
            "timestamp" => Wrap(80, "2026-11-27T21:00:00Z ", ""),
            "quote" => Wrap(80, "> ", ""),
            "concatenated-json" => ["\"diagnostic: " + token[..80] + "\" +", "\"" + token[80..] + "\""],
            "soft-break" => Wrap(75, "", "="),
            "intervening-json" => [token[..100], """{"type":"status"}""", token[100..]],
            "body" => ["status(" + token[13..] + ")"],
            "url-path" => ["https://example.invalid/" + token[..60] + "/path/" + token[60..]],
            _ => [token[..60] + form + token[60..]],
        };
        var redactor = new SecretShapes.OutputRedactor(containsProvision: line => SecretShapes.ContainsProvisionFragment(line, token));
        string[] safe = Redact(redactor, ["{unrelated}", .. input, "{complete}"]);

        Assert.Equal(input.Length + 2, safe.Length);
        Assert.Equal("{unrelated}", safe[0]);
        Assert.Equal("{complete}", safe[^1]);
        AssertNoFragment(token, safe);

        string[] Wrap(int width, string start, string end) => [.. token.Chunk(width).Select(part => start + new string(part) + end)];
    }

    [Theory]
    [InlineData(4)]
    [InlineData(9)]
    [InlineData(12)]
    public void ABackslashBreakInThePrefixIsWithheldByShapeAlone(int split)
    {
        string token = Token();
        var redactor = new SecretShapes.OutputRedactor();
        string[] safe = Redact(redactor, [token[..split] + "\\", token[split..], "{complete}"]);

        Assert.True(safe.SequenceEqual(["<secret>", "<secret>", "{complete}"]));
    }

    [Theory]
    [InlineData("\\\\")]
    [InlineData("^")]
    [InlineData("`")]
    public void ADecoratedBreakInThePrefixIsWithheldByShapeAlone(string marker)
    {
        string[] ordinary = ["task ends" + marker, "{complete}"];
        Assert.Equal(ordinary, Redact(new SecretShapes.OutputRedactor(), ordinary));

        string token = Token();
        for (int split = 1; split < 13; split++)
        {
            string first = token[..split] + marker;
            string second = token[split..];
            var redactor = new SecretShapes.OutputRedactor();
            string[] safe = Redact(redactor, [first, second, "{complete}"]);

            bool safeStream = safe.SequenceEqual(["<secret>", "<secret>", "{complete}"]);
            Assert.True(safeStream, $"Streaming redaction failed for a prefix split at {split}.");
            string text = first + "\r\n" + second;
            Assert.True(SecretShapes.HasClaudeSetupToken(text), $"Shape detection failed for a prefix split at {split}.");
            Assert.True(SecretShapes.RedactOutput(text) == "<secret>", $"Whole-text redaction failed for a prefix split at {split}.");
        }
    }

    [Fact]
    public void ABackslashCanStillStartAnEscapeSplitAcrossLines()
    {
        string token = Token();
        var redactor = new SecretShapes.OutputRedactor();
        string[] safe = Redact(redactor, [token[..2] + "\\", "u002d" + token[3..], "{complete}"]);

        Assert.True(safe.SequenceEqual(["<secret>", "<secret>", "{complete}"]));
    }

    [Theory]
    [InlineData(@"\u0000")]
    [InlineData(@"\x01")]
    [InlineData("%1F")]
    [InlineData("&#127;")]
    [InlineData("&#x7f;")]
    public void EscapedControlsInSetupTokensWithholdTheWholeLineByShapeAlone(string separator)
    {
        string setup = Token();
        string input = $"error: {setup[..60]}{separator}{setup[60..]}!";

        Assert.True(SecretShapes.RedactOutput(input, "<secret>", out int count) == "<secret>");
        Assert.Equal(1, count);
        Assert.True(Redact(new SecretShapes.OutputRedactor(), [input]).SequenceEqual(["<secret>"]));
    }

    [Theory]
    [InlineData(@"%\x30\x31")]
    [InlineData(@"%\x31\x66")]
    [InlineData(@"&#\x31;")]
    public void NestedEscapedControlsInWindowsPathsWithholdSetupTokenTailsByShapeAlone(string separator)
    {
        string setup = Token()[..108];
        string input = $@"error: C:\Users\runneradmin\{setup[..70]}{separator}{setup[70..]}!";

        Assert.True(SecretShapes.RedactOutput(input, "<secret>", out int count) == "<secret>");
        Assert.Equal(1, count);
        Assert.True(Redact(new SecretShapes.OutputRedactor(), [input]).SequenceEqual(["<secret>"]));
    }

    [Theory]
    [InlineData("aws-credentials")]
    [InlineData("service-account")]
    public void EscapedCredentialFilesAreWithheldInStreamJson(string kind)
    {
        string aws = "AKIA" + "0123456789ABCDEF";
        string key = RandomNumberGenerator.GetHexString(40);
        string body = RandomNumberGenerator.GetHexString(64);
        string content = kind == "aws-credentials"
            ? $"[default]\naws_access_key_id = {aws}\naws_secret_access_key = {key}\n"
            : JsonSerializer.Serialize(new { private_key = "-----BEGIN " + $"PRIVATE KEY-----\n{body}\n-----END PRIVATE KEY-----\n" });
        string input = JsonSerializer.Serialize(new { type = "tool_result", content });
        string setup = Token();

        Assert.True(SecretShapes.RedactOutput(input, "<secret>", out int count) == "<secret>");
        Assert.Equal(1, count);
        Assert.True(Redact(new SecretShapes.OutputRedactor(), [input]).SequenceEqual(["<secret>"]));
        Assert.True(Redact(new SecretShapes.OutputRedactor(
            containsProvision: line => SecretShapes.ContainsProvisionFragment(line, setup)), [input]).SequenceEqual(["<secret>"]));
    }

    [Theory]
    [InlineData(@"\n│ ")]
    [InlineData(@"\n> ")]
    [InlineData(@"\n# ")]
    [InlineData(@"\n| ")]
    [InlineData(@"\r\n│ ")]
    public void EscapedDecoratedWrapsInSetupTokensWithholdTheWholeLineByShapeAlone(string separator)
    {
        string setup = Token();
        string input = $"error: {setup[..60]}{separator}{setup[60..]}!";

        Assert.True(SecretShapes.RedactOutput(input, "<secret>", out int count) == "<secret>");
        Assert.Equal(1, count);
        Assert.True(Redact(new SecretShapes.OutputRedactor(), [input]).SequenceEqual(["<secret>"]));
    }

    [Theory]
    [InlineData(@"C:\\Users\\runneradmin\\records\ncontinued")]
    [InlineData(@"C:\Users\runneradmin\records\n")]
    [InlineData(@"C:\Users\runneradmin\%41\records")]
    [InlineData(@"C:\Users\runneradmin\x01\records")]
    [InlineData(@"C:\Users\runneradmin\x250A\records")]
    [InlineData("""{"path":"C:\ncontinued"}""")]
    public void WindowsPathsDoNotHideOtherEscapesOnCredentialLines(string path)
    {
        string aws = "AKIA" + "0123456789ABCDEF";
        string input = $"error: {path}; key: {aws}!";

        Assert.True(SecretShapes.RedactOutput(input, "<secret>", out int count) == "<secret>");
        Assert.Equal(1, count);
        Assert.True(Redact(new SecretShapes.OutputRedactor(), [input]).SequenceEqual(["<secret>"]));
    }

    [Theory]
    [InlineData("aws-credentials")]
    [InlineData("private-key")]
    public void EscapesAfterCredentialLabelsDoNotCountAsWindowsPathSeparators(string kind)
    {
        string credentials = kind == "aws-credentials"
            ? "AKIA" + $"0123456789ABCDEF {RandomNumberGenerator.GetHexString(40)}"
            : "-----BEGIN " + $"PRIVATE KEY----- {RandomNumberGenerator.GetHexString(64)} -----END PRIVATE KEY-----";
        string input = $@"error: key:\n{credentials}";

        Assert.True(SecretShapes.RedactOutput(input, "<secret>", out int count) == "<secret>");
        Assert.Equal(1, count);
        Assert.True(Redact(new SecretShapes.OutputRedactor(), [input]).SequenceEqual(["<secret>"]));
    }

    [Theory]
    [InlineData(@"Y:\notes", @"\")]
    [InlineData(@"C:\Users\runneradmin\AppData\Local\Temp", @"\")]
    [InlineData(@"\\buildhost\share\Temp", @"\")]
    [InlineData(@"\\?\C:\builds\x64\Release", @"\")]
    [InlineData(@"\\?\UNC\buildhost\share\Temp", @"\")]
    [InlineData(@"C:\\Users\\runneradmin\\AppData\\Local\\Temp", @"\\")]
    [InlineData(@"\\\\buildhost\\share\\Temp", @"\\")]
    [InlineData(@"\\\\?\\UNC\\buildhost\\share\\Temp", @"\\")]
    [InlineData(@"path:C:\Users\r_andy\Temp", @"\")]
    [InlineData(@"C:\Users\römer\Temp", @"\")]
    public void WindowsPathsRemainInDiagnosticsWhenPlainCredentialsAreRemoved(string directory, string separator)
    {
        string path = string.Join(separator, directory, new string('a', 32), "records", "x.json");
        string aws = "AKIA" + "0123456789ABCDEF";
        string setup = Token();
        string input = $"error: {path}; keys: {aws}; {setup}!";
        string expected = $"error: {path}; keys: <secret>; <secret>!";

        Assert.DoesNotMatch(SecretShapes.Secret(), path);
        Assert.Equal(path, SecretShapes.RedactOutput(path));
        Assert.True(SecretShapes.RedactOutput(input, "<secret>", out int count) == expected);
        Assert.Equal(2, count);
        Assert.True(Redact(new SecretShapes.OutputRedactor(), [input]).SequenceEqual([expected]));

        string partlyEscaped = setup[..60] + @"\x41" + setup[60..];
        Assert.True(SecretShapes.RedactOutput($"error: {path}; {partlyEscaped}!") == "<secret>");
        string encodedPathCredential = path + separator + "x41" + aws[1..];
        Assert.True(SecretShapes.RedactOutput($"error: {encodedPathCredential}; {aws}!") == "<secret>");
        string fragment = setup[50..62];
        Assert.True(SecretShapes.RedactOutput($"error: {path}; {fragment}!",
            containsProvision: text => SecretShapes.ContainsProvisionFragment(text, setup)) == "<secret>");
    }

    [Fact]
    public void EveryTwelveCharacterWindowIsWithheldWhileElevenCharactersAlonePass()
    {
        string token = Token();
        var redactor = new SecretShapes.OutputRedactor(containsProvision: line => SecretShapes.ContainsProvisionFragment(line, token));
        string shortText = "(" + token[40..51] + ")";
        string[] input = [shortText, .. Enumerable.Range(0, token.Length - 11).Select(i => "before" + token[i..(i + 12)] + "after!")];
        string[] safe = Redact(redactor, input);

        Assert.Equal(input.Length, safe.Length);
        Assert.True(safe[0] == shortText);
        Assert.All(safe.Skip(1), line => Assert.True(line == "<secret>"));
    }

    [Fact]
    public void LineParitySurvivesRandomEscapeFragmentsAndMegabyteLines()
    {
        string token = Token();
        var redactor = new SecretShapes.OutputRedactor(containsProvision: line => SecretShapes.ContainsProvisionFragment(line, token));
        var random = new Random(167);
        string[] fragments = ["\\", "u002", "2d", "%", "%2d", "&", "&#45;", "\u001b[", "1;31m", " ", "suffix", token[50..62]];
        string[] input = [.. Enumerable.Range(0, 3000).Select(_ => string.Concat(Enumerable.Range(0, random.Next(1, 12))
            .Select(_ => fragments[random.Next(fragments.Length)]))), new string('X', 1_000_000), new string('Y', 2_000_000), "{complete}"];
        string[] safe = Redact(redactor, input);

        Assert.Equal(input.Length, safe.Length);
        Assert.Equal("{complete}", safe[^1]);
        AssertNoFragment(token, safe);
    }

    private static string Token() => "sk-ant-" + "oat01-" + RandomNumberGenerator.GetHexString(202);

    private static string[] Redact(SecretShapes.OutputRedactor redactor, string[] input) =>
        [.. input.SelectMany(redactor.Push).Concat(redactor.Complete()).Select(line => line.Text)];

    private static void AssertNoFragment(string token, IEnumerable<string> lines) =>
        Assert.All(lines, line => Assert.DoesNotContain(Enumerable.Range(0, token.Length - 11), offset =>
            line.AsSpan().Contains(token.AsSpan(offset, 12), StringComparison.Ordinal)));
}
