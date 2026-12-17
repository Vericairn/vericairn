// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Runtime.Providers;

namespace Vericairn.Adapters.Git;

internal static partial class GitPushGuardHooks
{
    private const string DisabledPrePush = "guard.unavailable: Git's effective hook.pre-push.enabled setting disables the pre-push event. Enable it before using the guard.";
    private const string UnverifiedPrePush = "guard.unavailable: Git could not verify whether the pre-push event is enabled.";
    private static readonly Version TraditionalEventSwitch = new(2, 98);

    private static readonly string[] EventEnvironment =
    [
        "PATH", "HOME", "HOMEDRIVE", "HOMEPATH", "USERPROFILE", "SystemRoot", "WINDIR", "PATHEXT", "TMPDIR", "TEMP", "TMP",
        "XDG_CONFIG_HOME",
    ];
    private static readonly string[] ConfigFileOverrides = ["GIT_CONFIG_SYSTEM", "GIT_CONFIG_GLOBAL", "GIT_CONFIG_NOSYSTEM"];

    internal static bool IsPrePushEventRefusal(ProviderRefusedException exception) =>
        exception.Message is DisabledPrePush or UnverifiedPrePush;

    internal static void RequirePrePushEnabled(string checkout, TimeSpan? deadline = null, bool workspace = false)
    {
        var watch = Stopwatch.StartNew();
        TimeSpan budget = deadline ?? TimeSpan.FromSeconds(10);
        ProcessResult setting = Run(["config", "--includes", "--name-only", "--get-regexp", "^hook\\.pre-push\\.enabled$"]);
        if (setting is { Outcome: ProcessOutcome.Exited, ExitCode: 1, StandardOutput.Length: 0 }) return;
        if (setting is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 }) throw new ProviderRefusedException(UnverifiedPrePush);

        // Git 2.55 and 2.56 apply the event switch only to configured hooks. Git 2.98 (including its
        // release candidates, upstream c3764d15e6) uses the same effective event bit for traditional hooks.
        ProcessResult version = Run(["--version"]);
        if (version is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 }
            || version.StandardOutput.Split([' ', '.'], 5) is not ["git", "version", var major, var minor, _]
            || !Version.TryParse(major + "." + minor, out var parsed))
            throw new ProviderRefusedException(UnverifiedPrePush);
        if (parsed < TraditionalEventSwitch) return;

        // Ask Git to evaluate its scopes, includes, and Boolean values. Listing a synthetic configured hook
        // exposes the effective event bit even before a traditional hook exists. Git never runs the command.
        string name = "vericairn-pre-push-probe-" + Guid.NewGuid().ToString("N");
        ProcessResult hooks = Run(["-c", $"hook.{name}.event=pre-push", "-c", $"hook.{name}.command=:",
            "hook", "list", "-z", "--show-scope", "pre-push"]);
        if (hooks is not { Outcome: ProcessOutcome.Exited, ExitCode: 0 }) throw new ProviderRefusedException(UnverifiedPrePush);
        string[] entries = hooks.StandardOutput.Split('\0');
        if (entries.Contains("command\tevent-disabled\t" + name, StringComparer.Ordinal))
            throw new ProviderRefusedException(DisabledPrePush);
        if (!entries.Contains("command\t" + name, StringComparer.Ordinal))
            throw new ProviderRefusedException(UnverifiedPrePush);

        ProcessResult Run(string[] arguments)
        {
            TimeSpan remaining = budget - watch.Elapsed;
            if (remaining <= TimeSpan.Zero) throw new ProviderRefusedException(UnverifiedPrePush);
            var start = new ProcessStartInfo("git")
            {
                WorkingDirectory = checkout, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
            };
            start.Environment.Clear();
            // The workspace shell and its isolated settlement observer both drop Git config environment overrides.
            foreach (string variable in workspace ? EventEnvironment : EventEnvironment.Concat(ConfigFileOverrides))
                if (Environment.GetEnvironmentVariable(variable) is { } value) start.Environment[variable] = value;
            start.Environment["LC_ALL"] = "C";
            start.ArgumentList.Add("--no-pager");
            foreach (string argument in arguments) start.ArgumentList.Add(argument);
            return BoundedProcess.Run(start, remaining, HookLimit);
        }
    }
}
