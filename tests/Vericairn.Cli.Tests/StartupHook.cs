// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Runtime.CompilerServices;
using Vericairn.Records.Signing;

// The .NET host looks up this type and its Initialize method by name.
internal static class StartupHook
{
    internal const string CustodyHomeVariable = "VERICAIRN_TEST_CUSTODY_HOME";

    internal static void Initialize()
    {
        // A package driver or shell may load the hook too. Resolve product dependencies only in the CLI.
        if (Assembly.GetEntryAssembly()?.GetName().Name == "vericairn")
            ConfigureCustody();
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void ConfigureCustody()
    {
        string? home = Environment.GetEnvironmentVariable(CustodyHomeVariable);
        if (home is null || !Path.IsPathFullyQualified(home) ||
            home != Environment.GetEnvironmentVariable(VericairnHome.EnvironmentVariable))
        {
            throw new InvalidOperationException("The CLI custody stand-in requires its own scratch Vericairn home.");
        }

        // The scoped source inventories the scratch home's keys and leaves the default home and native stores alone.
        VericairnHome.Scope = () => home;
    }
}
