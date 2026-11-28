// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using Vericairn.Cli.Tests;

namespace Vericairn.Runtime.Tests;

internal static partial class FakeHarness
{
    static partial void ConfigureMcpChild(ProcessStartInfo start) => CliChildCustody.Isolate(start);
}
