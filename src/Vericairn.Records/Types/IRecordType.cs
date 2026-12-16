// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Vericairn.Records.Estate;
using Vericairn.Records.Model;

namespace Vericairn.Records.Types;

/// <summary>Documentation of one body field, printed by <c>vericairn records describe</c>.</summary>
/// <param name="Name">Field name.</param>
/// <param name="Kind">Value kind in plain words.</param>
/// <param name="Required">Whether the field is required (in the formats that have it).</param>
/// <param name="Description">What the field means.</param>
/// <param name="SinceFormat">The record format that introduced the field; records of older formats never carry it.</param>
public sealed record FieldDescription(string Name, string Kind, bool Required, string Description, long SinceFormat = RecordFormats.First)
{
    /// <summary>
    /// From 0.9.4 (DOCS-46), for an array: whether it may be empty; null for any other kind. An item is never an empty string.
    /// </summary>
    public bool? EmptyAllowed { get; init; }

    /// <summary>From 0.9.4 (DOCS-46): the value's limits in words, such as "1 to 4,000 characters"; null when none applies.</summary>
    public string? Limits { get; init; }

    /// <summary>
    /// From 0.9.4 (DOCS-46), for an object of fixed members or an array of such objects: each member, described from the rules its
    /// validator reads it by; empty for any other field.
    /// </summary>
    public IReadOnlyList<FieldDescription> Members { get; init; } = [];
}

/// <summary>Field kinds shown with the form a value takes.</summary>
internal static class FieldKinds
{
    /// <summary>A whole-second UTC time; records describe and the record reference show its form with the kind.</summary>
    internal const string Timestamp = "timestamp (" + RecordParser.TimestampForm + ")";
}

/// <summary>A record type: its name, documentation, and body rules.</summary>
public interface IRecordType
{
    /// <summary>Kebab-case type name.</summary>
    string Name { get; }

    /// <summary>One-sentence meaning.</summary>
    string Summary { get; }

    /// <summary>Required subject type, or null when the type has no subject.</summary>
    string? SubjectType { get; }

    /// <summary>Whether a subject must be pinned to an exact hash.</summary>
    bool SubjectHashRequired { get; }

    /// <summary>Body field documentation.</summary>
    IReadOnlyList<FieldDescription> Fields { get; }

    /// <summary>The record format that introduced the type; a record of an older format cannot be of this type.</summary>
    long SinceFormat => RecordFormats.First;

    /// <summary>Validates the body and the record's relationships.</summary>
    void Validate(ValidationContext context);
}

/// <summary>Everything a type validator can see.</summary>
public sealed class ValidationContext
{
    /// <summary>Creates a context.</summary>
    public ValidationContext(EstateModel model, RecordEnvelope record, FindingList findings)
        : this(model, record, findings, findings)
    {
    }

    internal ValidationContext(EstateModel model, RecordEnvelope record, FindingList findings, FindingList bodyFindings)
    {
        Model = model ?? throw new ArgumentNullException(nameof(model));
        Record = record ?? throw new ArgumentNullException(nameof(record));
        Findings = findings ?? throw new ArgumentNullException(nameof(findings));
        BodyFindings = bodyFindings;
        Body = new BodyReader(record.Body, record.ExpectedPath + "#body", bodyFindings, record.Format, findings);
    }

    /// <summary>The record format the record under validation states; its rules are the ones that apply.</summary>
    public long Format => Record.Format;

    /// <summary>The whole estate.</summary>
    public EstateModel Model { get; }

    /// <summary>The record under validation.</summary>
    public RecordEnvelope Record { get; }

    /// <summary>Where findings go.</summary>
    public FindingList Findings { get; }

    // The full judgment receives both sets of findings in order. Draft preflight collects this set alone.
    internal FindingList BodyFindings { get; }

    internal bool CheckingBody => !ReferenceEquals(BodyFindings, Findings);

    // Local cut evidence is available to the runtime's duplicate-outcome check. Other type checks still read the portable record.
    internal Func<EstateModel, RecordEnvelope, RecordEnvelope, bool>? VerifyRequestClosure { get; init; }

    /// <summary>Reader over the body.</summary>
    public BodyReader Body { get; }

    /// <summary>Repository-relative location of the record.</summary>
    public string Location => Record.ExpectedPath;

    /// <summary>Finds any record by id.</summary>
    public RecordEnvelope? Find(string? id) => id is not null && Model.ById.TryGetValue(id, out RecordEnvelope? record) ? record : null;

    /// <summary>Finds a current (not superseded) record of a type.</summary>
    public RecordEnvelope? FindCurrent(string? id, string type)
    {
        RecordEnvelope? record = Find(id);
        return record is not null && record.Type == type && Model.IsCurrent(record) ? record : null;
    }

    /// <summary>The principal record currently describing a principal id.</summary>
    public RecordEnvelope? Principal(string? id) => Model.CurrentPrincipal(id);

    /// <summary>
    /// True when the principal held the role at this record's place: as it stood at the record's time in an estate that has adopted
    /// history checkpoints (<see cref="EstateModel.HasRoleAt"/>), as it is now in any other estate.
    /// </summary>
    public bool HasRole(string? principalId, string role) => Model.HasRoleAt(principalId, role, Record);

    /// <summary>
    /// True when a grant gave the principal the scope at this record's place and had not expired when it was authored: in an estate that
    /// has adopted history checkpoints, each grant as it stood then, bounded by closings (<see cref="EstateModel.HasScopeAt"/>).
    /// </summary>
    public bool HasScope(string? principalId, string scope) => Model.HasScopeAt(principalId, scope, Record);

    /// <summary>Checks that a body field references an existing record of the expected type; returns the record.</summary>
    public RecordEnvelope? RequireReference(string field, string? id, string expectedType)
    {
        if (id is null)
        {
            return null;
        }

        RecordEnvelope? target = Find(id);
        if (target is null)
        {
            Findings.Error("body.reference", $"{Location}#body.{field}", $"'{field}' references {id}, which does not exist in this estate.");
            return null;
        }

        if (target.Type != expectedType)
        {
            Findings.Error("body.reference", $"{Location}#body.{field}", $"'{field}' must reference a {expectedType} record, not a {target.Type}.");
            return null;
        }

        if (!Model.Counts(target))
        {
            Findings.Error("record.reference-not-counting", $"{Location}#body.{field}", $"'{field}' references {id}, which does not count: it is kept as evidence and grants nothing, so nothing can rest on it.");
            return null;
        }

        return target;
    }

    /// <summary>Adds an error whose rule needs the estate's records or the record's signatures.</summary>
    public void Error(string code, string message) => Findings.Error(code, Location, message);

    /// <summary>Adds an error whose rule reads only the record's own content.</summary>
    internal void BodyError(string code, string message) => BodyFindings.Error(code, Location, message);

    /// <summary>Adds a warning about the record as a whole.</summary>
    public void Warning(string code, string message) => Findings.Warning(code, Location, message);
}
