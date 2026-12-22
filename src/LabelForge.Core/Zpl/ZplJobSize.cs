using System.Globalization;

namespace LabelForge.Core.Zpl;

/// <summary>How much a ZPL stream prints.</summary>
/// <param name="Formats">The ^XA blocks that print something. Setup blocks and stored
/// formats are not counted.</param>
/// <param name="Labels">The labels that come out, or null when a ^PQ states no usable
/// quantity, such as one still holding a marker.</param>
public readonly record struct ZplJobSize(int Formats, long? Labels)
{
    private const int MaxQuantity = 99_999_999;

    /// <summary>Adds up the ^PQ quantity of every block, since each has its own.</summary>
    public static ZplJobSize Read(string? zpl)
    {
        int formats = 0;
        long labels = 0;
        bool known = true;
        bool open = false;
        bool draws = false;
        bool stored = false;
        long? quantity = 1;

        foreach (ZplCommand command in ZplCommandReader.Read(zpl ?? string.Empty))
        {
            if (command.Prefix != '^')
            {
                continue;
            }

            switch (command.Code)
            {
                case "XA":
                    (open, draws, stored, quantity) = (true, false, false, 1);
                    break;

                case "PQ" when open:
                    quantity = Quantity(command.Arg(0));
                    break;

                // ^DF keeps the block for a later ^XF, and ^IS with N keeps it as an image.
                case "DF":
                case "IS" when command.Arg(1).Equals("N", StringComparison.OrdinalIgnoreCase):
                    stored = true;
                    break;

                case "FD" or "FV" or "SN" or "XG" or "IM" or "IL" or "XF"
                    or "GB" or "GC" or "GD" or "GE" or "GF" or "GS":
                    draws = true;
                    break;

                case "XZ" when open:
                    open = false;
                    if (draws && !stored)
                    {
                        formats++;
                        labels += quantity ?? 0;
                        known &= quantity is not null;
                    }

                    break;
            }
        }

        return new ZplJobSize(formats, known ? labels : null);
    }

    private static long? Quantity(string stated) =>
        stated.Length == 0 ? 1
        : int.TryParse(stated, NumberStyles.None, CultureInfo.InvariantCulture, out int value)
            && value is > 0 and <= MaxQuantity ? value
        : null;
}
