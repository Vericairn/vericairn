// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Security.Cryptography.X509Certificates;

namespace Vericairn.Records.Authoring;

internal static partial class AndroidAttestationRoots
{
    internal static X509Certificate2Collection Load()
    {
        var roots = new X509Certificate2Collection();
        roots.ImportFromPem(Pem);
        return roots;
    }
}
