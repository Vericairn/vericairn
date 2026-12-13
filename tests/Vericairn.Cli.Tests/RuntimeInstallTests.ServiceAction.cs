// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine.Parsing;
using System.Diagnostics;
using System.Text;
using Vericairn.Daemon;
using Vericairn.Protocol;
using Vericairn.Records.Signing;

namespace Vericairn.Cli.Tests;

public sealed partial class RuntimeInstallTests
{
    internal sealed class ServiceAction : IDisposable
    {
        private readonly CancellationTokenSource stop;
        private readonly Task<int> serving;
        private readonly StringWriter error = new();
        private readonly StartupOutput output = new();

        private ServiceAction(ServicePlan plan, string unitContent, string scratch, CancellationToken cancellationToken,
            Func<DaemonEndpoint, CancellationToken, Task<HealthResponse?>>? hostProbe = null, Func<DaemonEndpoint, HealthResponse?>? cliProbe = null)
        {
            // A different inherited home exercises the service definition's environment or encoded Windows argument.
            ProcessStartInfo action = RuntimeServiceHomeTests.ReadService(plan with { UnitContent = unitContent }, Path.Combine(scratch, "inherited-home"));
            Assert.Equal("vericairn", action.FileName);
            string[] arguments = action.ArgumentList.Count > 0 ? action.ArgumentList.ToArray() : CommandLineParser.SplitCommandLine(action.Arguments).ToArray();
            // The fixture needs the local listener and the real host publication. It does not need a TLS certificate.
            arguments = [.. arguments, "--no-loopback"];
            var listener = new RelayListener(Path.Combine(scratch, "unused-local-socket"));
            var options = new DaemonOptions { LocalTransport = (listener.EndPoint, listener), ProbeLocalOwner = hostProbe };
            stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            var serveContext = new CommandContext(output, error, stop.Token);
            var serve = new DaemonLifecycle(serveContext, cliProbe, options);
            string? home = Environment.GetEnvironmentVariable(VericairnHome.EnvironmentVariable);
            serving = Task.Run(() =>
            {
                Environment.SetEnvironmentVariable(VericairnHome.EnvironmentVariable, action.Environment[VericairnHome.EnvironmentVariable]);
                try
                {
                    return Invoke(serveContext, new RuntimeServeCommand(serveContext, serve), arguments);
                }
                finally
                {
                    Environment.SetEnvironmentVariable(VericairnHome.EnvironmentVariable, home);
                }
            });
        }

        internal DaemonEndpoint Endpoint { get; private set; } = null!;

        internal static ServiceAction Start(ServicePlan plan, string unitContent, string scratch, CancellationToken cancellationToken)
        {
            var action = new ServiceAction(plan, unitContent, scratch, cancellationToken);
            try
            {
                Task first = action.FirstResult(cancellationToken);
                if (first == action.serving)
                {
                    int code = action.serving.GetAwaiter().GetResult();
                    Assert.Fail($"runtime serve exited {code} before publishing its endpoint. {action.error}");
                }

                string root = action.output.Ready.Task.GetAwaiter().GetResult();
                action.Endpoint = Assert.IsType<DaemonEndpoint>(DaemonHost.Discover(root));
                Assert.Equal(plan.VericairnHome, action.Endpoint.VericairnHome);
                return action;
            }
            catch (Exception startupFailure)
            {
                try
                {
                    action.Stop(requireClean: false);
                }
                catch (Exception stopFailure)
                {
                    if (!ReferenceEquals(startupFailure, stopFailure))
                        throw new AggregateException("The fixture runtime failed during startup and shutdown.", startupFailure, stopFailure);
                }

                throw;
            }
        }

        internal static string Refuse(ServicePlan plan, string scratch, Func<DaemonEndpoint, CancellationToken, Task<HealthResponse?>> hostProbe,
            Func<DaemonEndpoint, HealthResponse?>? cliProbe = null)
        {
            CancellationToken cancellationToken = TestContext.Current.CancellationToken;
            var action = new ServiceAction(plan, plan.UnitContent, scratch, cancellationToken, hostProbe, cliProbe);
            try
            {
                Assert.Same(action.serving, action.FirstResult(cancellationToken));
                Assert.Equal(CommandContext.Failed, action.serving.GetAwaiter().GetResult());
                return action.error.ToString();
            }
            finally
            {
                action.Stop(requireClean: false);
            }
        }

        private Task FirstResult(CancellationToken cancellationToken) => Task.WhenAny(output.Ready.Task, serving)
            .WaitAsync(TestTiming.HangTimeout, cancellationToken).GetAwaiter().GetResult();

        public void Dispose() => Stop(requireClean: true);

        private void Stop(bool requireClean)
        {
            try
            {
                stop.Cancel();
                int code = serving.WaitAsync(TestTiming.HangTimeout).GetAwaiter().GetResult();
                if (requireClean)
                    Assert.True(code == CommandContext.Clean, error.ToString());
            }
            finally
            {
                stop.Dispose();
                output.Dispose();
                error.Dispose();
            }
        }

        private sealed class StartupOutput : TextWriter
        {
            internal TaskCompletionSource<string> Ready { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

            public override Encoding Encoding => Encoding.UTF8;

            public override void WriteLine(string? value)
            {
                const string Marker = " serving ";
                if (value is null || !value.StartsWith("vericairnd ", StringComparison.Ordinal))
                    return;

                int index = value.IndexOf(Marker, StringComparison.Ordinal);
                if (index >= 0)
                    Ready.TrySetResult(value[(index + Marker.Length)..]);
            }
        }
    }
}
