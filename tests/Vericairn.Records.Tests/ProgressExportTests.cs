// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Vericairn.Records.Estate;

namespace Vericairn.Records.Tests;

public sealed class ProgressExportTests
{
    [Theory]
    [InlineData("=IF(1,\"one\",\"two\")", "\"'=IF(1,\"\"one\"\",\"\"two\"\")\"")]
    [InlineData("+1", "\"'+1\"")]
    [InlineData("-1", "\"'-1\"")]
    [InlineData("@SUM(1)", "\"'@SUM(1)\"")]
    [InlineData("\t=1", "\"'\t=1\"")]
    [InlineData("\r=1", "\"'\r=1\"")]
    public void FormulaLeadingCellsAreEscapedAsTextInCsv(string text, string csvCell)
    {
        JsonElement progress = JsonSerializer.SerializeToElement(new { attention = new[] { new { kind = "work", text } } });

        string csv = ProgressExport.Render(progress, ["attention"], "csv");
        Assert.Equal("kind,text,record,recordType,hash,subject,state,asOf,command,target\r\n"
            + $"work,{csvCell},,,,,,,,\r\n", csv);

        using JsonDocument json = JsonDocument.Parse(ProgressExport.Render(progress, ["attention"], "json"));
        Assert.Equal(text, json.RootElement.GetProperty("attention")[0].GetProperty("text").GetString());
    }
}
