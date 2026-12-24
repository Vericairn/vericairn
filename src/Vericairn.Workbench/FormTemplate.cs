// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia.Controls;
using Avalonia.Controls.Templates;
using Avalonia.Markup.Xaml.Templates;
using Avalonia.Metadata;

namespace Vericairn.Workbench;

/// <summary>
/// From 0.9.7 (FIX-254), the view of a page whose form a person fills in and sends. Avalonia's own data template hands the controls of one
/// page to the next page of its kind, and a control that is handed over writes the first page's choice into the second one's form. This
/// one builds new controls for every page, so what they write is what the person did on that page.
/// </summary>
public sealed class FormTemplate : ITypedDataTemplate
{
    /// <summary>The kind of page.</summary>
    [DataType]
    public Type? DataType { get; set; }

    /// <summary>The view.</summary>
    [Content]
    [TemplateContent]
    public object? Content { get; set; }

    /// <inheritdoc />
    public bool Match(object? data) => DataType?.IsInstanceOfType(data) == true;

    /// <inheritdoc />
    public Control? Build(object? param) => TemplateContent.Load(Content)?.Result;
}
