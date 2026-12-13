// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Globalization;
using System.Text.Json;

namespace Vericairn.Daemon;

internal static class ServiceOwnership
{
    internal static IReadOnlyList<string> LaunchdProcessQuery { get; } = ["launchctl", "list"];

    internal static bool OwnsProcess(ServicePlan plan, int processId, Func<IReadOnlyList<string>, ServiceCommandResult>? execute,
        CancellationToken cancellationToken)
    {
        if (processId <= 0)
            return false;

        string pid = processId.ToString(CultureInfo.InvariantCulture);
        try
        {
            IReadOnlyList<string> command = plan.Platform switch
            {
                "macos" => LaunchdProcessQuery,
                "windows" => WindowsProcessQuery(plan.Label, pid),
                _ => plan.StartupStatus,
            };
            ServiceCommandResult result = ServiceInstaller.ExecuteQuery(command, execute, cancellationToken);
            if (result.ExitCode != 0)
                return false;

            if (plan.Platform == "macos")
                return LaunchdOwnsProcess(result.Output, plan.Label, pid);

            if (plan.Platform == "windows")
                return WindowsOwnsProcess(plan, processId, result.Output);

            string[] lines = result.Output.Split('\n', StringSplitOptions.TrimEntries);
            return plan.Platform switch
            {
                "linux" => lines.Contains("ActiveState=active", StringComparer.Ordinal)
                    && lines.Contains("MainPID=" + pid, StringComparer.Ordinal),
                _ => false,
            };
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or Win32Exception or JsonException or FormatException)
        {
            return false;
        }
    }

    private static bool LaunchdOwnsProcess(string output, string label, string pid)
    {
        // launchctl list documents PID, exit status and label columns in the caller's bootstrap session.
        // launchctl print remains a diagnostic and may change format between macOS versions.
        foreach (string line in output.Split('\n'))
        {
            string[] columns = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (columns.Length == 3 && columns[0] == pid && columns[2] == label)
                return true;
        }
        return false;
    }

    private sealed record WindowsTaskInstance(string Path, Guid InstanceGuid, int State, int EngineProcessId);
    private sealed record WindowsTaskProcess(int ProcessId, int ParentProcessId, long CreatedAt, string ExecutablePath, string CommandLine);
    private sealed record WindowsTaskEvidence(string Path, string ActionPath, string Arguments, WindowsTaskProcess Process,
        long ParentCreatedAt, WindowsTaskInstance[] Instances);

    private static bool WindowsOwnsProcess(ServicePlan plan, int processId, string output)
    {
        if (plan.WindowsAction is not { } action
            || JsonSerializer.Deserialize<WindowsTaskEvidence>(Convert.FromBase64String(output)) is not { } evidence
            || evidence.Process is not { } process || process.ProcessId != processId || process.CreatedAt <= 0 || evidence.Instances is null)
            return false;

        string taskPath = "\\" + plan.Label;
        if (!string.Equals(evidence.Path, taskPath, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(evidence.ActionPath, action.Command, StringComparison.OrdinalIgnoreCase)
            || !string.Equals(evidence.Arguments, action.Arguments, StringComparison.Ordinal)
            || !string.Equals(process.ExecutablePath, action.Command, StringComparison.OrdinalIgnoreCase)
            || !WindowsCommandLineMatches(process.CommandLine, action.Command, action.Arguments))
            return false;

        // The task has one direct Exec action. Its live process can be the engine itself or a direct
        // child of that running instance's engine. Check the parent creation time to exclude a reused PID.
        return evidence.Instances.Count(instance => instance.InstanceGuid != Guid.Empty && instance.State == 4
            && string.Equals(instance.Path, taskPath, StringComparison.OrdinalIgnoreCase)
            && (instance.EngineProcessId == processId
                || instance.EngineProcessId > 0 && instance.EngineProcessId == process.ParentProcessId
                && evidence.ParentCreatedAt > 0 && evidence.ParentCreatedAt <= process.CreatedAt)) == 1;
    }

    private static bool WindowsCommandLineMatches(string? commandLine, string executable, string arguments)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
            return false;
        ReadOnlySpan<char> text = commandLine.AsSpan().TrimStart();
        int end = text[0] == '"' ? text[1..].IndexOf('"') + 1 : text.IndexOfAny(' ', '\t');
        if (end < 1)
            return false;

        int start = text[0] == '"' ? 1 : 0;
        ReadOnlySpan<char> command = text[start..end];
        ReadOnlySpan<char> remainder = text[(end + start)..];
        return remainder.Length > 0 && (remainder[0] is ' ' or '\t')
            && command.Equals(executable, StringComparison.OrdinalIgnoreCase)
            && remainder.TrimStart().Equals(arguments, StringComparison.Ordinal);
    }

    private static IReadOnlyList<string> WindowsProcessQuery(string label, string pid)
    {
        // Query the exact registered action, the active instance(s) and the endpoint's claimed PID.
        // CIM supplies the image, command line and creation time independently of Task Scheduler.
        // ASCII carries the UTF-8 evidence through Windows PowerShell's console encoding.
        string powerShell = OperatingSystem.IsWindows()
            ? Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe")
            : "powershell.exe";
        string task = label.Replace("'", "''", StringComparison.Ordinal);
        string script = $$"""
            $ErrorActionPreference = 'Stop'
            $scheduler = New-Object -ComObject 'Schedule.Service'
            $scheduler.Connect()
            $task = $scheduler.GetFolder('\').GetTask('{{task}}')
            $actions = $task.Definition.Actions
            if ($actions.Count -ne 1) { exit 1 }
            $action = $actions.Item(1)
            if ($action.Type -ne 0) { exit 1 }

            $process = Get-CimInstance -ClassName Win32_Process -Filter 'ProcessId = {{pid}}'
            if ($null -eq $process -or $null -eq $process.CreationDate) { exit 1 }
            $parent = Get-CimInstance -ClassName Win32_Process -Filter ('ProcessId = ' + $process.ParentProcessId)
            $parentCreatedAt = if ($null -ne $parent -and $null -ne $parent.CreationDate) {
                $parent.CreationDate.ToUniversalTime().Ticks
            } else { 0 }
            $instances = $task.GetInstances(0)
            $running = @(for ($i = 1; $i -le $instances.Count; $i++) {
                $instance = $instances.Item($i)
                @{
                    Path = [string]$instance.Path
                    InstanceGuid = ([guid]$instance.InstanceGuid).ToString('D')
                    State = [int]$instance.State
                    EngineProcessId = [int]$instance.EnginePID
                }
            })
            $evidence = @{
                Path = [string]$task.Path
                ActionPath = [string]$action.Path
                Arguments = [string]$action.Arguments
                ParentCreatedAt = $parentCreatedAt
                Instances = $running
                Process = @{
                    ProcessId = [int]$process.ProcessId
                    ParentProcessId = [int]$process.ParentProcessId
                    CreatedAt = $process.CreationDate.ToUniversalTime().Ticks
                    ExecutablePath = [string]$process.ExecutablePath
                    CommandLine = [string]$process.CommandLine
                }
            }
            [Convert]::ToBase64String([Text.Encoding]::UTF8.GetBytes(($evidence | ConvertTo-Json -Depth 4 -Compress)))
            """;
        return [powerShell, "-NoLogo", "-NoProfile", "-NonInteractive", "-Command", script];
    }
}
