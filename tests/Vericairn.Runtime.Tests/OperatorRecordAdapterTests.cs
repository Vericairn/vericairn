// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.Json.Nodes;
using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Signing;
using Vericairn.Runtime.Providers;

namespace Vericairn.Runtime.Tests;

public sealed class OperatorRecordAdapterTests
{
    private const string Trailer = "Reviewed-by: Fixture operator";
    private const string BlockedTerm = "unpublished detail";

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APublicTrailerAwareAdapterContinuesFilteredActions(bool retained)
    {
        using var fixture = new OperatorRecordTests.Fixture(device: false);
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        DeclareMessagePolicy(fixture, signing);
        IRecordCommitAdapter adapter = Register(fixture, "Record a reviewed decision.");
        if (retained) fixture.Fail = "scan";

        OperatorRecordResponse result = fixture.Run();
        if (retained)
        {
            Assert.NotNull(result.Record);
            Assert.NotNull(result.Head);
            Assert.Equal("known-failure", result.Change?.Status);
            Assert.Equal(0, fixture.Remote.Pushes);
            fixture.Reopen();
            fixture.Service.Providers.RecordCommitAdapter = adapter;
            fixture.Fail = null;
            OperatorRecordResponse resumed = fixture.Run("The earlier scan stopped before dispatch.");
            Assert.Equal((result.Record, result.Head), (resumed.Record, resumed.Head));
            result = resumed;
        }

        Assert.True(result.Ok, result.Message + " " + result.NextStep);
        Assert.Equal(1, fixture.Local.Commits);
        Assert.Equal(1, fixture.Remote.Pushes);
        Assert.EndsWith("\n\n" + Trailer, fixture.Remote.CommitMessage, StringComparison.Ordinal);
    }

    [Fact]
    public void ThePublicAdapterPreviewCanRefuseBeforeStorage()
    {
        using var fixture = new OperatorRecordTests.Fixture(device: false);
        using var signing = new CommitMessageTests.Signing(fixture.Estate);
        DeclareMessagePolicy(fixture, signing);
        Register(fixture, "Record an " + BlockedTerm + ".");

        OperatorRecordResponse result = fixture.Run();

        Assert.Equal("commit-message-refused", result.Problem?.Code);
        Assert.Contains("carries a term of the estate's blocked terms", result.Message, StringComparison.Ordinal);
        Assert.Empty(fixture.Service.Session.Load().OfType("acceptance"));
        Assert.Empty(fixture.Events);
    }

    [Theory]
    [InlineData("PrepareCommitMessage")]
    [InlineData("ReadCommitMessage")]
    public void OperatorMessageMethodsAreAvailableToPublicAdapters(string name) =>
        Assert.NotNull(typeof(IRecordCommitAdapter).GetMethod(name));

    private static void DeclareMessagePolicy(OperatorRecordTests.Fixture fixture, CommitMessageTests.Signing signing)
    {
        CommitMessageTests.Declare(fixture.Estate, signing, "adapter-messages",
            CommitMessageTests.Rule("terms", BlockedTerms.Kind, new() { ["terms"] = new JsonArray(BlockedTerm) }),
            CommitMessageTests.Rule("trailer", CommitMessages.Kind, new() { ["trailer"] = Trailer }));
        fixture.Estate.AdmitFileSigner(issuer: Assert.IsType<StoreSigner>(signing.Signer));
        fixture.Reopen();
    }

    private static IRecordCommitAdapter Register(OperatorRecordTests.Fixture fixture, string body)
    {
        // The generated adapter lives in a separate assembly and forwards only the public interface contract.
        IRecordCommitAdapter adapter = DispatchProxy.Create<IRecordCommitAdapter, PublicAdapter>();
        ((PublicAdapter)adapter).Target = new TrailerAdapter(fixture, body);
        fixture.Service.Providers.RecordCommitAdapter = adapter;
        return adapter;
    }

    public class PublicAdapter : DispatchProxy
    {
        internal IRecordCommitAdapter Target { get; set; } = null!;

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            try { return targetMethod!.Invoke(Target, args); }
            catch (TargetInvocationException exception) when (exception.InnerException is not null)
            {
                ExceptionDispatchInfo.Throw(exception.InnerException);
                throw;
            }
        }
    }

    private sealed class TrailerAdapter(OperatorRecordTests.Fixture fixture, string body) : IRecordCommitAdapter
    {
        private IRecordCommitAdapter Local => fixture.Local;

        public RecordCommitBasis Prepare(string directory) => Local.Prepare(directory);
        public RecordCommitBasis Prepare(string directory, IReadOnlySet<string> receipts) => Local.Prepare(directory, receipts);

        public void Branch(string directory, RecordCommitBasis basis, string branch, IReadOnlyDictionary<string, string> files) =>
            Local.Branch(directory, basis, branch, files);

        public void Branch(string directory, RecordCommitBasis basis, string branch, IReadOnlyDictionary<string, string> files,
            IReadOnlySet<string> receipts) => Local.Branch(directory, basis, branch, files, receipts);

        public string Commit(string directory, string branch, string basis, IReadOnlyDictionary<string, string> files,
            IReadOnlySet<string> receipts) => Local.Commit(directory, branch, basis, files, receipts);

        public string Commit(string directory, string branch, string basis, IReadOnlyDictionary<string, string> files,
            IReadOnlySet<string> receipts, IReadOnlyDictionary<string, string> carried, IReadOnlyList<string> trailers)
        {
            string head = Local.Commit(directory, branch, basis, files, receipts, carried);
            fixture.Remote.CommitMessage = PrepareCommitMessage(string.Empty, carried.Count, trailers);
            return head;
        }

        public string PrepareCommitMessage(string recordPath, int carriedCount, IReadOnlyList<string> trailers) =>
            body + (trailers.Count == 0 ? string.Empty : "\n\n" + string.Join('\n', trailers));

        public string? ReadCommitMessage(string directory, string head) =>
            head == fixture.Local.Head && fixture.Local.Commits == 1 ? fixture.Remote.CommitMessage : null;

        public bool HasRuntimeCommitMetadata(string directory, string head, string recordPath, int carriedCount, IReadOnlyList<string> trailers) =>
            Local.HasRuntimeCommitMetadata(directory, head, recordPath, carriedCount, trailers)
            && ReadCommitMessage(directory, head) == PrepareCommitMessage(recordPath, carriedCount, trailers);

        public void Verify(string directory, string head, string basis, IReadOnlyDictionary<string, string> files) =>
            Local.Verify(directory, head, basis, files);

        public void Check(string directory, string branch, string head, IReadOnlySet<string> receipts) =>
            Local.Check(directory, branch, head, receipts);
    }
}
