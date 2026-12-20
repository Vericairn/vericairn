// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;

namespace Vericairn.Runtime.Objects;

/// <summary>Objects as files named by their hash in one directory, written atomically; the repository's objects/ directory uses this layout.</summary>
public sealed class FileObjectStore : IObjectStore, IBoundedObjectReads
{
    private readonly string directory;
    private readonly string root;
    private readonly string relativeDirectory;

    /// <summary>Creates a store over a directory (created on first write).</summary>
    public FileObjectStore(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        this.directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
        root = Path.GetDirectoryName(this.directory) ?? this.directory;
        relativeDirectory = Path.GetFileName(this.directory);
    }

    /// <inheritdoc />
    public string Kind => "file";

    /// <inheritdoc />
    public string Put(ReadOnlySpan<byte> bytes)
    {
        string hash = ContentHash.Sha256(bytes);
        string path = PathOf(hash);
        if (Has(hash))
        {
            return hash;
        }

        Directory.CreateDirectory(directory);
        string temporary = Path.Combine(directory, "." + Hex(hash) + ".tmp-" + Environment.ProcessId.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using (FileStream stream = new(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(bytes);
            stream.Flush(flushToDisk: true);
        }

        try
        {
            File.Move(temporary, path, overwrite: false);
        }
        catch (IOException) when (File.Exists(path))
        {
            File.Delete(temporary);
        }

        return hash;
    }

    /// <inheritdoc />
    public bool Has(string hash) => EstateFiles.Exists(root, RelativePathOf(hash));

    /// <inheritdoc />
    public byte[]? Read(string hash) => Read(hash, Array.MaxLength);

    /// <summary>Reads verified content after checking its size on the same open file.</summary>
    /// <exception cref="ObjectReadLimitException">The file exceeds the supplied allocation limit.</exception>
    public byte[]? Read(string hash, int maximumBytes)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);
        using FileStream? stream = EstateFiles.TryOpen(root, RelativePathOf(hash));
        if (stream is null) return null;
        long length = stream.Length;
        if (length > Math.Min(maximumBytes, Array.MaxLength)) throw new ObjectReadLimitException();
        byte[] bytes = new byte[(int)length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new IOException("The custody file grew while it was being read.");

        string actual = ContentHash.Sha256(bytes);
        return actual == hash ? bytes : throw ObjectCorruptedException.For(hash, actual);
    }

    /// <inheritdoc />
    public IReadOnlyList<string> List()
    {
        using IDisposable pin = EstateFiles.Pin(root);
        IEnumerable<string> paths = relativeDirectory.Length == 0
            ? EstateFiles.RootNames(root).Where(name => EstateFiles.Exists(root, name))
            : EstateFiles.EnumerateFiles(root, relativeDirectory, recursive: false);
        return paths.Select(Path.GetFileName).Select(name => "sha256:" + name).Where(ContentHash.IsValid).ToList();
    }

    /// <inheritdoc />
    public bool Remove(string hash)
    {
        string path = PathOf(hash);
        if (!File.Exists(path))
        {
            return false;
        }

        File.Delete(path);
        return true;
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }

    long? IBoundedObjectReads.Length(string hash)
    {
        using FileStream? stream = EstateFiles.TryOpen(root, RelativePathOf(hash));
        return stream?.Length;
    }

    bool IBoundedObjectReads.ReadExactly(string hash, Span<byte> destination)
    {
        using FileStream? stream = EstateFiles.TryOpen(root, RelativePathOf(hash));
        if (stream is null || stream.Length != destination.Length) return false;
        try
        {
            stream.ReadExactly(destination);
            return true;
        }
        catch (EndOfStreamException) { return false; }
    }

    private string RelativePathOf(string hash) => EstateLayout.Relative(root, PathOf(hash));

    private static string Hex(string hash) => hash[ContentHash.Prefix.Length..];

    private string PathOf(string hash)
    {
        if (!ContentHash.IsValid(hash))
        {
            throw new ArgumentException("Not a content hash.", nameof(hash));
        }

        return Path.Combine(directory, Hex(hash));
    }
}

/// <summary>A custody object exceeds the reader's allocation limit.</summary>
public sealed class ObjectReadLimitException : IOException
{
    /// <summary>Creates the size refusal.</summary>
    public ObjectReadLimitException() : base("The custody object exceeds the read limit.") { }

    /// <summary>Creates the size refusal with its message.</summary>
    public ObjectReadLimitException(string message) : base(message) { }

    /// <summary>Creates the size refusal with its message and cause.</summary>
    public ObjectReadLimitException(string message, Exception innerException) : base(message, innerException) { }
}
