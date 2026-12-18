using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

internal record LedgerLine(string InvoiceKey, string Label, long Cents);
internal record LedgerPayload(byte[] Bytes, LedgerLine[] Lines)
{
    public long Cents => Lines.Sum(line => line.Cents);

    public static LedgerPayload Decode(byte[] bytes)
    {
        const string Header = "invoice_id\tlabel\tamount_usd";
        ReadOnlySpan<byte> content = bytes;
        // A single optional UTF-8 BOM is grammar, not a byte normalization.
        if (content.StartsWith(Encoding.UTF8.Preamble))
            content = content[Encoding.UTF8.Preamble.Length..];

        string text;
        try
        {
            text = new UTF8Encoding(false, true).GetString(content);
        }
        catch (DecoderFallbackException)
        {
            throw new InvalidDataException("Use well-formed UTF-8.");
        }

        var crlf = text.Contains("\r\n", StringComparison.Ordinal);
        if (crlf)
        {
            var stripped = text.Replace("\r\n", "", StringComparison.Ordinal);
            if (stripped.Contains('\r') || stripped.Contains('\n'))
                throw new InvalidDataException("Use one uniform line-ending style.");
            text = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        }
        else if (text.Contains('\r'))
        {
            throw new InvalidDataException("Bare carriage returns are unsupported.");
        }
        if (!text.EndsWith('\n'))
            throw new InvalidDataException("End the last record with a newline.");
        var rows = text[..^1].Split('\n');
        if (rows.Length is < 2 or > 101 || rows[0] != Header)
            throw new InvalidDataException("Use the three-column TSV header and 1–100 rows.");

        var keys = new HashSet<string>(StringComparer.Ordinal);
        var lines = new LedgerLine[rows.Length - 1];
        for (var index = 1; index < rows.Length; index++)
        {
            var fields = rows[index].Split('\t');
            if (fields.Length != 3 ||
                !Regex.IsMatch(fields[0], "^[0-9]{6}$") || !keys.Add(fields[0]) ||
                fields[1].Length is < 1 or > 80 || fields[1].Any(char.IsControl) ||
                fields[1] != fields[1].Trim() ||
                !Regex.IsMatch(fields[2], @"^-?(0|[1-9][0-9]{0,7})\.[0-9]{2}$") ||
                !decimal.TryParse(fields[2], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint,
                    CultureInfo.InvariantCulture, out var amount) || amount == 0)
            {
                throw new InvalidDataException($"Invalid data in TSV row {index + 1}.");
            }
            lines[index - 1] = new LedgerLine(fields[0], fields[1], checked((long)(amount * 100)));
        }
        return new LedgerPayload(bytes, lines);
    }
}
