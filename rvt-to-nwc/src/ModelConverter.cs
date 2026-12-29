using System.Reflection;
using System.Text;
using System.Text.Json;
using NwcIO;
using NwcIO.Model;
using RvtIO;
using RvtIO.Gltf;
using RvtIO.Meshes;
using RvtIO.Model;

namespace AvaTools.RvtToNwc;

/// <summary>
/// Converts one model in this process: reads the RVT file directly, writes the NWC, and lists every element that is missing or
/// simplified. Neither Revit nor Navisworks is used. The RVT file is only read.
/// The fixed rules of the master 3D view are in <see cref="MasterView"/>.
/// </summary>
public static class ModelConverter
{
    // Revit versions whose output was compared with an NWC made by Navisworks (see README).
    private static readonly HashSet<string> Compared = new() { "2023", "2024", "2025", "2026", "2027" };

    public static ModelResult Convert(string model, string nwcPart, string checkPart, Action<string> progress)
    {
        var result = new ModelResult { Model = model };
        RvtFileMetadataSummary metadata = new RvtFileReader().ReadMetadata(model);
        result.RevitVersion = metadata.RevitVersion ?? "";
        if (metadata.IsStandaloneFamily)
            throw new InvalidDataException("This is a family, not a project.");

        var diagnostics = new RvtReadDiagnostics();
        var messages = new OldCopyWatch();
        progress("Reading");
        RevitFileInfo info = new RvtFileReader(new RvtReaderOptions
        {
            R22Layout = true,
            SystemFamilyNameLocale = "ENU",
            SeparateFacesWithDistinctOpenings = true,
            FineCircularEdges = true,               // round shapes as smooth as the reader can make them
            ReleasePartitions = true,               // large models: drop the raw data before the elements are built
            // Unpacked raw data goes to a temporary file that deletes itself, not to memory.
            CreatePartitionScratch = () => new FileStream(Path.Combine(Path.GetTempPath(), "rvt_to_nwc_" + Guid.NewGuid().ToString("N") + ".tmp"),
                FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 16, FileOptions.DeleteOnClose),
            Diagnostics = diagnostics,
            DiagnosticOutput = messages,
        }).Read(model);
        var fix = new ModelFix(info);
        fix.Apply();

        progress("Building shapes");
        RvtDocument document = RvtDocument.FromInfo(info);
        MeshSet shapes = ElementMeshes.Extract(document, new ElementMeshOptions
        {
            UseSymbolPlacements = true,             // equal families have equal shapes to the last digit: the NWC holds them once
            IncludeModelLinesAndReinforcement = true,
            IncludeDatumGeometry = false,           // no grids, no levels
            SmoothFamilySurfaces = true,
        });

        progress("Writing NWC");
        var view = new MasterView(info);
        var tree = new ModelTree(document, model, view, fix, shapes.Symbols);
        foreach (ElementMesh shape in shapes.Elements)
            tree.Add(shape);
        using (var output = new FileStream(nwcPart, FileMode.CreateNew, FileAccess.ReadWrite))
            NwcWriter.WriteNative(tree.Build(), output);

        progress("Checking");
        Verify(nwcPart, tree, result);
        if (tree.WithoutUnit.Count > 0)
            result.Notes.Add("Values without a unit: " + string.Join(", ", tree.WithoutUnit));
        ListFindings(info, document, fix, view, tree, checkPart, result);
        AddReadProblems(diagnostics, result);
        if (messages.OldCopiesKept)
            result.Notes.Insert(0, "Older saved copies inside the RVT could not be told from the current ones: positions, sizes and types " +
                "can be out of date. Save the model with Compact File in Revit and convert it again");
        if (!Compared.Contains(result.RevitVersion))
            result.Notes.Insert(0, "Revit version '" + result.RevitVersion + "' was never compared with an NWC made by Navisworks: check this NWC by hand");
        result.Status = result.Notes.Count > 0 ? Status.Check : Status.Exported;
        return result;
    }

    /// <summary>Opens the finished file again and compares it with what should be in it.</summary>
    private static void Verify(string file, ModelTree tree, ModelResult result)
    {
        NwcDocument written = NwcDocument.Open(file);
        result.NwcBytes = new FileInfo(file).Length;
        result.Triangles = written.Meshes.Sum(m => (long)m.TriangleCount);
        result.Written = tree.Written.Count;
        if (result.Written == 0)
            throw new InvalidDataException("No element with a 3D shape was found in the model.");
        if (result.Triangles != tree.Triangles)
            throw new InvalidDataException("The NWC holds " + result.Triangles + " triangles instead of " + tree.Triangles + ".");
    }

    private static void ListFindings(RevitFileInfo info, RvtDocument document, ModelFix fix, MasterView view, ModelTree tree, string checkPart, ModelResult result)
    {
        var rows = new List<string[]>();
        void Row(string finding, Element element, string reason) => rows.Add(new[]
        {
            finding, info.GetSourceElementId(element.Id).ToString(), view.CategoryName(element), element.FamilyName ?? "", element.Name ?? "", reason
        });
        var seen = new HashSet<int>();
        foreach (Element element in info.Elements)
        {
            if (!seen.Add(element.Id) || tree.Written.Contains(element.Id) || document.TypeElementIds.Contains(element.Id))
                continue;
            if (fix.Missing(element, view, tree.Written) is var (finding, reason))
                Row(finding, element, reason);
        }
        foreach (var (element, faces) in tree.Incomplete)
            Row("Incomplete shape", element, faces > 0 ? faces + " faces of this element could not be built" : "Only a part of the shape could be read");
        foreach (int id in fix.StoreysMissing)
            if (document.GetElement(id) is Element stair)
                Row("Incomplete shape", stair, "Multi-storey stair: the height of one of its levels is not known, that storey is missing");
        foreach (int id in fix.WithoutLightCone(tree.Written))
            if (document.GetElement(id) is Element fixture)
                Row("Light beam left out", fixture, "The fixture is in the NWC. The surface that shows its light beam is not: it is not a part of the building");

        foreach (var group in rows.GroupBy(r => r[0]).OrderBy(g => Findings.Order(g.Key)))
        {
            int count = group.Count();
            switch (group.Key)
            {
                case Findings.NotWritten: result.NotWritten = count; break;
                case Findings.Rule: result.LeftOutByRule = count; continue;
                case "Incomplete shape": result.Incomplete = count; break;
                case "Light beam left out": continue;
            }
            result.Notes.Add(count + " x " + group.Key + " (" + string.Join(", ", group.GroupBy(r => r[2]).OrderByDescending(g => g.Count()).Take(4)
                .Select(g => g.Key + " " + g.Count())) + ")");
        }
        if (rows.Count > 0)
            Csv.Write(checkPart, new[] { "Finding", "Element ID", "Category", "Family", "Name", "Explanation" },
                      rows.OrderBy(r => Findings.Order(r[0])).ThenBy(r => r[2]).ToList());
    }

    private static void AddReadProblems(RvtReadDiagnostics diagnostics, ModelResult result)
    {
        int failed = diagnostics.Streams.Sum(s => s.Failed), limits = diagnostics.LimitHits.Count;
        if (failed > 0)
            result.Notes.Insert(0, failed + " blocks of the RVT file could not be read: elements can be missing without being listed");
        if (limits > 0)
            result.Notes.Insert(0, "The RVT file is over a size limit of the reader: elements can be missing without being listed");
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
