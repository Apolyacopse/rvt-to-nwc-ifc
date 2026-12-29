using System.Reflection;
using System.Text.RegularExpressions;
using RvtIO.Model;

namespace AvaTools.RvtToNwc;

/// <summary>
/// The master 3D view as fixed rules. Detail level Fine, every phase (phase filter None), primary design options, original elements and not parts, model
/// categories only, no section box, no crop, no view template, no temporary hiding. Never written: grids, levels, rooms, areas,
/// spaces, zones, annotation, analytical elements, imported or linked CAD, linked models.
/// The views saved in the model are not read: hiding an element or a category there changes nothing here.
/// </summary>
public sealed class MasterView
{
    public const string Rules = "Detail level Fine; all phases; primary design options; original elements, no parts; model categories; shared coordinates; no section box; " +
        "no CAD, grids, levels, rooms, spaces, annotation, analytical elements or linked models";

    private const int Parts = -2000269, Foundations = -2001300;

    // Categories that are not model categories of the master view, by the built-in name.
    private static readonly Regex Excluded = new(
        "^(OST_)?(Views?|Viewports?|Sheets|Rooms|Areas|MEPSpaces|HVAC_Zones|Levels|Grids|CLines|.*Tags|.*Dims|Dimensions|" +
        "Constraints|Materials|Cameras|SectionBox|RasterImages|.*Schedule.*|.*Annotation.*|.*Symbols?|DetailComponents|TextNotes|" +
        "Matchline|ReferencePoints|.*Load.*|.*Analytical.*|Phases|SunStudy|ProjectInformation|IOS.*|DesignOption.*|" +
        "(?!(OST_)?(Furniture|Curta|StructuralFraming)).*Systems?|ElectricalCircuit|WireInsulations|Wire|RvtLinks|Dwg.*|.*\\.(dwg|dxf|dgn|sat|skp|3dm|stl|obj)|Coordination_Model|ProjectBasePoint|" +
        "SharedBasePoint|SitePoint.*|VolumeOfInterest|Viewers|Elev|Sections|Callouts|PlanRegion|FilledRegion|MaskingRegion|" +
        "CurtainGrids.*|.*CenterLine|ColorFillSchema|FabricAreas|AreaRein|PathRein|ConduitRun|CableTrayRun|.*Cut|Assemblies|" +
        "RoomSeparationLines|MEPSpaceSeparationLines|AreaSchemeLines|SketchLines|PropertyLines?)$", RegexOptions.IgnoreCase);

    private static readonly MethodInfo EnglishName = typeof(Element).Assembly.GetType("RvtIO.Lookup.EnglishCategoryNames")
        ?.GetMethod("Get", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);

    private readonly Dictionary<int, Element> byId = new();

    public MasterView(RevitFileInfo info)
    {
        foreach (Element element in info.Elements)
            byId.TryAdd(element.Id, element);
    }

    /// <summary>Null when the master view shows the element, otherwise the reason in words.</summary>
    public string Hides(Element element)
    {
        string kind = ModelFix.ClassOf(element);
        if (kind == "RvtLinkInstance")
            return "Linked model. Convert the linked file as well and append its NWC in Navisworks";
        if (kind == "ImportInstance" || kind.StartsWith("Import", StringComparison.Ordinal))
            return "Imported or linked CAD file: never written";
        if (element.OwnerViewId is > 0)
            return "Belongs to one view only";
        if (element.CategoryId is not int category)
            return "Has no category";
        if (category == Parts)
            return "Part: the original element is written instead";
        if (category >= 0 || Excluded.IsMatch(element.Category ?? ""))
            return "Category is off in the master view";
        return null;
    }

    /// <summary>A foundation slab is stored as a floor. Its type has the right category.</summary>
    public int? CategoryId(Element element) => ModelFix.ClassOf(element) == "Floor" && byId.TryGetValue(element.TypeId, out Element type) && type.CategoryId == Foundations
        ? Foundations : element.CategoryId;

    /// <summary>The category as Revit and Navisworks show it in English.</summary>
    public string CategoryName(Element element)
    {
        string name = CategoryId(element) is int id ? EnglishName?.Invoke(null, new object[] { id }) as string : null;
        if (!string.IsNullOrEmpty(name))
            return name;
        name = element.Category ?? "";
        return Regex.Replace(name.StartsWith("OST_", StringComparison.Ordinal) ? name[4..] : name, "(?<=[a-z])(?=[A-Z])", " ");
    }
}
