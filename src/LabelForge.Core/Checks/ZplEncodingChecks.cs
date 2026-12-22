using System.Globalization;
using System.Text;
using LabelForge.Core.Model;
using LabelForge.Core.Templating;
using LabelForge.Core.Zpl;

namespace LabelForge.Core.Checks;

/// <summary>One field whose text the printer will read in a different encoding from the
/// one it is sent in.</summary>
/// <param name="Field">The ^FD or ^FV command, with its place in the source.</param>
/// <param name="Characters">The characters at fault, comma separated.</param>
/// <param name="Escapes">Each character with the ^FH escape that prints it, or empty when
/// the code page in force has no such character.</param>
/// <param name="CodePage">The code page the printer reads the field in.</param>
public sealed record ZplEncodingIssue(
    ZplCommandSpan Field, string Characters, string Escapes, int CodePage)
{
    public string Describe()
    {
        string problem = $"Line {Field.Line}: {Characters} typed directly in a field the printer reads as "
            + $"code page {CodePage}, so other characters will print.";
        return Escapes.Length > 0
            ? $"{problem} Use ^FH escapes ({Escapes}), or ^CI28 on firmware x.14 or later."
            : $"{problem} Use ^CI28 on firmware x.14 or later.";
    }
}

/// <summary>
/// Finds accents that look right in every preview and print wrong.
///
/// ZPL is sent as UTF-8, where an accent is two bytes, but a printer reads field data in
/// the code page ^CI selected and most real labels select none. Each of those bytes then
/// prints as a character of its own. The offline preview cannot show it, because it draws
/// the text it was given rather than the bytes a printer would receive.
/// </summary>
public static class ZplEncodingChecks
{
    /// <param name="latin1">The text goes out as Latin-1 bytes, not UTF-8. Under ^CI27 the
    /// printer then reads each of them as the character it stands for.</param>
    public static IReadOnlyList<ZplEncodingIssue> Find(
        string? zpl, MarkerSyntax? markers = null, bool latin1 = false)
    {
        if (string.IsNullOrEmpty(zpl))
        {
            return [];
        }

        MarkerSyntax syntax = markers ?? MarkerSyntax.Default;
        var issues = new List<ZplEncodingIssue>();
        int internationalSet = 0;
        char indicator = '_';
        foreach (ZplCommandSpan span in ZplCommandReader.ReadWithSpans(zpl))
        {
            switch (span.Command.Code)
            {
                case "CI":
                    internationalSet = span.Command.Int(0);
                    break;

                case "FS" or "XA":
                    indicator = '_';
                    break;

                case "FH":
                    string stated = span.Command.Parameters.Trim();
                    indicator = stated.Length > 0 ? stated[0] : '_';
                    break;

                // Beyond the sets that are modelled there is no telling what prints.
                case "FD" or "FV" when internationalSet != 28 && ZplCodePage.IsModelled(internationalSet)
                    && !(latin1 && internationalSet == 27):
                    if (Check(span, internationalSet, indicator, syntax) is { } issue)
                    {
                        issues.Add(issue);
                    }

                    break;
            }
        }

        return issues;
    }

    private static ZplEncodingIssue? Check(
        ZplCommandSpan span, int internationalSet, char indicator, MarkerSyntax markers)
    {
        if (System.Text.Ascii.IsValid(span.Command.Parameters))
        {
            return null;
        }

        Rune[] characters = TemplateScanner.Scan(span.Command.Parameters, markers)
            .Where(segment => segment.Kind == TemplateSegmentKind.Literal)
            .SelectMany(segment => segment.Text.EnumerateRunes())
            .Where(rune => !rune.IsAscii)
            .Distinct()
            .ToArray();
        if (characters.Length == 0)
        {
            return null;
        }

        string[] escapes = characters
            .Select(c => (Character: c, Value: ZplCodePage.EncodeByte(c, internationalSet)))
            .Where(e => e.Value is not null)
            .Select(e => string.Create(
                CultureInfo.InvariantCulture, $"{e.Character} = {indicator}{e.Value:X2}"))
            .ToArray();

        return new ZplEncodingIssue(
            span,
            string.Join(", ", characters),
            string.Join(", ", escapes),
            internationalSet == 27 ? 1252 : ZplCodePage.Default);
    }
}
