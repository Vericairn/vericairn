// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Vericairn.Protocol;
using Vericairn.Runtime.Service;

namespace Vericairn.Workbench.Tests;

/// <summary>
/// An estate with a result to review, its review page and composers in the window, and what a person does with them. The rows over these
/// pages are two classes of about the same time, so that two shares can run them side by side.
/// </summary>
public abstract class ReviewPages(HeadlessFixture fixture)
{
    private protected readonly HeadlessFixture fixture = fixture;

    private protected const string Order = """{"key":"W-1","kind":"ordinary","title":"Prepare the reading copy","intent":"Prepare a copy for review.","scope":["manuscript"],"exitQuestion":"Is it ready to read?","inputs":[],"deliverables":["reading copy"]}""";
    private protected const string Brief = """{"outcome":"A reading copy.","sources":[],"permittedChanges":["the manuscript"],"prohibitedEffects":["no publication"],"workspace":["example repository"],"limits":[],"expectedOutputs":["reading copy"],"reviewCriteria":["the chapters are complete"],"recovery":"Record the missing sections before stopping."}""";
    private protected const string Complete = """{"outcome":"completed","summary":"The reading copy is ready.","outputs":[],"evidence":[],"checks":[{"name":"completeness","outcome":"passed","summary":"All chapters are present."}],"limitations":[],"unresolvedEffects":[],"nextStep":"none"}""";
    private protected const string ReviewDraft = "Chapter two is missing its closing paragraph.";
    private protected const string ReviewFindings = "error: the closing paragraph is missing";
    private protected const string AcceptanceDraft = "Accepted for the next reading.";
    private protected const string SecondReview = "Read the revised copy.";
    private protected const string AnotherOrder = "W-2";
    private protected const string TwoFindings = "error: the closing paragraph is missing\nwarning: the page numbers restart";
    private protected static readonly string[] AssignmentFields =
        ["Outcome", "Permitted changes", "Prohibited effects", "Workspace", "Limits", "Expected outputs", "Review criteria", "Recovery", "Note"];

    public static TheoryData<string, int, int> ReceiptForms => new()
    {
        { "review", 1200, 800 }, { "review", 720, 480 },
        { "acceptance", 1200, 800 }, { "acceptance", 720, 480 },
        { "assignment", 1200, 800 }, { "assignment", 720, 480 },
    };

    private protected static CancellationToken Token => TestContext.Current.CancellationToken;

    private protected static ShellViewModel NewShell(Func<string, IEstateConnection> connect, string person) =>
        new(connect, new FakeRuntimeManager(), new Preferences(Seed.Temp("wb-review-tab-prefs"))) { ActingOverride = person };

    private protected sealed record Estate(string Root, string Operator, string Contributor, string Reviewer, string Result);

    private protected static Estate SeedEstate(bool addDevices = false, string profile = "repository-synced")
    {
        string root = Seed.Temp("wb-review-tab");
        string scratch = Seed.Temp("wb-review-tab-seed");
        string op = Seed.Init(root, profile: profile);
        string contributor = Seed.Admit(root, op, scratch, "Contributor One", "agent", "contributor");
        string reviewer = Seed.Admit(root, op, scratch, "Reviewer One", "agent", "reviewer");
        if (addDevices)
        {
            AddDevice(root, op, op, "Operator device");
            AddDevice(root, op, reviewer, "Reviewer device");
        }

        using EstateService api = EstateService.Open(root);
        WriteOutcome order = api.NewRecord(new("work-order", op, Seed.Json(Order)));
        Assert.True(order.Ok, order.Problem?.Message);
        return new Estate(root, op, contributor, reviewer, AddResult(api, op, contributor));
    }

    private protected static string AddResult(EstateService api, string op, string contributor, string? id = null)
    {
        WriteOutcome assignment = api.Assign(new("W-1", contributor, op, Seed.Json(Brief)));
        Assert.True(assignment.Ok, assignment.Problem?.Message);
        WriteOutcome attempt = api.Attempt(new(assignment.Written!.Id, contributor, "the reading copy", "Read through the manuscript."));
        Assert.True(attempt.Ok, attempt.Problem?.Message);
        WriteOutcome result = api.NewRecord(new("result", contributor, Seed.Json(Complete),
            $"attempt:{attempt.Written!.Id}:{attempt.Written.Hash}", Id: id));
        Assert.True(result.Ok, result.Problem?.Message);
        return result.Written!.Id;
    }

    private protected static void AddDevice(string root, string op, string principal, string name)
    {
        string id = Seed.Id(Seed.Cli("--estate", root, "--json", "devices", "create", "--principal", principal, "--name", name, "--custody", "file"));
        Seed.Cli("--estate", root, "--json", "devices", "admit", id, "--by", op, "--note", "A Workbench test device.");
    }

    private protected static string AddReviewByReviewer(Estate estate, string subject, string summary = "Read the first copy.")
    {
        using var service = EstateService.Open(estate.Root);
        RecordResponse record = Assert.IsType<RecordResponse>(service.Record(subject));
        WriteOutcome review = service.NewRecord(new("review", estate.Reviewer,
            Seed.Json($$"""{"independence":"independent-agent","outcome":"pass","summary":"{{summary}}","findings":[]}"""),
            $"{record.Type}:{record.Id}:{record.Hash}"));
        Assert.True(review.Ok, review.Problem?.Message);
        return review.Written!.Id;
    }

    private protected static void AddOrder(Estate estate, string key)
    {
        using var service = EstateService.Open(estate.Root);
        WriteOutcome order = service.NewRecord(new("work-order", estate.Operator, Seed.Json(Order.Replace("W-1", key, StringComparison.Ordinal))));
        Assert.True(order.Ok, order.Problem?.Message);
    }

    private protected Task<MainWindow> ShowTargetWindowAsync(ShellViewModel shell, int width, int height, bool dark) =>
        fixture.Ui(() =>
        {
            ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
            var window = new MainWindow(shell) { Width = width, Height = height, RequestedThemeVariant = theme };
            window.Show();
            window.UpdateLayout();
            Assert.Equal(new Size(width, height), window.ClientSize);
            Assert.Equal(theme, window.ActualThemeVariant);
            return window;
        });

    private protected Task<MainWindow> ShowReconnectWindowAsync(ShellViewModel shell, int width, int height, bool dark) =>
        fixture.Ui(() =>
        {
            shell.SelectedRegion = shell.Regions.First(region => region.Name == "Work");
            ThemeVariant theme = dark ? ThemeVariant.Dark : ThemeVariant.Light;
            var window = new MainWindow(shell) { Width = width, Height = height, RequestedThemeVariant = theme };
            window.Show();
            window.UpdateLayout();
            Assert.Equal(new Size(width, height), window.ClientSize);
            Assert.Equal(theme, window.ActualThemeVariant);
            return window;
        });

    private protected static void FillReview(ReviewWorkspace page) =>
        (page.ReviewSummary, page.ReviewOutcome, page.ReviewFindings, page.AcceptanceStatement) =
        (ReviewDraft, "fail", ReviewFindings, AcceptanceDraft);

    private protected static void FillComposer(AssignmentComposer page, string contributor)
    {
        page.Contributor = page.Contributors.Single(row => row.Id == contributor);
        page.Outcome = "A complete reading copy.";
        page.PermittedChanges = "the manuscript";
        page.ProhibitedEffects = "no publication";
        page.Workspace = "example repository";
        page.Limits = "one reading session";
        page.ExpectedOutputs = "reading copy";
        page.ReviewCriteria = "the chapters are complete";
        page.Recovery = "Record what remains.";
        page.Note = "Start with chapter two.";
    }

    private protected static async Task RefreshFromKeyboardAsync(MainWindow window, ShellViewModel shell)
    {
        window.KeyPress(Key.F5, RawInputModifiers.None, PhysicalKey.F5, null);
        await shell.PendingOperation.WaitAsync(TestTiming.HangTimeout, Token);
    }

    private protected static async Task<WriteOutcome> StoreThenLoseReplyAsync(Task<WriteOutcome> write)
    {
        WriteOutcome result = await write;
        Assert.True(result.Ok, result.Problem?.Message);
        throw new ClientTimeoutException(outcomeUnknown: true);
    }

    private protected async Task WithReceiptFormAsync(string form, int width, int height,
        Func<Estate, ShellViewModel, MainWindow, Document, Task> check)
    {
        Estate estate = SeedEstate(addDevices: true);
        if (form == "acceptance")
        {
            using var service = EstateService.Open(estate.Root);
            RecordResponse subject = Assert.IsType<RecordResponse>(service.Record(estate.Result));
            foreach (string summary in new[] { "Read the first copy.", SecondReview })
            {
                WriteOutcome review = service.NewRecord(new("review", estate.Reviewer,
                    Seed.Json($$"""{"independence":"independent-agent","outcome":"pass","summary":"{{summary}}","findings":[]}"""),
                    $"result:{subject.Id}:{subject.Hash}"));
                Assert.True(review.Ok, review.Problem?.Message);
            }
        }

        using var shell = NewShell(root => new ReviewTestConnection(root), estate.Operator);
        await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
        MainWindow window = await ShowTargetWindowAsync(shell, width, height, dark: width < 1000);
        try
        {
            Document page = await OpenReceiptFormAsync(estate, shell, form);
            await check(estate, shell, window, page);
        }
        finally { await fixture.Ui(window.Close); }
    }

    private protected Task<Document> OpenReceiptFormAsync(Estate estate, ShellViewModel shell, string form) =>
        fixture.UiAsync<Document>(async () => form == "assignment"
            ? Assert.IsType<AssignmentComposer>(await shell.OpenComposerAsync("W-1", Token))
            : Assert.IsType<ReviewWorkspace>(await shell.OpenReviewAsync(estate.Result, Token)));

    private protected async Task<string> SendFirstAsync(Estate estate, ShellViewModel shell, MainWindow window, Document page, string form)
    {
        await fixture.Ui(() =>
        {
            if (page is AssignmentComposer composer) Assert.NotEqual(estate.Contributor, composer.Contributor?.Id);
            FillFirst(estate, window, page, form);
        });
        await SendReceiptFormAsync(shell, window, page, form, pointer: true);
        string receipt = ReceiptStatus(page);
        Assert.StartsWith($"Written: {form}", receipt, StringComparison.Ordinal);
        Assert.Equal(1, StoredReceiptCount(estate, form));
        using var service = EstateService.Open(estate.Root);
        string? id = page is AssignmentComposer assignment ? assignment.WrittenId : ((ReviewWorkspace)page).WrittenId;
        RecordResponse stored = Assert.IsType<RecordResponse>(service.Record(Assert.IsType<string>(id)));
        Assert.NotEmpty(stored.Envelope.GetProperty("signatures").EnumerateArray());
        return receipt;
    }

    private protected static void FillFirst(Estate estate, MainWindow window, Document page, string form)
    {
        if (page is AssignmentComposer composer) FillComposer(composer, estate.Contributor);
        else if (page is ReviewWorkspace review && form == "review") (review.ReviewOutcome, review.ReviewFindings) = ("fail", TwoFindings);
        else if (page is ReviewWorkspace acceptance)
            acceptance.Reviews.First(review => !review.Display.EndsWith(SecondReview, StringComparison.Ordinal)).Selected = true;
        TypeReceiptField(window, form, FirstWords(form));
    }

    private protected async Task AssertUnchangedSendAsync(Estate estate, ShellViewModel shell, MainWindow window, Document page,
        string form, string receipt)
    {
        bool buttonEnabled = await fixture.Ui(() => ReceiptButton(window, page, form).IsEnabled);
        await SendReceiptFormAsync(shell, window, page, form, pointer: true);
        await SendReceiptFormAsync(shell, window, page, form, pointer: false);
        Assert.Equal(1, StoredReceiptCount(estate, form));
        Assert.Equal(receipt, ReceiptStatus(page));
        Assert.False(buttonEnabled);
    }

    private protected static void AssertEmptyReceiptForm(Document page)
    {
        if (page is AssignmentComposer assignment)
        {
            Assert.Equal((string.Empty, string.Empty, string.Empty, string.Empty, string.Empty),
                (assignment.Outcome, assignment.PermittedChanges, assignment.ProhibitedEffects, assignment.Workspace, assignment.Limits));
            Assert.Equal((string.Empty, string.Empty, string.Empty, string.Empty),
                (assignment.ExpectedOutputs, assignment.ReviewCriteria, assignment.Recovery, assignment.Note));
            Assert.Equal(assignment.Contributors[0], assignment.Contributor);
        }
        else if (page is ReviewWorkspace review)
        {
            Assert.Equal(("pass", string.Empty, string.Empty, string.Empty),
                (review.ReviewOutcome, review.ReviewSummary, review.ReviewFindings, review.AcceptanceStatement));
            Assert.All(review.Reviews, earlier => Assert.False(earlier.Selected));
        }
    }

    private protected Task SendReceiptFormAsync(ShellViewModel shell, MainWindow window, Document page, string form, bool pointer) =>
        fixture.UiAsync(async () =>
        {
            if (pointer)
            {
                Button button = ReceiptButton(window, page, form);
                button.BringIntoView();
                window.UpdateLayout();
                Point point = Assert.IsType<Point>(button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window));
                Assert.True(new Rect(window.ClientSize).Contains(point));
                window.MouseMove(point, RawInputModifiers.None);
                window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
                window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
            }
            else
            {
                Keys.Focus(window, ReceiptField(form));
                RawInputModifiers modifiers = RawInputModifiers.Control;
                if (form == "acceptance") modifiers |= RawInputModifiers.Shift;
                window.KeyPress(Key.Enter, modifiers, PhysicalKey.Enter, null);
                window.KeyRelease(Key.Enter, modifiers, PhysicalKey.Enter, null);
            }

            await shell.PendingOperation.WaitAsync(TestTiming.HangTimeout, Token);
        });

    private protected static int StoredReceiptCount(Estate estate, string form)
    {
        using var service = EstateService.Open(estate.Root);
        return service.Records(form).Count(record => record.Envelope.GetProperty("by").GetString() == estate.Operator)
            - (form == "assignment" ? 1 : 0);
    }

    private protected static Button ReceiptButton(MainWindow window, Document page, string form)
    {
        window.UpdateLayout();
        return Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<Button>(), button =>
            button.IsEffectivelyVisible && ReferenceEquals(button.DataContext, page) && Equals(button.Content, $"Send the {form}"));
    }

    private protected static void TypeReceiptField(MainWindow window, string form, string words)
    {
        string field = ReceiptField(form);
        Keys.Focus(window, field);
        TextBox box = Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<TextBox>(), box => box.IsFocused
            && AutomationProperties.GetName(box) == field);
        if (words.Length == 0) box.Text = string.Empty;
        else
        {
            box.SelectAll();
            Keys.Type(window, words, field);
        }
    }

    private protected static TextBox FieldBox(MainWindow window, string field)
    {
        window.UpdateLayout();
        return Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<TextBox>(), box =>
            box.IsEffectivelyVisible && AutomationProperties.GetName(box) == field);
    }

    private protected static void TypeAndRemoveALetter(MainWindow window, string field)
    {
        Keys.Focus(window, field);
        TextBox box = FieldBox(window, field);
        string before = box.Text ?? string.Empty;
        box.CaretIndex = before.Length;
        Keys.Type(window, "x", field);
        Assert.Equal(before + "x", box.Text);
        window.KeyPress(Key.Back, RawInputModifiers.None, PhysicalKey.Backspace, null);
        Assert.Equal(before, box.Text ?? string.Empty);
    }

    private protected static void SwitchTab(MainWindow window, ShellViewModel shell, Document page, bool click)
    {
        window.UpdateLayout();
        TabItem Header(Document of) => Assert.Single(window.DocumentTabs.GetVisualDescendants().OfType<TabItem>(), tab => ReferenceEquals(tab.DataContext, of));
        if (click)
        {
            // The strip scrolls to the selected tab after a layout pass. Let it, then scroll to the tab to click.
            Dispatcher.UIThread.RunJobs();
            TabItem tab = Header(page);
            tab.BringIntoView();
            Dispatcher.UIThread.RunJobs();
            window.UpdateLayout();
            Point point = Assert.IsType<Point>(tab.TranslatePoint(new Point(12, tab.Bounds.Height / 2), window));
            window.MouseMove(point, RawInputModifiers.None);
            window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        }
        else
        {
            Header(shell.SelectedDocument!).Focus(NavigationMethod.Tab);
            int steps = shell.Documents.IndexOf(page) - shell.Documents.IndexOf(shell.SelectedDocument!);
            for (int step = 0; step < Math.Abs(steps); step++)
            {
                if (steps < 0) window.KeyPress(Key.Left, RawInputModifiers.None, PhysicalKey.ArrowLeft, null);
                else window.KeyPress(Key.Right, RawInputModifiers.None, PhysicalKey.ArrowRight, null);
                window.UpdateLayout();
            }
        }

        window.UpdateLayout();
        Assert.Same(page, shell.SelectedDocument);
    }

    private protected static string FirstWords(string form) => form switch
    {
        "review" => ReviewDraft,
        "acceptance" => AcceptanceDraft,
        _ => "Prepare a complete reading copy.",
    };

    private protected static string ReceiptField(string form) => form switch
    {
        "review" => "Review summary",
        "acceptance" => "Acceptance statement",
        _ => "Outcome",
    };

    private protected static string ReceiptWords(Document page, string form) => page switch
    {
        AssignmentComposer assignment => assignment.Outcome,
        ReviewWorkspace review when form == "review" => review.ReviewSummary,
        ReviewWorkspace review => review.AcceptanceStatement,
        _ => throw new InvalidOperationException("Expected a form that can be sent."),
    };

    private protected static string ReceiptStatus(Document page) => page switch
    {
        AssignmentComposer assignment => assignment.Status,
        ReviewWorkspace review => review.Status,
        _ => throw new InvalidOperationException("Expected a form that can be sent."),
    };

    // What the person sees of one form, read from the controls in the window: a line for each field.
    private protected static string Shown(MainWindow window, string form)
    {
        window.UpdateLayout();
        Control[] controls = [.. window.DocumentTabs.GetVisualDescendants().OfType<Control>().Where(control => control.IsEffectivelyVisible)];
        string Chosen(string name) => Assert.Single(controls.OfType<ComboBox>(), box => AutomationProperties.GetName(box) == name).SelectedItem switch
        {
            ContributorRow row => row.Id,
            object value => value.ToString()!,
            null => "nothing",
        };
        string Words(string name) => Lines(FieldBox(window, name).Text);
        return string.Join('\n', form switch
        {
            "review" => ["outcome: " + Chosen("Review outcome"), "summary: " + Words("Review summary"),
                "findings: " + Words("Findings, one per line, prefixed error:, warning: or info:")],
            "acceptance" => ["statement: " + Words("Acceptance statement"), "basis: " + string.Join(", ", controls.OfType<CheckBox>()
                .Where(box => box.IsChecked == true).Select(box => ((ReviewRow)box.DataContext!).Id).Order(StringComparer.Ordinal))],
            _ => (string[])["contributor: " + Chosen("Contributor"), .. AssignmentFields.Select(field => field + ": " + Words(field))],
        });
    }

    // The same lines, read from the record that the page's receipt names.
    private protected static string StoredForm(Estate estate, Document page, string form)
    {
        using var service = EstateService.Open(estate.Root);
        string id = Assert.IsType<string>(page is AssignmentComposer composer ? composer.WrittenId : ((ReviewWorkspace)page).WrittenId);
        return StoredForm(Assert.IsType<RecordResponse>(service.Record(id)), form);
    }

    private protected static string StoredForm(RecordResponse record, string form)
    {
        Assert.Equal(form, record.Type);
        JsonElement body = record.Envelope.GetProperty("body");
        string Text(JsonElement from, string name) => from.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString()! : string.Empty;
        string[] All(JsonElement from, string name) => [.. from.GetProperty(name).EnumerateArray().Select(entry => entry.GetString()!)];
        if (form == "review")
            return string.Join('\n', "outcome: " + Text(body, "outcome"), "summary: " + Lines(Text(body, "summary")), "findings: "
                + string.Join(" | ", body.GetProperty("findings").EnumerateArray().Select(finding => Text(finding, "severity") + ": " + Text(finding, "summary"))));
        if (form == "acceptance")
            return string.Join('\n', "statement: " + Lines(Text(body, "statement")), "basis: " + string.Join(", ", All(body, "basis").Order(StringComparer.Ordinal)));
        JsonElement brief = body.GetProperty("brief");
        string[] lines = ["contributor: " + Text(body, "contributor"), .. AssignmentFields.Select(field => field + ": " + field switch
        {
            "Outcome" or "Recovery" => Lines(Text(brief, field.ToLowerInvariant())),
            "Note" => Lines(Text(body, "note")),
            "Permitted changes" => string.Join(" | ", All(brief, "permittedChanges")),
            "Prohibited effects" => string.Join(" | ", All(brief, "prohibitedEffects")),
            "Expected outputs" => string.Join(" | ", All(brief, "expectedOutputs")),
            "Review criteria" => string.Join(" | ", All(brief, "reviewCriteria")),
            _ => string.Join(" | ", All(brief, field.ToLowerInvariant())),
        })];
        return string.Join('\n', lines);
    }

    private protected static string Lines(string? text) =>
        string.Join(" | ", (text ?? string.Empty).Split('\n').Select(line => line.Trim()).Where(line => line.Length != 0));
}
