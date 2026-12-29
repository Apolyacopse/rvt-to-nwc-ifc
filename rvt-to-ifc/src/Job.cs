using System.Text.Json;

namespace AvaTools.RvtToIfc;

/// <summary>The IFC versions the reader can write.</summary>
public sealed record IfcChoice(string Key, string Caption, string Preset, string Schema)
{
    public static readonly IfcChoice[] All =
    {
        new("IFC2x3CV2", "IFC2x3 Coordination View 2.0", "ifc2x3-coordination-view-2.0", "IFC2X3"),
        new("IFC4RV", "IFC4 Reference View", "ifc4-reference-view-1.2", "IFC4"),
        new("IFC4DTV", "IFC4 Design Transfer View", "ifc4-design-transfer-view-1.0", "IFC4"),
    };

    public static IfcChoice Find(string key) =>
        All.FirstOrDefault(c => string.Equals(c.Key, key, StringComparison.OrdinalIgnoreCase));

    public override string ToString() => Caption;
}

/// <summary>What the user chose. Saved between runs, and handed to the process that converts one model.</summary>
public sealed class RunOptions
{
    public List<string> Models { get; set; } = new();
    public string Output { get; set; } = "";
    public string Ifc { get; set; } = IfcChoice.All[0].Key;
    public bool RevitParameters { get; set; } = true;
    public bool BaseQuantities { get; set; } = true;
    public bool Rooms { get; set; }
    public double LimitMinutes { get; set; } = 120;

    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AVA_Tools", "rvt_to_ifc.json");

    public static RunOptions Load()
    {
        try
        {
            RunOptions options = JsonSerializer.Deserialize<RunOptions>(File.ReadAllText(SettingsPath)) ?? new RunOptions();
            if (IfcChoice.Find(options.Ifc) == null)
                options.Ifc = IfcChoice.All[0].Key;
            return options;
        }
        catch (Exception)
        {
            return new RunOptions();         // first run or damaged file
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath));
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this));
        }
        catch (Exception)
        {
            // The run matters more than remembering the choices.
        }
    }
}

public static class Status
{
    public const string Waiting = "Waiting", Exported = "EXPORTED", Check = "EXPORTED - CHECK", Failed = "FAILED",
                        Stopped = "NOT RUN - STOPPED";
}

/// <summary>The version of this program, written in the log, in the IFC header and in the window title.</summary>
public static class Job
{
    public static string ProgramVersion { get; } = typeof(Job).Assembly.GetName().Version?.ToString(3) ?? "";
}

/// <summary>The result of one model, one row of the log.</summary>
public sealed class ModelResult
{
    public string Model { get; set; } = "";
    public string Status { get; set; } = "";
    public string RevitVersion { get; set; } = "";
    public string IfcFile { get; set; } = "";
    public string CheckFile { get; set; } = "";
    public string IfcSchema { get; set; } = "";
    public long IfcBytes { get; set; }
    public long IfcObjectsWithGeometry { get; set; }
    public int Written { get; set; }
    public int NotWritten { get; set; }
    public int NoShape { get; set; }
    public int BoxOnly { get; set; }
    public int Approximate { get; set; }
    public int NoGeometry { get; set; }
    public int LeftOutByRule { get; set; }
    public double Seconds { get; set; }
    public List<string> Notes { get; set; } = new();
}
