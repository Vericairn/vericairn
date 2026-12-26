// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Providers.GitHub;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Providers;
using Vericairn.Runtime.Service;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class ReleaseProviderInventoryTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GitHubReleaseInventoryRequiresAnExplicitProtectedRef(bool json)
    {
        using var estate = new TestEstate(3);
        using var api = EstateService.Open(estate.Root);
        api.Providers = new ProviderRegistry();
        api.Providers.Register(new GitHubReleaseProvider());

        string[] command = ["--estate", estate.Root, "release", "providers"];
        CliHarness.Outcome result = CliHarness.RunWithApi(api, null, json ? ["--json", .. command] : command);
        Assert.Equal(0, result.Code);
        if (json)
        {
            JsonElement github = Assert.Single(result.Json.EnumerateArray(), row =>
                row.GetProperty("provider").GetString() == GitHubReleaseProvider.ProviderId);
            JsonElement reference = Assert.Single(github.GetProperty("settings").EnumerateArray(), setting =>
                setting.GetProperty("name").GetString() == "ref");
            Assert.True(reference.GetProperty("required").GetBoolean());
            Assert.Equal(JsonValueKind.Null, reference.GetProperty("default").ValueKind);
            Assert.Contains("protected refs/tags/", reference.GetProperty("summary").GetString(), StringComparison.Ordinal);
        }
        else
        {
            string reference = Assert.Single(result.Out.Split('\n'), line => line.TrimStart().StartsWith("ref ", StringComparison.Ordinal));
            Assert.Contains("required", reference, StringComparison.Ordinal);
            Assert.Contains("protected refs/tags/", reference, StringComparison.Ordinal);
            Assert.DoesNotContain("default main", reference, StringComparison.Ordinal);
        }
    }
}
