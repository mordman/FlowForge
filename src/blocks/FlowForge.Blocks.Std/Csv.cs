using System.Text;

namespace FlowForge.Blocks.Std;

/// <summary>CSV по RFC 4180: кавычки, удвоенные кавычки, CRLF; автоопределение разделителя (§4.3, ETL-01/02).</summary>
internal static class Csv
{
    public static char ResolveDelimiter(string? configured, string firstLine)
    {
        if (!string.IsNullOrEmpty(configured) && configured != "auto")
        {
            return configured switch
            {
                "tab" or "\\t" => '\t',
                _ => configured[0],
            };
        }

        var best = ',';
        var bestCount = 0;
        foreach (var candidate in new[] { ',', ';', '\t', '|' })
        {
            var count = firstLine.Count(ch => ch == candidate);
            if (count > bestCount)
            {
                best = candidate;
                bestCount = count;
            }
        }
        return best;
    }

    public static List<List<string>> Parse(string text, char delimiter, char quote = '"')
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (inQuotes)
            {
                if (ch == quote && i + 1 < text.Length && text[i + 1] == quote)
                {
                    field.Append(quote);
                    i++;
                }
                else if (ch == quote)
                {
                    inQuotes = false;
                }
                else
                {
                    field.Append(ch);
                }
                continue;
            }

            if (ch == quote)
            {
                inQuotes = true;
            }
            else if (ch == delimiter)
            {
                row.Add(field.ToString());
                field.Clear();
            }
            else if (ch == '\n')
            {
                row.Add(field.ToString());
                field.Clear();
                rows.Add(row);
                row = [];
            }
            else if (ch != '\r')
            {
                field.Append(ch);
            }
        }

        if (field.Length > 0 || row.Count > 0)
        {
            row.Add(field.ToString());
            rows.Add(row);
        }

        rows.RemoveAll(r => r.Count == 1 && r[0].Length == 0);
        return rows;
    }

    public static string Escape(string cell, char delimiter, char quote = '"')
    {
        var needsQuoting = cell.Contains(delimiter) || cell.Contains(quote)
            || cell.Contains('\n') || cell.Contains('\r');
        if (!needsQuoting) return cell;
        return quote + cell.Replace(quote.ToString(), new string(quote, 2)) + quote;
    }
}
