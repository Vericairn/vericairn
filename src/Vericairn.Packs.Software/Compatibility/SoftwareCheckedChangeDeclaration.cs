// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Records.Types;

internal static class SoftwareCheckedChangeDeclaration
{
    internal const string HostStatusSetting = "hostStatus";
    internal const string StatusContext = "vericairn/checked-push";
}

public static partial class ProductChanges
{
    private static partial void ValidateDomainChecks(BodyReader reader, CheckedChangeSettings settings, IReadOnlyList<string> checks)
    {
        string setting = SoftwareCheckedChangeDeclaration.HostStatusSetting;
        string status = SoftwareCheckedChangeDeclaration.StatusContext;
        if (settings.IsLooser(setting, estate: null)
            && settings.Relaxations.Any(approval => approval.Setting == setting)
            && checks.Contains(status, StringComparer.Ordinal))
            reader.Error("product.changes-host-status", "requiredChecks",
                $"The required check '{status}' conflicts with the approved hostStatus: none. Remove the check or restore the default host-status setting and remove its approval in this revision.");
    }
}
