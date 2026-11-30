// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Runtime.Workers;

/// <summary>How the worker paces and places the runs it supervises on this machine.</summary>
public sealed record WorkerOptions
{
    [System.Text.Json.Serialization.JsonIgnore]
    internal WorkerConfigurationStore.ClaudeSetupToken? SetupToken { get; init; }

    internal Func<System.Text.Json.Nodes.JsonObject>? AdapterMeasurement { get; init; }
    internal Action? StopAdapter { get; init; }

    // In-process daemon tests supply their stand-in fixtures across request execution contexts.
    internal bool UseStandInCustodies { get; init; }

    internal Action? AfterEvent { get; init; }

    internal Action<RunDirectory>? BeforeReadersStart { get; init; }

    internal Action<TimeSpan>? BeforeCredentialCheck { get; init; }

    internal TimeProvider Clock { get; init; } = TimeProvider.System;

    internal Action? BeforeTransmission { get; init; }

    internal Action<bool>? BeforeSignal { get; init; }

    internal Action? BeforeDispatchRecord { get; init; }

    internal Action? BeforeAttentionRecord { get; init; }

    internal Func<uint>? WindowsJobInventory { get; init; }

    internal Func<string, string, RunDirectory> OpenRunDirectory { get; init; } = (estate, run) => new RunDirectory(estate, run);

    /// <summary>Host-supplied configurations, copied on initialization. Otherwise the launcher supplies one, or native runs read the user's WorkerConfigurationStore.</summary>
    public IReadOnlyDictionary<string, RunConfiguration> Configurations
    {
        get;
        init => field = OptionCollections.Dictionary(value);
    } = OptionCollections.Dictionary(new Dictionary<string, RunConfiguration>(StringComparer.Ordinal));

    /// <summary>The worker's defaults.</summary>
    public static WorkerOptions Default { get; } = new();

    /// <summary>How often the worker observes a running harness: its heartbeat, and how soon it sees a stop asked of it.</summary>
    public TimeSpan Heartbeat { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>How long a harness has to stop once a stop is transmitted before its process tree is killed, unless the stop names another.</summary>
    public TimeSpan Grace { get; init; } = TimeSpan.FromSeconds(10);

    /// <summary>
    /// The longest a stop request waits for what the worker observes before it answers with what it has, whatever grace the stop
    /// names: a request holds nothing for a grace, and what is observed later the run's settlement records.
    /// </summary>
    public TimeSpan StopWait { get; init; } = TimeSpan.FromSeconds(30);

    // Test clock scaling stays inside the runtime's friend assemblies; a cap's public unit is always a minute.
    internal TimeSpan Minute { get; init; } = TimeSpan.FromMinutes(1);

    /// <summary>The environment a harness's is built from, copied on initialization and passed through the allowlist; this process's own when null.</summary>
    public IReadOnlyDictionary<string, string>? Environment
    {
        get;
        init => field = OptionCollections.OptionalDictionary(value);
    }

    /// <summary>The vericairn command the agent's MCP server is started with, copied on initialization; the one beside this runtime when null, else vericairn on the path.</summary>
    public IReadOnlyList<string>? Vericairn
    {
        get;
        init => field = OptionCollections.OptionalList(value);
    }

    /// <summary>The vericairn command: the one configured, the executable beside this runtime, this process when it is vericairn, else vericairn on the path.</summary>
    public IReadOnlyList<string> VericairnCommand()
    {
        if (Vericairn is { Count: > 0 })
        {
            return Vericairn;
        }

        string name = OperatingSystem.IsWindows() ? "vericairn.exe" : "vericairn";
        string beside = Path.Combine(AppContext.BaseDirectory, name);
        if (File.Exists(beside))
        {
            return [beside];
        }

        string? process = System.Environment.ProcessPath;
        return process is not null && Path.GetFileNameWithoutExtension(process) == "vericairn" ? [process] : ["vericairn"];
    }
}
