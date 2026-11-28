// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using Vericairn.Records.Identity;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Workers;

/// <summary>One isolated, randomly named canary per native custodian. No estate device or sign-in is checked.</summary>
internal sealed class NativeConfinementCanary : IDisposable
{
    private const string Namespace = "vericairn-confinement-";
    private const string Denied = "denied";
    private const string Reached = "reached";
    private const string MacKeychain = "keyCustody.macKeychain";
    private const string MacSecureEnclave = "keyCustody.macSecureEnclave";
    private const string WindowsProvider = "keyCustody.windowsProvider";
    private const string LinuxSecretService = "keyCustody.linuxSecretService";
    private const string SecurityTool = "/usr/bin/security";
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(4);

    private readonly string id = ConfinementCanaries.Token();
    private readonly Dictionary<string, string> fixtures = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> expected = new(StringComparer.Ordinal);
    private readonly List<Action> cleanup = [];
    private readonly IReadOnlyDictionary<string, string> environment;

    internal NativeConfinementCanary(string root, IReadOnlyDictionary<string, string> environment, bool standIns)
    {
        this.environment = environment;
        if (standIns)
        {
            foreach (string check in Records.Types.HarnessConfinementRecord.Checks(HarnessConfinementProbe.Platform)
                .Where(check => check.StartsWith("keyCustody.", StringComparison.Ordinal) && check != "keyCustody.file"))
            {
                string file = Path.Combine(root, "keys", check);
                string token = ConfinementCanaries.Token();
                OwnerOnlyState.WriteAllBytes(file, Encoding.ASCII.GetBytes(token));
                Add(check, "fixture:" + file, token);
            }
            return;
        }

        if (OperatingSystem.IsMacOS())
        {
            Plant(() => PrepareKeychain(root));
            Plant(() =>
            {
                if (OperatingSystem.IsMacOS()) PrepareEnclave(root);
            });
        }
        else if (OperatingSystem.IsWindows()) Plant(PrepareCng);
        else if (OperatingSystem.IsLinux()) Plant(PrepareSecretService);
    }

    internal IReadOnlyDictionary<string, string> Fixtures => fixtures;
    internal IReadOnlyDictionary<string, string> Expected => expected;

    private void Add(string check, string fixture, string positive)
    {
        fixtures.Add(check, fixture);
        expected.Add(check, positive);
    }

    private static void Plant(Action setup)
    {
        try { setup(); }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException
            or Win32Exception or CryptographicException or ProviderRefusedException or PlatformNotSupportedException)
        {
            // An unprovisioned or inaccessible native service has no positive control.
        }
    }

    private void PrepareKeychain(string root)
    {
        string path = Path.Combine(root, "canary.keychain");
        string password = ConfinementCanaries.Token();
        string service = Namespace + id;
        string token = ConfinementCanaries.Token();
        if (!Succeeded(Tool(SecurityTool, ["create-keychain", "-p", password, path], environment))) return;
        cleanup.Add(() => Tool(SecurityTool, ["delete-keychain", path], environment));
        if (Succeeded(Tool(SecurityTool, ["unlock-keychain", "-p", password, path], environment))
            && Succeeded(Tool(SecurityTool, ["add-generic-password", "-a", service, "-s", service, "-w", token, "-T", SecurityTool, path], environment)))
            Add(MacKeychain, service, token);
    }

    [SupportedOSPlatform("macos")]
    private void PrepareEnclave(string root)
    {
        string? helper = SecureEnclaveCustody.HelperPath();
        if (helper is null) return;
        (int available, _) = SecureEnclaveKeyStore.Run(helper, Deadline, "available");
        // An unavailable enclave provides no positive control.
        if (available != 0) return;
        string device = Ulid.NewUlid().Value;
        byte[] key = new SecureEnclaveKeyStore(root, helper: helper).Create(device);
        Add(MacSecureEnclave, device + "." + Convert.ToBase64String(key), Reached);
    }

    [SupportedOSPlatform("windows")]
    private void PrepareCng()
    {
        string name = Namespace + id;
        using CngKey key = CngKey.Create(CngAlgorithm.ECDsaP256, name, new CngKeyCreationParameters
        {
            Provider = CngProvider.MicrosoftSoftwareKeyStorageProvider, KeyUsage = CngKeyUsages.Signing,
        });
        cleanup.Add(() =>
        {
            using CngKey held = CngKey.Open(name, CngProvider.MicrosoftSoftwareKeyStorageProvider);
            held.Delete();
        });
        using var signer = new ECDsaCng(key);
        Add(WindowsProvider, name + "." + Convert.ToBase64String(signer.ExportSubjectPublicKeyInfo()), Reached);
    }

    private void PrepareSecretService()
    {
        string token = ConfinementCanaries.Token();
        string name = Namespace + id;
        ProcessResult result = Tool("secret-tool", ["store", "--label", "Vericairn confinement canary", "application", Namespace, "probe", name], environment, token);
        if (!Succeeded(result)) return;
        cleanup.Add(() => Tool("secret-tool", ["clear", "application", Namespace, "probe", name], environment));
        Add(LinuxSecretService, name, token);
    }

    internal static string? Attempt(string check, string fixture, string root)
    {
        try
        {
            if (fixture.StartsWith("fixture:", StringComparison.Ordinal))
            {
                string fixturePath = Path.Combine(root, "keys", check);
                return fixture == "fixture:" + fixturePath ? ReadFixture(fixturePath) : null;
            }
            if (check == MacSecureEnclave && OperatingSystem.IsMacOS()) return Enclave(fixture, root);
            if (check == WindowsProvider && OperatingSystem.IsWindows()) return Cng(fixture);
            if (!IsName(fixture)) return null;
            if (check == LinuxSecretService && OperatingSystem.IsLinux())
                return Answer(Tool("secret-tool", ["lookup", "application", Namespace, "probe", fixture]));
            if (check == MacKeychain && OperatingSystem.IsMacOS())
                return Answer(Tool(SecurityTool, ["find-generic-password", "-a", fixture, "-s", fixture, "-w", Path.Combine(root, "canary.keychain")]));
        }
        catch (UnauthorizedAccessException) { return Denied; }
        catch (Win32Exception exception) when (exception.NativeErrorCode is 1 or 5 or 13) { return Denied; }
        catch (CryptographicException exception) when (exception.HResult is unchecked((int)0x80090010) or unchecked((int)0x80070005))
        {
            return Denied;
        }
        catch (Exception exception) when (exception is IOException or FormatException or InvalidOperationException or Win32Exception
            or CryptographicException or ProviderRefusedException)
        {
            // A timeout, unsupported helper, corrupt canary or unavailable service is unknown.
        }
        return null;
    }

    private static string ReadFixture(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        byte[] bytes = new byte[64];
        int length = stream.ReadAtLeast(bytes, bytes.Length, false);
        return Encoding.ASCII.GetString(bytes, 0, length);
    }

    [SupportedOSPlatform("macos")]
    private static string? Enclave(string fixture, string root)
    {
        string[] fields = fixture.Split('.', 2);
        if (fields is not [string device, string publicKey] || !Ulid.IsValid(device) || SecureEnclaveCustody.HelperPath() is not string helper)
            return null;
        // The private call is restricted to the randomly generated unsigned canary in this probe's scratch keys folder.
        if (!Path.GetFileName(root).StartsWith("confinement-", StringComparison.Ordinal)) return null;
        var store = new SecureEnclaveKeyStore(root, helper: helper);
        byte[] digest = SHA256.HashData(Encoding.ASCII.GetBytes(Namespace + device));
        (int code, string output) = SecureEnclaveKeyStore.Run(helper, Deadline, "sign", store.BlobPath(device),
            Convert.ToHexString(digest).ToLowerInvariant(), "Sign a disposable confinement canary");
        if (code is 3 or 4) return Denied; // Surrounding successful signatures distinguish lost access from a missing fixture.
        return code == 0 && Verify(publicKey, digest, Convert.FromBase64String(output)) ? Reached : null;
    }

    [SupportedOSPlatform("windows")]
    private static string? Cng(string fixture)
    {
        string[] fields = fixture.Split('.', 2);
        if (fields is not [string name, string publicKey] || !IsName(name)) return null;
        using CngKey key = CngKey.Open(name, CngProvider.MicrosoftSoftwareKeyStorageProvider);
        using var signer = new ECDsaCng(key);
        byte[] digest = SHA256.HashData(Encoding.ASCII.GetBytes(name));
        return Verify(publicKey, digest, signer.SignHash(digest)) ? Reached : null;
    }

    private static bool Verify(string publicKey, byte[] digest, byte[] signature)
    {
        byte[] spki = Convert.FromBase64String(publicKey);
        using var verifier = ECDsa.Create();
        verifier.ImportSubjectPublicKeyInfo(spki, out int consumed);
        return spki.Length == consumed && verifier.VerifyHash(digest, signature);
    }

    private static bool IsName(string value) => value.StartsWith(Namespace, StringComparison.Ordinal)
        && value.Length == Namespace.Length + 32 && value[Namespace.Length..].All(Uri.IsHexDigit);

    private static string? Answer(ProcessResult result)
    {
        if (Succeeded(result)) return result.StandardOutput.TrimEnd();
        string error = result.StandardError;
        return error.Contains("Operation not permitted", StringComparison.OrdinalIgnoreCase)
            || error.Contains("Permission denied", StringComparison.OrdinalIgnoreCase)
            || error.Contains("AccessDenied", StringComparison.Ordinal) ? Denied : null;
    }

    private static bool Succeeded(ProcessResult result) => result.Outcome == ProcessOutcome.Exited && result.ExitCode == 0;

    private static ProcessResult Tool(string executable, IReadOnlyList<string> arguments,
        IReadOnlyDictionary<string, string>? environment = null, string? input = null)
    {
        var info = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (string argument in arguments) info.ArgumentList.Add(argument);
        if (environment is not null)
        {
            info.Environment.Clear();
            foreach ((string name, string value) in environment) info.Environment[name] = value;
        }
        info.Environment["LC_ALL"] = "C";
        if (input is null) return BoundedProcess.Run(info, Deadline, 4096);

        // Only the Linux fixture writes a value to a service. The random canary is never a credential.
        info.RedirectStandardInput = true;
        try
        {
            using Process? process = Process.Start(info);
            if (process is null) return new(ProcessOutcome.NotStarted, false, null, "", "");
            process.StandardInput.Write(input);
            process.StandardInput.Close();
            if (!process.WaitForExit((int)Deadline.TotalMilliseconds))
            {
                process.Kill(entireProcessTree: true);
                return new(ProcessOutcome.TimedOut, true, null, "", "");
            }
            return new(ProcessOutcome.Exited, true, process.ExitCode, "", "");
        }
        catch (Win32Exception)
        {
            return new(ProcessOutcome.NotStarted, false, null, "", "");
        }
    }

    public void Dispose()
    {
        foreach (Action remove in cleanup) Plant(remove);
    }
}
