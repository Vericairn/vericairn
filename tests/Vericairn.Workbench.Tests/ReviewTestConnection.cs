// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Reflection;
using System.Runtime.ExceptionServices;
using Vericairn.Protocol;
using Vericairn.Runtime.Service;

namespace Vericairn.Workbench.Tests;

/// <summary>The in-process runtime with a seam for holding an individual answer or substituting a failed reply.</summary>
internal sealed class ReviewTestConnection : IEstateConnection
{
    internal ReviewTestConnection(string root)
    {
        Root = root;
        Service = EstateService.Open(root);
        Api = DispatchProxy.Create<IEstateApi, ReviewTestApi>();
        StandIn.Service = Service;
    }

    internal EstateService Service { get; }
    private ReviewTestApi StandIn => (ReviewTestApi)Api;
    internal Func<string, object?[], Func<object?>, object?>? Intercept
    {
        get => StandIn.Intercept;
        set => StandIn.Intercept = value;
    }

    public string Root { get; }
    public IEstateApi Api { get; }
    public string Mode => "daemon";
    public string Where => "in-process review test service";
    public void Refresh() { }
    public void Dispose() => Service.Dispose();
}

[System.Diagnostics.CodeAnalysis.SuppressMessage("Performance", "CA1852", Justification = "DispatchProxy generates a subclass at runtime.")]
public class ReviewTestApi : DispatchProxy
{
    internal EstateService Service { get; set; } = null!;
    internal Func<string, object?[], Func<object?>, object?>? Intercept { get; set; }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        object? Call()
        {
            try { return targetMethod!.Invoke(Service, args); }
            catch (TargetInvocationException exception) when (exception.InnerException is not null)
            {
                ExceptionDispatchInfo.Capture(exception.InnerException).Throw();
                throw;
            }
        }

        return Intercept is { } intercept ? intercept(targetMethod!.Name, args ?? [], Call) : Call();
    }
}
