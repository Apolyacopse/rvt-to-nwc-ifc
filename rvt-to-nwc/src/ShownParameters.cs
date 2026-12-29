using System.Globalization;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using RvtIO.Ifc;
using RvtIO.Model;

namespace AvaTools.RvtToNwc;

/// <summary>
/// The parameters of an element as Revit shows them: name, group and value with its unit. The reader has these rules in its IFC part,
/// where they were compared with Revit's own export; this class asks that part for the values and turns them into text.
/// A value that the file does not hold (results that Revit calculates) is left out, never written as 0.
/// </summary>
public sealed class ShownParameters
{
    private const BindingFlags Any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private readonly IfcExporter source;
    private readonly IReadOnlyDictionary<int, Element> byId;
    private readonly MethodInfo properties = Method("ShownProperties"), typeOf = Method("ShownTypeOf"), typeNames = Method("TypeObjectNameParts");
    private readonly bool profile;
    private PropertyInfo groupOf, nameOf, valueOf, idOf;

    public ShownParameters(RevitFileInfo info, IReadOnlyDictionary<int, Element> byId)
    {
        this.byId = byId;
        source = new IfcExporter(IfcExportConfiguration.FromPreset(IfcExportPresetKind.Ifc4ReferenceView12) with
        {
            PropertySets = new IfcPropertySetConfiguration
            {
                ExportRevitPropertySets = true, GroupRevitParametersByGroup = true,
                RevitParameterUnits = IfcRevitParameterUnits.Ifc, RevitParameterNames = IfcRevitParameterNames.Display,
            },
        }, null);
        Set("_userParameters", Read(info, "UserParameters"));
        Set("_pipeSizeSymbol", Read(info, "PipeSizeSymbol"));
        PipeSizeWithoutUnit = Read(info, "PipeSizeSymbol") as string == "";
        Set("_ductSizeSymbol", Read(info, "DuctSizeSymbol"));
        profile = (bool)Read(source, "CurrentProfile");
    }

    /// <summary>The project shows pipe sizes without mm.</summary>
    public bool PipeSizeWithoutUnit { get; }

    /// <summary>The type of the element, also for pipes, ducts, conduits and cable trays, which refer to it in another way.</summary>
    public Element TypeOf(Element element) => (Element)typeOf.Invoke(null, new object[] { element, byId });

    /// <summary>Family and type name. System families have a name in Revit (for example Round Duct) that is not stored on the element.</summary>
    public (string Family, string Type) Names(Element type)
    {
        string full = ((ValueTuple<string, string>)typeNames.Invoke(null, new object[] { type, profile })).Item1 ?? "";
        int colon = full.IndexOf(':');
        return colon > 0 ? (full[..colon].Trim(), full[(colon + 1)..].Trim()) : (null, null);
    }

    public IEnumerable<(string Name, ShownValue Value, int Id, string Key)> Of(Element element, string familyAndType, bool isType)
    {
        var list = (System.Collections.IEnumerable)properties.Invoke(source, new object[] { element, byId, familyAndType, isType });
        foreach (object item in list)
        {
            if (nameOf == null)
                (groupOf, nameOf, valueOf, idOf) = (Property(item, "Group"), Property(item, "Name"), Property(item, "Value"), Property(item, "ParameterId"));
            ShownValue value = Value((string)valueOf.GetValue(item));
            if (!string.IsNullOrWhiteSpace(value.Text))
            {
                var (name, id) = ((string)nameOf.GetValue(item), (int)idOf.GetValue(item));
                yield return (name, value, id, Key(name, id, (string)groupOf.GetValue(item)));
            }
        }
    }

    // The internal name of a parameter in an NWC of Navisworks: the number of a Revit parameter, or the name and the group of another one.
    private static string Key(string name, int id, string group) => "lcldrevit_parameter_" + (id < 0 ? id.ToString(CultureInfo.InvariantCulture)
        : new string(name.Select(c => c < 128 ? c : '?').ToArray()) + Groups.GetValueOrDefault(group ?? ""));

    private static readonly Dictionary<string, string> Groups = new()
    {
        ["Model Properties"] = "_PG_ADSKMODELPROPERTIES", ["Visibility"] = "_PG_VISIBILITY", ["Dimensions"] = "_PG_DIMENSIONS", ["Constraints"] = "_PG_CONSTRAINTS", ["Data"] = "_PG_DATA",
        ["Electrical - Loads"] = "_PG_ELECTRICALLOADS", ["Materials and Finishes"] = "_PG_MATERIALS", ["Mechanical"] = "_PG_MECHANICAL", ["Graphics"] = "_PG_GRAPHICS",
        ["Identity Data"] = "_PG_IDENTITYDATA", ["Text"] = "_PG_TEXT", ["IFC Parameters"] = "_PG_IFC", ["General"] = "_PG_GENERAL", ["Plumbing"] = "_PG_PLUMBING",
        ["Construction"] = "_PG_CONSTRUCTION", ["Mechanical - Flow"] = "_PG_MECHANICALAIRFLOW", ["Mechanical - Loads"] = "_PG_MECHANICALLOADS", ["Electrical"] = "_PG_ELECTRICAL",
        ["Electrical Engineering"] = "_PG_ELECTRICALENGINEERING", ["Structural"] = "_PG_STRUCTURAL", ["Photometrics"] = "_PG_LIGHTPHOTOMETRICS", ["Analytical Model"] = "_PG_ANALYTICALMODEL",
    };

    // Factor from the value of the reader (lengths in mm, temperatures in °C, the rest in SI units) to the unit that is shown, and the number of decimals.
    private static readonly Dictionary<string, (double Factor, string Unit, int Decimals)> Units = new()
    {
        ["IFCLENGTHMEASURE"] = (1, " mm", 3), ["IFCPOSITIVELENGTHMEASURE"] = (1, " mm", 3), ["IFCNONNEGATIVELENGTHMEASURE"] = (1, " mm", 3),
        ["IFCAREAMEASURE"] = (1, " m²", 6), ["IFCVOLUMEMEASURE"] = (1, " m³", 6),
        ["IFCPLANEANGLEMEASURE"] = (1, "°", 6), ["IFCPOSITIVEPLANEANGLEMEASURE"] = (1, "°", 6),
        ["IFCELECTRICVOLTAGEMEASURE"] = (1, " V", 3), ["IFCELECTRICCURRENTMEASURE"] = (1, " A", 3), ["IFCPOWERMEASURE"] = (1, " W", 3),
        ["IFCFREQUENCYMEASURE"] = (1, " Hz", 3), ["IFCVOLUMETRICFLOWRATEMEASURE"] = (1000, " L/s", 6), ["IFCPRESSUREMEASURE"] = (1, " Pa", 3),
        ["IFCMASSMEASURE"] = (1, " kg", 3), ["IFCMASSDENSITYMEASURE"] = (1, " kg/m³", 3), ["IFCFORCEMEASURE"] = (1, " N", 3),
        ["IFCLINEARVELOCITYMEASURE"] = (1, " m/s", 6), ["IFCILLUMINANCEMEASURE"] = (1, " lx", 3), ["IFCLUMINOUSFLUXMEASURE"] = (1, " lm", 3),
        ["IFCLUMINOUSINTENSITYMEASURE"] = (1, " cd", 3), ["IFCTHERMALTRANSMITTANCEMEASURE"] = (1, " W/(m²·K)", 6),
        ["IFCWARPINGCONSTANTMEASURE"] = (1, " m⁶", 12), ["IFCMOMENTOFINERTIAMEASURE"] = (1, " m⁴", 12), ["IFCSECTIONMODULUSMEASURE"] = (1, " m³", 9),
        ["IFCLINEARFORCEMEASURE"] = (1, " N/m", 3), ["IFCSPECIFICHEATCAPACITYMEASURE"] = (1, " J/(kg·K)", 3), ["IFCTHERMALCONDUCTIVITYMEASURE"] = (1, " W/(m·K)", 6),
        ["IFCTHERMODYNAMICTEMPERATUREMEASURE"] = (1, " °C", 3),
    };

    /// <summary>Kinds of value that were met without a unit in <see cref="Units"/>. They are shown as the bare number with the kind.</summary>
    public HashSet<string> WithoutUnit { get; } = new();

    // The kinds that Navisworks keeps as numbers and shows in the units of its own options: how much of its unit (foot, square foot, cubic foot, radian) one of ours is.
    private static readonly Dictionary<string, (int Type, double Factor)> Numbers = new()
    {
        ["IFCLENGTHMEASURE"] = (6, 1 / 304.8), ["IFCPOSITIVELENGTHMEASURE"] = (6, 1 / 304.8), ["IFCNONNEGATIVELENGTHMEASURE"] = (6, 1 / 304.8),
        ["IFCPLANEANGLEMEASURE"] = (7, Math.PI / 180), ["IFCPOSITIVEPLANEANGLEMEASURE"] = (7, Math.PI / 180),
        ["IFCAREAMEASURE"] = (10, 1 / (0.3048 * 0.3048)), ["IFCVOLUMEMEASURE"] = (11, 1 / (0.3048 * 0.3048 * 0.3048)),
        ["IFCREAL"] = (1, 1), ["IFCRATIOMEASURE"] = (1, 1), ["IFCCOUNTMEASURE"] = (1, 1), ["IFCNUMERICMEASURE"] = (1, 1),
    };

    private ShownValue Value(string step)
    {
        string text = Text(step);
        int open = step.IndexOf('(');
        string kind = step[..open], content = step[(open + 1)..^1];
        if (text == null || content.StartsWith('\''))
            return new ShownValue(text);
        if (kind is "IFCBOOLEAN" or "IFCLOGICAL")
            return new ShownValue(text, 3, text == "Yes" ? 1 : 0);
        if (kind == "IFCINTEGER" && int.TryParse(content, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int integer))
            return new ShownValue(text, 2, integer);
        return Numbers.TryGetValue(kind, out var unit) && double.TryParse(content, NumberStyles.Float, CultureInfo.InvariantCulture, out double number)
            ? new ShownValue(text, unit.Type, unit.Type == 1 ? double.Parse(number.ToString("G12", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture) : number * unit.Factor) : new ShownValue(text);
    }

    private string Text(string step)
    {
        int open = step.IndexOf('(');
        string kind = step[..open], content = step[(open + 1)..^1];
        if (content.StartsWith('\''))
            return Decode(content[1..^1]);
        if (kind is "IFCBOOLEAN" or "IFCLOGICAL")
            return content == ".T." ? "Yes" : content == ".F." ? "No" : null;
        if (!double.TryParse(content, NumberStyles.Float, CultureInfo.InvariantCulture, out double number))
            return content;
        if (Units.TryGetValue(kind, out var unit))
            return Round(number * unit.Factor, unit.Decimals) + unit.Unit;
        if (kind is not ("IFCREAL" or "IFCINTEGER" or "IFCRATIOMEASURE" or "IFCCOUNTMEASURE" or "IFCMONETARYMEASURE" or "IFCNUMERICMEASURE"))
            WithoutUnit.Add(kind);
        return kind == "IFCINTEGER" ? content : Round(number, 9);
    }

    private static string Round(double value, int decimals)
    {
        value = Math.Round(value, decimals);
        return (value == 0 ? 0 : value).ToString("0.############", CultureInfo.InvariantCulture);
    }

    /// <summary>Text in an IFC file: doubled quotes and coded characters outside ASCII.</summary>
    private static string Decode(string text)
    {
        text = text.Replace("''", "'");
        text = Regex.Replace(text, @"\\X2\\([0-9A-Fa-f]+)\\X0\\", m => Encoding.BigEndianUnicode.GetString(System.Convert.FromHexString(m.Groups[1].Value)));
        text = Regex.Replace(text, @"\\X4\\([0-9A-Fa-f]+)\\X0\\", m => Encoding.GetEncoding("utf-32BE").GetString(System.Convert.FromHexString(m.Groups[1].Value)));
        text = Regex.Replace(text, @"\\X\\([0-9A-Fa-f]{2})", m => ((char)System.Convert.ToInt32(m.Groups[1].Value, 16)).ToString());
        text = Regex.Replace(text, @"\\S\\(.)", m => ((char)(m.Groups[1].Value[0] + 128)).ToString());
        return text.Replace(@"\\", @"\");
    }

    private static MethodInfo Method(string name) => typeof(IfcExporter).GetMethod(name, Any) ?? throw Missing(name);

    private static PropertyInfo Property(object item, string name) => item.GetType().GetProperty(name, Any) ?? throw Missing(name);

    private static object Read(object item, string name) => Property(item, name).GetValue(item);

    private void Set(string name, object value) => (typeof(IfcExporter).GetField(name, Any) ?? throw Missing(name)).SetValue(source, value);

    private static Exception Missing(string name) => new InvalidOperationException(name + " is not available in this version of RvtIO.");
}

/// <summary>A value as text and, where Navisworks has a kind of number for it, as that number.</summary>
/// <param name="Text">The value with its unit.</param>
/// <param name="Type">Kind in the NWC: 1 number, 2 integer, 3 yes or no, 4 text, 6 length, 7 angle, 8 another element, 10 area, 11 volume.</param>
/// <param name="Number">The value in the unit of the NWC: feet, radians, square or cubic feet.</param>
public readonly record struct ShownValue(string Text, int Type = 4, double Number = 0)
{
    public static implicit operator ShownValue(string text) => new(text);
}
