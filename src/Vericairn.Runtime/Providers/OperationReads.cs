// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

namespace Vericairn.Runtime.Providers;

/// <summary>
/// From 0.9.6 (FIX-212): the reads one operation shares. A command the command line runs, or a request the daemon serves, opens one
/// scope on its flow; within it an adapter keeps what it read at an immutable pin (an exact commit's tree and blobs in a registered
/// clone, and the temporary Git view it read them through), so one operation reads each pinned commit once however many accounts it
/// makes over it. A scope never outlives its operation: the next command or request, which may see moved clones and other pins,
/// starts empty, and a call outside any scope reads as before. Disposing the scope ends it and releases what it holds.
/// </summary>
internal sealed class OperationReads : IDisposable
{
    private static readonly AsyncLocal<OperationReads?> Current = new();
    private readonly object gate = new();
    private readonly Dictionary<object, object?> items = [];
    private readonly OperationReads? outer;
    private int ended;

    private OperationReads(OperationReads? outer) => this.outer = outer;

    /// <summary>The calling flow's open scope, or null outside any operation.</summary>
    internal static OperationReads? Open
    {
        get
        {
            OperationReads? scope = Current.Value;
            while (scope is not null && scope.Ended) scope = scope.outer;
            return scope;
        }
    }

    /// <summary>Opens the operation's scope; within an open one, the outer scope is the operation's and this returns a no-op.</summary>
    internal static IDisposable Begin()
    {
        if (Open is not null) return Nested.Instance;
        var scope = new OperationReads(Current.Value);
        Current.Value = scope;
        return scope;
    }

    private bool Ended => Volatile.Read(ref ended) != 0;

    /// <summary>
    /// The value this operation keeps under <paramref name="key"/>, created once; null once the scope has ended. A value that is
    /// <see cref="IDisposable"/> is disposed when the scope ends, and one made while the scope was ending is disposed at once, so
    /// nothing an ended operation made outlives it.
    /// </summary>
    internal T? Shared<T>(object key, Func<T> create) where T : class
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(create);
        lock (gate)
        {
            if (Ended) return null;
            if (items.TryGetValue(key, out object? held) && held is T known) return known;
            T made = create();
            // Dispose clears the items under this lock after it marks the scope ended: a value kept here before that is disposed
            // there, and one made after the mark is disposed here.
            if (!Ended)
            {
                items[key] = made;
                return made;
            }
            (made as IDisposable)?.Dispose();
            return null;
        }
    }

    /// <summary>
    /// Ends the calling flow's open scope before its command ends, as when a runtime starts supervising a run in the foreground:
    /// from then on each call reads on its own, so no copy of a clone is kept for the rest of a long-lived command.
    /// </summary>
    internal static void EndOpen() => Open?.Dispose();

    /// <inheritdoc />
    public void Dispose()
    {
        if (Interlocked.Exchange(ref ended, 1) != 0) return;
        if (ReferenceEquals(Current.Value, this)) Current.Value = outer;
        object?[] held;
        lock (gate)
        {
            held = [.. items.Values];
            items.Clear();
        }
        foreach (object? value in held) (value as IDisposable)?.Dispose();
    }

    private sealed class Nested : IDisposable
    {
        internal static readonly Nested Instance = new();

        public void Dispose() { }
    }
}
