// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using Avalonia;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Media.Fonts;
using Avalonia.Threading;
using Vericairn.Records.Signing;
using Vericairn.Records.Updates;
using Vericairn.Remote;

[assembly: AssemblyFixture(typeof(Vericairn.Remote.Tests.HeadlessFixture))]

namespace Vericairn.Remote.Tests;

/// <summary>Builds the application on the headless platform; the session's dispatcher thread runs every UI test.</summary>
public static class TestApp
{
    /// <summary>The brand's faces, linked from Workbench's assets into this assembly.</summary>
    internal static readonly Uri Fonts = new("fonts:Vericairn");

    /// <summary>The face of every proportional text role.</summary>
    internal const string BodyFont = "fonts:Vericairn#Inter";

    /// <summary>The face of identifiers, hashes and commands.</summary>
    internal const string MonoFont = "fonts:Vericairn#JetBrains Mono";

    /// <summary>Called by the headless session.</summary>
    /// <remarks>
    /// Remote names no proportional face, and its monospace role names Menlo or Consolas, so Skia measured its text with each
    /// platform's own fonts: Helvetica and Menlo on macOS, DejaVu Sans on Linux, whose wider glyphs stacked a card's actions and
    /// moved outcomes and scroll offsets in Linux CI only. The session uses the embedded brand faces for the default family and
    /// the monospace role instead, so that layout and every geometry assertion are the same on every platform.
    /// </remarks>
    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<RemoteApp>().UseSkia().UseHeadless(new AvaloniaHeadlessPlatformOptions
    {
        UseHeadlessDrawing = false,
        // Touch tests need the renderer's hit-test scene on the same dispatcher as layout.
        ShouldRenderOnUIThread = true,
    })
        .ConfigureFonts(fonts => fonts.AddFontCollection(new EmbeddedFontCollection(Fonts, new Uri("avares://Vericairn.Remote.Tests/Fonts"))))
        .With(new FontManagerOptions { DefaultFamilyName = BodyFont })
        .AfterSetup(builder => builder.Instance!.Resources["RemoteMonoFont"] = new FontFamily(MonoFont));
}

/// <summary>One headless Avalonia session for the assembly, with its own Vericairn home so no test touches the person's.</summary>
public sealed class HeadlessFixture : IDisposable
{
    /// <summary>Gives the test process its own Vericairn home before any test runs.</summary>
    public HeadlessFixture()
    {
        Environment.SetEnvironmentVariable(VericairnHome.EnvironmentVariable, Directory.CreateTempSubdirectory("vericairn-remote-tests-home-").FullName);
        new ReleaseUpdateStore().Configure(false);
    }

    /// <summary>The session.</summary>
    public HeadlessUnitTestSession Session { get; } = HeadlessUnitTestSession.StartNew(typeof(TestApp));

    /// <summary>Runs an asynchronous function on the UI thread and returns its result, the dispatcher drained.</summary>
    public Task<T> UiAsync<T>(Func<Task<T>> function) => Session.Dispatch(async () =>
    {
        T result = await function().ConfigureAwait(true);
        Dispatcher.UIThread.RunJobs();
        return result;
    }, TestContext.Current.CancellationToken);

    /// <summary>
    /// Nothing to dispose: HeadlessUnitTestSession.Dispose deadlocks with Avalonia 12.1.4 (see Workbench's fixture), and the session's
    /// loop never keeps the process alive.
    /// </summary>
    public void Dispose()
    {
    }
}
