// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Text;
using System.Text.Json;
using Vericairn.Records.Estate;
using Vericairn.Records.Hashing;
using Vericairn.Records.Model;
using Vericairn.Protocol;
using Vericairn.Records.Types;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Workers;

namespace Vericairn.Cli;

internal sealed class SourcesRenderReviewCommand : Command
{
    internal SourcesRenderReviewCommand(CommandContext context)
        : base("render-review", "Render the exact commits of a repository review from this machine's registered clone. Writes nothing.")
    {
        var repository = new Argument<string>("resource") { Description = "The current repository resource's id." };
        var head = new Option<string>("--head") { Description = "The exact reviewed head commit.", Required = true };
        var start = new Option<string?>("--base") { Description = "The exact base commit. Omit only to render the repository's one baseline." };
        var instructions = new Option<bool>("--instructions") { Description = "Render each instruction file's path, exact hash and bytes at the head." };
        Arguments.Add(repository);
        Options.Add(head);
        Options.Add(start);
        Options.Add(instructions);
        SetAction(result => Execute(context, result.GetValue(context.EstateOption)!, result.GetValue(repository)!,
            result.GetValue(head)!, result.GetValue(start), result.GetValue(instructions), result.GetValue(context.JsonOption)));
    }

    private static int Execute(CommandContext context, string root, string resource, string head, string? @base, bool instructions, bool json)
    {
        if (!Patterns.GitObjectId.IsMatch(head) || @base is not null && !Patterns.GitObjectId.IsMatch(@base))
            return context.Fail("A repository review names complete lower-case Git commit ids.");
        if (instructions && @base is not null)
            return context.Fail("Render instruction files at an exact head without a commit range base.");
        return context.WithApi(root, api =>
        {
            if (api.Record(resource) is not { Type: "resource", Current: true } response
                || RecordParser.Parse(Encoding.UTF8.GetBytes(response.Envelope.GetRawText()), "resource", new FindingList(), checkFormatting: false) is not { } repository
                || EstateModel.BodyString(repository, "kind") != "repository")
                return context.Fail($"No current repository resource has id {resource}.");
            string? clone = FindClone(api, repository);
            if (clone is null)
                return context.Fail($"Register this machine's clone of resource {resource} with sources clone before rendering its review.");
            if (ProviderRegistry.Current.Workspace("git") is not { } workspace)
                return context.Fail("No Git workspace provider is installed to render the repository's commits.");

            WorkspaceHistory history = workspace.CheckCommitHistory(clone, head);
            if (history.Problem is string problem) return context.Fail(problem);
            if (!RepositoryCommitCoverage.MatchesRepository(repository, history))
                return context.Fail("The clone's observed origin or root does not match the repository resource.");
            if (instructions) return RenderInstructions(context, repository, history, head, json);
            if (@base is not null && (@base == head || !history.Parents.ContainsKey(@base)))
                return context.Fail("The review's base is an ancestor of the head and precedes it.");

            string? rootCommit = null;
            string? remote = null;
            if (@base is null)
            {
                rootCommit = RepositoryReviewRange.RootOf(repository) ?? (history.Roots.Count == 1 ? history.Roots[0] : null);
                if (rootCommit is null)
                    return context.Fail("This baseline needs a single repository root, or a root already declared by its resource.");
                remote = RepositoryReviewRange.RemoteOf(repository);
                string? captured = RepositoryBaselines.CapturedHead(api.Health().Estate, remote, rootCommit);
                if (captured is null)
                    return context.Fail("This machine has no readable baseline head captured at registration or release adoption. Cut the baseline on a runtime that captured the head.");
                if (captured != head)
                    return context.Fail($"Use --head {captured} for the exact baseline head captured at registration or release adoption, or supply --base for a range review.");
            }

            var range = new RepositoryReviewRange(@base, head, remote, rootCommit);
            if (RepositoryCommitCoverage.Render(repository, range, history) is not string rendered)
                return context.Fail("The exact commit range could not be rendered.");
            using JsonDocument document = JsonDocument.Parse(rendered);
            string renderedHash = ContentHash.Sha256(Encoding.UTF8.GetBytes(rendered));
            var rangeFields = new Dictionary<string, string> { ["head"] = head };
            if (@base is not null) rangeFields["base"] = @base;
            if (rootCommit is not null) rangeFields["root"] = rootCommit;
            if (remote is not null) rangeFields["remote"] = remote;
            string subject = $"resource:{repository.Id}:{repository.ComputedHash}";
            if (json)
            {
                context.Output.WriteLine(JsonSerializer.Serialize(new { subject, renderedHash, range = rangeFields, rendering = document.RootElement }));
            }
            else
            {
                context.Output.WriteLine("Repository " + subject);
                foreach ((string name, string value) in rangeFields) context.Output.WriteLine(name + " " + value);
                context.Output.WriteLine("renderedHash " + renderedHash);
                if (document.RootElement.GetProperty("patch").GetString() is string patch)
                    context.Output.WriteLine(patch);
                else
                    context.Output.WriteLine("A baseline accepts existing history by its repository identity and exact head.");
            }

            return CommandContext.Clean;
        });
    }

    private static string? FindClone(IEstateApi api, RecordEnvelope repository)
    {
        IReadOnlyDictionary<string, string> clones = RepositoryClones.All(api.Health().Estate);
        var seen = new HashSet<string>(StringComparer.Ordinal) { repository.Id };
        string? revision = repository.Id;
        string? previous = repository.Supersedes;
        while (revision is not null)
        {
            if (clones.GetValueOrDefault(revision) is string clone && Directory.Exists(clone)) return clone;
            if (previous is null || !seen.Add(previous) || api.Record(previous) is not { Type: "resource" } record) return null;
            revision = previous;
            previous = record.Envelope.TryGetProperty("supersedes", out JsonElement supersedes) && supersedes.ValueKind == JsonValueKind.String
                ? supersedes.GetString() : null;
        }
        return null;
    }

    private static int RenderInstructions(CommandContext context, RecordEnvelope repository, WorkspaceHistory history, string head, bool json)
    {
        if (history.ReadInstructionFiles?.Invoke(head) is not { } inventory)
            return context.Fail("The workspace provider cannot inventory committed instruction files. Select the built-in Git workspace provider.");
        if (inventory.Problem is string problem) return context.Fail(problem);
        var files = inventory.Files.OrderBy(file => file.Key, StringComparer.Ordinal)
            .Select(file => new { path = file.Key, hash = ContentHash.Sha256(file.Value), commit = head }).ToArray();
        string subject = $"resource:{repository.Id}:{repository.ComputedHash}";
        if (json)
        {
            var rendering = files.Select(file => new { file.path, bytes = inventory.Files[file.path] });
            context.Output.WriteLine(JsonSerializer.Serialize(new { subject, files, rendering }));
        }
        else
        {
            context.Output.WriteLine("Repository " + subject);
            foreach (var file in files)
            {
                context.Output.WriteLine($"{JsonSerializer.Serialize(file.path)} {file.hash} at {file.commit}");
                // JSON quoting keeps control characters in repository text out of the terminal.
                foreach (string line in Encoding.UTF8.GetString(inventory.Files[file.path]).Split('\n'))
                    context.Output.WriteLine(JsonSerializer.Serialize(line));
            }
        }
        return CommandContext.Clean;
    }
}
