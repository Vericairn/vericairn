// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Globalization;
using System.Text.Json;
using Microsoft.Testing.Platform.Builder;
using Microsoft.Testing.Platform.Extensions;
using Microsoft.Testing.Platform.Extensions.Messages;

namespace Vericairn.TestSupport;

internal static class CiTestActivity
{
    public static void AddExtensions(ITestApplicationBuilder builder, string[] arguments)
    {
        if (Environment.GetEnvironmentVariable("VERICAIRN_CI_TEST_ACTIVITY") is not { Length: > 0 } directory)
        {
            return;
        }

        var path = Path.Combine(directory, Environment.ProcessId.ToString(CultureInfo.InvariantCulture) + ".jsonl");
        File.WriteAllText(path, string.Empty);
        builder.TestHost.AddDataConsumer(_ => new ActivityConsumer(path));
    }

    // Keep the event write on the publishing path even if the test host's thread pool stops servicing work.
#pragma warning disable TPEXP
    private sealed class ActivityConsumer(string path) : IDataConsumer, IBlockingDataConsumer
#pragma warning restore TPEXP
    {
        public string Uid => nameof(CiTestActivity);
        public string Version => "1";
        public string DisplayName => "CI test activity";
        public string Description => "Records test starts and finishes for the CI watchdog.";
        public Type[] DataTypesConsumed { get; } = [typeof(TestNodeUpdateMessage)];

        public Task<bool> IsEnabledAsync() => Task.FromResult(true);

        public Task ConsumeAsync(IDataProducer dataProducer, IData value, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var update = (TestNodeUpdateMessage)value;
            var test = update.TestNode;
            // The xUnit adapter can use a single case UID across the rows of a delayed theory.
            var id = test.Uid.Value + ":" + test.DisplayName;

            var record = test.Properties.SingleOrDefault<TestNodeStateProperty>() switch
            {
                InProgressTestNodeStateProperty => JsonSerializer.Serialize(new
                {
                    @event = "start",
                    id,
                    name = test.DisplayName,
                    startedUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                }),
                TestNodeStateProperty and not DiscoveredTestNodeStateProperty => JsonSerializer.Serialize(new
                {
                    @event = "finish",
                    id,
                }),
                _ => null,
            };
            if (record is not null)
            {
                File.AppendAllText(path, record + "\n");
            }

            return Task.CompletedTask;
        }
    }
}
