// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Model;
using Vericairn.Records.Identity;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Sdk;

namespace Vericairn.Remote.Tests;

public sealed class RemoteSignOutTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SignOutFailureIsAnnouncedBesideTheSignOutAction(bool pairing)
    {
        using TestEstate estate = RemoteFixtures.Seeded();
        using var connections = new FakeConnections(estate.Root) { CannotSignOut = true };
        if (!pairing)
            await connections.PairAsync("192.168.1.20:7443", "code", "Test phone", CancellationToken.None);
        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections) { SelectedArea = 5 };
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            var announced = new List<string>();
            Action<string>? previous = RemoteApp.AnnounceSigningStatus;
            RemoteApp.AnnounceSigningStatus = announced.Add;
            try
            {
                var disclosure = Assert.Single(view.GetLogicalDescendants().OfType<Expander>(),
                    expander => Equals(expander.Header, pairing ? "Shared phone" : "Preferences and access"));
                disclosure.IsExpanded = true;
                await model.ReviewSignOutCommand.ExecuteAsync();
                string review = model.AccessMessage;
                model.ConfirmSignOut = true;
                await model.SignOutCommand.ExecuteAsync();
                RemotePhoneLayoutTests.Settle(window);

                var button = Assert.Single(disclosure.GetLogicalDescendants().OfType<Button>(),
                    control => Equals(control.Content, "Sign out of this phone"));
                var panel = Assert.IsType<StackPanel>(button.Parent);
                var result = Assert.IsType<TextBlock>(panel.Children[panel.Children.IndexOf(button) + 1]);
                string message = Assert.IsType<string>(result.Text);
                Assert.Contains("Sign-out could not finish", message, StringComparison.Ordinal);
                Assert.True(result.IsEffectivelyVisible);
                Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(result));
                Assert.Equal(review, model.AccessMessage);
                Assert.Equal([review, message], announced);
                return true;
            }
            finally
            {
                RemoteApp.AnnounceSigningStatus = previous;
                window.Close();
            }
        });
    }

    [Fact]
    public async Task SignOutRemovesReplacedKeysAndUnreadableConnectionsWithoutChangingRuntimeAdmission()
    {
        using TestEstate estate = RemoteFixtures.Seeded(3);
        using var fake = new FakeConnections(estate.Root);
        RuntimeConnection earlier = (await fake.PairAsync("192.168.1.20:7443", "code", "Old pairing", CancellationToken.None)) with { PresenceDevice = Ulid.NewUlid().Value };
        RuntimeConnection current = (await fake.PairAsync("192.168.1.20:7443", "code", "Current pairing", CancellationToken.None)) with { PresenceDevice = Ulid.NewUlid().Value };
        DirectoryInfo home = Directory.CreateTempSubdirectory("vericairn-phone-sign-out-");
        try
        {
            var keys = new FileKeyStore(home.FullName);
            var presence = new PresenceKeyStandIn(home.FullName);
            var administrator = new StoreSigner(keys, earlier.Device);
            RecordEnvelope authority = RecordDevice(keys, earlier.Device, "Old pairing", "other");
            estate.NameFirstAuthority(Admit(authority).Id);
            _ = Admit(RecordDevice(presence, earlier.PresenceDevice!, "Old presence key", "ios", "required"));
            _ = Admit(RecordDevice(keys, current.Device, "Current pairing", "other"));
            _ = Admit(RecordDevice(presence, current.PresenceDevice!, "Current presence key", "ios", "required"));

            DirectoryInfo connections = home.CreateSubdirectory("connections");
            File.WriteAllText(Path.Combine(connections.FullName, current.Id + ".json"), JsonSerializer.Serialize(current, ProtocolJson.Options));
            File.WriteAllText(Path.Combine(connections.FullName, Ulid.NewUlid().Value + ".json"), "{ unreadable");
            var storage = new LocalNetworkConnections(home.FullName, keys, presence);
            Assert.Equal(current.Id, Assert.Single(storage.List()).Id);
            string[] devices = [earlier.Device, earlier.PresenceDevice!, current.Device, current.PresenceDevice!];
            Assert.All(devices, id => Assert.Contains(fake.Service.Devices(), device => device.Id == id && device.Admission == "admitted"));

            storage.SignOut();
            storage.SignOut();

            Assert.False(keys.Has(earlier.Device));
            Assert.False(presence.Has(earlier.PresenceDevice!));
            Assert.False(keys.Has(current.Device));
            Assert.False(presence.Has(current.PresenceDevice!));
            Assert.False(Directory.Exists(connections.FullName));
            Assert.All(devices, id => Assert.Contains(fake.Service.Devices(), device => device.Id == id && device.Admission == "admitted"));

            RecordEnvelope RecordDevice(IDeviceKeyStore keyStore, string id, string name, string platform, string? presenceRequirement = null)
            {
                string publicKey = RecordSigning.EncodePublicKey(keyStore.Create(id));
                var body = DeviceRecords.Body(estate.OperatorId, name, platform, keyStore.Kind, publicKey, ["local-network"], 3, presenceRequirement);
                return estate.Add("device", estate.OperatorId, JsonSerializer.Serialize(body), id: id, signer: new StoreSigner(keyStore, id));
            }

            RecordEnvelope Admit(RecordEnvelope device) => estate.Add("admission", estate.OperatorId,
                JsonSerializer.Serialize(new { principal = estate.OperatorId, status = "admitted", note = "Admitted for the test." }),
                device.Reference, signer: administrator);
        }
        finally { home.Delete(recursive: true); }
    }

    [Fact]
    public async Task PairingScreenCanSignOutWhenTheOnlyConnectionIsUnreadable()
    {
        DirectoryInfo home = Directory.CreateTempSubdirectory("vericairn-phone-unreadable-");
        try
        {
            var keys = new FileKeyStore(home.FullName);
            string orphan = Ulid.NewUlid().Value;
            _ = keys.Create(orphan);
            DirectoryInfo connections = home.CreateSubdirectory("connections");
            string unreadable = Path.Combine(connections.FullName, Ulid.NewUlid().Value + ".json");
            File.WriteAllText(unreadable, "{ unreadable");
            var storage = new LocalNetworkConnections(home.FullName, keys);
            await fixture.UiAsync(async () =>
            {
                var model = new RemoteViewModel(storage);
                Assert.True(model.Pairing);
                Assert.Empty(model.Estates);
                (Window window, RemoteView view) = RemoteFixtures.Show(model);
                Expander options = Assert.Single(view.GetLogicalDescendants().OfType<Expander>(), x => Equals(x.Header, "Shared phone"));
                options.IsExpanded = true;
                Assert.True(model.ReviewSignOutCommand.CanExecute(null));
                await model.ReviewSignOutCommand.ExecuteAsync();
                Assert.Contains("no readable pairing", model.AccessMessage, StringComparison.Ordinal);
                model.ConfirmSignOut = true;
                Assert.True(model.SignOutCommand.CanExecute(null));
                await model.SignOutCommand.ExecuteAsync();
                Assert.Contains("Signed out of this phone", model.PairingMessage, StringComparison.Ordinal);
                Assert.False(model.SignOutReviewed);
                window.Close();
                return true;
            });
            Assert.False(keys.Has(orphan));
            Assert.False(File.Exists(unreadable));
        }
        finally { home.Delete(recursive: true); }
    }
}
