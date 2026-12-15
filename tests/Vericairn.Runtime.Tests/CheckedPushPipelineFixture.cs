// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Runtime.ExceptionServices;
using Vericairn.Protocol;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

// Adapter and transport tests exercise the separate checked pipeline in process. Standalone entry-point
// tests use ChangesPush, and the operator record tests exercise the authorization before this pipeline.
internal static class CheckedPushPipelineFixture
{
    private static readonly MethodInfo CheckedPush = typeof(EstateService).GetMethod("ChangesPushChecked",
        BindingFlags.Instance | BindingFlags.NonPublic) ?? throw new MissingMethodException(nameof(EstateService), "ChangesPushChecked");

    internal static Task<ChangeResponse> ExerciseCheckedPushAsync(this EstateService service, ChangesPushRequest request, CancellationToken cancellationToken) =>
        ClientOperation.RunSynchronousAsync(nameof(IEstateApi.ChangesPush), () => service.ExerciseCheckedPush(request), true, service, cancellationToken);

    internal static ChangeResponse ExerciseCheckedPush(this EstateService service, ChangesPushRequest request)
    {
        try
        {
            return (ChangeResponse)CheckedPush.Invoke(service, [request, null, null])!;
        }
        catch (TargetInvocationException error) when (error.InnerException is { } underlying)
        {
            ExceptionDispatchInfo.Capture(underlying).Throw();
            throw;
        }
    }
}
