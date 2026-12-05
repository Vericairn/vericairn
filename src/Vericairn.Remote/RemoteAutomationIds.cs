// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Data.Converters;
using Vericairn.Presentation;

namespace Vericairn.Remote;

internal static class RemoteAutomationIds
{
    public static IValueConverter AttentionCard { get; } = new FuncValueConverter<AttentionItem, string?>(
        item => AttentionId(item?.Kind == "decision needed" ? "DecisionCard" : "Card", item));

    public static IValueConverter AttentionSummary { get; } = new FuncValueConverter<AttentionItem, string?>(
        item => AttentionId("Summary", item));

    public static IValueConverter AttentionOpenSubject { get; } = new FuncValueConverter<AttentionItem, string?>(
        item => AttentionId("OpenSubject", item));

    public static IValueConverter AttentionAcknowledge { get; } = new FuncValueConverter<AttentionItem, string?>(
        item => AttentionId("Acknowledge", item));

    public static IValueConverter AttentionNextAction { get; } = new FuncValueConverter<AttentionItem, string?>(
        item => AttentionId("NextAction", item));

    private static string? AttentionId(string control, AttentionItem? item)
    {
        string? key = item?.Notice?.Key;
        if (key is null && item?.SubjectId is { } subject)
            key = $"{item.Kind}:{item.SubjectType}:{subject}";
        return key is null ? null : $"Remote.Attention.{control}-{key}";
    }
}
