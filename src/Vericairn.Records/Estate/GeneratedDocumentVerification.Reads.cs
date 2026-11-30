// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Records.Estate;

public static partial class GeneratedDocumentVerification
{
    internal static FileStream? TryOpenFile(string root, string path, bool missingForDirectory = false)
    {
        ValidateDestination(path);
        return EstateFiles.TryOpen(root, path, exactCase: true, missingForDirectory: missingForDirectory);
    }

    internal static byte[] ReadFile(string root, string path)
    {
        using FileStream? file = TryOpenFile(root, path);
        return file is not null ? EstateFiles.ReadAllBytes(file) : throw new FileNotFoundException($"The estate document {path} is absent.");
    }
}
