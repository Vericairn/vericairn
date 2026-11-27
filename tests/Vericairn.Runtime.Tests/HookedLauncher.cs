// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Packs.Software;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

/// <summary>
/// A launcher that serves as another one does and runs hooks at known points of a run's start, so a test changes the estate there:
/// when the worker verifies it, after the preflight has read the records and before the workspace is prepared and the intent
/// recorded, its answer, when it gives one, being the launcher's refusal; and when the worker asks it for the command, after the
/// intent is recorded and before the launch.
/// </summary>
internal sealed class HookedLauncher(IAgentLauncher inner, Func<string?>? verify = null, Action? command = null, Action<LaunchContext>? prepared = null, Func<string, IReadOnlyList<HarnessAction>>? readActions = null, Action<LaunchContext>? beforeCommand = null, Action<LaunchContext>? probed = null, bool standInCannotSend = false) : IAgentLauncher
{
    public string Launcher => inner.Launcher;

    public RunCapabilities ExecutionCapabilities => inner.ExecutionCapabilities;
    public RunConfiguration? Configuration => inner.Configuration;
    public RunPreflight Preflight(LaunchContext context) => inner.Preflight(context);
    public RunPreflight Probe(LaunchContext context)
    {
        RunPreflight result = inner.Probe(context);
        probed?.Invoke(context);
        return result;
    }
    public HarnessExecution? ReadExecution(string line) => inner.ReadExecution(line);
    public IReadOnlyList<HarnessExecution> ReadExecutionArtifacts(string runDirectory) => inner.ReadExecutionArtifacts(runDirectory);

    public ProviderDescriptor Descriptor => inner.Descriptor;

    public TimeSpan StallLimit => inner.StallLimit;

    public RunWatchSettings WatchDefaults => inner.WatchDefaults;

    public string Limitations => inner.Limitations;

    public bool Generic => inner.Generic;

    public bool? StandardToolsSend => standInCannotSend ? false : inner.StandardToolsSend;

    public string? Harness => inner.Harness;

    public IReadOnlyList<string> EnvironmentNames => inner.EnvironmentNames;

    /// <summary>Puts a hooked Claude Code launcher in the place of the run estate's own, beside its other providers.</summary>
    public static void Install(RunEstate run, Func<string?>? verify = null, Action? command = null, Func<string, IReadOnlyList<HarnessAction>>? readActions = null)
    {
        var registry = new ProviderRegistry();
        registry.Register(new HookedLauncher(new ReportedLauncher(new ClaudeCodeLauncher()), verify, command, readActions: readActions));
        registry.Register(new ReportedLauncher(new CodexLauncher()));
        registry.Register(new ReportedLauncher(new GenericLauncher()));
        registry.Register(new GitWorktreeWorkspaces(FakeHarness.ScopeCommand()));
        run.Service.Providers = registry;
    }

    public string? Verify(IReadOnlyDictionary<string, string> settings, IReadOnlyDictionary<string, string> environment) => verify?.Invoke() ?? inner.Verify(settings, environment);

    public IReadOnlyList<string> Command(LaunchContext context)
    {
        command?.Invoke();
        beforeCommand?.Invoke(context);
        return inner.Command(context);
    }

    public LaunchContext Prepare(LaunchContext context)
    {
        LaunchContext result = inner.Prepare(context);
        prepared?.Invoke(result);
        return result;
    }

    public HarnessSignal? Read(string line) => inner.Read(line);

    public IReadOnlyList<HarnessAction> ReadActions(string line) => readActions?.Invoke(line) ?? inner.ReadActions(line);

    public IReadOnlyList<HarnessToolResult> ReadToolResults(string line) => inner.ReadToolResults(line);
}
