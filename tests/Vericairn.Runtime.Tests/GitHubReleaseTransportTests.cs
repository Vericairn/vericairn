// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Vericairn.Providers.GitHub;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Tests;

public sealed class GitHubReleaseTransportTests
{
    private const string Probe = "VERICAIRN_TEST_RELEASE_TRANSPORT";
    private const string Method = "Vericairn.Runtime.Tests.GitHubReleaseTransportTests.ProductionTransportProbe";

    [Theory]
    [InlineData(null, null, null, false)]
    [InlineData("1", "0", null, false)]
    [InlineData("0", null, "1", false)]
    [InlineData("0", null, null, true)]
    [InlineData(null, "0", null, true)]
    public Task ProductionTransportUsesTheHostsStartupSettings(string? diagnostics, string? legacy, string? trace, bool allowed)
        => RunProbe(diagnostics, legacy, trace, allowed ? "allowed" : "refused");

    [Fact]
    public Task ProductionHttpsUsesFreshLoginAndSanitizesRedirects()
    {
        try
        {
            using var prerequisite = new GitHubReleaseTlsFixture(TestContext.Current.CancellationToken);
        }
        catch (CryptographicException exception) when (OperatingSystem.IsMacOS() &&
            exception.GetType().Name == "AppleCommonCryptoCryptographicException")
        {
            Assert.Skip("The macOS sandbox does not permit the fixture TLS certificate's temporary keychain.");
        }
        return RunProbe("0", null, null, "tls");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void TlsFixtureImportsAServerKeyForSchannel(bool windows)
    {
        using RSA key = RSA.Create(2048);
        var request = new CertificateRequest("CN=release-transport-test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        using X509Certificate2 original = request.Create(request.SubjectName,
            X509SignatureGenerator.CreateForRSA(key, RSASignaturePadding.Pkcs1), now.AddMinutes(-5), now.AddMinutes(5), [1]);
        using X509Certificate2 imported = X509CertificateLoader.LoadCertificate(original.RawData);
        List<X509KeyStorageFlags> imports = [];

        X509Certificate2 prepared = GitHubReleaseTlsFixture.PrepareServerCertificate(original, windows, (certificate, flags) =>
        {
            Assert.Same(original, certificate);
            imports.Add(flags);
            return imported;
        });

        if (windows)
        {
            Assert.Equal(X509KeyStorageFlags.DefaultKeySet, Assert.Single(imports));
            Assert.Same(imported, prepared);
        }
        else
        {
            Assert.Empty(imports);
            Assert.Same(original, prepared);
        }
    }

    private static async Task RunProbe(string? diagnostics, string? legacy, string? trace, string mode)
    {
        string executable = Environment.ProcessPath ?? throw new InvalidOperationException("The test host path is unavailable.");
        using var child = new Process
        {
            StartInfo = new(executable) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true },
        };
        if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
            child.StartInfo.ArgumentList.Add(typeof(GitHubReleaseTransportTests).Assembly.Location);
        foreach (string argument in new[] { "--filter-method", Method, "--progress", "off", "--minimum-expected-tests", "1" })
            child.StartInfo.ArgumentList.Add(argument);

        var environment = child.StartInfo.Environment;
        environment.Clear();
        foreach (string name in new[] { "PATH", "HOME", "USERPROFILE", "SystemRoot", "TMPDIR", "TMP", "TEMP", "DOTNET_ROOT" })
            if (Environment.GetEnvironmentVariable(name) is string value) environment[name] = value;
        environment[Probe] = mode;
        if (diagnostics is not null) environment["DOTNET_EnableDiagnostics"] = diagnostics;
        if (legacy is not null) environment["COMPlus_EnableDiagnostics"] = legacy;
        if (trace is not null)
        {
            environment["DOTNET_EnableEventPipe"] = trace;
            // EventPipe can create a file at startup. Use a file owned by this test.
            string home = Environment.GetEnvironmentVariable("HOME") ?? Path.GetTempPath();
            environment["DOTNET_EventPipeOutputPath"] = Path.Combine(home, "release-trace-" + Guid.NewGuid().ToString("N") + ".nettrace");
        }

        Assert.True(child.Start());
        try
        {
            Task output = child.StandardOutput.BaseStream.CopyToAsync(Stream.Null, TestContext.Current.CancellationToken);
            Task error = child.StandardError.BaseStream.CopyToAsync(Stream.Null, TestContext.Current.CancellationToken);
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            deadline.CancelAfter(TimeSpan.FromSeconds(30));
            await child.WaitForExitAsync(deadline.Token);
            await Task.WhenAll(output, error);
            Assert.Equal(0, child.ExitCode);
        }
        finally
        {
            if (!child.HasExited)
            {
                child.Kill(entireProcessTree: true);
                await child.WaitForExitAsync(CancellationToken.None);
            }
            if (trace is not null) File.Delete(environment["DOTNET_EventPipeOutputPath"]!);
        }
    }

    public static bool IsProbe => Environment.GetEnvironmentVariable(Probe) is not null;

    [Fact(Skip = "Runs in a separately launched test host with known startup settings.", SkipUnless = nameof(IsProbe))]
    public async Task ProductionTransportProbe()
    {
        string? mode = Environment.GetEnvironmentVariable(Probe);
        if (mode == "tls")
        {
            using var fixture = new GitHubReleaseTlsFixture(TestContext.Current.CancellationToken);
            using var tls = GitHubReleaseProvider.CreateHandler();
            tls.ConnectCallback = fixture.Connect;
            tls.SslOptions.RemoteCertificateValidationCallback = fixture.TrustCertificate;
            await fixture.VerifyAsync(new GitHubReleaseProvider(fixture.ReadLogin, tls));
            return;
        }

        int logins = 0, connections = 0;
        string syntheticLogin = Guid.NewGuid().ToString("N");
        using var handler = GitHubReleaseProvider.CreateHandler();
        handler.ConnectCallback = (_, _) =>
        {
            connections++;
            return ValueTask.FromException<Stream>(new IOException());
        };
        var provider = new GitHubReleaseProvider(_ =>
        {
            logins++;
            return new(ProcessOutcome.Exited, true, 0, syntheticLogin, "");
        }, handler);
        ProviderRefusedException refusal = Assert.Throws<ProviderRefusedException>(() =>
            provider.ResolveCommit("example/widget", new Dictionary<string, string>()));
        bool allowed = mode == "allowed";
        Assert.Equal(allowed ? 1 : 0, logins);
        Assert.Equal(allowed ? 1 : 0, connections);
        if (!allowed) Assert.Contains("DOTNET_EnableDiagnostics=0", refusal.Message, StringComparison.Ordinal);
        Assert.False(refusal.Message.Contains(syntheticLogin, StringComparison.Ordinal));
    }
}
