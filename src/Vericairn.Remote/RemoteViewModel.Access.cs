// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Presentation;
using Vericairn.Protocol;
using Vericairn.Records.Identity;

namespace Vericairn.Remote;

/// <summary>A device of the selected person, with its admission standing as observed by the runtime.</summary>
public sealed record RemoteAccessDevice(string Id, string Name, string Standing);

public sealed partial class RemoteViewModel
{
    private const int AccessChangeLimit = 1000;
    private const string DevicesUnchecked = "Refresh this account to check device standing.";
    private IReadOnlyList<RemoteAccessDevice> accessDevices = [];
    private RemoteAccessDevice? selectedAccessDevice;
    private string accessChange = string.Empty;
    private string accessDeviceMessage = DevicesUnchecked;
    private string accessRequestMessage = string.Empty;

    /// <summary>The person's devices returned by the current check. These rows are read-only.</summary>
    public IReadOnlyList<RemoteAccessDevice> AccessDevices { get => accessDevices; private set => Set(ref accessDevices, value); }

    /// <summary>The one device the person's request concerns.</summary>
    public RemoteAccessDevice? SelectedAccessDevice
    {
        get => selectedAccessDevice;
        set { if (Set(ref selectedAccessDevice, value)) RequestAccessChangeCommand.NotifyCanExecuteChanged(); }
    }

    /// <summary>What the person is asking the administrator to change.</summary>
    public string AccessChange
    {
        get => accessChange;
        set { if (Set(ref accessChange, value ?? string.Empty)) RequestAccessChangeCommand.NotifyCanExecuteChanged(); }
    }

    /// <summary>Whether device standing has been observed and how fresh it is.</summary>
    public string AccessDeviceMessage { get => accessDeviceMessage; private set => Set(ref accessDeviceMessage, value); }

    /// <summary>The last request's recorded receipt or its refusal.</summary>
    public string AccessRequestMessage { get => accessRequestMessage; private set => Set(ref accessRequestMessage, value); }

    /// <summary>Sends a question about a device to the estate's administrator.</summary>
    public AsyncCommand RequestAccessChangeCommand { get; private set; } = null!;

    private void InitializeDeviceAccessCommands() =>
        RequestAccessChangeCommand = Command(RequestAccessChangeAsync, () => !Busy && Selected is { Current: true } &&
            SelectedAccessDevice is { } device && AccessDevices.Contains(device) && AccessChange.Trim().Length is > 0 and <= AccessChangeLimit);

    private void ClearDeviceAccess()
    {
        AccessDevices = [];
        SelectedAccessDevice = null;
        AccessChange = string.Empty;
        AccessDeviceMessage = DevicesUnchecked;
        AccessRequestMessage = string.Empty;
    }

    private static RemoteAccessDevice AccessDevice(RemoteEstate estate, DeviceRow device)
    {
        string key = device.Id == estate.Connection.Device ? " · this phone's request device" :
            device.Id == estate.Connection.PresenceDevice ? " · this phone's presence device" : string.Empty;
        return new(device.Id, device.Name ?? device.Id, device.Admission + key);
    }

    private async Task ReadAccessDevicesAsync(RemoteEstate estate)
    {
        try
        {
            IReadOnlyList<DeviceRow> devices = await estate.Client!.DevicesAsync().ConfigureAwait(true);
            if (Selected != estate) return;
            AccessDevices = devices.Where(d => d.Principal == estate.Connection.Principal).Select(d => AccessDevice(estate, d)).ToArray();
            AccessDeviceMessage = AccessDevices.Count == 0 ? "The runtime reported no devices for this account." : $"Observed {Now}.";
        }
        catch (Exception exception) when (DecisionFailure(exception))
        {
            if (Selected == estate) AccessDeviceMessage = "Device standing is unavailable. Refresh to check it again.";
        }
    }

    private async Task RequestAccessChangeAsync()
    {
        if (Selected is not { Current: true, Client: { } api } estate || SelectedAccessDevice is not { } displayed || !AccessDevices.Contains(displayed))
            return;
        string change = AccessChange.Trim();
        if (change.Length is 0 or > AccessChangeLimit) return;

        Busy = true;
        AccessRequestMessage = "Checking the selected device with the runtime.";
        string? preparedId = null;
        try
        {
            DeviceRow? device = (await api.DevicesAsync().ConfigureAwait(true))
                .FirstOrDefault(d => d.Id == displayed.Id && d.Principal == estate.Connection.Principal);
            if (device is null || AccessDevice(estate, device) != displayed)
            {
                await ReadAccessDevicesAsync(estate).ConfigureAwait(true);
                if (Selected == estate) AccessRequestMessage = "Device standing changed. Review the current list before requesting a change.";
                return;
            }

            RecordResponse? charter = await api.RecordAsync(estate.Connection.Estate).ConfigureAwait(true);
            if (Selected != estate) return;
            if (charter?.Type != "estate" || charter.Id != estate.Connection.Estate)
                throw new InvalidDataException("The runtime did not provide the estate's original charter.");
            RemoteDecisionReader.Validate(charter);
            string? administrator = RemoteDecisionReader.Text(RemoteDecisionReader.Body(charter), "operator");
            if (!Ulid.IsValid(administrator))
                throw new InvalidDataException("The estate's administrator is unavailable.");

            var request = new NewRecordRequest("ask", estate.Connection.Principal, JsonSerializer.SerializeToElement(new
            {
                to = administrator,
                question = $"Please review access for {displayed.Name} ({displayed.Id}). {change}",
                recommendation = "Review this device's access and apply the requested change on the runtime if appropriate.",
                consequence = "The device's existing standing continues while the request waits for review.",
                state = "open",
            }), Subject: "device:" + displayed.Id);

            WriteOutcome outcome = await connections.WriteAccessAskAsync(estate.Connection, request, prepared =>
            {
                if (Selected != estate || !PreparedMatches(prepared, request, allowFormat2: true)) return false;
                preparedId = prepared.Id;
                return true;
            }).ConfigureAwait(true);
            if (Selected != estate) return;
            if (outcome.Ok && outcome.Written is { } written)
            {
                AccessChange = string.Empty;
                AccessRequestMessage = $"Access request {written.Id} was recorded for the estate administrator to review.";
            }
            else if (outcome.Written is { } kept)
            {
                AccessChange = string.Empty;
                AccessRequestMessage = $"Check recorded ask {kept.Id} on the runtime. {outcome.Problem?.Message}";
            }
            else
            {
                AccessRequestMessage = outcome.Problem?.Message ?? $"Check ask {preparedId} on the runtime before sending another request.";
                if (outcome.Problem is null) AccessChange = string.Empty;
            }
        }
        catch (Exception exception) when (DecisionFailure(exception))
        {
            if (Selected != estate) return;
            AccessRequestMessage = preparedId is null ? ClientFailure.FromException(exception)?.Message ?? exception.Message :
                $"Check ask {preparedId} on the runtime before sending another request. The phone could not confirm the outcome.";
            if (preparedId is not null) AccessChange = string.Empty;
        }
        finally { Busy = false; }
    }
}
