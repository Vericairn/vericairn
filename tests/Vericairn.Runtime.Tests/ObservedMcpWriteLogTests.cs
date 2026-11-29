// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Model;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Workers;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class ObservedMcpWriteLogTests
{
    [Fact]
    public void AReadErrorKeepsTheVerifiedWriteLogPrefix()
    {
        using var estate = new TestEstate(3);
        var directory = new RunDirectory(estate.Estate.Id, estate.Builder.Id);
        directory.Create();
        var reference = new RecordReference(estate.Builder.Type, estate.Builder.Id, estate.Builder.ComputedHash);
        ObservedMcpWrites.Append(directory, reference);

        ObservedMcpWrites.Observation observed = ObservedMcpWrites.ReadVerifiedLines(directory, Interrupted());
        Assert.False(observed.Complete);
        Assert.Equal(1, observed.Count);
        Assert.Equal(reference, Assert.Single(observed.Records));

        IEnumerable<string> Interrupted()
        {
            yield return JsonSerializer.Serialize(reference, ProtocolJson.Options);
            throw new IOException("The fixture log stopped yielding lines.");
        }
    }
}
