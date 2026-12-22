using System.Text;
using LabelForge.Core.Model;
using LabelForge.Core.Zpl;

namespace LabelForge.Core.Templating;

/// <summary>
/// Fills the markers of a ZPL stream that goes to a printer or to the preview of one.
///
/// It works on the generated text, as the system that fills the markers in production
/// does, so a test shows what that system's label will be. The one difference is that a
/// value's accents are written as ^FH escapes in the code page the printer reads: a value
/// typed here is text, and pasted in raw it would print as other characters.
/// </summary>
public static class ZplTemplateFiller
{
    private const string Indicators = "_\\|#%$@!";

    /// <param name="resolve">As in <see cref="TemplateSubstitutor.Substitute"/>.</param>
    public static string Fill(string zpl, Func<string, string?>? resolve = null, MarkerSyntax? markers = null)
    {
        ArgumentNullException.ThrowIfNull(zpl);
        MarkerSyntax syntax = markers ?? MarkerSyntax.Default;
        var substitutor = new TemplateSubstitutor(syntax);
        var filled = new StringBuilder(zpl.Length);
        int copied = 0;
        int internationalSet = 0;
        char? indicator = null;

        foreach (ZplCommandSpan span in ZplCommandReader.ReadWithSpans(zpl))
        {
            switch (span.Command.Code)
            {
                case "CI":
                    internationalSet = span.Command.Int(0);
                    break;

                case "FS" or "XA":
                    indicator = null;
                    break;

                case "FH":
                    string stated = span.Command.Parameters.Trim();
                    indicator = stated.Length > 0 ? stated[0] : '_';
                    break;

                case "FD" or "FV" when span.Command.Parameters.Contains(syntax.Open, StringComparison.Ordinal):
                    string data = span.Command.Parameters;
                    int dataStart = span.Offset + 3;
                    if (Escape(data, substitutor, resolve, syntax, internationalSet, indicator) is { } escaped)
                    {
                        filled.Append(substitutor.Substitute(zpl[copied..span.Offset], resolve));
                        if (indicator is null)
                        {
                            filled.Append("^FH").Append(escaped.Indicator);
                        }

                        filled.Append(zpl, span.Offset, 3).Append(escaped.Data);
                        copied = dataStart + data.Length;
                    }

                    break;
            }
        }

        return copied == 0
            ? substitutor.Substitute(zpl, resolve)
            : filled.Append(substitutor.Substitute(zpl[copied..], resolve)).ToString();
    }

    /// <summary>The field with its values escaped, or null when none of them needs it.</summary>
    private static (char Indicator, string Data)? Escape(
        string data,
        TemplateSubstitutor substitutor,
        Func<string, string?>? resolve,
        MarkerSyntax syntax,
        int internationalSet,
        char? stated)
    {
        (bool IsLiteral, string Text)[] parts = TemplateScanner.Scan(data, syntax)
            .Select(s => s.Kind == TemplateSegmentKind.Literal
                ? (true, s.Text)
                : (false, substitutor.Substitute(s.Text, resolve)))
            .ToArray();
        if (!parts.Any(p => !p.IsLiteral && p.Text.EnumerateRunes().Any(r => EscapeOf(r, internationalSet) is not null)))
        {
            return null;
        }

        // An indicator of our own must not occur in the field, where it would start
        // escapes nobody wrote.
        char? indicator = stated;
        if (indicator is null)
        {
            string whole = string.Concat(parts.Select(p => p.Text));
            int free = Indicators.AsSpan().IndexOfAnyExcept(whole);
            if (free < 0)
            {
                return null;
            }

            indicator = Indicators[free];
        }

        var sb = new StringBuilder(data.Length + 16);
        foreach ((bool isLiteral, string text) in parts)
        {
            if (isLiteral)
            {
                sb.Append(text);
                continue;
            }

            foreach (Rune rune in text.EnumerateRunes())
            {
                if (EscapeOf(rune, internationalSet) is { } value)
                {
                    sb.Append(indicator).Append(value.ToString("X2"));
                }
                else
                {
                    sb.Append(rune);
                }
            }
        }

        return (indicator.Value, sb.ToString());
    }

    /// <summary>The byte to escape <paramref name="rune"/> as, or null to send it as it is:
    /// plain text, UTF-8 under ^CI28, or a character the code page does not have.</summary>
    private static byte? EscapeOf(Rune rune, int internationalSet) =>
        rune.Value is '^' or '~' ? (byte)rune.Value
        : rune.IsAscii || internationalSet == 28 || !ZplCodePage.IsModelled(internationalSet) ? null
        : ZplCodePage.EncodeByte(rune, internationalSet);
}
