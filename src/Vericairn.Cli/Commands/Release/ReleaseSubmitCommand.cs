// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using Vericairn.Protocol;
using static Vericairn.Cli.CommandContext;

namespace Vericairn.Cli;

internal sealed class ReleaseSubmitCommand : Command
{
    public ReleaseSubmitCommand(CommandContext context)
        : base("submit", "The current operator records the release intent and dispatches through the provider when admission allows it. Use --check to preview admission. Publication is a separate operator action.")
    {
        var checkOption = new Option<bool>("--check") { Description = "Report every submission objection and its next action at the exact commit; signs, records, retains and dispatches nothing, and needs no presence." };
        var byOption = new Option<string>("--by") { Description = "Principal id recording the operation (ULID).", Required = true };
        var versionOption = new Option<string>("--version") { Description = "The version to release, for example 0.4.0.", Required = true };
        var productOption = new Option<string>("--product") { Description = "Product record id the release belongs to; its declared release destination supplies the provider and settings the request does not name.", Required = true };
        var providerOption = new Option<string?>("--provider") { Description = "The provider id, for example github-releases; the product's declared provider when omitted." };
        var repositoryOption = new Option<string?>("--repository") { Description = "The setting repository (for GitHub, owner/name of the repository whose workflow builds the release)." };
        var refOption = new Option<string?>("--ref") { Description = "Provider's build ref. GitHub Actions dispatch requires the reviewed protected refs/tags/<name> from the product or request." };
        var commitOption = new Option<string?>("--commit") { Description = "Prepared exact commit for every source check; required in format 3 or for release-repository document checks." };
        var expectedOption = new Option<string?>("--expected") { Description = "Expected current product hash; required in format 3." };
        var workflowOption = new Option<string?>("--workflow") { Description = "The setting workflow (the release workflow file); the provider's default when omitted." };
        var settingOption = new Option<string[]>("--setting") { Description = "Any declared setting as name=value; repeatable.", AllowMultipleArgumentsPerToken = true };
        var reconciliationOption = new Option<string?>("--reconciliation") { Description = "Describe how an earlier attempt was settled. A retry under the same release identity also requires verified non-dispatch." };
        var lineOption = new Option<string?>("--line") { Description = "Release line; defaults to current." };
        var channelOption = new Option<string?>("--channel") { Description = "stable (default), lts, prerelease or nightly; determines the manual publication command." };
        var endOption = new Option<string?>("--end-of-support") { Description = "RFC 3339 end of support; required only for lts." };
        var backportOption = new Option<string?>("--backport-of") { Description = "Published release record id carried across from another line of this product." };
        var backportHashOption = new Option<string?>("--backport-hash") { Description = "Exact hash of --backport-of." };
        Options.Add(checkOption);
        Options.Add(productOption);
        Options.Add(versionOption);
        Options.Add(byOption);
        Options.Add(providerOption);
        Options.Add(repositoryOption);
        Options.Add(refOption);
        Options.Add(commitOption);
        Options.Add(expectedOption);
        Options.Add(workflowOption);
        Options.Add(settingOption);
        Options.Add(reconciliationOption);
        Options.Add(lineOption);
        Options.Add(channelOption);
        Options.Add(endOption);
        Options.Add(backportOption);
        Options.Add(backportHashOption);
        SetAction(parseResult => Execute(context,
            parseResult.GetValue(context.EstateOption)!,
            parseResult.GetValue(productOption)!,
            parseResult.GetValue(versionOption)!,
            parseResult.GetValue(byOption)!,
            parseResult.GetValue(providerOption),
            parseResult.GetValue(repositoryOption),
            parseResult.GetValue(refOption),
            parseResult.GetValue(workflowOption),
            parseResult.GetValue(settingOption) ?? [],
            parseResult.GetValue(reconciliationOption),
            parseResult.GetValue(commitOption),
            parseResult.GetValue(expectedOption),
            parseResult.GetValue(context.JsonOption),
            parseResult.GetValue(checkOption),
            parseResult.GetValue(lineOption),
            parseResult.GetValue(channelOption),
            parseResult.GetValue(endOption),
            parseResult.GetValue(backportOption),
            parseResult.GetValue(backportHashOption)));
    }

    private static int Execute(CommandContext context, string root, string product, string version, string by, string? provider, string? repository, string? reference, string? workflow, string[] settings, string? reconciliation, string? commit, string? expected, bool json, bool check, string? line, string? channel, string? endOfSupport, string? backport, string? backportHash)
    {
        Dictionary<string, string>? parsed = CommandSettings.Parse(settings, out string? problem);
        if (parsed is null) return context.Fail(problem!);
        if ((backport is null) != (backportHash is null)) return context.Fail("--backport-of and --backport-hash are supplied together.");
        var request = new ReleaseSubmitRequest(product, version, repository, by, reference, workflow, reconciliation, provider, parsed, commit, expected)
        {
            ClientBuild = VersionText(), Line = line, Channel = channel, EndOfSupport = endOfSupport,
            BackportOf = backport is null ? null : new(backport, backportHash!),
        };
        return context.WithApi(root, api => ReleaseOutput.Write(context, check ? api.ReleaseCheck(request) : api.ReleaseSubmit(request), json, version, by, product), readOnly: check);
    }
}
