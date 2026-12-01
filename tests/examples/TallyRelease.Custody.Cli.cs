// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Authoring;
using Vericairn.Records.Identity;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Tests;
using static Vericairn.Cli.Tests.ExampleJourneyRunner;

namespace Vericairn.Cli.Tests;

internal static class TallyReleaseCustody
{
    private const string DeviceSuffix = ".p8";

    internal static CliHarness.Outcome CreatePresenceDevice(ExampleCommand command, string principal, string name)
    {
        using EstateService runtime = EstateService.Open(command.Estate);
        var custody = new RecordingCustody(ReviewCustody(command));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        string id = Ulid.NewUlid(now).Value;
        string publicKey = RecordSigning.EncodePublicKey(custody.Create(id));
        long format = runtime.Session.Manifest.RecordFormat;

        // Seed the desktop device as the stand-in for native enrollment. The ordinary admission command admits it.
        var body = DeviceRecords.Body(principal, name, "macos", custody.Kind, publicKey, ["embedded"], format, "required");
        RecordDraft draft = DeviceRecords.Draft(principal, id, now, format, body);
        runtime.Session.Write(RecordAuthor.Create(draft, [new StoreSigner(custody, id)]));
        return new(0, JsonSerializer.Serialize(new { id }), "");
    }

    internal static CliHarness.Outcome WriteReview(ExampleCommand command)
    {
        using EstateService runtime = EstateService.Open(command.Estate);
        var presence = new RecordingCustody(ReviewCustody(command));
        runtime.KeyStores = [presence];
        // The borrowed API has no terminal prompt. Acknowledge the runtime's rendering for the scratch presence key.
        int confirmations = 0;
        runtime.RenderedCutReview = (device, _) =>
        {
            confirmations++;
            return presence.Has(device);
        };
        CliHarness.Outcome outcome = CliHarness.RunWithApi(runtime, null, ["--estate", command.Estate, "--json", .. command.Arguments]);
        if (outcome.Code == 0 && (confirmations != 1 || presence.Reasons.Count != 1))
            throw new InvalidDataException("The repository review must be rendered, confirmed and signed once with the fixture's presence device.");
        return outcome;
    }

    internal static CliHarness.Outcome IsolateFileKey(ExampleCommand command, string device) =>
        MoveFileKey(device, command.Home, DispatcherCustody(command));

    internal static CliHarness.Outcome ReturnFileKey(ExampleCommand command, string device) =>
        MoveFileKey(device, DispatcherCustody(command), command.Home);

    internal static void AddWorkerSigners(EstateService runtime, ExampleCommand command)
    {
        // The embedded caller can sign as the dispatcher while the worker inventories only its own scratch home.
        runtime.KeyStores = [new FileKeyStore(command.Home), new FileKeyStore(DispatcherCustody(command))];
    }

    private static CliHarness.Outcome MoveFileKey(string device, string sourceHome, string targetHome)
    {
        if (!Ulid.IsValid(device)) throw new InvalidDataException("The tally fixture can move only a named device key.");
        string target = Path.Combine(targetHome, "keys");
        Directory.CreateDirectory(target);
        string file = device + DeviceSuffix;
        File.Move(Path.Combine(sourceHome, "keys", file), Path.Combine(target, file));
        return new(0, "{}", "");
    }

    private static string ReviewCustody(ExampleCommand command) => Path.Combine(command.Scratch, "reviewer-custody");

    private static string DispatcherCustody(ExampleCommand command) => Path.Combine(command.Scratch, "dispatcher-custody");
}
