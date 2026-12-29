using System.Reflection;
using System.Text;
using RvtIO;
using RvtIO.Export;
using RvtIO.Ifc;
using RvtIO.Model;

namespace AvaTools.RvtToIfc;

/// <summary>
/// Converts one model in this process: reads the RVT file directly, writes the IFC, and lists every element that is missing or
/// simplified. Revit is not used. The RVT file is only read.
/// </summary>
public static class ModelConverter
{
    // Revit versions whose output was compared with Revit's own IFC export (see README).
    private static readonly HashSet<string> Compared = new() { "2022", "2024", "2025", "2026", "2027" };

    public static ModelResult Convert(string model, string ifcPart, string checkPart, RunOptions options, Action<string> progress)
    {
        var result = new ModelResult { Model = model };
        IfcChoice choice = IfcChoice.Find(options.Ifc);

        RvtFileMetadataSummary metadata = new RvtFileReader().ReadMetadata(model);
        result.RevitVersion = metadata.RevitVersion ?? "";
        if (metadata.IsStandaloneFamily)
            throw new InvalidDataException("This is a family, not a project.");

        var diagnostics = new RvtReadDiagnostics();
        var messages = new OldCopyWatch();
        progress("Reading");
        RevitFileInfo info = new RvtFileReader(new RvtReaderOptions
        {
            R22Layout = true,                       // the layout the IFC exporter works on, as in the reader's own command line
            SystemFamilyNameLocale = "ENU",
            SeparateFacesWithDistinctOpenings = true,
            ReleasePartitions = true,               // large models: drop the raw data before the elements are built
            // Unpacked raw data goes to a temporary file that deletes itself, not to memory.
            CreatePartitionScratch = () => new FileStream(Path.Combine(Path.GetTempPath(), "rvt_to_ifc_" + Guid.NewGuid().ToString("N") + ".tmp"),
                FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose),
            Diagnostics = diagnostics,
            DiagnosticOutput = messages,
        }).Read(model);

        var fix = new ModelFix(info);
        fix.Apply();

        progress("Writing IFC");
        var skipped = new SkipLog();
        IfcExporter.OriginatingSystem = "AVA RVT to IFC " + Job.ProgramVersion + " (RvtIO)";
        var exporter = new IfcExporter(Configuration(choice, options), null) { SkipLog = skipped };
        exporter.Export(info, ifcPart);

        IfcFile.RemovePeople(ifcPart);
        IfcFile.Check(ifcPart, choice.Schema, result);
        progress("Checking");
        ListFindings(info, fix, exporter, skipped, checkPart, result);
        AddReadProblems(diagnostics, result);
        if (messages.OldCopiesKept)
            result.Notes.Insert(0, "Older saved copies inside the RVT could not be told from the current ones: positions, sizes and types " +
                "can be out of date. Save the model with Compact File in Revit and convert it again");
        if (!Compared.Contains(result.RevitVersion))
            result.Notes.Insert(0, "Revit version '" + result.RevitVersion + "' was never compared with a Revit export: check this IFC by hand");
        result.Status = result.Notes.Count > 0 ? Status.Check : Status.Exported;
        return result;
    }

    private static IfcExportConfiguration Configuration(IfcChoice choice, RunOptions options)
    {
        IfcExportConfiguration preset = IfcExportConfiguration.FromPreset(choice.Key switch
        {
            "IFC4RV" => IfcExportPresetKind.Ifc4ReferenceView12,
            "IFC4DTV" => IfcExportPresetKind.Ifc4DesignTransferView10,
            _ => IfcExportPresetKind.Ifc2x3CoordinationView20,
        });
        return preset with
        {
            Spatial = new IfcSpatialAndRoomConfiguration { ExportRoomsAsSpaces = options.Rooms },
            Quantities = new IfcQuantityConfiguration { ExportBaseQuantities = options.BaseQuantities },
            PropertySets = options.RevitParameters
                ? new IfcPropertySetConfiguration
                {
                    ExportRevitPropertySets = true, GroupRevitParametersByGroup = true,
                    RevitParameterUnits = IfcRevitParameterUnits.Ifc, RevitParameterNames = IfcRevitParameterNames.Display,
                }
                : new IfcPropertySetConfiguration { ExportRevitPropertySets = false },
        };
    }

    private const int GridLines = -2000220;

    private static void ListFindings(RevitFileInfo info, ModelFix fix, IfcExporter exporter, SkipLog skipped, string checkPart, ModelResult result)
    {
        var byId = new Dictionary<int, Element>();
        foreach (Element element in info.Elements)
            byId.TryAdd(element.Id, element);
        var rows = new List<string[]>();
        void Row(string finding, int id, string category, string reason)
        {
            byId.TryGetValue(id, out Element element);
            rows.Add(new[] { finding, info.GetSourceElementId(id).ToString(), Reasons.Category(category), element?.FamilyName ?? "",
                             element?.Name ?? "", reason });
        }

        var written = exporter.ExportedElementQualities.Select(q => q.Id).ToHashSet();
        var notWritten = new Dictionary<string, int>();
        foreach (var (id, category, reason) in SkippedElements(skipped))
        {
            if ((Reasons.IsMissing(category, reason) || Reasons.IsNoShape(category, reason)) && fix.NotALoss(id, reason, written) is string why)
            {
                result.LeftOutByRule++;
                Row("Left out by rule", id, category, why);
            }
            else if (Reasons.IsMissing(category, reason))
            {
                result.NotWritten++;
                Row("NOT IN IFC", id, category, Reasons.Explain(reason));
            }
            else if (Reasons.IsNoShape(category, reason))
            {
                result.NoShape++;
                Row("NOT IN IFC - no 3D shape", id, category, Reasons.Explain(reason));
            }
            else if (Reasons.IsRule(reason) && Reasons.IsModelCategory(category))
            {
                result.LeftOutByRule++;
                Row("Left out by rule", id, category, Reasons.Explain(reason));
            }
            else if (fix.Hidden(id, category, reason, written) is var (finding, note))
            {
                if (finding == "Left out by rule")
                    result.LeftOutByRule++;
                else
                    notWritten[finding] = notWritten.GetValueOrDefault(finding) + 1;
                Row(finding, id, category, note);
            }
        }
        foreach (ElementGeometryQuality item in exporter.ExportedElementQualities)
        {
            switch (item.Quality)
            {
                case GeometryQualityClass.BoxOnly:
                    result.BoxOnly++;
                    Row("BOX ONLY", item.Id, item.Class, "Written as a box: size and position only, no real shape or volume");
                    break;
                case GeometryQualityClass.Approximated:
                    result.Approximate++;
                    Row("Approximate shape", item.Id, item.Class, "Shape rebuilt from partial data: volume can differ from Revit");
                    break;
                case GeometryQualityClass.None:
                    result.NoGeometry++;
                    int parts = fix.NestedWritten(item.Id, written);
                    Row("No geometry", item.Id, item.Class, parts > 0
                        ? "Parent of a nested family: in the IFC without a shape of its own. Its " + parts + " nested parts are in the IFC"
                        : "In the IFC without a shape of its own. Normal for assemblies such as curtain walls and stairs");
                    break;
            }
        }
        foreach (int id in fix.WithoutLightCone(written))
            Row("Light beam left out", id, "OST_LightingFixtures", "The fixture is in the IFC. The surface that shows its light beam is not: it is not a part of the building");
        int gridLines = exporter.ExportedElementQualities.Count(q => byId.TryGetValue(q.Id, out Element grid) && grid.CategoryId == GridLines);
        result.Written = exporter.ExportedElementQualities.Count - gridLines;
        if (gridLines > 0)
            result.Notes.Add(gridLines + " grid lines are also in the IFC");

        if (result.NotWritten > 0)
            result.Notes.Add(result.NotWritten + " model elements are NOT in the IFC (" + string.Join(", ", rows
                .Where(r => r[0] == "NOT IN IFC").GroupBy(r => r[2]).OrderByDescending(g => g.Count()).Take(4)
                .Select(g => g.Key + " " + g.Count())) + ")");
        foreach (var (finding, count) in notWritten.OrderBy(n => n.Key))
            result.Notes.Add(count + " " + finding.ToLowerInvariant().Replace("cad", "CAD") + (count == 1 ? " is" : "s are") + " not in the IFC");
        if (result.NoShape > 0)
            result.Notes.Add(result.NoShape + " elements without a 3D shape, usually symbols, are not in the IFC");
        if (result.BoxOnly > 0)
            result.Notes.Add(result.BoxOnly + " elements are boxes only");
        if (result.Approximate > 0)
            result.Notes.Add(result.Approximate + " elements have an approximate shape");
        if (result.Written == 0)
            result.Notes.Add("No element was written");
        if (rows.Count > 0)
            Csv.Write(checkPart, new[] { "Finding", "Element ID", "Category", "Family", "Name", "Explanation" },
                      rows.OrderBy(r => Reasons.Order(r[0])).ThenBy(r => r[2]).ToList());
    }

    private static void AddReadProblems(RvtReadDiagnostics diagnostics, ModelResult result)
    {
        int failed = diagnostics.Streams.Sum(s => s.Failed), limits = diagnostics.LimitHits.Count;
        if (failed > 0)
            result.Notes.Insert(0, failed + " blocks of the RVT file could not be read: elements can be missing without being listed");
        if (limits > 0)
            result.Notes.Insert(0, "The RVT file is over a size limit of the reader: elements can be missing without being listed");
    }

    /// <summary>Every skipped element. The public list keeps five examples per group, so this takes the full private one.</summary>
    private static List<(int Id, string Class, string Reason)> SkippedElements(SkipLog log)
    {
        FieldInfo field = typeof(SkipLog).GetField("_entries", BindingFlags.NonPublic | BindingFlags.Instance);
        return field?.GetValue(log) as List<(int, string, string)>
               ?? throw new InvalidOperationException("The list of skipped elements is not available in this version of RvtIO.");
    }
}

/// <summary>Listens to the reader's messages for the one that says older copies of changed elements were not removed.</summary>
public sealed class OldCopyWatch : TextWriter
{
    public bool OldCopiesKept { get; private set; }

    public override Encoding Encoding => Encoding.UTF8;

    public override void Write(char value) { }

    public override void WriteLine(string value) =>
        OldCopiesKept |= value != null && (value.Contains("Record routing: not applied") || value.Contains("stale records kept"));
}

public static class Csv
{
    public static void Write(string path, string[] header, IEnumerable<string[]> rows)
    {
        using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
        writer.WriteLine(Line(header));
        foreach (string[] row in rows)
            writer.WriteLine(Line(row));
    }

    public static string Line(IEnumerable<string> values) => string.Join(",", values.Select(v =>
        "\"" + string.Join(' ', (v ?? "").Split((char[])null, StringSplitOptions.RemoveEmptyEntries)).Replace("\"", "\"\"") + "\""));
}
