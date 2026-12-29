using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace AvaTools.RvtToNwc;

/// <summary>
/// Converts several models at the same time, as many as the free memory allows, each in its own process, so that a model that crashes, runs
/// out of memory or hangs does not stop the others. A finished NWC gets its final name only at the end; existing files are never replaced.
/// </summary>
public sealed class BatchRunner
{
    private readonly RunOptions _options;
    private readonly CancellationToken _stop;
    private readonly Action<int, string, ModelResult> _show;
    private const long GigaByte = 1L << 30;
    private readonly object _names = new();
    private readonly ConcurrentDictionary<int, long> _memory = new();               // of the models that are being converted
    private readonly ConcurrentDictionary<int, bool> _crashedInCompany = new();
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
        using var log = new StreamWriter(OpenLog(Path.Combine(_options.Output, "RVT_to_NWC_Log_" + stamp)),
                                         new UTF8Encoding(true)) { AutoFlush = true };
        log.WriteLine(Csv.Line(new[]
        {
            "No", "Model", "Status", "Saved In Revit", "NWC File", "NWC Size (bytes)", "Elements Written", "Triangles",
            "Elements NOT In NWC", "Incomplete Shape", "Left Out By Rule", "Duration (s)", "Check List", "Notes", "Program Version"
        }));
        // The largest model first: it takes longest, and the small ones fill the rest of the memory beside it.
        var waiting = Enumerable.Range(0, _options.Models.Count).OrderByDescending(Size).ToList();
        var running = new List<(int Index, Task<ModelResult> Work)>();
        var alone = new List<int>();            // crashed beside other models: once more, with the whole computer for itself
        while (waiting.Count + running.Count + alone.Count > 0)
        {
            foreach (var job in running.Where(r => r.Work.IsCompleted).ToList())
            {
                running.Remove(job);
                if (_crashedInCompany.TryRemove(job.Index, out _) && !_stop.IsCancellationRequested)
                {
                    alone.Add(job.Index);
                    _show(job.Index, Status.Waiting, null);
                }
                else
                    Finish(log, job.Index, job.Work.Result);
            }
            if (_stop.IsCancellationRequested)
            {
                foreach (int index in waiting.Concat(alone).Order())
                    Finish(log, index, new ModelResult { Model = _options.Models[index], Status = Status.Stopped });
                waiting.Clear();
                alone.Clear();
            }
            int next = running.Count == 0 ? (waiting.Count > 0 ? waiting[0] : alone.Count > 0 ? alone[0] : -1)
                : running.Count < Together ? waiting.FindIndex(Fits) is int place and >= 0 ? waiting[place] : -1 : -1;
            if (next >= 0)
            {
                bool company = waiting.Remove(next);
                if (!company)
                    alone.Remove(next);
                _memory[next] = 0;
                running.Add((next, Task.Factory.StartNew(() => ConvertOne(next, company), TaskCreationOptions.LongRunning)));
            }
            else if (running.Count > 0)
                Task.WaitAny(running.Select(r => (Task)r.Work).ToArray(), 500);
        }
        Results.Sort((x, y) => _options.Models.IndexOf(x.Model).CompareTo(_options.Models.IndexOf(y.Model)));
    }

    /// <summary>Models at the same time. Reading keeps two to four processor cores busy.</summary>
    private int Together => _options.Parallel > 0 ? _options.Parallel : Math.Clamp(Environment.ProcessorCount / 4, 1, 4);

    private long Size(int index)
    {
        try
        {
            using FileStream file = File.OpenRead(_options.Models[index]);      // the size of the file itself, also behind a link
            return file.Length;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    // Measured with free memory left: up to 6.1 GB for a model of 188 MB and 10.5 GB for one of 339 MB. With less the reader still runs, it gives
    // memory back sooner.
    private long Need(int index) => 2 * GigaByte + 22 * Size(index);

    /// <summary>True when the free memory is enough for this model on top of what the running ones will still take.</summary>
    private bool Fits(int index)
    {
        long promised = _memory.Sum(job => Math.Max(0, Need(job.Key) - job.Value));
        return FreeMemory.Bytes() - promised - GigaByte >= Need(index);
    }

    private void Finish(StreamWriter log, int index, ModelResult result)
    {
        Results.Add(result);
        log.WriteLine(Csv.Line(new[]
        {
            (index + 1).ToString(), result.Model, result.Status, result.RevitVersion, result.NwcFile, result.NwcBytes.ToString(),
            result.Written.ToString(), result.Triangles.ToString(), result.NotWritten.ToString(), result.Incomplete.ToString(),
            result.LeftOutByRule.ToString(), result.Seconds.ToString("0", CultureInfo.InvariantCulture), result.CheckFile,
            string.Join(" | ", result.Notes), Job.ProgramVersion
        }));
        _show(index, result.Status, result);
    }

    private ModelResult ConvertOne(int index, bool company)
    {
        string model = _options.Models[index];
        string part = Path.Combine(_options.Output, "~" + Guid.NewGuid().ToString("N"));
        string nwcPart = part + ".nwc", checkPart = part + ".csv", resultFile = part + ".result";
        var watch = Stopwatch.StartNew();
        ModelResult result;
        try
        {
            string problem = RunProcess(index, company, new[] { "--one", model, nwcPart, checkPart, resultFile });
            result = problem == null && File.Exists(resultFile)
                ? JsonSerializer.Deserialize<ModelResult>(File.ReadAllText(resultFile))
                : Failed(model, problem ?? "The conversion ended without a result");
            if (result.Status is Status.Exported or Status.Check)
            {
                lock (_names)
                {
                    string free = FreePair(Path.Combine(_options.Output, Path.GetFileNameWithoutExtension(model)));
                    File.Move(nwcPart, free + ".nwc");
                    result.NwcFile = free + ".nwc";
                    if (File.Exists(checkPart))
                    {
                        File.Move(checkPart, free + "_check.csv");
                        result.CheckFile = free + "_check.csv";
                    }
                }
            }
        }
        catch (Exception ex)
        {
            result = Failed(model, ex.Message);
        }
        foreach (string file in new[] { nwcPart, checkPart, resultFile })
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        _memory.TryRemove(index, out _);
        result.Seconds = watch.Elapsed.TotalSeconds;
        return result;
    }

    private static long MemoryOf(Process process)
    {
        try
        {
            process.Refresh();
            return process.WorkingSet64;
        }
        catch (InvalidOperationException)
        {
            return 0;           // it has just ended
        }
    }

    private static ModelResult Failed(string model, string reason) =>
        new() { Model = model, Status = Status.Failed, Notes = { reason } };

    /// <summary>Null when the process ended normally, otherwise what went wrong.</summary>
    private string RunProcess(int index, bool company, string[] arguments)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath)
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string argument in arguments)
            start.ArgumentList.Add(argument);
        // Several heaps let the threads of the reader work at the same time instead of waiting for the memory manager. The number is hexadecimal.
        start.Environment["DOTNET_gcServer"] = "1";
        start.Environment["DOTNET_GCHeapCount"] = Math.Clamp(Environment.ProcessorCount / 2, 2, 4).ToString("X");
        var errors = new StringBuilder();
        using var process = new Process { StartInfo = start };
        process.OutputDataReceived += (_, e) => { if (e.Data != null) _show(index, e.Data, null); };
        process.ErrorDataReceived += (_, e) => { if (e.Data != null && errors.Length < 2000) errors.Append(e.Data).Append(' '); };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        var watch = Stopwatch.StartNew();
        bool shared = false;
        while (!process.WaitForExit(200))
        {
            bool late = watch.Elapsed.TotalMinutes > _options.LimitMinutes;
            if (!late && !_stop.IsCancellationRequested)
            {
                _memory[index] = MemoryOf(process);
                if (_memory.Count > 1)
                    shared = true;
                continue;
            }
            process.Kill(true);
            process.WaitForExit();
            return late ? "Stopped after the limit of " + _options.LimitMinutes.ToString("0.##", CultureInfo.InvariantCulture) + " minutes"
                        : "Stopped by the user";
        }
        process.WaitForExit();
        if (process.ExitCode != 0 && company && shared)
            _crashedInCompany[index] = true;
        return process.ExitCode == 0 ? null : "The conversion crashed (code " + process.ExitCode + "). " + errors;
    }

    private static string FreePair(string stem)
    {
        string free = stem;
        for (int number = 2; File.Exists(free + ".nwc") || File.Exists(free + "_check.csv"); number++)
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

/// <summary>The memory that a new program can take now without pushing others out.</summary>
internal static class FreeMemory
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Status
    {
        public uint Length, Load;
        public ulong TotalPhysical, FreePhysical, TotalCommit, FreeCommit, TotalVirtual, FreeVirtual, FreeExtended;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref Status status);

    /// <summary>0 when it cannot be read: then one model runs at a time.</summary>
    public static long Bytes()
    {
        if (OperatingSystem.IsWindows())
        {
            var status = new Status { Length = (uint)Marshal.SizeOf<Status>() };
            return GlobalMemoryStatusEx(ref status) ? (long)Math.Min(status.FreePhysical, status.FreeCommit) : 0;
        }
        string line = File.Exists("/proc/meminfo") ? File.ReadLines("/proc/meminfo").FirstOrDefault(l => l.StartsWith("MemAvailable:", StringComparison.Ordinal)) : null;
        return line != null && long.TryParse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1], out long kilobytes) ? kilobytes * 1024 : 0;
    }
}
