// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections.Immutable;
using System.Text.Json;
using Vericairn.Records.Estate;

namespace Vericairn.Records.Types;

/// <summary>Domain-owned values and the settings whose declared values require approval.</summary>
internal sealed record CheckedChangeDomainSettings(JsonElement Value, ImmutableArray<string> LooserSettings)
{
    internal static CheckedChangeDomainSettings Default { get; } = new(default, []);
}

/// <summary>Checks the closed record shape from the shipped domain profile, including in standalone record readers.</summary>
internal static partial class CheckedChangeSettingProfile
{
    private sealed record Field(string Name, string[]? Choices = null, string? RelaxedValue = null, Field[]? Members = null,
        PatternLimits? Patterns = null, int? PathLength = null, string? PathHint = null, bool Required = false);

    private sealed record PatternLimits(int MaxCount, int MaxLength, string ExcludedCharacters, string Invalid, string MatchesTarget);

    private static readonly Field[] Fields = ShippedFields();

    private static partial Field[] ShippedFields();

    internal static CheckedChangeDomainSettings Read(BodyReader settings, string? target, string relaxationCode)
    {
        var looser = ImmutableArray.CreateBuilder<string>();
        ReadMembers(Fields, settings, "", target, relaxationCode, looser);
        return new(settings.Element, looser.ToImmutable());
    }

    private static void ReadMembers(IReadOnlyList<Field> fields, BodyReader reader, string prefix, string? target,
        string relaxationCode, ImmutableArray<string>.Builder looser)
    {
        foreach (Field field in fields)
        {
            string name = field.Name;
            if (field.Members is { } members && (field.Choices is null
                || reader.Has(name) && reader.Element.GetProperty(name).ValueKind != JsonValueKind.String))
            {
                if (reader.Nested(name, field.Required) is { } child)
                {
                    ReadMembers(members, child, prefix + name + ".", target, relaxationCode, looser);
                    child.NoOtherKeys();
                }
            }
            else if (field.Choices is { } choices)
            {
                if (reader.Enum(name, field.Required, choices) is { } value && value == field.RelaxedValue)
                    looser.Add(prefix + name);
            }
            else if (field.PathLength is int length)
            {
                reader.Text(name, field.Required, length, Patterns.RelativePath, field.PathHint);
            }
            else if (field.Patterns is { } limits
                && reader.StringArray(name, field.Required, maxItemLength: limits.MaxLength) is { Count: > 0 } patterns)
            {
                looser.Add(prefix + name);
                char[] excluded = limits.ExcludedCharacters.ToCharArray();
                if (patterns.Count > limits.MaxCount || patterns.Any(pattern => !PathPatterns.Valid(pattern)
                    || pattern.Any(char.IsWhiteSpace) || pattern.IndexOfAny(excluded) >= 0 || pattern.Contains("***", StringComparison.Ordinal)))
                    reader.Error("body.value", name, limits.Invalid);
                if (target is not null && patterns.Any(pattern => MatchesDestination(target, pattern)))
                    reader.Error(relaxationCode, name, limits.MatchesTarget);
            }
        }
    }

    internal static bool MatchesDestination(string destination, string pattern) =>
        pattern.Contains('*', StringComparison.Ordinal) ? PathPatterns.Matches(destination, pattern) : destination == pattern;
}
