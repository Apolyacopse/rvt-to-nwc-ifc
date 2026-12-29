using System.Text;
using System.Text.RegularExpressions;

namespace AvaTools.RvtToIfc;

/// <summary>Works on the written IFC as text, independent of the library that wrote it.</summary>
public static class IfcFile
{
    private const string ObjectToken = "IFCPRODUCTDEFINITIONSHAPE(";
    private const string EndMarker = "END-ISO-10303-21;";

    /// <summary>
    /// Blanks the author and organisation of the file header, the person and the organisation record: the writer copies them from the project
    /// information of the model. Same length, so nothing else in the file moves.
    /// </summary>
    public static void RemovePeople(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite);
        var buffer = new byte[(int)Math.Min(stream.Length, 262144)];
        stream.ReadExactly(buffer);
        string head = Encoding.Latin1.GetString(buffer);
        const string Text = @"'(?:[^']|'')*'";
        string clean = Regex.Replace(head, @"(FILE_NAME\s*\(\s*" + Text + @"\s*,\s*" + Text + @"\s*,\s*)(\([^;]*?\)\s*,\s*\([^;]*?\))(\s*,\s*')",
            m => m.Groups[1].Value + "(''),('')".PadRight(m.Groups[2].Length) + m.Groups[3].Value);
        clean = Regex.Replace(clean, @"(=\s*IFCPERSON\s*\()([^;]*)(\)\s*;)",
            m => m.Groups[1].Value + "$,'','',$,$,$,$,$".PadRight(m.Groups[2].Length) + m.Groups[3].Value);
        clean = Regex.Replace(clean, @"(=\s*IFCORGANIZATION\s*\()(?![^;]*'RvtIO')([^;]*)(\)\s*;)",
            m => m.Groups[1].Value + "$,'',$,$,$".PadRight(m.Groups[2].Length) + m.Groups[3].Value);
        if (clean.Length != head.Length)
            throw new InvalidDataException("The IFC header has an unexpected form.");
        stream.Position = 0;
        stream.Write(Encoding.Latin1.GetBytes(clean));
    }

    public static void Check(string path, string expectedSchema, ModelResult result)
    {
        var start = new StringBuilder();
        string rest = "", last = "";
        var buffer = new byte[4 * 1024 * 1024];
        using FileStream stream = File.OpenRead(path);
        for (int read; (read = stream.Read(buffer, 0, buffer.Length)) > 0;)
        {
            string text = rest + Encoding.Latin1.GetString(buffer, 0, read);
            if (start.Length < 262144)
                start.Append(text, rest.Length, Math.Min(262144, text.Length - rest.Length));
            for (int at = text.IndexOf(ObjectToken, StringComparison.Ordinal); at >= 0;
                 at = text.IndexOf(ObjectToken, at + 1, StringComparison.Ordinal))
                result.IfcObjectsWithGeometry++;
            rest = text[Math.Max(0, text.Length - (ObjectToken.Length - 1))..];
            last = text[Math.Max(0, text.Length - 4096)..];
        }
        result.IfcSchema = Regex.Match(start.ToString(), @"FILE_SCHEMA\s*\(\s*\(\s*'([^']*)'").Groups[1].Value;
        result.IfcBytes = stream.Length;
        if (!string.Equals(result.IfcSchema, expectedSchema, StringComparison.OrdinalIgnoreCase))
            result.Notes.Add("Unexpected IFC schema '" + result.IfcSchema + "'");
        if (!last.Contains(EndMarker))
            result.Notes.Add("The IFC file is incomplete (no end marker)");
    }
}
