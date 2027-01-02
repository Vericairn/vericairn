// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Workers;
using Xunit.v3;

namespace Vericairn.Runtime.Tests;

/// <summary>Each test class reaches its own Vericairn home, and so does every process it starts (FIX-118).</summary>
public sealed class TestHomeTests
{
    [Fact]
    public void SharedCollectionsAreReservedForProcessIsolation()
    {
        Type[] classes = typeof(TestHomeTests).Assembly.GetTypes();
        var exclusiveCollections = classes
            .Select(type => (Type: type, Definition: type.GetCustomAttribute<CollectionDefinitionAttribute>()))
            .Where(entry => entry.Definition is { DisableParallelization: true })
            .Select(entry => entry.Definition!.Name ?? CollectionAttribute.GetCollectionNameForType(entry.Type))
            .ToHashSet(StringComparer.Ordinal);

        var memberships = classes
            .SelectMany(type => type.GetCustomAttributes(inherit: true).OfType<ICollectionAttribute>()
                .Select(collection => (Class: type, Collection: collection.Name)))
            .ToArray();

        // xUnit serializes classes with the same collection name even without a collection definition.
        // The retired "home" collection grouped classes that already have isolated storage.
        Assert.Empty(memberships
            .Where(member => member.Collection == "home" || !exclusiveCollections.Contains(member.Collection))
            .Select(member => $"{member.Class.Name} ({member.Collection})")
            .Order(StringComparer.Ordinal));

        var expected = new Dictionary<string, Type[]>(StringComparer.Ordinal)
        {
            // The one-second polling window and the 20,000-record wall-clock budget need the test host to themselves.
            [TestHome.SerialCollection] = [typeof(OperatorRecordPollingTests), typeof(PerformanceBudgetTests)],
            // These collections share process-wide state.
            ["inherited git environment"] = [typeof(CheckedPushScanEnvironmentTests), typeof(SecretScanInheritedEnvironmentTests)],
            ["linked workspace roots"] = [typeof(LinkedWorkspaceRootsTests)],
            ["Local companion cultures"] = [typeof(LocalCompanionTests)],
            ["platform home lookup"] = [typeof(PlatformHomeLookupTests)],
            ["policy-sources"] =
            [
                typeof(DutyEvidenceSourceTests),
                typeof(OperationReadTests),
                typeof(PolicyAdoptionJourneyTests),
                typeof(PolicySourceTests),
                typeof(ReferenceCoverageSourceTests),
                typeof(ReleaseBasisCommitTests),
                typeof(ReleaseCadenceTests),
                typeof(ReleasePolicyGateTests),
                typeof(SecurityReportHoldTests),
                typeof(SecurityReportTests),
            ],
            ["process umask"] = [typeof(LocalStateModeTests), typeof(WorkspaceMetadataTests)],
            ["stopped change session"] = [typeof(StoppedChangesTests)],
            // Upgrade tests already use an exclusive collection.
            ["upgrade"] =
            [
                typeof(CheckedChangeUpgradeAuthorityTests),
                typeof(CheckedChangeUpgradeTests),
                typeof(EstateReleaseLineTests),
                typeof(FormatOneFixtureTests),
                typeof(GeneratedMemberUpgradeTests),
                typeof(InstructionInventoryUpgradeTests),
                typeof(InstructionReviewClosureTests),
                typeof(InstructionReviewInventoryRevisionTests),
                typeof(InstructionReviewUpgradeRecoveryTests),
                typeof(InstructionReviewUpgradeTests),
                typeof(PolicyMigrationTests),
                typeof(PublishedDependencyUpgradeTests),
                typeof(SoftwareFlowTests),
                typeof(UpgradeReturnCollisionTests),
                typeof(UpgradeReturnIndexTests),
                typeof(UpgradeReturnInstructionsTests),
                typeof(UpgradeReturnLaterRecordTests),
                typeof(UpgradeReturnLayoutTests),
                typeof(UpgradeReturnLocalRetryTests),
                typeof(UpgradeReturnLocalTests),
                typeof(UpgradeReturnMarkTests),
                typeof(UpgradeReturnPageTests),
                typeof(UpgradeReturnPlaceTests),
                typeof(UpgradeReturnRecoveryTests),
                typeof(UpgradeReturnRepeatTests),
                typeof(UpgradeReturnResumeTests),
                typeof(UpgradeReturnSettingsTests),
                typeof(UpgradeReturnSparseTests),
            ],
            // These measure the cost of search or status in isolation.
            ["search-performance"] = [typeof(SearchPerformanceTests)],
            ["status-performance"] =
            [typeof(ProgressPassCountTests), typeof(StatusCostTests), typeof(StatusPassCountTests), typeof(StatusPerformanceTests)],
        };
        var expectedMemberships = expected.SelectMany(collection => collection.Value
            .Select(type => (Class: type, Collection: collection.Key))).ToArray();
        Assert.Empty(memberships.Except(expectedMemberships)
            .Select(member => $"Unexpected exclusive class {member.Class.Name} ({member.Collection})")
            .Concat(expectedMemberships.Except(memberships)
                .Select(member => $"Missing exclusive class {member.Class.Name} ({member.Collection})"))
            .Order(StringComparer.Ordinal));
    }

    [Fact]
    public void ATestClassHasItsOwnHomeInsideTheProcessHome()
    {
        string process = Path.GetFullPath(Environment.GetEnvironmentVariable(VericairnHome.EnvironmentVariable)!);
        string home = VericairnHome.Path();
        Assert.NotEqual(process, home);
        Assert.Equal(process, Path.GetDirectoryName(home));
        Assert.True(Directory.Exists(home));
        Assert.Equal(home, VericairnHome.Path());
        Assert.Equal(home, TestHome.ClassHome());
        // Named by the class's full name, so every other class reaches another directory.
        string name = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(typeof(TestHomeTests).FullName!)))[..12];
        Assert.Equal(name, Path.GetFileName(home));
    }

    [Fact]
    public async Task CodeOutsideEveryTestClassKeepsTheProcessHome()
    {
        string process = Path.GetFullPath(Environment.GetEnvironmentVariable(VericairnHome.EnvironmentVariable)!);
        Task<string> outside;
        using (ExecutionContext.SuppressFlow())
        {
            outside = Task.Run(VericairnHome.Path, TestContext.Current.CancellationToken);
        }

        Assert.Equal(process, await outside);
        Assert.NotEqual(process, VericairnHome.Path());
    }

    [Fact]
    public void AProcessStartedFromATestIsGivenItsClassHome()
    {
        Assert.Equal(VericairnHome.Path(), WorkerEnvironment.Current()[VericairnHome.EnvironmentVariable]);
        Assert.Equal(VericairnHome.Path(), WorkerEnvironment.Build(WorkerEnvironment.Current())[VericairnHome.EnvironmentVariable]);
    }
}
