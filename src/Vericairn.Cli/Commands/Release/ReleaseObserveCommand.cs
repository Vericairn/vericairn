// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using Vericairn.Protocol;
using Vericairn.Records.Identity;
using Vericairn.Sdk;
using static Vericairn.Cli.CommandContext;

namespace Vericairn.Cli;

internal sealed class ReleaseObserveCommand : Command
{
    public ReleaseObserveCommand(CommandContext context)
        : base("observe", "The current operator observes the original release or explicitly resumes an approved stop. Use --check to preview recovery, --reconcile to check a possible dispatch at a held stop, or --withdrawal to observe a draft deletion.")
    {
        var byOption = new Option<string>("--by") { Description = "Principal id recording the operation (ULID).", Required = true };
        var versionOption = new Option<string>("--version") { Description = "The version to release, for example 0.4.0.", Required = true };
        var providerOption = new Option<string?>("--provider") { Description = "The provider id, for example github-releases; the product's declared provider when omitted." };
        var repositoryOption = new Option<string?>("--repository") { Description = "The setting repository (for GitHub, owner/name of the repository whose workflow builds the release)." };
        var observeProductOption = new Option<string?>("--product") { Description = "Product record id, to find the operation by product and version." };
        var qualifiedOption = new Option<string[]>("--qualified") { Description = "Platform whose qualification is recorded for the candidate; repeatable.", AllowMultipleArgumentsPerToken = true };
        var limitationOption = new Option<string[]>("--limitation") { Description = "A known limitation of the candidate; repeatable.", AllowMultipleArgumentsPerToken = true };
        var signingOption = new Option<string>("--signing") { Description = "Signing state recorded on the candidate.", DefaultValueFactory = _ => "unsigned developer build" };
        var cancelOption = new Option<string?>("--cancel") { Description = "Record why an intent with verified non-dispatch is canceled. A possible workflow start remains held for observation." };
        var previewOption = new Option<bool>("--check") { Description = "Show a held release's recovery status without recording or dispatching." };
        var deviceOption = new Option<string?>("--device") { Description = "Addressed operator's admitted device id (ULID), used with --check to read the exact release approval from the local daemon." };
        var resumeOption = new Option<string?>("--resume") { Description = "Exact held operation id. Resume once on the dispatching runtime after current rendered operator approval with verified presence and proof of non-dispatch." };
        var reconcileOption = new Option<bool>("--reconcile") { Description = "Fence local resume and observe the held release under its original provider and identity. If there is no exposure stop, observe the original release normally." };
        var withdrawalOption = new Option<string?>("--withdrawal") { Description = "Draft-deletion intent id. After the operator records dispatch or uncertainty, observe under the deletion intent's authority." };
        Options.Add(withdrawalOption);
        Options.Add(versionOption);
        Options.Add(byOption);
        Options.Add(observeProductOption);
        Options.Add(providerOption);
        Options.Add(repositoryOption);
        Options.Add(qualifiedOption);
        Options.Add(limitationOption);
        Options.Add(signingOption);
        Options.Add(cancelOption);
        Options.Add(previewOption);
        Options.Add(deviceOption);
        Options.Add(resumeOption);
        Options.Add(reconcileOption);
        Validators.Add(parse =>
        {
            if ((parse.GetValue(previewOption) || parse.GetValue(resumeOption) is not null)
                && (parse.GetValue(cancelOption) is not null || parse.GetValue(withdrawalOption) is not null
                    || parse.GetValue(qualifiedOption) is { Length: > 0 } || parse.GetValue(limitationOption) is { Length: > 0 }
                    || parse.GetResult(signingOption) is { Implicit: false }))
            {
                parse.AddError("Use --check and --resume separately from cancellation, withdrawal and candidate recording options.");
            }
            if (parse.GetValue(previewOption) && parse.GetValue(resumeOption) is not null)
                parse.AddError("Use either --check or --resume.");
            if (parse.GetValue(deviceOption) is { } device && (!parse.GetValue(previewOption) || !Ulid.IsValid(device)))
                parse.AddError("Use --device <device-id> with --check and supply the admitted device's ULID.");
            if (parse.GetValue(reconcileOption) && (parse.GetValue(previewOption) || parse.GetValue(resumeOption) is not null
                || parse.GetValue(cancelOption) is not null || parse.GetValue(withdrawalOption) is not null))
                parse.AddError("Use --reconcile separately from --check, --resume, --cancel and --withdrawal.");
        });
        SetAction(parseResult => Execute(context,
            parseResult.GetValue(context.EstateOption)!,
            parseResult.GetValue(versionOption)!,
            parseResult.GetValue(byOption)!,
            parseResult.GetValue(observeProductOption),
            parseResult.GetValue(providerOption),
            parseResult.GetValue(repositoryOption),
            parseResult.GetValue(qualifiedOption) ?? [],
            parseResult.GetValue(limitationOption) ?? [],
            parseResult.GetValue(signingOption)!,
            parseResult.GetValue(cancelOption),
            parseResult.GetValue(withdrawalOption),
            parseResult.GetValue(previewOption),
            parseResult.GetValue(deviceOption),
            parseResult.GetValue(resumeOption),
            parseResult.GetValue(reconcileOption),
            parseResult.GetValue(context.JsonOption)));
    }

    private static int Execute(CommandContext context, string root, string version, string by, string? product, string? provider, string? repository, string[] qualified, string[] limitations, string signing, string? cancel, string? withdrawal, bool preview, string? device, string? resume, bool reconcile, bool json)
    {
        var request = new ReleaseObserveRequest(version, repository, by, qualified, limitations, signing, cancel, product, provider)
        {
            Withdrawal = withdrawal,
            PreviewRecovery = preview,
            Resume = resume,
            Reconcile = reconcile,
        };
        if (device is null || context.BorrowedApi is not null) return context.WithApi(root, Read, readOnly: preview);
        if (context.UseEmbedded) return context.Fail("Leave embedded mode to open the exact release approval through the signed local daemon connection.");
        return context.WithDaemon(root, "the exact release approval", client =>
        {
            if (DeviceRequestSigner.Find(device) is not { } signer)
                return context.Fail("This machine does not hold that device. Use the addressed operator's admitted device on the runtime's desktop.");
            using var signed = new VericairnClient(client.Endpoint, signer);
            return Read(signed);
        }, localOnly: true);

        int Read(IEstateApi api) => ReleaseOutput.Write(context, api.ReleaseObserve(request), json, version, by, product);
    }
}
