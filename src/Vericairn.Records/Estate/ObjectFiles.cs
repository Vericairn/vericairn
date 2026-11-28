// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Hashing;

namespace Vericairn.Records.Estate;

/// <summary>
/// An estate's <c>objects/</c> directory read as the loader reads it: each object a regular file named by its hash, measured before it
/// is read, and a link or anything else not held.
/// </summary>
internal sealed class ObjectFiles(string root) : ISplitObjectSource
{
    public long? Length(string hash, CancellationToken cancellationToken)
    {
        if (!ContentHash.IsValid(hash)) return null;
        try
        {
            using FileStream? file = EstateFiles.TryOpen(root, PathOf(hash));
            return file?.Length;
        }
        catch (Exception exception) when (exception is not EstatePathRefusedException && exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    public bool Read(string hash, Span<byte> destination, CancellationToken cancellationToken)
    {
        if (!ContentHash.IsValid(hash)) return false;
        try
        {
            using FileStream? stream = EstateFiles.TryOpen(root, PathOf(hash));
            if (stream is null || stream.Length != destination.Length) return false;
            stream.ReadExactly(destination);
            return true;
        }
        catch (Exception exception) when (exception is not EstatePathRefusedException && exception is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static string PathOf(string hash) => EstateLayout.ObjectsDirectory + "/" + hash[ContentHash.Prefix.Length..];
}
