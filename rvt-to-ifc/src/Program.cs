using System.Globalization;
using System.Text.Json;

namespace AvaTools.RvtToIfc;

/// <summary>
/// Without arguments: the window. With --run: no window, for example for Windows Task Scheduler:
///   AVA_RVT_to_IFC.exe --run --output "D:\IFC" [--ifc IFC2x3CV2|IFC4RV|IFC4DTV] [--no-revit-parameters]
///       [--no-quantities] [--rooms] [--limit-minutes 120] "D:\A.rvt" "D:\B.rvt"
/// Exit code: 0 = every model exported without remarks, 1 = look at the CSV log, 2 = wrong arguments.
/// </summary>
internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 6 && args[0] == "--one")
            return ConvertOne(args);
        if (args.Length > 0)
            return RunWithoutWindow(args);
#if WINDOW
        System.Windows.Forms.Application.EnableVisualStyles();
        System.Windows.Forms.Application.SetCompatibleTextRenderingDefault(false);
        System.Windows.Forms.Application.Run(new MainForm(RunOptions.Load()));
        return 0;
#else
        Console.Error.WriteLine("Add --run to convert without the window");
        return 2;
#endif
    }

    private static int ConvertOne(string[] args)
    {
        ModelResult result;
        try
        {
            var options = JsonSerializer.Deserialize<RunOptions>(File.ReadAllText(args[4]));
            result = ModelConverter.Convert(args[1], args[2], args[3], options, Console.WriteLine);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            result = new ModelResult { Model = args[1], Status = Status.Failed, Notes = { ex.Message } };
        }
        File.WriteAllText(args[5], JsonSerializer.Serialize(result));
        return 0;
    }

    private static int RunWithoutWindow(string[] args)
    {
        RunOptions options;
        try
        {
            options = Parse(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 2;
        }
        var runner = new BatchRunner(options, CancellationToken.None, (index, state, _) =>
            Console.WriteLine("[" + state + "] " + options.Models[index]));
        try
        {
            runner.Run();
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
        Console.WriteLine("Log: " + runner.LogPath);
        return runner.Results.All(r => r.Status == Status.Exported) ? 0 : 1;
    }

    private static RunOptions Parse(string[] args)
    {
        var options = new RunOptions();
        var queue = new Queue<string>(args);
        string Value(string option) => queue.Count > 0 ? queue.Dequeue() : throw new ArgumentException(option + " needs a value");
        bool run = false;
        while (queue.Count > 0)
        {
            string arg = queue.Dequeue();
            switch (arg)
            {
                case "--run": run = true; break;
                case "--no-revit-parameters": options.RevitParameters = false; break;
                case "--no-quantities": options.BaseQuantities = false; break;
                case "--rooms": options.Rooms = true; break;
                case "--output": options.Output = Path.GetFullPath(Value(arg)); break;
                case "--ifc":
                    options.Ifc = IfcChoice.Find(Value(arg))?.Key ?? throw new ArgumentException(
                        "Unknown IFC version. Use one of: " + string.Join(", ", IfcChoice.All.Select(c => c.Key)));
                    break;
                case "--limit-minutes":
                    if (!double.TryParse(Value(arg), NumberStyles.Float, CultureInfo.InvariantCulture, out double minutes) || minutes <= 0)
                        throw new ArgumentException(arg + " needs a number above 0");
                    options.LimitMinutes = minutes;
                    break;
                default:
                    if (arg.StartsWith("--", StringComparison.Ordinal))
                        throw new ArgumentException("Unknown option " + arg);
                    options.Models.Add(Path.GetFullPath(arg));
                    break;
            }
        }
        if (!run)
            throw new ArgumentException("Add --run to convert without the window");
        if (options.Models.Count == 0)
            throw new ArgumentException("No model given");
        if (!Directory.Exists(options.Output))
            throw new ArgumentException("--output needs an existing folder");
        return options;
    }
}
