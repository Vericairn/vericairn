// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;

namespace Vericairn.Remote;

/// <summary>Presentation and categories for one paired account on this phone.</summary>
public sealed record RemoteNotificationPreferences(string Privacy, IReadOnlyList<string> Categories)
{
    /// <summary>Disable delivery, show a generic notice, or include an attention category.</summary>
    public static IReadOnlyList<string> PrivacyOptions { get; } = ["Off", "Private", "Show category"];

    internal static RemoteNotificationPreferences Default { get; } = new("Off", EventVocabulary.Categories.ToArray());

    internal bool Valid => PrivacyOptions.Contains(Privacy, StringComparer.Ordinal) && Categories is not null &&
        Categories.Count == Categories.Distinct(StringComparer.Ordinal).Count() &&
        Categories.All(EventVocabulary.Categories.Contains);
}

/// <summary>A phone notice holds an opaque event key and presentation text. It never holds an estate subject or authority.</summary>
public sealed record RemoteNotification(string Key, string Text)
{
    internal string? Occurrence { get; init; }
    internal bool Reminder { get; init; }
}

/// <summary>The occurrence of a posted system alert and when the phone stops suppressing its replay.</summary>
public sealed record RemoteNotificationReceipt(string Key, string Occurrence, DateTimeOffset ExpiresAt)
{
    internal const int Limit = 1024;
    internal static readonly TimeSpan Retention = TimeSpan.FromHours(24);
}

/// <summary>The opaque event key and local tap identity of a content-free system alert.</summary>
public sealed record RemoteNotificationTap(string Key, string Id);

/// <summary>A category choice for the selected account.</summary>
public sealed class RemoteNotificationCategory(string category, bool enabled) : Vericairn.Presentation.Observable
{
    private bool selected = enabled;

    /// <summary>An attention category.</summary>
    public string Category { get; } = category;

    /// <summary>Whether Remote follows this category.</summary>
    public bool Selected { get => selected; set => Set(ref selected, value); }
}

/// <summary>An alert this pairing received but is still waiting to post under the phone's allowance.</summary>
public sealed record RemotePendingPhoneAlert(string Key, string Occurrence, string Category, WindowReminder? Reminder, bool JournalOccurrence);
