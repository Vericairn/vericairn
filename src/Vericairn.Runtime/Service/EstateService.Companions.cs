// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Protocol;
using Vericairn.Records.Estate;
using Vericairn.Records.Model;
using Vericairn.Runtime.Reading;

namespace Vericairn.Runtime.Service;

public sealed partial class EstateService
{
    /// <summary>Installed reader coverage and exact declared destinations; no files or records are written.</summary>
    public CompanionsResponse Companions()
    {
        lock (gate)
        {
            using IDisposable pin = EstateFiles.Pin(session.Root);
            EstateModel model = session.Load();
            return RequestDeviceRefusal(model) is not null || model.Findings.HasErrors
                ? new(1, "unavailable", null, [], [], [], "The complete permitted reader basis is unavailable.")
                : CompanionReader.Coverage(McpReadView(model), ReadCompanionManifest());
        }
    }

    /// <summary>Renders only after current access and the complete source selection have been resolved.</summary>
    public CompanionResponse CompanionRender(CompanionRequest request) => ReadCompanion(request, true);

    /// <summary>Inspects the same exact source basis without invoking the generator.</summary>
    public CompanionResponse CompanionSources(CompanionRequest request) => ReadCompanion(request, false);

    private CompanionResponse ReadCompanion(CompanionRequest request, bool render)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (gate)
        {
            using IDisposable pin = EstateFiles.Pin(session.Root);
            EstateModel model = session.Load();
            if (RequestDeviceRefusal(model) is not null || model.Findings.HasErrors)
                return CompanionResponse.Unavailable("The complete permitted reader basis is unavailable.");
            if (McpActive && (request.Revision ?? request.Declaration) is { } selected
                && model.ById.TryGetValue(selected, out RecordEnvelope? record) && McpRecordProblem(model, record) is { } exposure)
                return CompanionResponse.Unavailable(exposure.Message);
            return CompanionReader.Read(McpReadView(model), request, render, ReadCompanionManifest,
                McpActive ? source => McpCompanionSource(model, source) : null);
        }
    }

    private bool McpCompanionSource(EstateModel model, DocumentSourceSnapshot source)
    {
        if (source.Kind == "record")
            return model.ById.TryGetValue(source.Identity, out RecordEnvelope? record) && McpCanServe(model, record);
        if (source.Path is not { } path) return true;
        return model.Current("document-revision").Where(revision =>
            EstateModel.BodyString(revision, "path") == path).All(revision => McpCanServe(model, revision));
    }

    private byte[] ReadCompanionManifest() => EstateFiles.ReadAllBytes(session.Root, EstateLayout.ManifestPath);

    /// <summary>Fresh comparison writes no repairs, pins, clearance, or recovery journal.</summary>
    public CompanionComparison CompanionCompare(CompanionCompareRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        lock (gate)
        {
            using IDisposable pin = EstateFiles.Pin(session.Root);
            EstateModel model = session.Load();
            return RequestDeviceRefusal(model) is not null || model.Findings.HasErrors
                ? CompanionReader.UnavailableComparison() : CompanionReader.Compare(McpReadView(model), request);
        }
    }
}
