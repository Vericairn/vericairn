// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using System.Text.Json.Nodes;
using Vericairn.Records.Authoring;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Records.Types;

namespace Vericairn.Records.Tests;

public sealed class CheckedChangeSettingsTests
{
    [Fact]
    public void CoreWorkflowSettingsLeaveTheDefaultLocationToTheProvider() =>
        Assert.Equal(JsonValueKind.Undefined, CheckedChangeSettings.Default.Domain.Value.ValueKind);

    [Fact]
    public void EntriesKeepIndependentValuesAndRecordAllLooserSettings()
    {
        using var fixture = new PolicyFixture();
        DeclareMessages(fixture, new() { ["trailer"] = "Reviewed-by: Test Reviewer" });
        JsonObject code = Entry(fixture, "code");
        code["settings"] = new JsonObject
        {
            ["messages"] = new JsonObject { ["blockedTerms"] = "warn", ["trailer"] = "none" },
            ["guard"] = new JsonObject { ["state"] = "off", ["exemptBranches"] = new JsonArray("scratch/**"), ["tags"] = "allowed" },
            ["workflows"] = "none",
            ["hostStatus"] = "none",
            ["requiresReader"] = true,
        };
        string[] settings = ["messages.blockedTerms", "messages.trailer", "guard.state", "guard.exemptBranches", "guard.tags", "workflows", "hostStatus"];
        Dictionary<string, string> decisions = settings.ToDictionary(setting => setting, setting =>
        {
            JsonObject body = fixture.DecisionBody();
            body["title"] = "Approve the repository setting " + setting;
            return fixture.Add("decision", body).Id;
        }, StringComparer.Ordinal);
        code["relaxations"] = new JsonArray(settings.Select(setting => Approval(fixture, setting, decisions[setting])).ToArray());
        JsonObject site = Entry(fixture, "site");
        site["settings"] = new JsonObject
        {
            ["messages"] = new JsonObject { ["trailer"] = "Reviewed-by: Test Reviewer" },
            ["requiresReader"] = true,
            ["workflows"] = new JsonObject { ["allowList"] = "checks/actions.allow" },
        };
        JsonObject docs = Entry(fixture, "docs");
        RecordEnvelope product = Product(fixture, code, site, docs);
        EstateModel model = fixture.Estate.Load();
        Assert.DoesNotContain(model.Findings, finding => finding.Severity == Severity.Error);

        CommitMessages.Settings estate = CommitMessages.In(model, fixture.Estate.Clock);
        IReadOnlyList<ProductChangeDeclaration> declarations = ProductChanges.Read(product.Body)!;
        CheckedChangeSettings codeSettings = declarations[0].Settings;
        CommitMessages.Settings codeMessages = codeSettings.Messages(estate, "code");
        Assert.Equal(CommitMessages.Warn, codeMessages.Level);
        Assert.False(codeMessages.RequiresTrailers);
        Assert.Equal(settings.Skip(2).Order(StringComparer.Ordinal), codeSettings.Domain.LooserSettings.Order(StringComparer.Ordinal));
        Assert.Equal(settings, codeSettings.EffectiveRelaxations(estate).Select(item => item.Setting));
        Assert.All(codeSettings.Relaxations, item =>
        {
            Assert.Equal(decisions[item.Setting], item.Decision);
            Assert.Equal("Use the approved repository setting.", item.Reason);
        });

        CheckedChangeSettings siteSettings = declarations[1].Settings;
        CommitMessages.Settings siteMessages = siteSettings.Messages(estate, "site");
        Assert.Equal(CommitMessages.Refuse, siteMessages.Level);
        Assert.Equal("Reviewed-by: Test Reviewer", Assert.Single(siteMessages.Trailers).Line);
        Assert.Equal("checks/actions.allow", siteSettings.Domain.Value.GetProperty("workflows").GetProperty("allowList").GetString());
        Assert.Empty(siteSettings.EffectiveRelaxations(estate));

        CheckedChangeSettings docsSettings = declarations[2].Settings;
        Assert.Equal(estate, docsSettings.Messages(estate, "docs"));
        Assert.Equal(JsonValueKind.Undefined, docsSettings.Domain.Value.ValueKind);
        Assert.Empty(docsSettings.Domain.LooserSettings);
        Assert.Empty(docsSettings.EffectiveRelaxations(estate));
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void AProposedReplacementThatDropsTheEstateTrailerRequiresApproval(bool delegated, bool marked)
    {
        using var fixture = new PolicyFixture();
        const string estateTrailer = "Reviewed-by: Estate Reviewer";
        DeclareMessages(fixture, new() { ["trailer"] = estateTrailer });
        if (delegated)
            fixture.Add("authority", new()
            {
                ["grantee"] = fixture.Estate.BuilderId, ["scope"] = new JsonArray(Scopes.Administer),
                ["reserved"] = new JsonArray(), ["conditions"] = new JsonArray(), ["basis"] = fixture.Decision.Id,
            });
        JsonObject entry = Entry(fixture, "code");
        var settings = new JsonObject { ["messages"] = new JsonObject { ["trailer"] = "Signed-off-by: Repository Builder" } };
        if (marked) settings["requiresReader"] = true;
        entry["settings"] = settings;
        var draft = new RecordDraft("product", delegated ? fixture.Estate.BuilderId : fixture.Estate.OperatorId,
            PolicyFixture.Element(ProductBody([entry])), At: fixture.Estate.Clock.AddSeconds(1), Format: fixture.Estate.RecordFormat);
        AuthoredRecord proposal = RecordAuthor.Create(draft, [delegated ? fixture.BuilderSigner : fixture.OperatorSigner]);

        Finding refusal = Assert.Single(EstateLoader.CheckRecordBody(fixture.Estate.Load(), proposal.Envelope));
        Assert.Equal("product.changes-relaxation", refusal.Code);
        Assert.EndsWith(".changes.repositories[0].relaxations", refusal.Location, StringComparison.Ordinal);

        IReadOnlyList<RecordFile> files =
            [.. EstateLoader.EnumerateRecordFiles(fixture.Estate.Root), new(proposal.RelativePath, proposal.Bytes)];
        EstateModel proposed = EstateLoader.Load(fixture.Estate.Root, files, cache: null,
            proposedRecords: new HashSet<RecordReference> { proposal.Envelope.Reference });
        Finding writeRefusal = Assert.Single(proposed.Findings, finding => finding.Severity == Severity.Error);
        Assert.Equal(refusal, writeRefusal);

        RecordAuthor.Write(fixture.Estate.Root, proposal);
        EstateModel stored = fixture.Estate.Load();
        Assert.False(stored.Findings.HasErrors);
        Assert.Equal(proposal.Envelope.Reference, stored.ById[proposal.Envelope.Id].Reference);
        settings["messages"]!["trailer"] = estateTrailer;
        fixture.Estate.SetClock(proposal.Envelope.AtTime);
        fixture.Add("product", ProductBody([(JsonObject)entry.DeepClone()]), supersedes: proposal.Envelope.Id);
        fixture.AssertValid();
    }

    [Theory]
    [InlineData(false, false, false, false, false)]
    [InlineData(true, false, false, false, false)]
    [InlineData(false, true, false, false, true)]
    [InlineData(true, true, false, false, true)]
    [InlineData(false, false, true, false, false)]
    [InlineData(true, false, true, false, false)]
    [InlineData(false, false, true, true, true)]
    [InlineData(false, false, false, true, true)]
    public void OnlyAnExactLineMeetingEveryEstateRequirementNeedsNoApproval(
        bool requiresSame, bool requiresOther, bool offersSame, bool offersOnlyOther, bool looser)
    {
        const string line = "Reviewed-by: Both Reviewers";
        const string otherLine = "Reviewed-by: Another Reviewer";
        List<CommitMessages.Trailer> required = [];
        if (requiresSame) required.Add(new(line, "same-line"));
        if (requiresOther) required.Add(new(otherLine, "other-line"));
        List<CommitMessages.TrailerAlternatives> alternatives = [];
        if (offersSame) alternatives.Add(new("group-including-line", [otherLine, line]));
        if (offersOnlyOther) alternatives.Add(new("another-group", [otherLine, "Reviewed-by: Third Reviewer"]));
        CommitMessages.Settings estate = CommitMessages.Settings.None with { Trailers = [.. required], Alternatives = [.. alternatives] };
        var repository = new CheckedChangeSettings { Trailer = line };

        Assert.Equal(looser, CommitMessages.Check(estate, [("head", "Record an update\n\n" + line)]).Refusal is not null);
        Assert.Equal(looser, repository.IsLooser(CheckedChangeSettings.TrailerSetting, estate));
    }

    [Theory]
    [InlineData(true, false, false, true)]
    [InlineData(false, true, false, true)]
    [InlineData(false, false, false, false)]
    [InlineData(false, true, true, false)]
    public void EqualLinesAndTrailerWaiversKeepTheirExistingApprovalRules(
        bool matchesEstate, bool approved, bool delegated, bool valid)
    {
        using var fixture = new PolicyFixture();
        const string line = "Reviewed-by: Estate Reviewer";
        DeclareMessages(fixture, new() { ["trailer"] = line });
        if (delegated)
            fixture.Add("authority", new()
            {
                ["grantee"] = fixture.Estate.BuilderId, ["scope"] = new JsonArray(Scopes.Administer),
                ["reserved"] = new JsonArray(), ["conditions"] = new JsonArray(), ["basis"] = fixture.Decision.Id,
            });
        JsonObject entry = Entry(fixture, "code");
        entry["settings"] = new JsonObject
        {
            ["messages"] = new JsonObject { ["trailer"] = matchesEstate ? line : "none" },
            ["requiresReader"] = true,
        };
        if (approved) entry["relaxations"] = new JsonArray(Approval(fixture, "messages.trailer"));

        RecordEnvelope product = Product(fixture, [entry], builder: delegated, sign: true);
        EstateModel model = fixture.Estate.Load();

        Assert.Equal(valid, !model.Findings.HasErrors);
        if (!valid)
            Assert.Contains(model.Findings, finding => finding.Code == "product.changes-relaxation");
        else
        {
            CheckedChangeSettings settings = Assert.Single(ProductChanges.Read(product.Body)!).Settings;
            CommitMessages.Settings estate = CommitMessages.In(model, fixture.Estate.Clock);
            Assert.Equal(matchesEstate, settings.Messages(estate, "code").RequiresTrailers);
            Assert.Equal(approved, settings.EffectiveRelaxations(estate).Any());
        }
    }

    [Theory]
    [InlineData("messages.blockedTerms")]
    [InlineData("messages.trailer")]
    public void ASettingThatEqualsTheEstateDefaultCannotCarryRelaxationApproval(string setting)
    {
        using var fixture = new PolicyFixture();
        DeclareMessages(fixture, new() { ["blockedTerms"] = "warn" });
        JsonObject entry = Entry(fixture, "code");
        entry["settings"] = new JsonObject
        {
            ["messages"] = new JsonObject { ["blockedTerms"] = "warn", ["trailer"] = "none" },
        };
        entry["settings"]!["requiresReader"] = true;
        entry["relaxations"] = new JsonArray(Approval(fixture, setting));
        Product(fixture, entry);

        Assert.Contains(fixture.Estate.Load().Findings, finding => finding.Code == "product.changes-relaxation"
            && finding.Location.EndsWith(".relaxations[0].setting", StringComparison.Ordinal));
    }

    [Fact]
    public void EqualSettingsNeedNoApprovalAndDoNotWeakenChangedPolicy()
    {
        using var fixture = new PolicyFixture();
        RecordEnvelope warning = DeclareMessages(fixture, new() { ["blockedTerms"] = "warn" });
        JsonObject entry = Entry(fixture, "code");
        entry["settings"] = new JsonObject
        {
            ["messages"] = new JsonObject { ["blockedTerms"] = "warn", ["trailer"] = "none" },
        };
        RecordEnvelope product = Product(fixture, entry);
        EstateModel first = fixture.Estate.Load();
        Assert.DoesNotContain(first.Findings, finding => finding.Severity == Severity.Error);
        CheckedChangeSettings settings = Assert.Single(ProductChanges.Read(product.Body)!).Settings;
        CommitMessages.Settings before = CommitMessages.In(first, fixture.Estate.Clock);
        Assert.Equal(CommitMessages.Warn, settings.Messages(before, "code").Level);

        DeclareMessages(fixture, new() { ["blockedTerms"] = "refuse", ["trailer"] = "Reviewed-by: Test Reviewer" }, warning);
        EstateModel current = fixture.Estate.Load();
        Assert.DoesNotContain(current.Findings, finding => finding.Severity == Severity.Error);
        CommitMessages.Settings after = CommitMessages.In(current, fixture.Estate.Clock);
        CommitMessages.Settings messages = settings.Messages(after, "code");
        Assert.Equal(CommitMessages.Refuse, messages.Level);
        Assert.Equal("Reviewed-by: Test Reviewer", Assert.Single(messages.Trailers).Line);
        Assert.Empty(settings.EffectiveRelaxations(after));
    }

    [Fact]
    public void AnApprovalThatNoLongerWeakensTheEstateIsNotInForce()
    {
        using var fixture = new PolicyFixture();
        JsonObject entry = Entry(fixture, "code");
        entry["settings"] = new JsonObject
        {
            ["messages"] = new JsonObject { ["blockedTerms"] = "warn" },
            ["requiresReader"] = true,
        };
        entry["relaxations"] = new JsonArray(Approval(fixture, "messages.blockedTerms"));
        RecordEnvelope product = Product(fixture, entry);
        CheckedChangeSettings settings = Assert.Single(ProductChanges.Read(product.Body)!).Settings;
        Assert.Single(settings.EffectiveRelaxations(CommitMessages.In(fixture.Estate.Load(), fixture.Estate.Clock)));

        DeclareMessages(fixture, new() { ["blockedTerms"] = "warn" });
        EstateModel current = fixture.Estate.Load();
        Assert.DoesNotContain(current.Findings, finding => finding.Severity == Severity.Error);
        Assert.Empty(settings.EffectiveRelaxations(CommitMessages.In(current, fixture.Estate.Clock)));
    }

    [Fact]
    public void ARepositoryTrailerCannotContainAWholeBlockedTerm()
    {
        using var fixture = new PolicyFixture();
        DeclareRule(fixture, "terms", BlockedTerms.Kind, new() { ["terms"] = new JsonArray("internal label") });
        JsonObject entry = Entry(fixture, "code");
        entry["settings"] = new JsonObject
        {
            ["messages"] = new JsonObject { ["trailer"] = "Reviewed-by: Internal Label" },
            ["requiresReader"] = true,
        };
        Product(fixture, entry);

        Assert.Contains(fixture.Estate.Load().Findings, finding => finding.Code == "product.changes-trailer");
    }

    [Theory]
    [InlineData("blockedTerms", "refuse", null, true)]
    [InlineData("blockedTerms", "refuse", false, false)]
    [InlineData("blockedTerms", "refuse", true, true)]
    [InlineData("trailer", "Reviewed-by: Test Reviewer", null, true)]
    [InlineData("trailer", "Reviewed-by: Test Reviewer", true, true)]
    [InlineData("trailer", "none", true, false)]
    [InlineData("trailer", "none", false, false)]
    [InlineData("trailer", "none", null, true)]
    public void StrengtheningMessagesFencesAReaderThatWouldIgnoreTheRequirement(string setting, string value, bool? marker, bool accepted)
    {
        using var fixture = new PolicyFixture();
        JsonObject entry = Entry(fixture, "code");
        var settings = new JsonObject { ["messages"] = new JsonObject { [setting] = value } };
        if (marker is bool flag) settings["requiresReader"] = flag;
        entry["settings"] = settings;
        RecordEnvelope product = Product(fixture, entry);
        EstateModel model = fixture.Estate.Load();

        if (accepted)
        {
            Assert.NotNull(ProductChanges.Read(product.Body));
            Assert.DoesNotContain(model.Findings, finding => finding.Severity == Severity.Error);
        }
        else
        {
            Assert.Null(ProductChanges.Read(product.Body));
            Assert.Contains(model.Findings, finding => finding.Code == "product.changes-reader");
        }
    }

    [Theory]
    [InlineData(true, true, "vericairn/checked-push", true)]
    [InlineData(true, false, "vericairn/checked-push", false)]
    [InlineData(true, true, "vericairn-checked-push", false)]
    [InlineData(false, false, "vericairn/checked-push", false)]
    public void OnlyAnApprovedHostStatusRelaxationConflictsWithTheExactRequiredStatus(
        bool relaxed, bool marked, string check, bool refused)
    {
        using var fixture = new PolicyFixture();
        JsonObject entry = Entry(fixture, "code");
        entry["requiredChecks"] = new JsonArray("tests", check);
        if (relaxed)
        {
            var settings = new JsonObject { ["hostStatus"] = "none" };
            if (marked) settings["requiresReader"] = true;
            entry["settings"] = settings;
            entry["relaxations"] = new JsonArray(Approval(fixture, "hostStatus"));
        }
        RecordEnvelope product = Product(fixture, entry);
        EstateModel model = fixture.Estate.Load();

        if (refused)
        {
            Finding finding = Assert.Single(model.Findings, item => item.Code == "product.changes-host-status");
            Assert.Equal(Severity.Error, finding.Severity);
            Assert.EndsWith(".changes.repositories[0].requiredChecks", finding.Location, StringComparison.Ordinal);
            Assert.Contains(check, finding.Message, StringComparison.Ordinal);
            Assert.Null(ProductChanges.Read(product.Body));
        }
        else
        {
            Assert.DoesNotContain(model.Findings, item => item.Severity == Severity.Error);
            ProductChangeDeclaration declaration = Assert.Single(ProductChanges.Read(product.Body)!);
            Assert.Equal(new[] { "tests", check }, declaration.RequiredChecks);
            Assert.Equal(marked, declaration.Settings.Relaxations.Any(item => item.Setting == "hostStatus"));
        }
    }

    [Fact]
    public void ADecisionRecordedAfterTheDeclarationCannotApproveIt()
    {
        using var fixture = new PolicyFixture();
        DateTimeOffset earlier = fixture.Estate.Clock;
        RecordEnvelope decision = fixture.Add("decision", fixture.DecisionBody());
        fixture.Estate.SetClock(earlier.AddSeconds(-10));
        JsonObject entry = Entry(fixture, "code");
        entry["settings"] = new JsonObject { ["hostStatus"] = "none", ["requiresReader"] = true };
        JsonObject approval = Approval(fixture, "hostStatus");
        approval["decision"] = decision.Id;
        entry["relaxations"] = new JsonArray(approval);
        Product(fixture, entry);

        Assert.Contains(fixture.Estate.Load().Findings, finding => finding.Code == "product.changes-relaxation"
            && finding.Location.EndsWith(".relaxations[0].decision", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("delegated")]
    [InlineData("unsigned")]
    [InlineData("wrong-author")]
    [InlineData("late")]
    [InlineData("missing")]
    public void AReaderFencedRelaxationRequiresTheOperatorsSignatureAndEarlierRecordedDecision(string state)
    {
        using var fixture = new PolicyFixture();
        JsonObject entry = Entry(fixture, "code");
        entry["settings"] = new JsonObject
        {
            ["messages"] = new JsonObject { ["blockedTerms"] = "refuse" },
            ["hostStatus"] = "none",
            ["requiresReader"] = true,
        };
        JsonObject approval = Approval(fixture, "hostStatus");
        entry["relaxations"] = new JsonArray(approval);
        if (state == "delegated")
            fixture.Add("authority", new JsonObject
            {
                ["grantee"] = fixture.Estate.BuilderId, ["scope"] = new JsonArray(Scopes.Administer),
                ["reserved"] = new JsonArray(), ["conditions"] = new JsonArray(), ["basis"] = fixture.Decision.Id,
            });
        if (state is "wrong-author" or "late")
        {
            DateTimeOffset at = fixture.Estate.Clock;
            approval["decision"] = fixture.Add("decision", fixture.DecisionBody(), builder: state == "wrong-author").Id;
            if (state == "late") fixture.Estate.SetClock(at.AddSeconds(-2));
        }
        if (state == "missing")
            approval["decision"] = Vericairn.Records.Identity.Ulid.NewUlid(fixture.Estate.Clock).Value;

        RecordEnvelope product = Product(fixture, [entry], builder: state == "delegated", sign: state != "unsigned");
        EstateModel model = fixture.Estate.Load();
        if (state is "delegated" or "unsigned")
        {
            if (state == "delegated")
            {
                Assert.True(model.HasScopeAt(fixture.Estate.BuilderId, Scopes.Administer, product));
                Assert.DoesNotContain(model.Findings, finding => finding.Code == "product.changes-author");
            }
            Assert.Contains(model.Findings, finding => finding.Location.StartsWith(product.ExpectedPath, StringComparison.Ordinal)
                && finding.Message.Contains("operator", StringComparison.OrdinalIgnoreCase)
                && finding.Code == (state == "delegated" ? "product.changes-relaxation" : "signature.required"));
        }
        else
        {
            Assert.Contains(model.Findings, finding => finding.Code == "product.changes-relaxation"
                && finding.Location.EndsWith(".relaxations[0].decision", StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void HistoricalRefusalAndExactTrailerStayReadableAndInheritTheEstate(bool hasTrailer)
    {
        using var fixture = new PolicyFixture();
        DeclareMessages(fixture, new() { ["blockedTerms"] = "warn", ["trailer"] = "Reviewed-by: Estate Reviewer" });
        JsonObject entry = Entry(fixture, "code");
        entry["settings"] = new JsonObject
        {
            ["messages"] = hasTrailer ? new JsonObject { ["trailer"] = "Reviewed-by: Repository Reviewer" }
                : new JsonObject { ["blockedTerms"] = "refuse" },
        };
        RecordEnvelope product = Product(fixture, entry);
        EstateModel model = fixture.Estate.Load();

        Assert.DoesNotContain(model.Findings, finding => finding.Severity == Severity.Error);
        CheckedChangeSettings settings = Assert.Single(ProductChanges.Read(product.Body)!).Settings;
        CommitMessages.Settings estate = CommitMessages.In(model, fixture.Estate.Clock);
        Assert.Equal(estate, settings.Messages(estate, "code"));
    }

    [Fact]
    public void HistoricalRelaxationsThatMatchedTheEstateDefaultStayReadable()
    {
        using var fixture = new PolicyFixture();
        DeclareMessages(fixture, new() { ["blockedTerms"] = "warn" });
        JsonObject entry = Entry(fixture, "code");
        entry["settings"] = new JsonObject
        {
            ["messages"] = new JsonObject { ["blockedTerms"] = "warn", ["trailer"] = "none" },
        };
        entry["relaxations"] = new JsonArray(Approval(fixture, "messages.blockedTerms"), Approval(fixture, "messages.trailer"));
        RecordEnvelope product = Product(fixture, entry);
        EstateModel model = fixture.Estate.Load();

        Assert.DoesNotContain(model.Findings, finding => finding.Severity == Severity.Error);
        CheckedChangeSettings settings = Assert.Single(ProductChanges.Read(product.Body)!).Settings;
        CommitMessages.Settings estate = CommitMessages.In(model, fixture.Estate.Clock);
        Assert.Equal(estate, settings.Messages(estate, "code"));
        Assert.Empty(settings.EffectiveRelaxations(estate));
    }

    private static JsonObject Approval(PolicyFixture fixture, string setting, string? decision = null) => new()
    {
        ["setting"] = setting, ["reason"] = "Use the approved repository setting.", ["decision"] = decision ?? fixture.Decision.Id,
    };

    private static RecordEnvelope DeclareMessages(PolicyFixture fixture, JsonObject parameters, RecordEnvelope? previous = null) =>
        DeclareRule(fixture, "messages", CommitMessages.Kind, parameters, previous);

    private static RecordEnvelope DeclareRule(PolicyFixture fixture, string key, string kind, JsonObject parameters, RecordEnvelope? previous = null)
    {
        JsonObject policy = fixture.PolicyBody(key, duty: false);
        policy["startsAt"] = previous is null ? RecordParser.FormatTimestamp(fixture.Estate.Clock.AddSeconds(2))
            : previous.Body.GetProperty("startsAt").GetString();
        policy["rules"] = new JsonArray(new JsonObject { ["key"] = key, ["kind"] = kind, ["version"] = 1, ["parameters"] = parameters });
        return fixture.Policy(policy, previous);
    }

    private static JsonObject Entry(PolicyFixture fixture, string key)
    {
        RecordEnvelope repository = fixture.Add("resource", new JsonObject
        {
            ["kind"] = "repository", ["name"] = key, ["role"] = "Source",
            ["location"] = new JsonObject { ["github"] = "Example/" + key }, ["visibility"] = "private",
        });
        return new()
        {
            ["key"] = key, ["role"] = key, ["repository"] = repository.Id,
            ["provider"] = "example", ["target"] = "main", ["requiredChecks"] = new JsonArray("tests"),
        };
    }

    private static RecordEnvelope Product(PolicyFixture fixture, params JsonObject[] entries) => Product(fixture, entries, builder: false, sign: true);

    private static RecordEnvelope Product(PolicyFixture fixture, JsonObject[] entries, bool builder, bool sign) =>
        fixture.Add("product", ProductBody(entries), builder: builder, sign: sign);

    private static JsonObject ProductBody(JsonObject[] entries) => new()
    {
        ["name"] = "Widget", ["slug"] = "widget", ["summary"] = "A widget.",
        ["editions"] = new JsonArray(new JsonObject { ["name"] = "Community", ["slug"] = "community", ["summary"] = "Free." }),
        ["surfaces"] = new JsonArray(new JsonObject { ["name"] = "CLI", ["slug"] = "cli", ["summary"] = "Commands." }),
        ["changes"] = new JsonObject { ["repositories"] = new JsonArray(entries) },
    };
}
