// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Runtime.Versioning;
using System.Text.RegularExpressions;
using Vericairn.Records.Processes;

namespace Vericairn.Records.Signing;

/// <summary>Reads Secret Service item attributes, including locked items, without looking up or unlocking their secrets.</summary>
internal static partial class LinuxDeviceInventory
{
    private const string Service = "org.freedesktop.secrets";
    private const string Kind = SecretServiceCustody.Kind;

    [SupportedOSPlatform("linux")]
    internal static NativeDeviceInventory Read()
    {
        string? bus = Environment.GetEnvironmentVariable("DBUS_SESSION_BUS_ADDRESS");
        string? runtime = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        bool knownBus = !string.IsNullOrWhiteSpace(bus) || runtime is not null && File.Exists(Path.Combine(runtime, "bus"));
        if (ProgramPath.TryResolve("gdbus") is not string tool)
        {
            // On a headless system without a session bus there is no Secret Service the worker can access.
            bool canAutolaunch = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DISPLAY"));
            return knownBus || canAutolaunch ? new([], [Kind]) : new([], []);
        }

        return Inspect((path, method, arguments) => Call(tool, path, method, arguments), knownBus);
    }

    internal static NativeDeviceInventory Inspect(Func<string, string, string[], (int ExitCode, string Output)> call, bool knownBus)
    {
        try
        {
            (int code, string result) = call("/org/freedesktop/secrets", "org.freedesktop.Secret.Service.SearchItems", ["{'application': 'vericairn'}"]);
            if (code != 0)
            {
                if (result.Contains("org.freedesktop.DBus.Error.ServiceUnknown:", StringComparison.Ordinal)
                    || (!knownBus && result.Contains("Cannot autolaunch D-Bus without X11", StringComparison.Ordinal)))
                    return new([], []);
                return new([], [Kind]);
            }
            if (!SearchResult().IsMatch(result))
                return new([], [Kind]);

            var keys = new HashSet<LocalDeviceKey>();
            bool unknown = false;
            foreach (Match match in ObjectPath().Matches(result))
            {
                (int itemCode, string item) = call(match.Groups[1].Value, "org.freedesktop.DBus.Properties.Get", ["org.freedesktop.Secret.Item", "Attributes"]);
                Match device = DeviceAttribute().Match(item);
                if (itemCode == 0 && device.Success && Identity.Ulid.IsValid(device.Groups[1].Value))
                    keys.Add(new(device.Groups[1].Value, Kind));
                else
                    unknown = true;
            }
            return new([.. keys], unknown ? [Kind] : []);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            return new([], [Kind]);
        }
    }

    private static (int ExitCode, string Output) Call(string tool, string path, string method, string[] arguments)
    {
        var start = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (string argument in new[] { "call", "--session", "--timeout", "5", "--dest", Service, "--object-path", path, "--method", method }.Concat(arguments))
            start.ArgumentList.Add(argument);
        // Error names are stable, and the local GLib error identifying a machine with no session bus is read in the C locale.
        start.Environment["LC_ALL"] = "C";

        using Process process = ProgramPath.Start(start) ?? throw new InvalidOperationException("The D-Bus metadata query did not start.");
        Task<string> output = process.StandardOutput.ReadToEndAsync();
        Task<string> error = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(TimeSpan.FromSeconds(6)))
        {
            process.Kill(entireProcessTree: true);
            process.WaitForExit();
            return (4, string.Empty);
        }
        return (process.ExitCode, (process.ExitCode == 0 ? output.Result : error.Result).Trim());
    }

    private const string PathValue = @"(?:objectpath )?'/[A-Za-z0-9_/]+'";
    private const string PathArray = @"(?:@ao )?\[(?:" + PathValue + "(?:, " + PathValue + @")*)?\]";

    [GeneratedRegex(@"^\(" + PathArray + ", " + PathArray + @"\)$", RegexOptions.CultureInvariant)]
    private static partial Regex SearchResult();

    [GeneratedRegex(@"'(/[A-Za-z0-9_/]+)'", RegexOptions.CultureInvariant)]
    private static partial Regex ObjectPath();

    [GeneratedRegex(@"[\{,] ?'device': '([A-Za-z0-9]+)'(?=[,\}])", RegexOptions.CultureInvariant)]
    private static partial Regex DeviceAttribute();
}
