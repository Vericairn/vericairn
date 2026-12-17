// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.BookFixture;
using Vericairn.Protocol;
using Vericairn.Records.Authoring;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;
using Vericairn.Runtime.Workers;
using static Vericairn.BookFixture.BookEffectReview;

namespace Vericairn.Runtime.Tests;

public sealed partial class EffectReviewTests
{
    [Fact]
    public void RuntimeContainsNoSoftwarePackImplementation()
    {
        var runtime = typeof(ProviderRegistry).Assembly;
        Assert.DoesNotContain(runtime.GetTypes(), type =>
            type.Namespace?.StartsWith("Vericairn.Packs.Software", StringComparison.Ordinal) == true);
        Assert.DoesNotContain(runtime.GetReferencedAssemblies(), name => name.Name == "Vericairn.Packs.Software");
    }

    [Theory]
    [InlineData("InspectOutgoing")]
    [InlineData("RenderOutgoing")]
    [InlineData("StoreOpening")]
    [InlineData("ReadOpening")]
    [InlineData("ResolveDestination")]
    public void RuntimeDoesNotOwnSoftwareReviewAndCompatibilityContracts(string member)
    {
        var interfaces = typeof(ProviderRegistry).Assembly.GetTypes().Where(type => type.IsInterface);
        Assert.DoesNotContain(interfaces.SelectMany(type => type.GetMethods()), method => method.Name == member);
    }

    [Fact]
    public void RuntimeHasNoCompatibilityInterfaceForReadingBranchAndTargetTips()
    {
        var interfaces = typeof(ProviderRegistry).Assembly.GetTypes().Where(type => type.IsInterface);
        Assert.DoesNotContain(interfaces.SelectMany(type => type.GetMethods()), method =>
            method.GetParameters().Select(parameter => parameter.Name).TakeLast(3)
                .SequenceEqual(["branch", "targetHead", "remoteHead"]));
    }

    [Fact]
    public void AHostWithoutTheBookPackReportsTheMissingDeclaration()
    {
        using var estate = new TestEstate(3);
        using var service = EstateService.Open(estate.Root);
        using var signer = new WritePresenceSigner(estate, service, "desktop", charterPresence: null);
        var book = LoadPublicBookFixture();
        IEffectReviewProvider pack = InstallPublicBook(service, book.Create(false, null));
        string by = estate.OperatorId;
        RecordEnvelope stop = Assert.IsType<RecordEnvelope>(book.Hold(service, by, pack, estate.Estate.Reference,
            PaperbackText, null).Operation);
        Assert.False(service.Providers.UnclassifiedEffectStop(stop));

        service.Providers = new();

        Assert.True(service.Providers.UnclassifiedEffectStop(stop));
        OperatorHeldItem item = Assert.Single(service.OperatorActItems(by, heldCommands: true).Held);
        Assert.Equal(new OperatorClosePin(stop.Id, stop.ComputedHash), item.Subject);
        Assert.Equal(OperatorHeldItem.EffectUnavailable, item.Hold);
        Assert.Contains("verified declaration for this effect is unavailable", item.Reason, StringComparison.Ordinal);
        Assert.Contains("operation.exposure", item.Reason, StringComparison.Ordinal);
        Assert.Equal(OperatorHeldItem.CommandLineWithPackGuidance, item.Clears);
        Assert.Equal("guidance", item.NextStepKind);
        Assert.Null(item.CompleteReviewCommand);
        Assert.Null(item.LocalPreviewAvailable);
    }

    [Fact]
    public void TheExistingCheckedAdapterFacadeAddsNoSoftwareTransportShape()
    {
        var runtime = typeof(ProviderRegistry).Assembly;
        string[] softwareTerms = ["push", "git", "targetRef", "refFence", "refspec", "refName", "pullRequest", "worktree", "branch"];
        Assert.DoesNotContain(runtime.GetTypes(), type => type.IsSubclassOf(typeof(Exception)) && SoftwareShape(type.Name));
        var checkedAdapter = runtime.GetType("Vericairn.Runtime.Providers.IPushAdapter", throwOnError: true)!;
        Assert.Equal([4, 5, 6], checkedAdapter.GetMethods().Where(method => method.Name == "Push")
            .Select(method => method.GetParameters().Length).Order().ToArray());
        var contracts = runtime.GetExportedTypes().Where(type => type.Namespace == typeof(ProviderRegistry).Namespace
            && type.Name.Contains("Effect", StringComparison.Ordinal));
        Assert.DoesNotContain(contracts.SelectMany(type => type.GetMethods()), method =>
            SoftwareShape(method.Name) || SoftwareShape(method.ReturnType.ToString())
            || method.GetParameters().Any(parameter => SoftwareShape(parameter.Name) || SoftwareShape(parameter.ParameterType.ToString())));

        bool SoftwareShape(string? name) =>
            name is not null && softwareTerms.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData("contentHash", false)]
    [InlineData("operatorRecord", true)]
    public void ABookTargetUsesOnlyItsDeclaredReviewPins(string field, bool registeredPack)
    {
        using var estate = new TestEstate(3);
        string by = estate.OperatorId;
        byte[] manuscript = "The lighthouse stood at the end of the road."u8.ToArray();
        string manuscriptHash = ContentHash.Sha256(manuscript);
        JsonObject intent = BookIntent("publish-book-edition");
        JsonObject pins = intent["target"]!.AsObject();
        pins[field] = ContentHash.Sha256("Book catalog metadata"u8);
        pins["manuscript"] = manuscriptHash;
        pins["charter"] = estate.Estate.Id;
        pins["charterHash"] = estate.Estate.ComputedHash;
        RecordEnvelope operation = estate.Add("operation", by, intent.ToJsonString());
        const string action = "Review the exact paperback manuscript.";
        RecordEnvelope request = estate.Add("operator-request", by, JsonSerializer.Serialize(new
        {
            to = by,
            askedBy = by,
            action,
            why = "The edition awaits the publisher's approval.",
            recommendation = "Review the edition and decide whether to proceed.",
            consequence = "Publication waits.",
            kind = "action",
            destination = "Book distribution",
            content = new[] { new { kind = "text", text = action, hash = ContentHash.Sha256(Encoding.UTF8.GetBytes(action)) } },
        }), operation.Reference);
        var draft = new RecordDraft("operator-request-close", by,
            JsonSerializer.SerializeToElement(new { outcome = "done" }), request.Reference);
        var registry = new ProviderRegistry();
        if (registeredPack) Assert.True(registry.RegisterIfAbsent(new BookEffectReview(manuscript)));

        CutRendering rendering = Assert.IsType<CutRendering>(CutRendering.Render(estate.Load(), draft, null, _ => null, _ => [],
            effectReviews: new(registry, estate.Root, estate.Estate.Id)));
        var files = rendering.Document.GetProperty("files").EnumerateArray();
        if (registeredPack) Assert.Equal(manuscriptHash, Assert.Single(files).GetProperty("hash").GetString());
        else Assert.Empty(files);
    }
}
