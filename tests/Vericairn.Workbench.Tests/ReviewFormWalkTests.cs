// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Vericairn.Protocol;
using Vericairn.Runtime.Service;

namespace Vericairn.Workbench.Tests;

public sealed partial class ReviewTabTests
{
    public static TheoryData<int, int, int> Walks
    {
        get
        {
            var cases = new TheoryData<int, int, int>();
            for (int seed = 1; seed <= 12; seed++) cases.Add(seed, seed % 2 == 0 ? 720 : 1200, seed % 2 == 0 ? 480 : 800);
            return cases;
        }
    }

    /// <summary>
    /// Walks at random through what can happen to a review, an acceptance and two assignments, in the window and through its controls.
    /// After every step the open page shows what the person left on it, and Send is on only when it should be. Every stored record is
    /// what stood on the page at the press, and nothing is stored again before the person changed something.
    /// </summary>
    [Theory]
    [MemberData(nameof(Walks))]
    public async Task ARandomWalkStoresOnlyWhatStoodOnThePageAndNothingTwice(int seed, int width, int height)
    {
        Estate estate = SeedEstate(addDevices: true);
        AddOrder(estate, AnotherOrder);
        AddReviewByReviewer(estate, estate.Result);
        AddReviewByReviewer(estate, estate.Result, SecondReview);
        var walk = new FormWalk(estate, seed);
        using ShellViewModel shell = NewShell(walk.Connect, estate.Operator);
        await fixture.UiAsync(() => shell.OpenEstateAsync(estate.Root, Token));
        MainWindow window = await ShowTargetWindowAsync(shell, width, height, dark: width < 1000);
        try
        {
            await fixture.UiAsync(async () =>
            {
                try { await walk.RunAsync(shell, window, steps: 90); }
                catch (Exception error) when (error is not OperationCanceledException)
                {
                    throw new Xunit.Sdk.XunitException($"Walk {seed} stopped after:\n{string.Join('\n', walk.Log)}\n  {FormWalk.Of(shell)}\n{error}");
                }
            });
        }
        finally { await fixture.Ui(window.Close); }

        TestContext.Current.TestOutputHelper?.WriteLine($"Walk {seed}: {string.Join(", ", walk.Seen.OrderBy(seen => seen.Key, StringComparer.Ordinal).Select(seen => $"{seen.Key} {seen.Value}"))}");
        Assert.True(walk.Seen.GetValueOrDefault("stored") >= 2, string.Join('\n', walk.Log));
        Assert.True(walk.Seen.GetValueOrDefault("came back whole") + walk.Seen.GetValueOrDefault("came back empty") >= 3, string.Join('\n', walk.Log));
    }

    [SuppressMessage("Security", "CA5394", Justification = "The walk repeats from its seed; nothing here is a secret.")]
    [SuppressMessage("Design", "CA1001", Justification = "The shell opens and disposes each connection.")]
    private sealed class FormWalk(Estate estate, int seed)
    {
        private static readonly string[] Words = ["Read it once.", "Read it twice.", "The last chapter is missing.", "Ready for the reader."];

        // What the person left in each form, and whether they changed it after its last receipt. A page is one review page or one composer.
        private sealed class Page(string name, params string[] forms)
        {
            internal string Name { get; } = name;
            internal string[] Forms { get; } = forms;
            internal Dictionary<string, string> Left { get; } = [];
            internal HashSet<string> Changed { get; } = [];
            internal bool HasReceipt { get; set; }
            internal bool Unknown { get; set; }
            internal Document? Open { get; set; }
            internal bool MustReopen { get; set; }
        }

        private readonly Random random = new(seed);
        private readonly Page[] pages = [new("result", "review", "acceptance"), new("W-1", "assignment"), new(AnotherOrder, "assignment")];
        private ReviewTestConnection connection = null!;
        private Func<Task<WriteOutcome>, Task<WriteOutcome>>? reply;
        private bool alias;

        internal List<string> Log { get; } = [];
        internal Dictionary<string, int> Seen { get; } = [];

        internal IEstateConnection Connect(string root) => connection = new ReviewTestConnection(root)
        {
            Intercept = (method, _, call) => reply is { } answer && method is nameof(IEstateApi.AssignAsync) or nameof(IEstateApi.NewRecordAsync)
                ? answer((Task<WriteOutcome>)call()!) : call(),
        };

        internal static string Of(ShellViewModel shell) => $"shell {(shell.IsBusy ? "busy" : "free")}: {Lines(shell.Status)}";

        private void Count(string what) => Seen[what] = Seen.GetValueOrDefault(what) + 1;

        internal async Task RunAsync(ShellViewModel shell, MainWindow window, int steps)
        {
            if (seed % 3 == 0)
            {
                // Outside Home, a refresh opens the region's own page and so leaves the form's tab by itself.
                shell.SelectedRegion = shell.Regions.First(region => region.Name == "Work");
                await shell.PendingOperation;
            }

            foreach (Page page in pages) await OpenAsync(shell, window, page);
            Log.Add("  " + Of(shell));
            for (int step = 0; step < steps; step++)
            {
                await IdleAsync(shell);
                Page page = pages.FirstOrDefault(page => page.Open is not null && ReferenceEquals(page.Open, shell.SelectedDocument)) ?? pages[0];
                if (!ReferenceEquals(page.Open, shell.SelectedDocument)) await OpenAsync(shell, window, page);
                switch (random.Next(100))
                {
                    case < 30: Edit(window, page); break;
                    case < 52: await PressAsync(shell, window, page, step > steps - 25); break;
                    case < 66: GoToAnotherTab(shell, window); break;
                    case < 78: await OpenAsync(shell, window, pages[random.Next(pages.Length)]); break;
                    case < 83:
                        Log.Add("refresh");
                        await RefreshFromKeyboardAsync(window, shell);
                        break;
                    case < 87:
                        Log.Add("a new review arrives");
                        AddReviewByReviewer(estate, estate.Result, Words[random.Next(Words.Length)]);
                        pages[0].MustReopen = true;
                        break;
                    case < 90:
                        Log.Add("close " + page.Name);
                        shell.Close(page.Open!);
                        page.Open = null;
                        page.Left.Clear();
                        page.Changed.Clear();
                        page.HasReceipt = false;
                        await OpenAsync(shell, window, page);
                        break;
                    case < 94:
                        if (random.Next(2) == 0) alias = !alias;
                        Log.Add("reconnect" + (alias ? " through the other path" : string.Empty));
                        foreach (Page open in pages) open.MustReopen = true;
                        await shell.OpenEstateAsync(alias ? Path.Combine(Path.GetDirectoryName(estate.Root)!, ".", Path.GetFileName(estate.Root)) : estate.Root, Token);
                        break;
                    case < 97:
                        Log.Add("the runtime starts again");
                        foreach (Page open in pages) open.MustReopen = true;
                        connection.Restart();
                        break;
                    default:
                        string next = shell.ActingPrincipalId == estate.Operator ? estate.Reviewer : estate.Operator;
                        Log.Add("act as " + (next == estate.Operator ? "the operator" : "the reviewer"));
                        foreach (Page open in pages) open.MustReopen = true;
                        shell.SelectedActing = shell.ActingCandidates.Single(device => device.Principal == next);
                        await shell.PendingOperation;
                        break;
                }

                Log.Add("  " + Of(shell));
                CheckOpenPage(shell, window);
            }
        }

        // The page in the window shows what the person left there, and each Send is on or off as its form stands.
        private void CheckOpenPage(ShellViewModel shell, MainWindow window)
        {
            if (pages.FirstOrDefault(page => page.Open is not null && ReferenceEquals(page.Open, shell.SelectedDocument)) is not { } page) return;
            foreach (string form in page.Forms)
            {
                Assert.Equal(page.Left[form], Shown(window, form));
                Assert.Equal(!page.Unknown && (!page.HasReceipt || page.Changed.Contains(form)), ReceiptButton(window, page.Open!, form).IsEnabled);
            }
        }

        // The window reads progress on a timer, and the shell drops a command that comes while another one runs (FIX-272). What the window
        // left for the dispatcher, such as moving the focus to a receipt, comes before a person's next act, and such a read can begin among
        // it. So look again after these jobs, until the shell is free and no job waits (FIX-282).
        private static async Task IdleAsync(ShellViewModel shell)
        {
            long started = Stopwatch.GetTimestamp();
            Dispatcher.UIThread.RunJobs();
            while (shell.IsBusy)
            {
                TimeSpan left = TestTiming.HangTimeout - Stopwatch.GetElapsedTime(started);
                try { await shell.PendingOperation.WaitAsync(left > TimeSpan.Zero ? left : TimeSpan.Zero, Token); }
                catch (TimeoutException) { left = TimeSpan.Zero; }
                Assert.True(left > TimeSpan.Zero, $"Waited {TestTiming.HangTimeout} for a free shell with no waiting job; {Of(shell)}");
                Dispatcher.UIThread.RunJobs();
            }
        }

        private async Task OpenAsync(ShellViewModel shell, MainWindow window, Page page)
        {
            await IdleAsync(shell);
            bool again = page.Open is not null;
            Document? before = page.Open;
            page.Open = page.Name == "result"
                ? Assert.IsType<ReviewWorkspace>(await shell.OpenReviewAsync(estate.Result, Token))
                : Assert.IsType<AssignmentComposer>(await shell.OpenComposerAsync(page.Name, Token));
            Assert.NotSame(before, page.Open);
            page.MustReopen = false;
            Log.Add($"open {page.Name}{(again ? " again" : string.Empty)}");
            foreach (string form in page.Forms)
            {
                string shown = Shown(window, form);
                if (again && (!page.HasReceipt || page.Changed.Contains(form)))
                {
                    Assert.Equal(page.Left[form], shown);
                    Count("came back whole");
                }
                else
                {
                    AssertBlank(shown, form);
                    if (again) Count("came back empty");
                }

                page.Left[form] = shown;
            }

            if (again && page.HasReceipt && !page.Unknown) Assert.StartsWith("Written: ", ReceiptStatus(page.Open), StringComparison.Ordinal);
            CheckOpenPage(shell, window);
        }

        private static void AssertBlank(string shown, string form)
        {
            string[] lines = shown.Split('\n');
            Assert.All(form == "acceptance" ? lines : lines[1..], line => Assert.EndsWith(": ", line, StringComparison.Ordinal));
            if (form == "review") Assert.Equal("outcome: pass", lines[0]);
        }

        private void GoToAnotherTab(ShellViewModel shell, MainWindow window)
        {
            Document next = shell.Documents[random.Next(shell.Documents.Count)];
            bool click = random.Next(2) == 0;
            Log.Add($"{(click ? "click" : "arrow keys to")} {next.Title}");
            SwitchTab(window, shell, next, click);
        }

        private void Edit(MainWindow window, Page page)
        {
            string form = page.Forms[random.Next(page.Forms.Length)];
            string before = Shown(window, form);
            bool touched = false;
            switch (random.Next(8))
            {
                case 0:
                    TypeAndRemoveALetter(window, FieldOf(form));
                    Log.Add($"type and remove a letter in {form}");
                    touched = true;
                    break;
                case 1 or 2 when form != "acceptance":
                    Key key = random.Next(2) == 0 ? Key.Down : Key.Up;
                    string chooser = form == "review" ? "Review outcome" : "Contributor";
                    Keys.Focus(window, chooser);
                    window.KeyPress(key, RawInputModifiers.None, key == Key.Down ? PhysicalKey.ArrowDown : PhysicalKey.ArrowUp, null);
                    Log.Add($"choose with {key} in {chooser}");
                    break;
                case 1 or 2 or 3 when form == "acceptance":
                    CheckBox[] boxes = [.. window.DocumentTabs.GetVisualDescendants().OfType<CheckBox>().Where(box => box.IsEffectivelyVisible)];
                    CheckBox chosen = boxes[random.Next(boxes.Length)];
                    chosen.Focus();
                    window.KeyPress(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
                    window.KeyRelease(Key.Space, RawInputModifiers.None, PhysicalKey.Space, null);
                    Log.Add($"{(chosen.IsChecked == true ? "check" : "uncheck")} {((ReviewRow)chosen.DataContext!).Id}");
                    break;
                default:
                    string field = FieldOf(form);
                    TextBox box = FieldBox(window, field);
                    string words = random.Next(6) == 0 ? string.Empty : Words[random.Next(Words.Length)];
                    touched = !string.IsNullOrEmpty(box.Text) || words.Length != 0;
                    TypeReceiptText(window, field, string.Empty);
                    if (words.Length != 0) TypeReceiptText(window, field, words);
                    Log.Add($"type \"{words}\" in {field}");
                    break;
            }

            string after = Shown(window, form);
            page.Left[form] = after;
            if (touched || after != before) page.Changed.Add(form);
        }

        private string FieldOf(string form) => form switch
        {
            "review" => random.Next(3) == 0 ? "Findings, one per line, prefixed error:, warning: or info:" : "Review summary",
            "acceptance" => "Acceptance statement",
            _ => AssignmentFields[random.Next(AssignmentFields.Length)],
        };

        private static void TypeReceiptText(MainWindow window, string field, string words)
        {
            TextBox box = FieldBox(window, field);
            box.Focus();
            box.SelectAll();
            if (words.Length == 0) window.KeyPress(Key.Delete, RawInputModifiers.None, PhysicalKey.Delete, null);
            else Keys.Type(window, field.StartsWith("Findings", StringComparison.Ordinal) ? "warning: " + words : words, field);
        }

        // The runtime refuses an empty form, so the walk completes most forms before a press, as a person would.
        private void Complete(MainWindow window, Page page, string form)
        {
            foreach (string field in form == "assignment" ? AssignmentFields : [ReceiptField(form)])
            {
                if (!string.IsNullOrEmpty(FieldBox(window, field).Text)) continue;
                TypeReceiptText(window, field, Words[random.Next(Words.Length)]);
                page.Changed.Add(form);
            }

            page.Left[form] = Shown(window, form);
            Log.Add("complete the " + form);
        }

        private async Task PressAsync(ShellViewModel shell, MainWindow window, Page page, bool mayLoseReply)
        {
            string form = page.Forms[random.Next(page.Forms.Length)];
            if (page.MustReopen && random.Next(4) != 0) await OpenAsync(shell, window, page);
            if ((!page.HasReceipt || page.Changed.Contains(form)) && random.Next(5) != 0) Complete(window, page, form);
            string atPress = Shown(window, form);
            bool on = ReceiptButton(window, page.Open!, form).IsEnabled;
            bool changed = page.Changed.Contains(form);
            HashSet<string> before = Stored(form);
            var entered = TestTiming.Signal();
            var release = TestTiming.Signal();
            bool lose = mayLoseReply && random.Next(6) == 0;
            reply = async write =>
            {
                WriteOutcome outcome = await write;
                entered.TrySetResult();
                await release.Task.WaitAsync(Token);
                return lose && outcome.Ok ? throw new ClientTimeoutException(outcomeUnknown: true) : outcome;
            };

            await IdleAsync(shell);
            string during = "nothing";
            if (random.Next(2) == 0) Click(window, page.Open!, form);
            else Shortcut(window, form);
            Task send = shell.PendingOperation;
            // The press itself runs waiting jobs too. When a read of progress begins among them, the shell drops the press: it is busy, and not sending.
            string atSend = Of(shell);
            bool dropped = on && shell.IsBusy && !shell.Status.StartsWith("Send ", StringComparison.Ordinal);
            try
            {
                await Task.WhenAny(entered.Task, send).WaitAsync(TestTiming.HangTimeout, Token);
                if (!send.IsCompleted && random.Next(2) == 0)
                {
                    during = "an edit";
                    // The shell is busy here on purpose, with the send that the walk holds until this edit is made. Only the jobs run.
                    Dispatcher.UIThread.RunJobs();
                    Edit(window, page);
                    if (random.Next(3) == 0) GoToAnotherTab(shell, window);
                }
            }
            finally { release.TrySetResult(); }
            await send.WaitAsync(TestTiming.HangTimeout, Token);
            reply = null;

            string[] added = [.. Stored(form).Except(before)];
            Log.Add($"press Send for the {form} of {page.Name} ({atSend}): Send was {(on ? "on" : "off")}, {during} during the send, {added.Length} stored{(lose ? ", reply lost" : string.Empty)}. {ReceiptStatus(page.Open!)}");
            if (!on || added.Length == 0)
            {
                Assert.Empty(added);
                Count(!on ? "off" : dropped ? "dropped" : "refused");
                return;
            }

            Count("stored");
            Assert.True(changed, "A form that nobody had changed was stored.");
            using (var service = EstateService.Open(estate.Root))
                Assert.Equal(atPress, StoredForm(Assert.IsType<RecordResponse>(service.Record(Assert.Single(added))), form));
            if (lose)
            {
                Count("reply lost");
                page.Unknown = true;
                return;
            }

            page.HasReceipt = true;
            if (page.Left[form] == atPress) page.Changed.Remove(form);
            else page.Changed.Add(form);
        }

        // The records of the walk itself: the reviews that arrive are counted before a press or not at all.
        private HashSet<string> Stored(string form)
        {
            using var service = EstateService.Open(estate.Root);
            return [.. service.Records(form).Select(record => record.Id)];
        }

        private static void Click(MainWindow window, Document page, string form)
        {
            Button button = ReceiptButton(window, page, form);
            button.BringIntoView();
            window.UpdateLayout();
            Point point = Assert.IsType<Point>(button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window));
            window.MouseMove(point, RawInputModifiers.None);
            window.MouseDown(point, MouseButton.Left, RawInputModifiers.None);
            window.MouseUp(point, MouseButton.Left, RawInputModifiers.None);
        }

        private static void Shortcut(MainWindow window, string form)
        {
            FieldBox(window, ReceiptField(form)).Focus();
            RawInputModifiers modifiers = form == "acceptance" ? RawInputModifiers.Control | RawInputModifiers.Shift : RawInputModifiers.Control;
            window.KeyPress(Key.Enter, modifiers, PhysicalKey.Enter, null);
            window.KeyRelease(Key.Enter, modifiers, PhysicalKey.Enter, null);
        }
    }
}
