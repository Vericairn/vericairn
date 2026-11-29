// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Tests;
using Vericairn.Runtime.Service;

namespace Vericairn.Runtime.Tests;

[Collection("home")]
public sealed class EstateRecordWriteBoundaryTests
{
    [Theory]
    [InlineData("objects")]
    [InlineData("estate/extra")]
    public void RecordWritesContinueBesideAnUnusedExternalLink(string location)
    {
        using var estate = new TestEstate(3);
        using EstateService service = EstateService.Open(estate.Root);
        string device = RunEstate.Ok(service.DeviceCreate(new DeviceCreateRequest(estate.OperatorId, "Operator's laptop", "file"))).Id;
        RunEstate.Ok(service.DeviceAdmit(new AdmitRequest(device, estate.OperatorId, "The first authority.")));

        DirectoryInfo outside = Directory.CreateTempSubdirectory("vericairn-write-boundary-");
        string entry = Path.Combine(outside.FullName, "external-entry.txt");
        string link = Path.Combine(estate.Root, location);
        string archive = Path.Combine(outside.FullName, "export.zip");
        try
        {
            File.WriteAllText(entry, "External fixture contents.");
            Directory.CreateDirectory(Path.GetDirectoryName(link)!);
            EstateExportTests.DirectoryLink(link, outside.FullName);

            RecordWritten written = RunEstate.Ok(service.NewRecord(new NewRecordRequest("work-order", estate.OperatorId, RunEstate.Json("""
                {"key":"W-1","kind":"ordinary","title":"Write a record","intent":"Exercise record admission.","scope":["records"],"exitQuestion":"Was the record written?","inputs":[],"deliverables":["record"]}
                """))));
            Assert.True(File.Exists(Path.Combine(estate.Root, written.Path)));

            string message = $"Refusing estate path \"{location}\": symbolic links and reparse points are not permitted.";
            Assert.Equal(message, Assert.Throws<EstatePathRefusedException>(() => service.Check()).Message);
            Assert.Equal(message, Assert.Throws<EstatePathRefusedException>(() => service.Status()).Message);
            (ExportResponse? exported, Problem? problem) = service.Export(new ExportRequest(archive));
            Assert.Null(exported);
            Assert.NotNull(problem);
            Assert.Equal("refused", problem.Code);
            Assert.Equal(message, problem.Message);
            Assert.Equal(entry, Assert.Single(Directory.EnumerateFileSystemEntries(outside.FullName)));
            Assert.Equal("External fixture contents.", File.ReadAllText(entry));
        }
        finally
        {
            if (new DirectoryInfo(link).LinkTarget is not null) Directory.Delete(link);
            outside.Delete(recursive: true);
        }
    }
}
