// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Types;
using static Vericairn.Records.Processes.RegularFileHandle;

namespace Vericairn.Adapters.Git;

internal sealed partial class GitLocalPushReceiver
{
    internal OpenedDirectory Root => root;

    internal RefLocation OpenRef(string branch, bool create)
    {
        string[] names = ("heads/" + branch).Split('/');
        var parents = new List<OpenedDirectory>();
        OpenedDirectory current = refs;
        try
        {
            foreach (string name in names[..^1])
            {
                if (!SafeName(name)) throw new IOException("The receiver ref has an unsafe name.");
                current = create ? current.OpenOrCreateDirectory(name) : current.OpenDirectory(name);
                parents.Add(current);
            }
            if (!SafeName(names[^1])) throw new IOException("The receiver ref has an unsafe name.");
            return new(current, parents, names, "refs/heads/" + branch);
        }
        catch (Exception error)
        {
            foreach (OpenedDirectory parent in Enumerable.Reverse(parents)) parent.Dispose();
            if (error is not (FileNotFoundException or DirectoryNotFoundException)) throw;
            return new(null, [], names, "refs/heads/" + branch);
        }
    }

    internal string? ReadRef(RefLocation reference, bool checkNamespace = false)
    {
        string? loose = null;
        if (reference.Parent is { } parent && parent.HasEntry(reference.Leaf))
        {
            Entry entry = parent.Classify(reference.Leaf);
            if (entry.Length > 128) throw new IOException("The loose receiver ref could not be verified.");
            using var reader = new StreamReader(new FileStream(parent.OpenFile(reference.Leaf, entry, out _), FileAccess.Read));
            loose = reader.ReadLine();
            if (loose is null || !Patterns.Commit.IsMatch(loose) || reader.ReadLine() is not null)
                throw new IOException("The receiver ref is not a direct commit ID.");
            if (!checkNamespace) return loose;
        }

        if (!root.HasEntry("packed-refs")) return loose;
        Entry packed = root.Classify("packed-refs");
        if (packed.Length > 64 * 1024 * 1024) throw new IOException("The packed receiver refs exceed the observation limit.");
        using var refsReader = new StreamReader(new FileStream(root.OpenFile("packed-refs", packed, out _), FileAccess.Read));
        string? found = null;
        while (refsReader.ReadLine() is { } line)
        {
            if (line.StartsWith('#') || line.StartsWith('^')) continue;
            int split = line.IndexOf(' ', StringComparison.Ordinal);
            if (split < 0 || !Patterns.Commit.IsMatch(line[..split]))
                throw new IOException("The receiving repository has an invalid packed ref.");
            string name = line[(split + 1)..];
            if (checkNamespace && (name.StartsWith(reference.Name + "/", StringComparison.Ordinal)
                || reference.Name.StartsWith(name + "/", StringComparison.Ordinal)))
                throw new IOException("The reviewed topic has a conflicting packed ref namespace.");
            if (name != reference.Name) continue;
            if (found is not null) throw new IOException("The receiving repository has duplicate packed refs.");
            found = line[..split];
        }
        return loose ?? found;
    }

    internal sealed class RefLocation(OpenedDirectory? parent, IReadOnlyList<OpenedDirectory> parents, string[] components, string name) : IDisposable
    {
        internal OpenedDirectory? Parent { get; } = parent;
        internal string Leaf => components[^1];
        internal string Name { get; } = name;

        internal bool ParentsAreCurrent(OpenedDirectory refsRoot)
        {
            if (Parent is null) return false;
            OpenedDirectory current = refsRoot;
            for (int i = 0; i < parents.Count; i++)
            {
                using OpenedDirectory named = current.OpenDirectory(components[i]);
                if (named.Identity != parents[i].Identity) return false;
                current = parents[i];
            }
            return true;
        }

        public void Dispose()
        {
            foreach (OpenedDirectory directory in parents.Reverse()) directory.Dispose();
        }
    }
}
