using System.Text.Json;

namespace AvaTools.RvtToNwc;

/// <summary>What the user chose. Saved between runs, and handed to the process that converts one model.</summary>
public sealed class RunOptions
{
    public List<string> Models { get; set; } = new();
    public string Output { get; set; } = "";
    public double LimitMinutes { get; set; } = 120;

    /// <summary>Models at the same time at most. 0: as many as suits the processor. The free memory always counts too.</summary>
    public int Parallel { get; set; }

    private static string SettingsPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AVA_Tools", "rvt_to_nwc.json");

    public static RunOptions Load()
    {
        try
        {
            return JsonSerializer.Deserialize<RunOptions>(File.ReadAllText(SettingsPath)) ?? new RunOptions();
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

/// <summary>The version of this program, written in the log and in the window title.</summary>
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
    public string NwcFile { get; set; } = "";
    public string CheckFile { get; set; } = "";
    public long NwcBytes { get; set; }
    public long Triangles { get; set; }
    public int Written { get; set; }
    public int NotWritten { get; set; }
    public int Incomplete { get; set; }
    public int LeftOutByRule { get; set; }
    public double Seconds { get; set; }
    public List<string> Notes { get; set; } = new();
}
