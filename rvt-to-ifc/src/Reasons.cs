using System.Text.RegularExpressions;

namespace AvaTools.RvtToIfc;

/// <summary>Sorts the elements the exporter left out: a loss the user must know about, a deliberate rule, or not a model element.</summary>
public static class Reasons
{
    // Not a placed model element: types, settings, content of loaded families, group definitions, old copies.
    private static readonly HashSet<string> NotModel = new()
    {
        "block-only-record", "group-template", "record-outside-exact-element-table", "owned-by-family-nonspatial", "type-element",
        "non-physical-category", "no-project-phase-reference", "level-is-not-a-project-level", "terrain-or-group-topography",
    };

    // A placed element that Revit's own exporter leaves out as well.
    private static readonly Dictionary<string, string> Rules = new()
    {
        ["outside-export-phase"] = "Demolished in, or created after, the last phase",
        ["non-primary-design-option"] = "Not in the primary design option",
        ["bounds-under-one-centimetre"] = "Its shape is smaller than 1 cm in every direction, usually an empty placeholder family",
        ["export-to-ifc-flag-no"] = "Export to IFC is set to No in the model",
        ["wall-not-visible"] = "Wall without a shape of its own in the file, for example the host of a stacked wall",
    };

    // No 3D shape found, usually a symbol. Not in Revit's own IFC in any model compared, but a shape that could not be read
    // looks the same, so these are listed apart instead of being hidden.
    private static readonly HashSet<string> NoShape = new() { "geometryless-product", "product-without-body", "no-geometry-or-location" };

    // Categories that hold no building element, whatever the reason.
    private static readonly Regex NotPhysical = new(
        "^(OST_)?(Views?|Viewports?|Sheets|Rooms|Areas|MEPSpaces|HVAC_Zones|Levels|Grids|CLines|.*Lines|.*Tags|.*Dims|Dimensions|" +
        "Constraints|Materials|Cameras|SectionBox|RasterImages|.*Schedule.*|.*Annotation.*|.*Symbols?|DetailComponents|TextNotes|" +
        "Matchline|ReferencePoints|.*Load.*|.*Analytical.*|Phases|SunStudy|ProjectInformation|IOS.*|DesignOption.*|" +
        ".*Systems?|ElectricalCircuit|WireInsulations|Wire|RvtLinks|Dwg.*|.*\\.dwg|Coordination_Model|ProjectBasePoint|" +
        "SharedBasePoint|SitePoint.*|VolumeOfInterest|Viewers|Elev|Sections|Callouts|PlanRegion|FilledRegion|MaskingRegion|" +
        ".*Opening.*|CurtainGrids.*|.*CenterLine|ColorFillSchema|FabricAreas|AreaRein|PathRein|ConduitRun|CableTrayRun|.*Cut|Reveals|Assemblies)$", RegexOptions.IgnoreCase);

    public static bool IsModelCategory(string category) =>
        category.StartsWith("OST_", StringComparison.Ordinal) && !NotPhysical.IsMatch(category);

    public static bool IsNoShapeReason(string reason) => NoShape.Contains(reason);

    public static bool IsRule(string reason) => Rules.ContainsKey(reason);

    public static bool IsNoShape(string category, string reason) => IsModelCategory(category) && NoShape.Contains(reason);

    /// <summary>An unknown reason counts as missing: better one false alarm than one silent loss.</summary>
    public static bool IsMissing(string category, string reason) =>
        IsModelCategory(category) && !NotModel.Contains(reason) && !NoShape.Contains(reason) && !Rules.ContainsKey(reason);

    public static string Explain(string reason) => Rules.TryGetValue(reason, out string text) ? text : reason switch
    {
        "no-ifc-class-for-category" => "The converter cannot write this category",
        "unplaced-owner-proxy" => "Belongs to another record that is not placed in the model, but the owner is not a group: check it in Revit",
        _ when NoShape.Contains(reason) => "No 3D shape found, usually a symbol only. Check it if it should be a real object",
        _ => "Shape or position not usable (" + reason + ")",
    };

    public static string Category(string category) =>
        Regex.Replace(category.StartsWith("OST_", StringComparison.Ordinal) ? category[4..] : category, "(?<=[a-z])(?=[A-Z])", " ");

    public static int Order(string finding) => finding switch
    { "NOT IN IFC" => 0, "NOT IN IFC - no 3D shape" => 1, "BOX ONLY" => 2, "Approximate shape" => 3, "No geometry" => 4,
      ModelFix.Link => 5, ModelFix.CadImport => 6, ModelFix.ModelLine => 7, _ => 8 };
}
