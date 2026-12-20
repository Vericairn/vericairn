// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.Collections;
using System.CommandLine;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Vericairn.Protocol;

namespace Vericairn.Cli;

/// <summary>Builds an operator command for PowerShell and cmd on Windows, or a POSIX shell elsewhere.</summary>
internal sealed partial class OperatorShellCommand
{
    internal const string NewOutputRequest = "Choose a new writable filename for --out.";
    private const int CmdLineLimit = 8191;
    private const int PosixMinimumArgMax = 4096;
    private const int PosixLauncherAllowance = 8192;
    private const string EncodedArgs = "--encoded-args";
    private const string EncodedValue = "utf8:";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly List<string> words = ["vericairn"];
    private bool encoded;
    private bool unrepresentable;

    internal OperatorShellCommand(string? estate, string command, bool embedded = false, string? embeddedArgument = null)
    {
        Option("--estate", estate);
        if (embeddedArgument is not null) Option("--embedded", embeddedArgument);
        else if (embedded) Add("--embedded");
        words.AddRange(["operator", command]);
    }

    internal void Add(string flag) => words.Add(flag);

    internal void Option(string name, string? value)
    {
        if (value is null) return;
        if (!IsRepresentable(value))
        {
            unrepresentable = true;
            return;
        }
        words.Add(QuoteOption(name, value, OperatingSystem.IsWindows(), out bool useEncoding));
        encoded |= useEncoding;
    }

    internal string? TryRender(out string line)
    {
        line = string.Empty;
        if (unrepresentable) return "Supply usable Unicode text for the arguments and try again.";
        IReadOnlyList<string> rendered = encoded ? [.. words, EncodedArgs] : words;
        if (!OperatingSystem.IsWindows())
        {
            long argMax = PosixArgMax();
            long wordLimit = OperatingSystem.IsLinux() ? 32L * Environment.SystemPageSize : argMax;
            if (!FitsPosix(rendered, argMax, wordLimit, PosixEnvironmentAllowance(argMax)))
                return "A replay exceeds this shell's argument size limit. Retry with the corrected options and supply the full original values manually.";
        }
        string command = string.Join(' ', rendered);
        // Windows lines are shared by PowerShell and cmd, so they must fit the smaller cmd limit.
        if (OperatingSystem.IsWindows() && !FitsWindows(command))
            return "A replay exceeds cmd's 8,191-character line limit. Retry with the corrected options and supply the full original values in a shell that accepts their length.";
        line = command;
        return null;
    }

    internal static bool FitsWindows(string line) => line.Length <= CmdLineLimit;

    internal static bool IsRepresentable(string value)
    {
        try { _ = Utf8.GetByteCount(value); return true; }
        catch (EncoderFallbackException) { return false; }
    }

    // Measure the rendered words conservatively, including the quotes a shell will remove, argv pointers, and nulls.
    internal static bool FitsPosix(IReadOnlyList<string> rendered, long argMax, long wordLimit, long environmentBytes)
    {
        long total = environmentBytes + 2 * IntPtr.Size;
        foreach (string word in rendered)
        {
            long bytes = Utf8.GetByteCount(word) + 1L;
            if (bytes > wordLimit) return false;
            total += bytes + IntPtr.Size;
        }
        return total <= argMax;
    }

    // execve(2) counts the environment and argv. Linux also limits each word to 32 pages, including its null.
    // https://man7.org/linux/man-pages/man2/execve.2.html#DESCRIPTION
    // Darwin's _SC_ARG_MAX reports KERN_ARGMAX, the kernel's combined argument and environment limit.
    // https://github.com/apple-oss-distributions/Libc/blob/main/gen/FreeBSD/sysconf.c
    private static long PosixArgMax()
    {
        nint limit = OperatingSystem.IsMacOS() ? Sysconf(1) : OperatingSystem.IsLinux() ? Sysconf(0) : -1;
        return limit > 0 ? limit : PosixMinimumArgMax;
    }

    private static long PosixEnvironmentAllowance(long argMax)
    {
        // The environment is measured only for size. Reserve room for the executable path and shell-added entries.
        long bytes = Math.Min(PosixLauncherAllowance, argMax / 8);
        foreach (DictionaryEntry variable in Environment.GetEnvironmentVariables())
            bytes += Encoding.UTF8.GetByteCount((string)variable.Key) + Encoding.UTF8.GetByteCount((string)variable.Value!) + 2L + IntPtr.Size;
        return bytes;
    }

#pragma warning disable SYSLIB1054 // The project does not use unsafe code.
    [DllImport("libc", EntryPoint = "sysconf")]
    private static extern nint Sysconf(int name);
#pragma warning restore SYSLIB1054

    internal static string QuoteOption(string name, string value, bool windows, out bool encoded) =>
        QuoteWord(name + "=", value, windows, out encoded);

    internal static string Quote(string value, bool windows, out bool encoded) =>
        QuoteWord(string.Empty, value, windows, out encoded);

    private static string QuoteWord(string prefix, string value, bool windows, out bool encoded)
    {
        bool bare = value.Length > 0 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/' or ':' or '='
            || (windows ? c == '\\' : c is '@' or '%' or '+' or ','))
            && !value.StartsWith('=') && (!windows || !PowerShellNumber().IsMatch(value));

        // The pinned parser expands raw @words and recognizes help aliases such as /h before an equals sign.
        // Attaching the value to its option makes the parser bind everything after the first equals as one value.
        // Quote leading equals values for zsh, and encode empty values, which the parser treats as missing.
        // Control and format characters stay off the display.
        // A quoted final backslash and an embedded double quote need different handling in cmd and legacy PowerShell.
        encoded = value.Length == 0 || value.StartsWith(EncodedValue, StringComparison.Ordinal)
            || (prefix.Length == 0 && (value.StartsWith('@') || (value.Length > 1 && value.StartsWith('-'))))
            || value.EnumerateRunes().Any(rune => Rune.IsControl(rune) || Rune.GetUnicodeCategory(rune) is
                UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            || (windows && !bare && (value.EndsWith('\\') || value.Any(c =>
                c is '"' or '$' or '`' or '%' or '!' or (>= '\u2018' and <= '\u201f'))));

        if (encoded) return prefix + EncodedValue + Convert.ToBase64String(Utf8.GetBytes(value));
        string word = prefix + value;
        if (bare) return word;
        return windows ? "\"" + word + "\"" : "'" + word.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
    }

    [GeneratedRegex(@"^[+-]?(0x[0-9a-f]+|0b[01]+|[0-9]+(\.[0-9]*)?(e[+-]?[0-9]+)?|\.[0-9]+(e[+-]?[0-9]+)?)[a-z]{0,4}$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PowerShellNumber();

    internal static Option<bool> AddEncodingOption(Command command, params Option[] values)
    {
        var encoding = new Option<bool>(EncodedArgs)
        {
            Description = "Decode utf8: arguments printed by this command. Other arguments keep their usual meaning.",
        };
        command.Options.Add(encoding);
        command.Validators.Add(result =>
        {
            if (!result.GetValue(encoding)) return;
            foreach (Option option in values)
            {
                if (result.GetResult(option) is not { } argument) continue;
                try
                {
                    foreach (var token in argument.Tokens) Decode(token.Value, true);
                }
                catch (Exception exception) when (exception is FormatException or DecoderFallbackException)
                {
                    result.AddError($"Invalid UTF-8 argument for {option.Name}. Supply the original value or copy the complete encoded argument.");
                }
            }
        });
        return encoding;
    }

    internal static string? Decode(string? value, bool encoded) =>
        encoded && value is not null && value.StartsWith(EncodedValue, StringComparison.Ordinal)
            ? Utf8.GetString(Convert.FromBase64String(value[EncodedValue.Length..]))
            : value;

    internal static Option<string?> OutputOption() => new("--out")
    {
        Description = "Write the successful --json listing to a new file in UTF-8.",
    };

    internal static string? NewListingFile(string name)
    {
        try
        {
            if (IsRepresentable(name))
            {
                string fresh = Path.Combine(Path.GetDirectoryName(name) ?? string.Empty,
                    Path.GetFileNameWithoutExtension(name) + "-" + Path.GetRandomFileName() + ".json");
                if (CanSaveListing(fresh)) return fresh;
            }
        }
        catch (Exception exception) when (IsFileFailure(exception)) { }

        string fallback = "listing-" + Path.GetRandomFileName() + ".json";
        return CanSaveListing(fallback) ? fallback : null;
    }

    internal static bool CanSaveListing(string file)
    {
        try
        {
            string path = ListingPath(file);
            if (ListingExists(path)) return false;
            // Check whether a new file can be created in this directory without creating the chosen file.
            string temporary = TemporaryBeside(path);
            using (new FileStream(temporary, ListingFileOptions(FileOptions.DeleteOnClose))) { }
            return !ListingExists(path);
        }
        catch (Exception exception) when (IsFileFailure(exception))
        {
            return false;
        }
    }

    internal static string? OutputRequest(string? file) =>
        file is not null && !CanSaveListing(file) ? NewOutputRequest : null;

    internal static bool ListingStillNew(string file)
    {
        try { return !ListingExists(ListingPath(file)); }
        catch (Exception exception) when (IsFileFailure(exception)) { return false; }
    }

    internal static int SaveListing<T>(CommandContext context, string file, T listing)
    {
        try
        {
            string path = ListingPath(file);
            bool created = false;
            try
            {
                using var stream = new FileStream(path, ListingFileOptions());
                created = true;
                JsonSerializer.Serialize(stream, listing, ProtocolJson.Options);
                stream.WriteByte((byte)'\n');
            }
            catch (Exception) when (created)
            {
                File.Delete(path);
                throw;
            }
            return CommandContext.Clean;
        }
        catch (Exception exception) when (IsFileFailure(exception))
        {
            return context.Fail("Could not save the listing: " + OperatorCommandLines.Plain(exception.Message)
                + "\n" + NewOutputRequest);
        }
    }

    private static string ListingPath(string file)
    {
        if (!IsRepresentable(file)) throw new IOException("Supply a filename with usable Unicode text.");
        string path = Path.GetFullPath(file);
        string name = Path.GetFileName(path);
        if (name.Length == 0 || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0
            || (OperatingSystem.IsWindows() && WindowsDeviceName().IsMatch(name)))
            throw new IOException("Choose a writable filename.");
        return path;
    }

    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM[1-9¹²³]|LPT[1-9¹²³]) *(\.|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WindowsDeviceName();

    private static bool ListingExists(string path)
    {
        try { _ = File.GetAttributes(path); return true; }
        catch (FileNotFoundException) { return false; }
    }

    private static string TemporaryBeside(string path) =>
        Path.Combine(Path.GetDirectoryName(path) ?? throw new IOException("Choose a file path."), Guid.NewGuid().ToString("N") + ".tmp");

    private static FileStreamOptions ListingFileOptions(FileOptions options = FileOptions.None)
    {
        var result = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = options };
        if (!OperatingSystem.IsWindows()) result.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return result;
    }

    private static bool IsFileFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
