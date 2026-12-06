// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Avalonia.Automation;
using Avalonia.Automation.Provider;
using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.VisualTree;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Identity;
using Vericairn.Records.Model;
using Vericairn.Records.Signing;
using Vericairn.Records.Tests;
using Vericairn.Sdk;

namespace Vericairn.Remote.Tests;

public sealed class RemoteAccessTests(HeadlessFixture fixture)
{
    [Theory]
    [InlineData(2L)]
    [InlineData(3L)]
    public async Task PreferencesShowOnlyThePersonsDevicesAndRecordAnAskWithoutRevokingAccess(long format)
    {
        using TestEstate estate = RemoteFixtures.Seeded(format);
        string member = estate.Add("principal", estate.OperatorId, """{"kind":"human","name":"Phone member","roles":["contributor"]}""").Id;
        using var connections = new FakeConnections(estate.Root);
        RuntimeConnection administrator = await connections.PairAsync("192.168.1.20:7443", "code", "Administrator phone", CancellationToken.None);
        RecordEnvelope authority = AddDevice(estate.OperatorId, "Administrator phone", administrator.Device);
        estate.NameFirstAuthority(Admit(authority, estate.OperatorId).Id);
        RecordEnvelope current = AddDevice(member, "Current phone", Ulid.NewUlid().Value);
        _ = Admit(current, member);
        RecordEnvelope older = AddDevice(member, "Former tablet", Ulid.NewUlid().Value);
        connections.Kept.Insert(0, administrator with
        {
            Id = Ulid.NewUlid().Value,
            Principal = member,
            PrincipalName = "Phone member",
            Estate = estate.Estate.Id,
            Device = current.Id,
            DevicePublicKey = EstateModel.BodyString(current, "publicKey")!,
        });

        await fixture.UiAsync(async () =>
        {
            var model = new RemoteViewModel(connections) { SelectedArea = 5 };
            (Window window, RemoteView view) = RemoteFixtures.Show(model);
            Expander preferences = Assert.Single(view.GetLogicalDescendants().OfType<Expander>(), x => Equals(x.Header, "Preferences and access"));
            preferences.IsExpanded = true;
            await model.RefreshCommand.ExecuteAsync();

            ListBox devices = Assert.Single(preferences.GetLogicalDescendants().OfType<ListBox>(),
                x => AutomationProperties.GetName(x) == "Your devices and their admission standing");
            RemoteAccessDevice[] expected = [new(current.Id, "Current phone", "admitted · this phone's request device"), new(older.Id, "Former tablet", "not admitted")];
            Assert.Equal(expected.OrderBy(d => d.Id, StringComparer.Ordinal), devices.ItemsSource!.Cast<RemoteAccessDevice>());
            Assert.DoesNotContain(model.AccessDevices, d => d.Id == administrator.Device);
            model.AccessChange = "Please review revocation for this lost device.";
            model.SelectedAccessDevice = new(administrator.Device, "Different account's phone", "admitted");
            Assert.False(model.RequestAccessChangeCommand.CanExecute(null));

            RemotePhoneLayoutTests.Settle(window);
            ListBoxItem[] rows = devices.GetVisualDescendants().OfType<ListBoxItem>().ToArray();
            var oldDevice = Assert.Single(rows, row => AutomationProperties.GetName(row) == "Former tablet");
            var currentDevice = Assert.Single(rows, row => AutomationProperties.GetName(row) == "Current phone");
            var currentPeer = RemotePhoneLayoutTests.Peer(currentDevice);
            Assert.Equal("Current phone", currentPeer.GetName());
            var selection = Assert.IsAssignableFrom<ISelectionItemProvider>(currentPeer);
            var oldPeer = RemotePhoneLayoutTests.Peer(oldDevice);
            int selectionUpdates = 0;
            oldPeer.PropertyChanged += (_, change) =>
            {
                if (change.Property == AutomationElementIdentifiers.NameProperty) selectionUpdates++;
            };
            Assert.IsAssignableFrom<ISelectionItemProvider>(oldPeer).Select();
            Assert.Equal(older.Id, model.SelectedAccessDevice?.Id);
            Assert.Equal(1, selectionUpdates);

            Button request = Assert.Single(preferences.GetLogicalDescendants().OfType<Button>(), x => Equals(x.Content, "Request an access change"));
            Assert.True(request.IsEnabled);
            DeviceRow[] before = connections.Service.Devices().ToArray();
            int disabledActivations = 0;
            connections.BeforeApiCall = method =>
            {
                if (method != "DevicesAsync") return;
                Assert.True(model.Busy);
                Assert.False(currentPeer.IsEnabled());
                selection.Select();
                Assert.Equal(older.Id, model.SelectedAccessDevice?.Id);
                disabledActivations++;
            };
            await model.RequestAccessChangeCommand.ExecuteAsync();
            connections.BeforeApiCall = null;
            Assert.Equal(1, disabledActivations);

            RecordEnvelope ask = Assert.Single(estate.Load().Current("ask"));
            Assert.Equal(member, ask.By);
            Assert.Equal(estate.OperatorId, EstateModel.BodyString(ask, "to"));
            Assert.Equal(older.Id, ask.Subject?.Id);
            Assert.Contains(older.Id, EstateModel.BodyString(ask, "question"), StringComparison.Ordinal);
            Assert.Equal(current.Id, Assert.Single(ask.Signatures).Device);
            Assert.Contains($"Access request {ask.Id} was recorded", model.AccessRequestMessage, StringComparison.Ordinal);
            Assert.Equal(before.Select(d => (d.Id, d.Admission)), connections.Service.Devices().Select(d => (d.Id, d.Admission)));
            Assert.False(model.RequestAccessChangeCommand.CanExecute(null));

            model.Selected = model.Estates[1];
            Assert.Empty(model.AccessDevices);
            Assert.Null(model.SelectedAccessDevice);
            Assert.Empty(model.AccessRequestMessage);
            await model.RefreshCommand.ExecuteAsync();
            Assert.Equal(administrator.Device, Assert.Single(model.AccessDevices).Id);
            window.Close();
            return true;
        });

        RecordEnvelope AddDevice(string principal, string name, string id)
        {
            string key = RecordSigning.EncodePublicKey(connections.RequestKeys.Create(id));
            var body = DeviceRecords.Body(principal, name, "other", "file-owner-only", key, ["local-network"], format);
            return estate.Add("device", principal, JsonSerializer.Serialize(body), id: id, signer: new StoreSigner(connections.RequestKeys, id));
        }

        RecordEnvelope Admit(RecordEnvelope device, string principal) =>
            estate.Add("admission", estate.OperatorId, JsonSerializer.Serialize(new { principal, status = "admitted", note = "Admitted for the test." }),
                device.Reference, signer: new StoreSigner(connections.RequestKeys, administrator.Device));
    }
}
