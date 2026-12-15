// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Vericairn.Records.Processes;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Adapters.Git;

/// <summary>Stages a pack of only the exact outgoing objects in runtime-owned temporary storage.</summary>
internal sealed class GitOutgoingPack : IDisposable
{
    private readonly Process process;
    private readonly Task errorDrain;

    private GitOutgoingPack(Process process)
    {
        this.process = process;
        errorDrain = process.StandardError.BaseStream.CopyToAsync(Stream.Null);
        GitChildren.Contain(process);
        GitChildren.Track(process);
    }

    internal static string? StagePack(ProcessStartInfo info, PushPlan plan)
    {
        using GitOutgoingPack? staging = Start(info);
        if (staging is null) return null;
        try
        {
            staging.Write(plan.Head + "\n^" + plan.TargetHead + "\n" + (plan.RemoteHead is { } topic ? "^" + topic + "\n" : ""));
            staging.process.StandardInput.Close();
            using var budget = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            string? pack = staging.ReadLine(budget.Token);
            return pack is not null && Patterns.Commit.IsMatch(pack) && staging.ReadLine(budget.Token) is null
                && staging.process.WaitForExit(TimeSpan.FromSeconds(5)) && staging.process.ExitCode == 0 ? "pack-" + pack : null;
        }
        catch (Exception error) when (error is IOException or InvalidOperationException or OperationCanceledException)
        {
            return null;
        }
    }

    private static GitOutgoingPack? Start(ProcessStartInfo info)
    {
        info.RedirectStandardInput = true;
        info.StandardInputEncoding = new UTF8Encoding(false);
        Process? started;
        try { started = ProgramPath.Start(info); }
        catch (Exception error) when (error is Win32Exception or IOException or UnauthorizedAccessException) { return null; }
        return started is null ? null : new GitOutgoingPack(started);
    }

    private void Write(string command)
    {
        process.StandardInput.Write(command);
        process.StandardInput.Flush();
    }

    private string? ReadLine(CancellationToken token) =>
        process.StandardOutput.ReadLineAsync(token).AsTask().WaitAsync(token).GetAwaiter().GetResult();

    public void Dispose()
    {
        try
        {
            try { process.StandardInput.Close(); }
            catch (IOException) { }
            if (!process.WaitForExit(TimeSpan.FromSeconds(2))) GitChildren.End(process, TimeSpan.FromSeconds(2));
            try { errorDrain.WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult(); }
            catch (Exception error) when (error is IOException or TimeoutException or ObjectDisposedException) { }
        }
        finally
        {
            GitChildren.Release(process);
            process.Dispose();
        }
    }
}
