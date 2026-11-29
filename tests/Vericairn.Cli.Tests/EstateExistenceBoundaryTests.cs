// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Tests;

namespace Vericairn.Cli.Tests;

[Collection("cli")]
public sealed class EstateExistenceBoundaryTests
{
    [Theory]
    [InlineData("check")]
    [InlineData("status")]
    public void RetirementChecksRefuseLinksEvenInIgnoredDirectories(string operation)
    {
        using var estate = new TestEstate();
        string outside = CliHarness.TempDirectory("retirement-outside");
        string link = Path.Combine(estate.Root, ".vericairn", "l");
        bool linked = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            File.WriteAllText(Path.Combine(outside, "present.txt"), "Fixture content.");
            estate.Add("retirement", estate.BuilderId, """{"path":".vericairn/l/present.txt","reason":"Fixture.","condition":"After review.","retiredAt":"2026-10-13T12:00:00Z"}""");
            estate.Add("retirement", estate.BuilderId, """{"path":".vericairn/l/absent.txt","reason":"Fixture.","condition":"After review.","retiredAt":"2026-10-13T12:00:00Z"}""");
            EstateLinkJourneyTests.CreateDirectoryLink(link, outside);
            linked = true;

            string[] command = operation == "check" ? ["estate", "check"] : ["status"];
            CliHarness.Outcome refused = CliHarness.Run(["--estate", estate.Root, "--json", .. command]);
            Assert.Equal(2, refused.Code);
            Assert.Empty(refused.Out);
            Assert.Contains("error: Refusing estate path \".vericairn/l\": symbolic links and reparse points are not permitted.",
                refused.Err.Split('\n'));
            Assert.DoesNotContain(outside, refused.Err, StringComparison.Ordinal);
            Assert.DoesNotContain("present.txt", refused.Err, StringComparison.Ordinal);
            Assert.DoesNotContain("absent.txt", refused.Err, StringComparison.Ordinal);
        }
        finally
        {
            if (linked) Directory.Delete(link);
            CliHarness.Delete(outside);
        }
    }
}
