// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Estate;
using Vericairn.Records.Processes;
using Vericairn.Records.Signing;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Progress;

/// <summary>
/// From 0.9.4 (WATCH-06): one progress target as the operator configured it on this machine: its name, the adapter that places it,
/// chosen by id as products choose their providers, the adapter's settings, its form, its title, and the events that refresh it and
/// those that add a comment (decision 01M784PSWP4N4J9EKZQ3PN6X8G).
/// </summary>
/// <param name="Name">A lower-case kebab-case name.</param>
/// <param name="Adapter">The adapter id, such as github-discussions.</param>
/// <param name="Settings">The adapter's settings, by name.</param>
/// <param name="Form">private or public; a target whose destination is readable beyond its members is always given the public form.</param>
/// <param name="Title">The place's title; null for "Progress of" and the estate's name.</param>
/// <param name="Refresh">The triggers that refresh it, in their text form.</param>
/// <param name="Comment">The triggers that add a comment, in their text form.</param>
internal sealed record ProgressTargetConfiguration(string Name, string Adapter, ImmutableSortedDictionary<string, string> Settings, string Form, string? Title,
    ImmutableArray<ProgressTrigger> Refresh, ImmutableArray<ProgressTrigger> Comment)
{
    /// <summary>The longest title a target takes.</summary>
    internal const int MaxTitle = 200;

    /// <summary>The most triggers one list holds.</summary>
    internal const int MaxTriggers = 32;

    /// <summary>
    /// Why a configuration cannot be used with an adapter, or null when it can: its name, form and title, and every setting the adapter
    /// declares as required present, none it does not declare, and each a single line.
    /// </summary>
    internal string? Problem(IProgressTargetAdapter? adapter) => Problem(adapter, out _);

    internal string? Problem(IProgressTargetAdapter? adapter, out ProgressSnapshotOptions? snapshot)
    {
        snapshot = null;
        if (!Patterns.Slug.IsMatch(Name) || Name.Length > 64) return $"A target's name is lower-case kebab-case, at most 64 characters, not '{Name}'.";
        if (!ProgressReport.TargetForms.Contains(Form, StringComparer.Ordinal)) return $"A target's form is private or public, not '{Form}'.";
        if (Title is not null && (Title.Trim().Length == 0 || Title.Length > MaxTitle || Title.Any(char.IsControl)))
            return $"A target's title is one line of at most {MaxTitle} characters.";
        if (Refresh.Length > MaxTriggers || Comment.Length > MaxTriggers) return $"A target names at most {MaxTriggers} triggers of each kind.";
        if (adapter is null) return $"No progress-target adapter '{Adapter}' is available in this build; nothing selects another.";
        IReadOnlyList<ProviderSetting> declared = adapter.Descriptor.DeclaredSettings;
        foreach (string name in Settings.Keys.Where(n => !declared.Any(d => d.Name == n)))
        {
            string allowed = string.Join(", ", declared.Select(d => d.Name));
            return adapter is ProgressWebhookTarget ? $"The webhook adapter takes only these settings: {allowed}."
                : $"The adapter {Adapter} takes no setting '{name}'; it takes {allowed}.";
        }
        foreach (ProviderSetting setting in declared.Where(d => d.Required && !Settings.ContainsKey(d.Name) && d.Default is null))
            return $"The adapter {Adapter} requires the setting '{setting.Name}': {setting.Summary}";
        foreach (KeyValuePair<string, string> setting in Settings.Where(s => s.Value.Trim().Length == 0 || s.Value.Length > 200 || s.Value.Any(char.IsControl)))
            return $"The setting '{setting.Key}' is one line of at most 200 characters.";
        if (adapter is not ProgressSnapshotTarget writer) return null;
        (ProgressSnapshotOptions? options, string? problem) = ProgressSnapshotOptions.Read(this, writer);
        snapshot = options;
        return problem;
    }

    /// <summary>The settings given to the adapter: the configured ones, with each declared default for a setting not configured.</summary>
    internal ImmutableSortedDictionary<string, string> Effective(IProgressTargetAdapter adapter)
    {
        ImmutableSortedDictionary<string, string>.Builder settings = Settings.ToBuilder();
        foreach (ProviderSetting setting in adapter.Descriptor.DeclaredSettings.Where(s => s.Default is not null && !settings.ContainsKey(s.Name)))
            settings[setting.Name] = setting.Default!;
        return settings.ToImmutable();
    }

    internal ImmutableSortedDictionary<string, string> DisplaySettings =>
        Adapter == "webhook" && Settings.TryGetValue("url", out string? url)
            ? Settings.SetItem("url", ProgressWebhookTarget.DisplayUrl(url) ?? "[invalid URL]") : Settings;

    internal JsonObject ToJson(bool forDisplay = false) => new()
    {
        ["name"] = Name,
        ["adapter"] = Adapter,
        ["settings"] = new JsonObject([.. (forDisplay ? DisplaySettings : Settings).Select(s => KeyValuePair.Create(s.Key, (JsonNode?)JsonValue.Create(s.Value)))]),
        ["form"] = Form,
        ["title"] = Title,
        ["refresh"] = new JsonArray([.. Refresh.Select(t => (JsonNode)JsonValue.Create(t.ToString()))]),
        ["comment"] = new JsonArray([.. Comment.Select(t => (JsonNode)JsonValue.Create(t.ToString()))]),
    };

    internal static ProgressTargetConfiguration FromJson(JsonNode node)
    {
        string Text(string name) => node[name]?.GetValue<string>() ?? throw new InvalidOperationException($"A target has no {name}.");
        ImmutableArray<ProgressTrigger> Triggers(string name) => node[name] is JsonArray list
            ? [.. list.Select(t => ProgressTrigger.Parse(t!.GetValue<string>()))]
            : throw new InvalidOperationException($"A target has no {name} list.");
        var settings = node["settings"] is JsonObject map
            ? map.ToImmutableSortedDictionary(s => s.Key, s => s.Value!.GetValue<string>(), StringComparer.Ordinal)
            : throw new InvalidOperationException("A target has no settings.");
        return new(Text("name"), Text("adapter"), settings, Text("form"), node["title"]?.GetValue<string>(), Triggers("refresh"), Triggers("comment"));
    }
}

/// <summary>
/// From 0.9.4 (WATCH-06): what this machine keeps of one target between runs: the place its adapter created, the event cursor its
/// follower reached, and the stops it last saw waiting on someone, so a comment is added once for each. Null waiting means the
/// follower has not yet looked, and its first look comments on nothing that already waited.
/// </summary>
internal sealed record ProgressTargetState(string? PlaceId = null, string? PlaceUrl = null, string? Cursor = null, ImmutableArray<string>? Waiting = null)
{
    // A digest of the full destination and body from the last confirmed POST.
    internal string? WebhookSnapshotHash { get; init; }

    internal ImmutableSortedDictionary<string, ProgressTargetComment> Comments { get; init; } =
        ImmutableSortedDictionary.Create<string, ProgressTargetComment>(StringComparer.Ordinal);

    internal ProgressTargetState RedactWebhookPlace()
    {
        string? address = ProgressWebhookTarget.DisplayUrl(PlaceUrl);
        return PlaceId == address && PlaceUrl == address ? this : this with { PlaceId = address, PlaceUrl = address };
    }

    internal JsonObject ToJson()
    {
        var node = new JsonObject
        {
            ["place"] = PlaceId is null ? null : new JsonObject { ["id"] = PlaceId, ["url"] = PlaceUrl },
            ["cursor"] = Cursor,
            ["waiting"] = Waiting is { } waiting ? new JsonArray([.. waiting.Select(w => (JsonNode)JsonValue.Create(w))]) : null,
        };
        if (Comments.Count != 0)
            node["comments"] = new JsonObject(Comments.Select(entry => KeyValuePair.Create<string, JsonNode?>(entry.Key, entry.Value.ToJson())));
        if (WebhookSnapshotHash is not null)
            node["webhookSnapshotHash"] = WebhookSnapshotHash;
        return node;
    }

    internal static ProgressTargetState FromJson(JsonNode? node)
    {
        if (node is null) return new();
        var state = new ProgressTargetState(node["place"]?["id"]?.GetValue<string>(), node["place"]?["url"]?.GetValue<string>(),
            node["cursor"]?.GetValue<string>(), node["waiting"] is JsonArray waiting ? [.. waiting.Select(w => w!.GetValue<string>())] : null)
        {
            WebhookSnapshotHash = node["webhookSnapshotHash"]?.GetValue<string>(),
        };
        return node["comments"] is JsonNode comments ? state with
        {
            Comments = comments.AsObject().ToImmutableSortedDictionary(e => e.Key, e => ProgressTargetComment.FromJson(e.Value), StringComparer.Ordinal),
        } : state;
    }
}

/// <summary>A local comment attempt, keyed by its event or wait. A missing outcome means the follower has no confirmation.</summary>
internal sealed record ProgressTargetComment(string Adapter, string PayloadHash, string Form, string PlaceId, string PlaceUrl, string? Outcome = null, string? Url = null)
{
    internal bool Uncertain => Outcome is null or "uncertain";

    internal JsonObject ToJson() => new()
    {
        ["adapter"] = Adapter,
        ["payloadHash"] = PayloadHash,
        ["form"] = Form,
        ["place"] = new JsonObject { ["id"] = PlaceId, ["url"] = PlaceUrl },
        ["outcome"] = Outcome,
        ["url"] = Url,
    };

    internal static ProgressTargetComment FromJson(JsonNode? node)
    {
        static string Required(JsonNode? value) => value?.GetValue<string>() ?? throw new InvalidOperationException("A progress target comment entry is incomplete.");
        string? outcome = node?["outcome"]?.GetValue<string>();
        if (outcome is not (null or "commented" or "refused" or "uncertain"))
            throw new InvalidOperationException("A progress target comment entry has an unknown outcome.");
        return new(Required(node?["adapter"]), Required(node?["payloadHash"]), Required(node?["form"]), Required(node?["place"]?["id"]),
            Required(node?["place"]?["url"]), outcome, outcome == "commented" ? Required(node?["url"]) : null);
    }
}

/// <summary>
/// From 0.9.4 (WATCH-06): the progress targets of one estate on this machine, kept owner-only beside its live store: machine
/// configuration, never a record, as the runtime's own settings are. The configuration and what the follower keeps are two files, so
/// a follower's cursor never rewrites what the operator configured.
/// </summary>
internal sealed class ProgressTargetStore(string directory)
{
    internal const string FileName = "progress-targets.json";
    internal const string StateFileName = "progress-targets-state.json";
    private const string Format = "vericairn.progress-targets/1";
    private const string StateFormat = "vericairn.progress-targets-state/1";

    /// <summary>The store of an estate on this machine: the directory of its live store.</summary>
    internal static ProgressTargetStore Of(string root) => new(Path.GetDirectoryName(EstateLocations.EndpointFilePath(root))!);

    internal string Directory => directory;

    /// <summary>Every configured target, by name.</summary>
    internal IReadOnlyList<ProgressTargetConfiguration> Load()
    {
        JsonNode? node = Read(FileName, Format);
        if (node?["targets"] is not JsonArray targets) return [];
        try
        {
            return [.. targets.Select(t => ProgressTargetConfiguration.FromJson(t!)).OrderBy(t => t.Name, StringComparer.Ordinal)];
        }
        catch (Exception exception) when (exception is InvalidOperationException or FormatException or ArgumentException)
        {
            throw new InvalidOperationException($"The progress targets in {Path.Combine(directory, FileName)} cannot be read: {exception.Message} Set them again with 'vericairn progress target set'.", exception);
        }
    }

    /// <summary>The target of a name, or null.</summary>
    internal ProgressTargetConfiguration? Find(string name) => Load().FirstOrDefault(t => t.Name == name);

    /// <summary>Adds or replaces a target.</summary>
    internal void Save(ProgressTargetConfiguration target)
    {
        using FileStream writeLock = Lock();
        List<ProgressTargetConfiguration> targets = [.. Load().Where(t => t.Name != target.Name), target];
        Write(FileName, new JsonObject { ["format"] = Format, ["targets"] = new JsonArray([.. targets.OrderBy(t => t.Name, StringComparer.Ordinal).Select(t => (JsonNode)t.ToJson())]) });
    }

    /// <summary>Removes a target and what this machine kept of it; false when none has the name.</summary>
    internal bool Remove(string name)
    {
        using FileStream writeLock = Lock();
        IReadOnlyList<ProgressTargetConfiguration> targets = Load();
        if (targets.All(t => t.Name != name)) return false;
        JsonObject states = States();
        Write(FileName, new JsonObject { ["format"] = Format, ["targets"] = new JsonArray([.. targets.Where(t => t.Name != name).Select(t => (JsonNode)t.ToJson())]) });
        states.Remove(name);
        Write(StateFileName, new JsonObject { ["format"] = StateFormat, ["targets"] = states });
        return true;
    }

    /// <summary>What this machine kept of a target.</summary>
    internal ProgressTargetState State(string name) => ProgressTargetState.FromJson(States()[name]);

    /// <summary>Changes one target's current state without discarding concurrent updates from another target or a refresh.</summary>
    internal ProgressTargetState Update(string name, Func<ProgressTargetState, ProgressTargetState> change)
    {
        using FileStream writeLock = Lock();
        JsonObject states = States();
        ProgressTargetState state = ProgressTargetState.FromJson(states[name]);
        ProgressTargetState next = change(state);
        if (ReferenceEquals(state, next)) return state;
        states[name] = next.ToJson();
        Write(StateFileName, new JsonObject { ["format"] = StateFormat, ["targets"] = states });
        return next;
    }

    private JsonObject States()
    {
        JsonNode? node = Read(StateFileName, StateFormat);
        if (node is null) return [];
        return node["targets"] is JsonObject targets ? (JsonObject)targets.DeepClone()
            : throw new InvalidOperationException("The progress target state has no targets object.");
    }

    private FileStream Lock() => Lock("progress-targets.lock", TimeSpan.FromSeconds(5));

    private FileStream Lock(string file, TimeSpan? timeout, CancellationToken cancellationToken = default)
    {
        OwnerOnlyState.CreateDirectory(directory);
        string path = Path.Combine(directory, file);
        var options = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = OwnerOnlyState.FileMode;

        long start = Stopwatch.GetTimestamp();
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(path, options);
            }
            catch (IOException exception) when (timeout is TimeSpan limit
                ? Stopwatch.GetElapsedTime(start) < limit
                : LeaseContended(exception))
            {
                if (cancellationToken.CanBeCanceled) cancellationToken.WaitHandle.WaitOne(25);
                else Thread.Sleep(25);
            }
        }
    }

    private static bool LeaseContended(IOException exception)
    {
        // FileStream reports the Win32 sharing violation on Windows and flock's EWOULDBLOCK on Unix.
        return OperatingSystem.IsWindows()
            ? (exception.HResult & 0xffff) == 32
            : exception.HResult == (OperatingSystem.IsMacOS() ? 35 : 11);
    }

    private JsonNode? Read(string name, string format)
    {
        string path = Path.Combine(directory, name);
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            using var reader = new StreamReader(stream);
            JsonNode? node = JsonNode.Parse(reader.ReadToEnd());
            return node?["format"]?.GetValue<string>() == format ? node : throw new InvalidOperationException($"{path} is not of format {format}.");
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException($"{path} cannot be read: {exception.Message}", exception);
        }
    }

    // The new text reaches the disk before it replaces the old, so a machine that stops loses at most this write, never a comment entry an
    // earlier write kept.
    private void Write(string name, JsonObject node)
    {
        OwnerOnlyState.CreateDirectory(directory);
        string path = Path.Combine(directory, name);
        string temporary = path + ".tmp";
        File.Delete(temporary);
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = OwnerOnlyState.FileMode;
        using (var stream = new FileStream(temporary, options))
        {
            stream.Write(Encoding.UTF8.GetBytes(node.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n"));
            stream.Flush(flushToDisk: true);
        }

        File.Move(temporary, path, overwrite: true);
        SyncDirectory(directory);
    }

    // The rename reaches the disk too, where the system lets a directory be synchronized; on Windows the move is left to the system.
    private static void SyncDirectory(string directory)
    {
        if (OperatingSystem.IsWindows()) return;
        int handle = open(directory, UnixFileOpenFlags.ReadOnly);
        if (handle < 0) return;
        try
        {
            _ = fsync(handle);
        }
        finally
        {
            _ = close(handle);
        }
    }

#pragma warning disable SYSLIB1054
#pragma warning disable CA2101
    [DllImport("libc", SetLastError = true)] private static extern int open([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int flags);
    [DllImport("libc", SetLastError = true)] private static extern int fsync(int handle);
    [DllImport("libc", SetLastError = true)] private static extern int close(int handle);
#pragma warning restore CA2101
#pragma warning restore SYSLIB1054

    /// <summary>
    /// Holds a target for one follower on this machine until the stream is disposed, or null when another follower holds it. The hold is
    /// released when its process ends, however it ends.
    /// </summary>
    internal FileStream? Follow(string name)
    {
        OwnerOnlyState.CreateDirectory(directory);
        var options = new FileStreamOptions { Mode = FileMode.OpenOrCreate, Access = FileAccess.ReadWrite, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = OwnerOnlyState.FileMode;
        try
        {
            return new FileStream(Path.Combine(directory, LeaseName(name, "follow")), options);
        }
        catch (IOException)
        {
            return null;
        }
    }

    /// <summary>
    /// Holds a webhook's comparison and send together. A follower waits for a concurrent refresh until it is canceled.
    /// </summary>
    internal FileStream RefreshWebhook(string name, CancellationToken cancellationToken = default) =>
        Lock(LeaseName(name, "webhook"), cancellationToken.CanBeCanceled ? null : TimeSpan.FromSeconds(20), cancellationToken);

    private static string LeaseName(string name, string purpose)
    {
        string hashed = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(name)))[..16];
        return $"progress-target-{hashed}.{purpose}";
    }

    /// <summary>True when a follower on this machine holds the target now.</summary>
    internal bool Followed(string name)
    {
        using FileStream? held = Follow(name);
        return held is null;
    }
}
