using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace AvaTools.RvtToIfc;

/// <summary>
/// Converts the models one after another, each in its own process, so that a model that crashes, runs out of memory or hangs
/// does not stop the others. A finished IFC gets its final name only at the end; existing files are never replaced.
/// </summary>
public sealed class BatchRunner
{
    private readonly RunOptions _options;
    private readonly CancellationToken _stop;
    private readonly Action<int, string, ModelResult> _show;
    public readonly List<ModelResult> Results = new();
    public string LogPath { get; private set; } = "";

    public BatchRunner(RunOptions options, CancellationToken stop, Action<int, string, ModelResult> show)
    {
        _options = options;
        _stop = stop;
        _show = show;
    }

    public void Run()
    {
        string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CultureInfo.InvariantCulture);
        using var log = new StreamWriter(OpenLog(Path.Combine(_options.Output, "RVT_to_IFC_Log_" + stamp)),
                                         new UTF8Encoding(true)) { AutoFlush = true };
        log.WriteLine(Csv.Line(new[]
        {
            "No", "Model", "Status", "Saved In Revit", "IFC File", "IFC Schema", "IFC Size (bytes)", "IFC Objects With Geometry",
            "Elements Written", "Elements NOT In IFC", "Not In IFC: No 3D Shape", "Box Only", "Approximate Shape", "No Geometry", "Left Out By Rule",
            "Duration (s)", "Check List", "Notes", "Program Version"
        }));
        for (int i = 0; i < _options.Models.Count; i++)
        {
            ModelResult result = _stop.IsCancellationRequested
                ? new ModelResult { Model = _options.Models[i], Status = Status.Stopped }
                : ConvertOne(i);
            Results.Add(result);
            log.WriteLine(Csv.Line(new[]
            {
                (i + 1).ToString(), result.Model, result.Status, result.RevitVersion, result.IfcFile, result.IfcSchema,
                result.IfcBytes.ToString(), result.IfcObjectsWithGeometry.ToString(), result.Written.ToString(),
                result.NotWritten.ToString(), result.NoShape.ToString(), result.BoxOnly.ToString(), result.Approximate.ToString(), result.NoGeometry.ToString(),
                result.LeftOutByRule.ToString(), result.Seconds.ToString("0", CultureInfo.InvariantCulture), result.CheckFile,
                string.Join(" | ", result.Notes), Job.ProgramVersion
            }));
            _show(i, result.Status, result);
        }
    }

    private ModelResult ConvertOne(int index)
    {
        string model = _options.Models[index];
        string part = Path.Combine(_options.Output, "~" + Guid.NewGuid().ToString("N"));
        string ifcPart = part + ".ifc", checkPart = part + ".csv", jobFile = part + ".job", resultFile = part + ".result";
        var watch = Stopwatch.StartNew();
        ModelResult result;
        try
        {
            File.WriteAllText(jobFile, JsonSerializer.Serialize(_options));
            string problem = RunProcess(index, new[] { "--one", model, ifcPart, checkPart, jobFile, resultFile });
            result = problem == null && File.Exists(resultFile)
                ? JsonSerializer.Deserialize<ModelResult>(File.ReadAllText(resultFile))
                : Failed(model, problem ?? "The conversion ended without a result");
            if (result.Status is Status.Exported or Status.Check)
            {
                string free = FreePair(Path.Combine(_options.Output, Path.GetFileNameWithoutExtension(model)));
                File.Move(ifcPart, free + ".ifc");
                result.IfcFile = free + ".ifc";
                if (File.Exists(checkPart))
                {
                    File.Move(checkPart, free + "_check.csv");
                    result.CheckFile = free + "_check.csv";
                }
            }
        }
        catch (Exception ex)
        {
            result = Failed(model, ex.Message);
        }
        foreach (string file in new[] { ifcPart, checkPart, jobFile, resultFile })
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        result.Seconds = watch.Elapsed.TotalSeconds;
        return result;
    }

    private static ModelResult Failed(string model, string reason) =>
        new() { Model = model, Status = Status.Failed, Notes = { reason } };

    /// <summary>Null when the process ended normally, otherwise what went wrong.</summary>
    private string RunProcess(int index, string[] arguments)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath)
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        var errors = new StringBuilder();
        using var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, e) => { if (e.Data != null) _show(index, e.Data, null); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null && errors.Length < 2000) errors.Append(e.Data).Append(' '); };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        var watch = Stopwatch.StartNew();
        while (!process.WaitForExit(200))
        {
            bool late = watch.Elapsed.TotalMinutes > _options.LimitMinutes;
            if (!late && !_stop.IsCancellationRequested)
                continue;
            process.Kill(true);
            process.WaitForExit();
            return late ? "Stopped after the limit of " + _options.LimitMinutes.ToString("0.##", CultureInfo.InvariantCulture) + " minutes"
                        : "Stopped by the user";
        }
        process.WaitForExit();
        return process.ExitCode == 0 ? null : "The conversion crashed (code " + process.ExitCode + "). " + errors;
    }

    private static string FreePair(string stem)
    {
        string free = stem;
        for (int number = 2; File.Exists(free + ".ifc") || File.Exists(free + "_check.csv"); number++)
            free = stem + "_" + number.ToString("00");
        return free;
    }

    /// <summary>A new log file, also when another run started in the same second.</summary>
    private FileStream OpenLog(string stem)
    {
        for (int number = 1; ; number++)
        {
            LogPath = stem + (number == 1 ? "" : "_" + number.ToString("00")) + ".csv";
            try
            {
                return new FileStream(LogPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
            }
            catch (IOException) when (File.Exists(LogPath))
            {
            }
        }
    }
}
