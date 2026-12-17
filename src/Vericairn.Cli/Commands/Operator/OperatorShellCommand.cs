// SPDX-License-Identifier: Apache-2.0
// Copyright (c) 2026 Jason Furr

using System.CommandLine;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Vericairn.Protocol;

namespace Vericairn.Cli;

/// <summary>Builds an operator command for PowerShell and cmd on Windows, or a POSIX shell elsewhere.</summary>
internal sealed partial class OperatorShellCommand
{
    private const int CmdLineLimit = 8191;
    private const string EncodedArgs = "--encoded-args";
    private const string EncodedValue = "utf8:";
    private static readonly UTF8Encoding Utf8 = new(false, true);
    private readonly List<string> words = ["vericairn"];
    private bool encoded;

    internal OperatorShellCommand(string? estate, string command)
    {
        Option("--estate", estate);
        words.AddRange(["operator", command]);
    }

    internal void Add(string flag) => words.Add(flag);

    internal void Option(string name, string? value)
    {
        if (value is null) return;
        words.Add(name);
        words.Add(Quote(value, OperatingSystem.IsWindows(), out bool useEncoding));
        encoded |= useEncoding;
    }

    public override string ToString() => string.Join(' ', words) + (encoded ? " " + EncodedArgs : string.Empty);

    // Windows lines are shared by PowerShell and cmd, so they must fit the smaller cmd limit.
    internal static bool Fits(string line, bool? windows = null) => !(windows ?? OperatingSystem.IsWindows()) || line.Length <= CmdLineLimit;

    internal static string Quote(string value, bool windows, out bool encoded)
    {
        bool bare = value.Length > 0 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '/' or ':' or '='
            || (windows ? c == '\\' : c is '@' or '%' or '+' or ','))
            && (!windows || !PowerShellNumber().IsMatch(value));

        // Control and format characters stay off the display. A leading @ would expand a response file in the CLI.
        // A quoted final backslash and an embedded double quote need different handling in cmd and legacy PowerShell.
        encoded = value.StartsWith(EncodedValue, StringComparison.Ordinal)
            || value.StartsWith('@') || (value.Length > 1 && value.StartsWith('-'))
            || value.EnumerateRunes().Any(rune => Rune.IsControl(rune) || Rune.GetUnicodeCategory(rune) is
                UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator)
            || (windows && !bare && (value.Length == 0 || value.EndsWith('\\') || value.Any(c =>
                c is '"' or '$' or '`' or '%' or '!' or (>= '\u2018' and <= '\u201f'))));

        if (encoded) return EncodedValue + Convert.ToBase64String(Utf8.GetBytes(value));
        if (bare) return value;
        return windows ? "\"" + value + "\"" : "'" + value.Replace("'", "'\\''", StringComparison.Ordinal) + "'";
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
        Description = "Write the successful --json listing directly to this file in UTF-8. An existing file is replaced.",
    };

    internal static int SaveListing<T>(CommandContext context, string file, T listing)
    {
        try
        {
            string path = Path.GetFullPath(file);
            string temporary = Path.Combine(Path.GetDirectoryName(path) ?? throw new IOException("Choose a file path."), Guid.NewGuid().ToString("N") + ".tmp");
            var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
            if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            var stream = new FileStream(temporary, options);
            try
            {
                using (stream)
                {
                    JsonSerializer.Serialize(stream, listing, ProtocolJson.Options);
                    stream.WriteByte((byte)'\n');
                }
                File.Move(temporary, path, overwrite: true);
            }
            finally { File.Delete(temporary); }
            return CommandContext.Clean;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return context.Fail("Could not save the listing: " + OperatorCommandLines.Plain(exception.Message)
                + "\nChoose a different writable path for --out and rerun the listing command.");
        }
    }
}
