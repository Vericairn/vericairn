// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Automation;
using Avalonia.Automation.Peers;
using Avalonia.Controls;

namespace Vericairn.Remote;

/// <summary>The label and exact choice for a Remote picker presented through native controls.</summary>
public sealed record RemotePickerChoice(object Item, string Name, string AutomationId, bool Selected);

/// <summary>Supplies the phone head with the same choices, selection and identifiers as the Remote picker.</summary>
public sealed record RemotePickerPresentation(string Name, IReadOnlyList<RemotePickerChoice> Choices)
{
    /// <summary>Hand off an open supported picker to the platform's native presentation.</summary>
    public static RemotePickerPresentation? OpenNative(RemoteComboBox picker)
    {
        if (!picker.IsDropDownOpen || !picker.IsEffectivelyEnabled || !picker.IsEffectivelyVisible ||
            Capture(picker) is not { } options)
            return null;

        picker.OpenNativePicker();
        return options;
    }

    /// <summary>Restore the originating control after the platform dismisses the native presentation.</summary>
    public static void CloseNative(RemoteComboBox picker, bool restoreOrigin = true) => picker.CloseNativePicker(restoreOrigin);

    /// <summary>Captures the options in the estate, intervention and ready-item pickers.</summary>
    public static RemotePickerPresentation? Capture(RemoteComboBox picker)
    {
        string? id = AutomationProperties.GetAutomationId(picker);
        if (id is not ("Remote.Connection.EstateSelector" or "Remote.Work.RunPicker" or "Remote.Work.RequestPicker") &&
            id?.StartsWith("Remote.Attention.ReadyChoice-", StringComparison.Ordinal) != true)
            return null;

        List<RemotePickerChoice> choices = [];
        for (int index = 0; index < picker.ItemCount; index++)
        {
            bool selected = picker.SelectedIndex == index;
            RemotePickerChoice? choice = picker.Items[index] switch
            {
                RemoteEstate estate => new(estate, estate.PickerName, $"Remote.Connection.EstateItem-{estate.Connection.Id}", selected),
                RemoteInterventionTarget run => new(run, run.Label, $"Remote.Work.RunItem-{run.Run}", selected),
                RemoteInterventionReceipt request => new(request, request.Label, $"Remote.Work.RequestItem-{request.Id}", selected),
                string action => new(action, action, $"Remote.Attention.ReadyChoiceItem-{action}", selected),
                _ => null,
            };
            if (choice is null) return null;
            choices.Add(choice);
        }

        string name = ControlAutomationPeer.CreatePeerForElement(picker).GetName();
        return choices.Count > 0 && !string.IsNullOrWhiteSpace(name) ? new(name, choices) : null;
    }

    /// <summary>Chooses the captured item only if it is still available in this picker.</summary>
    public static void Select(RemoteComboBox picker, RemotePickerChoice choice)
    {
        int index = picker.Items.IndexOf(choice.Item);
        if (picker.IsEffectivelyEnabled && picker.IsEffectivelyVisible && index >= 0)
            picker.SetCurrentValue(ComboBox.SelectedIndexProperty, index);
    }
}
