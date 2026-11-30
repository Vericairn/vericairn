// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Text.Json.Nodes;
using Vericairn.Records.Signing;
using Vericairn.Records.Updates;

namespace Vericairn.Cli.Tests;

internal static class CliChildCustody
{
    internal static void Isolate(ProcessStartInfo start, string? profile = null, bool startupHook = true)
    {
        string home = start.Environment[VericairnHome.EnvironmentVariable]
            ?? throw new InvalidOperationException("The CLI journey needs a scratch Vericairn home.");
        profile ??= Path.Combine(home, "test-user");
        Directory.CreateDirectory(profile);
        start.Environment["HOME"] = profile;
        start.Environment["DOTNET_CLI_HOME"] = profile;
        start.Environment["USERPROFILE"] = profile;
        if (OperatingSystem.IsWindows() && Path.GetPathRoot(profile) is string drive)
        {
            start.Environment["HOMEDRIVE"] = drive.TrimEnd(Path.DirectorySeparatorChar);
            start.Environment["HOMEPATH"] = profile[(drive.Length - 1)..];
        }
        start.Environment["APPDATA"] = Path.Combine(profile, "AppData", "Roaming");
        start.Environment["LOCALAPPDATA"] = Path.Combine(profile, "AppData", "Local");
        start.Environment["XDG_CONFIG_HOME"] = Path.Combine(profile, ".config");
        start.Environment["XDG_DATA_HOME"] = Path.Combine(profile, ".local", "share");
        start.Environment["XDG_CACHE_HOME"] = Path.Combine(profile, ".cache");
        start.Environment["XDG_STATE_HOME"] = Path.Combine(profile, ".local", "state");
        // On Linux, .NET opens this directory before creating the files for named mutexes.
        string runtime = Path.Combine(profile, "runtime");
        OwnerOnlyState.CreateDirectory(runtime);
        start.Environment["XDG_RUNTIME_DIR"] = runtime;
        start.Environment["CODEX_HOME"] = Path.Combine(profile, ".codex");
        start.Environment["CLAUDE_CONFIG_DIR"] = Path.Combine(profile, ".claude");
        start.Environment.Remove("DBUS_SESSION_BUS_ADDRESS");
        start.Environment.Remove(SecureEnclaveCustody.HelperVariable);
        start.Environment[StartupHook.CustodyHomeVariable] = home;
        if (startupHook)
            start.Environment["DOTNET_STARTUP_HOOKS"] = typeof(StartupHook).Assembly.Location;
        else
            start.Environment.Remove("DOTNET_STARTUP_HOOKS");
        var updates = new ReleaseUpdateStore(home);
        if (updates.Enabled) updates.Configure(false);
    }

    // Bootstrap may run in an older PowerShell. Load the hook only in this test's copied CLI payload.
    internal static void IsolateBootstrapPayload(string payload)
    {
        string path = Path.Combine(payload, "vericairn.runtimeconfig.json");
        JsonObject document = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        JsonObject options = document["runtimeOptions"]!.AsObject();
        var properties = options["configProperties"] as JsonObject ?? [];
        properties["STARTUP_HOOKS"] = typeof(StartupHook).Assembly.Location;
        if (properties.Parent is null) options["configProperties"] = properties;
        File.WriteAllText(path, document.ToJsonString());
    }
}
