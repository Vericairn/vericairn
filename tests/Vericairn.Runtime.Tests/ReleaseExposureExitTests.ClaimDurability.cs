// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Microsoft.Data.Sqlite;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Runtime.Tests;

public sealed partial class ReleaseExposureExitTests
{
    [Fact]
    public void AnApprovedReleaseCannotDispatchWhenItsJournalClaimCannotCommit()
    {
        using var fixture = new Fixture();
        RecordEnvelope stop = fixture.Stop();
        using var signer = new WritePresenceSigner(fixture.Run.Estate, fixture.Service, "desktop", charterPresence: null);
        fixture.Approve(stop, signer);
        Assert.Equal("verified-non-dispatch", Recovery(fixture.Service.ReleaseObserve(fixture.Observe)));

        var session = fixture.Service.Session;
        string state = EstateLocations.LiveStorePath(session.Root, session.Manifest.Estate, session.Manifest.Profile, session.Home);
        string journal = Path.Combine(Path.GetDirectoryName(state)!, "release-dispatch.db");
        bool initializeBaselineFixture = !File.Exists(journal);
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = journal,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            DefaultTimeout = 1,
        }.ToString());
        connection.Open();
        if (initializeBaselineFixture)
        {
            // The marker-file implementation has no database here. Hold the same simulated storage fault anyway.
            using SqliteCommand initialize = connection.CreateCommand();
            initialize.CommandText = "CREATE TABLE fixture_storage (value INTEGER NOT NULL);";
            initialize.ExecuteNonQuery();
        }

        ReleaseResponse refused;
        // A rollback-journal reader allows existing proof reads and prevents the new claim from committing.
        using (SqliteTransaction reader = connection.BeginTransaction(deferred: true))
        {
            using SqliteCommand read = connection.CreateCommand();
            read.Transaction = reader;
            read.CommandText = "SELECT COUNT(*) FROM sqlite_master;";
            Assert.NotNull(read.ExecuteScalar());
            Assert.Equal("verified-non-dispatch", Recovery(fixture.Service.ReleaseObserve(fixture.Observe)));

            refused = fixture.Service.ReleaseObserve(Resume(fixture.Observe, stop));
        }

        Assert.Empty(fixture.Provider.Builds.Dispatches);
        Assert.False(refused.Ok);
        Assert.Equal("release.claim", refused.Problem?.Code);
        Assert.Equal(stop.ComputedHash, fixture.Service.Session.Load().ById[stop.Id].ComputedHash);
    }
}
