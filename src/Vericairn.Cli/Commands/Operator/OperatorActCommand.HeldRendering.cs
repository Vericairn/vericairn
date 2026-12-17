// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Protocol;
using Vericairn.Records.Canonical;
using Vericairn.Sdk;

namespace Vericairn.Cli;

internal sealed partial class OperatorActCommand
{
    private static int ReadHeldRendering(CommandContext context, string root, string? by, string request, string device, bool json)
    {
        if (context.UseEmbedded) return context.Fail("Leave embedded mode to read the complete held rendering through the signed local daemon connection.");
        if (context.BorrowedApi is not null) return context.WithApi(root, Read, readOnly: true);
        return context.WithDaemon(root, "the complete held review", client =>
        {
            if (DeviceRequestSigner.Find(device) is not { } signer)
                return context.Fail("This machine does not hold the selected device. Use the addressed operator's admitted device on the runtime's desktop.");
            using var signed = new VericairnClient(client.Endpoint, signer);
            return Read(signed);
        }, localOnly: true);

        int Read(IEstateApi api)
        {
            OperatorActListResponse response = api.OperatorHeldReviewAsync(by, request, complete: true,
                context.CancellationToken).GetAwaiter().GetResult();
            if (response is not { Ok: true, ExactReview: { } review })
            {
                Problem problem = response.Problem ?? new("refused", "The runtime did not return the complete held review.", []);
                if (json) context.Output.WriteLine(JsonSerializer.Serialize(new { problem }, ProtocolJson.Options));
                else CommandContext.WriteRuntime(context.Error, problem.Message);
                return CommandContext.HasErrors;
            }

            if (json) context.Output.WriteLine(JsonSerializer.Serialize(review, ProtocolJson.Options));
            else
            {
                context.Error.WriteLine($"Rendering {review.Hash} for request {review.Request.Id} and operation {review.Effect.Id}.");
                context.Output.Write(CutRenderingJson.Serialize(review.Rendering));
            }
            return CommandContext.Clean;
        }
    }
}
