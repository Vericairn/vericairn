// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Workers;

namespace Vericairn.Cli.Tests;

/// <summary>
/// CODE-11: the support bundle holds what support needs, shows everything it holds, writes only the file named, and carries no
/// secret, machine path or record body.
/// </summary>
[Collection("cli")]
public sealed class SupportBundleTests
{
    // Assembled at run time so that no credential-shaped literal sits in the repository for the secret scan to find.
    private static readonly string Token = "ghp" + "_" + string.Concat(Enumerable.Repeat("abcdef", 6)) + "AB";

    [Fact]
    public void TheBundleShownIsTheBundleWrittenAndHoldsNoSecretPathOrRecordBody()
    {
        // First, so the harness has isolated the per-user state before the log path below is computed.
        string scratch = CliHarness.TempDirectory("support-bundle");
        using var estate = new TestEstate(2);
        string marker = "MARKER-" + Guid.NewGuid().ToString("N");
        estate.Add("work-order", estate.OperatorId, $$"""{"key":"SUPPORT-1","kind":"ordinary","title":"{{marker}}","intent":"Exercise the support bundle.","scope":["tests"],"exitQuestion":"Redacted?","inputs":[],"deliverables":["evidence"]}""");
        string log = DaemonLifecycle.DaemonLogPath(estate.Root);
        Directory.CreateDirectory(Path.GetDirectoryName(log)!);
        File.WriteAllLines(log, [
            "2026-11-01T10:00:00Z served a status read",
            $"2026-11-01T10:00:01Z error: refused a request with {Token} for {Path.Combine(estate.Root, "records", "x.json")}",
            $@"2026-11-01T10:00:02Z failed to open /Users/someone/Library/estate and C:\Users\someone\records with {Token}",
        ]);
        string output = Path.Combine(scratch, "bundle.json");
        try
        {
            CliHarness.Outcome bundle = CliHarness.Run("--estate", estate.Root, "support", "bundle", "--out", output);
            Assert.Equal(0, bundle.Code);
            Assert.Equal(bundle.Out, File.ReadAllText(output));
            Assert.Equal(["bundle.json"], Directory.GetFiles(scratch).Select(Path.GetFileName));
            foreach (string never in new[] { marker, Token, estate.Root, "/Users/someone", "C:\\Users\\someone", "Test Estate", "Test Operator" })
                Assert.DoesNotContain(never, bundle.Out, StringComparison.OrdinalIgnoreCase);

            JsonNode json = JsonNode.Parse(bundle.Out)!;
            Assert.Equal("vericairn.support/1", (string?)json["bundle"]);
            Assert.False(string.IsNullOrEmpty((string?)json["vericairn"]));
            Assert.Equal(1, (int?)json["estate"]!["workOrders"]!["planned"]);
            Assert.Equal("embedded", (string?)json["estate"]!["runtime"]);
            string errors = string.Join("\n", json["recentErrors"]!.AsArray().Select(line => (string?)line));
            Assert.Contains("refused a request with <secret> for ", errors, StringComparison.Ordinal);
            Assert.DoesNotContain("served a status read", errors, StringComparison.Ordinal);
            Assert.DoesNotContain(estate.Root, errors, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("failed to open <path> and <path> with <secret>", errors, StringComparison.Ordinal);
            Assert.True((int?)json["redacted"]!["secrets"] >= 2);
            Assert.True((int?)json["redacted"]!["paths"] >= 3, json["redacted"]!.ToJsonString());
        }
        finally { CliHarness.Delete(scratch); }
    }

    [Fact]
    public void TheBundleRedactsSetupTokensBeforeClippingAndWhenAdjacentToText()
    {
        string token = "sk-ant-" + "oat01-" + new string('a', 202);
        string scratch = CliHarness.TempDirectory("support-bundle-setup-token");
        using var estate = new TestEstate(2);
        string log = DaemonLifecycle.DaemonLogPath(estate.Root);
        Directory.CreateDirectory(Path.GetDirectoryName(log)!);
        File.WriteAllLines(log, [
            "error: prefix" + token,
            "error: " + new string('x', 281) + token,
            @"error: escaped \u0073" + token[1..],
        ]);
        try
        {
            CliHarness.Outcome bundle = CliHarness.Run("--estate", estate.Root, "support", "bundle");
            Assert.Equal(0, bundle.Code);
            Assert.DoesNotContain(token[..12], bundle.Out, StringComparison.Ordinal);
            JsonArray errors = JsonNode.Parse(bundle.Out)!["recentErrors"]!.AsArray();
            Assert.Equal("error: prefix<secret>", errors[0]?.GetValue<string>());
            Assert.EndsWith("<secret>", errors[1]!.GetValue<string>(), StringComparison.Ordinal);
            Assert.Equal("<secret>", errors[2]?.GetValue<string>());
        }
        finally { CliHarness.Delete(scratch); }
    }

    [Fact]
    public void AContinuationIsRedactedEvenWhenTheStartWasOutsideTheSelectedErrorLines()
    {
        string prefix = "sk" + "-ant-" + "oat01-";
        string first = prefix + new string('a', 87);
        string second = "error" + new string('b', 110);
        string scratch = CliHarness.TempDirectory("support-bundle-wrapped-setup-token");
        using var estate = new TestEstate(2);
        string log = DaemonLifecycle.DaemonLogPath(estate.Root);
        Directory.CreateDirectory(Path.GetDirectoryName(log)!);
        File.WriteAllLines(log, [first, second, "[separator]", "error: independent diagnostic"]);
        try
        {
            CliHarness.Outcome bundle = CliHarness.Run("--estate", estate.Root, "support", "bundle");
            Assert.Equal(0, bundle.Code);
            JsonNode output = JsonNode.Parse(bundle.Out)!;
            JsonArray errors = output["recentErrors"]!.AsArray();
            Assert.Equal(2, errors.Count);
            Assert.True(errors[0]?.GetValue<string>() == "<secret>");
            Assert.Equal("error: independent diagnostic", errors[1]?.GetValue<string>());
            Assert.Equal(1, (int?)output["redacted"]!["secrets"]);
        }
        finally { CliHarness.Delete(scratch); }
    }

    [Fact]
    public void TheDaemonWithholdsProvisionFragmentsBeforeTheSupportBundleReadsItsLog()
    {
        string prefix = "sk-ant-" + "oat01-";
        string token = prefix + RandomNumberGenerator.GetHexString(202);
        string replacement = prefix + RandomNumberGenerator.GetHexString(202);
        string scratch = CliHarness.TempDirectory("daemon-log-setup-token");
        using var estate = new TestEstate(2);
        string log = DaemonLifecycle.DaemonLogPath(estate.Root);
        Directory.CreateDirectory(Path.GetDirectoryName(log)!);
        var store = new WorkerConfigurationStore(Path.Combine(scratch, "state"));
        try
        {
            store.ImportClaudeSetupToken(token, "max");
            using (var writer = new DaemonLogWriter(File.CreateText(log), store))
            {
                writer.Write("error: (" + token[50..56]);
                writer.Flush();
                writer.WriteLine(token[56..62] + ")");
                using (ClaudeOutputSecrets.Protect(store.ReadClaudeSetupToken()))
                {
                    store.ImportClaudeSetupToken(replacement, "max");
                    writer.WriteLine("> " + token[70..]);
                    writer.WriteLine("> " + replacement[70..]);
                }
                Assert.False(ClaudeOutputSecrets.ContainsFragment(token[70..], store));
                writer.Write("error: " + replacement[70..]);
                store.RemoveClaudeSetupToken();
                writer.WriteLine(" completed");
                writer.WriteLine("error: independent diagnostic");
            }
            Assert.True(File.ReadAllLines(log).SequenceEqual(["<secret>", "<secret>", "<secret>", "<secret>", "error: independent diagnostic"]));
            CliHarness.Outcome bundle = CliHarness.Run("--estate", estate.Root, "support", "bundle");
            Assert.Equal(0, bundle.Code);
            Assert.Contains("error: independent diagnostic", bundle.Out, StringComparison.Ordinal);
            Assert.False(bundle.Out.Contains(token[70..], StringComparison.Ordinal));
            Assert.False(bundle.Out.Contains(replacement[70..], StringComparison.Ordinal));
        }
        finally { CliHarness.Delete(scratch); }
    }

    [Theory]
    [InlineData(@"\\buildhost\share\records\x.json")]
    [InlineData(@"\\?\UNC\buildhost\share\records\x.json")]
    public void WindowsNetworkPathsAreMaskedAndKnownSharesAreNamed(string path)
    {
        const string temp = @"\\otherhost\builds\Temp";
        var redactor = new SupportBundle.Redactor([(temp, "<temp>")]);

        string result = redactor.Text($@"error: failed to copy {path} to {temp}\reports");

        Assert.Equal(@"error: failed to copy <path> to <temp>\reports", result);
        Assert.Equal(0, redactor.Secrets);
        Assert.Equal(2, redactor.Paths);
    }

    [Theory]
    [InlineData("""{"path":"\\\\buildhost\\share\\records\\x.json"}""", """{"path":"<path>"}""")]
    [InlineData("""{"path":"\\\\?\\UNC\\buildhost\\share\\x.json"}""", """{"path":"<path>"}""")]
    [InlineData("file://buildhost/share/records", "<path>")]
    [InlineData("FILE://buildhost/share/records", "<path>")]
    [InlineData(@"\\buildhost\", "<path>")]
    [InlineData("""{"path":"\\\\buildhost\\"}""", """{"path":"<path>"}""")]
    public void NetworkPathSpellingsAreMaskedInSupportDiagnostics(string diagnostic, string expected)
    {
        var redactor = new SupportBundle.Redactor([]);

        string result = redactor.Text($@"error: {diagnostic} followed by \text and profile://buildhost/share");

        Assert.Equal($@"error: {expected} followed by \text and profile://buildhost/share", result);
        Assert.Equal(0, redactor.Secrets);
        Assert.Equal(1, redactor.Paths);
    }

    [Fact]
    public void AnExistingFileIsNeverReplacedAndOutsideAnEstateOnlyTheVersionAndPlatformAreGathered()
    {
        string scratch = CliHarness.TempDirectory("support-bundle-existing");
        string existing = Path.Combine(scratch, "bundle.json");
        File.WriteAllText(existing, "keep");
        try
        {
            CliHarness.Outcome refused = CliHarness.Run("--estate", scratch, "support", "bundle", "--out", existing);
            Assert.NotEqual(0, refused.Code);
            Assert.Equal("keep", File.ReadAllText(existing));

            CliHarness.Outcome outside = CliHarness.Run("--estate", scratch, "support", "bundle");
            Assert.Equal(0, outside.Code);
            JsonNode json = JsonNode.Parse(outside.Out)!;
            Assert.NotNull(json["platform"]);
            Assert.Equal(JsonValueKind.String, json["estate"]!.GetValueKind());
            Assert.Null(json["configuration"]);
        }
        finally { CliHarness.Delete(scratch); }
    }

    [Fact]
    public void TheRedactorRemovesWhatTheEstateCheckCallsSecretAndNamesKnownDirectories()
    {
        string temp = Path.TrimEndingDirectorySeparator(Path.GetTempPath());
        string home = Path.Combine(temp, "redactor-home-" + Guid.NewGuid().ToString("N"));
        var redactor = new SupportBundle.Redactor([(home, "<home>"), (temp, "<temp>")]);
        JsonNode redacted = redactor.Redact(new JsonObject
        {
            ["token"] = "anything at all",
            ["note"] = $"key {"AKIA" + "0123456789ABCDEF"} in {Path.Combine(home, "a", "b")} and {Path.Combine(temp, "reports")} and /home/someone/x and /tmp/y and /var/folders/ab/c",
            ["nested"] = new JsonArray("-----BEGIN " + "RSA PRIVATE KEY-----", 3),
        })!;
        Assert.Equal("<secret>", (string?)redacted["token"]);
        string note = (string?)redacted["note"] ?? string.Empty;
        Assert.DoesNotContain("AKIA", note, StringComparison.Ordinal);
        Assert.Contains("<home>", note, StringComparison.Ordinal);
        Assert.Contains("<temp>", note, StringComparison.Ordinal);
        Assert.DoesNotContain("/home/someone", note, StringComparison.Ordinal);
        Assert.DoesNotContain("/tmp/y", note, StringComparison.Ordinal);
        Assert.DoesNotContain("/var/folders", note, StringComparison.Ordinal);
        Assert.Equal("<secret>", (string?)redacted["nested"]![0]);
        Assert.Equal(3, (int?)redacted["nested"]![1]);
        Assert.Equal(3, redactor.Secrets);
    }

    [Fact]
    public void WindowsHomeAndTempAreNamedOnTheSameLineAsACredential()
    {
        const string home = @"C:\Users\runneradmin";
        const string temp = home + @"\AppData\Local\Temp";
        string directory = new('a', 32);
        var redactor = new SupportBundle.Redactor([(temp, "<temp>"), (home, "<home>")]);

        string result = redactor.Text($@"error: {Token} in {home}\records and {temp}\{directory}\a\b");

        Assert.Equal($@"error: <secret> in <home>\records and <temp>\{directory}\a\b", result);
        Assert.Equal(1, redactor.Secrets);
        Assert.Equal(2, redactor.Paths);
    }
}
