// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;

namespace Vericairn.Runtime.Workers;

/// <summary>Device identities created here, without retaining names, other estates' records or private keys.</summary>
internal static class MachineDeviceInventory
{
    private static string Root => Path.Combine(VericairnHome.Path(), "device-inventory");

    internal static void Remember(string device, bool person, bool presence)
    {
        try
        {
            string directory = OwnerOnlyState.CreateDirectory(Root, VericairnHome.Path());
            string path = Path.Combine(directory, device);
            string pending = Path.Combine(directory, Guid.NewGuid().ToString("N"));
            try
            {
                string custody = person ? (presence ? "presence" : "person") : "other";
                OwnerOnlyState.WriteAllBytes(pending, System.Text.Encoding.ASCII.GetBytes(custody));
                File.Move(pending, path, overwrite: true);
            }
            finally
            {
                File.Delete(pending);
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // An unavailable supplemental inventory still leaves the estate's recorded devices visible to the guard.
        }
    }

    internal static IReadOnlyList<string> Held(EstateModel model, IReadOnlyList<IDeviceKeyStore> stores) =>
        model.Current("device").Select(device => model.Chain(device)[0]).Concat(Remembered().Select(entry => entry.Device))
            .Distinct(StringComparer.Ordinal).Where(id => stores.Any(store => store.Has(id))).Order(StringComparer.Ordinal).ToArray();

    internal static IEnumerable<(string Device, string Reason)> UnattendedBeyond(EstateModel model, IReadOnlyList<IDeviceKeyStore> stores)
    {
        HashSet<string> known = model.Current("device").Select(device => model.Chain(device)[0]).ToHashSet(StringComparer.Ordinal);
        foreach ((string device, string custody) in Remembered())
        {
            if (known.Contains(device) || custody == "other") continue;
            IDeviceKeyStore? store = stores.FirstOrDefault(candidate =>
                (custody != "presence" || !DeviceKeyStores.PresenceKinds.Contains(candidate.Kind)) && candidate.Has(device));
            if (store is not null)
            {
                yield return (device, $"Device {device} of a person recorded on this machine is held in {store.Kind} custody and can sign unattended. Move the key into presence-enforcing custody or run the worker as a user that cannot use the key.");
            }
        }
    }

    private static List<(string Device, string Custody)> Remembered()
    {
        var observed = new List<(string Device, string Custody)>();
        try
        {
            foreach (string path in Directory.EnumerateFiles(Root).Order(StringComparer.Ordinal))
            {
                string device = Path.GetFileName(path);
                if (!Ulid.IsValid(device) || OwnerOnlyState.IsOwnRegularFile(path) == false || new FileInfo(path).Length > 8) continue;
                string custody = File.ReadAllText(path);
                if (custody is "person" or "presence" or "other") observed.Add((device, custody));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The current estate is evaluated separately, even if this supplementary inventory cannot be read.
        }
        return observed;
    }
}
