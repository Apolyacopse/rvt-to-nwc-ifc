using System.Reflection;
using RvtIO;
using RvtIO.Model;

namespace AvaTools.RvtToNwc;

/// <summary>
/// Corrects what the reader gets wrong before the NWC is written, and explains why some records are rightly not in the NWC.
/// Every correction uses the element's own stored type or owner. Nothing is guessed from names.
/// </summary>
public sealed class ModelFix
{
    private const int PipeCurves = -2008044, DuctCurves = -2008000, FlexPipe = -2008050, FlexDuct = -2008020, CableTray = -2008130, Conduit = -2008132;
    private const int LightingFixtures = -2001120, LevelElevation = -1007102, OverallSize = -1150434, PipeDiameter = -1140225, CurtainPanels = -2000170, CurtainMullions = -2000171;

    private static readonly HashSet<string> CurveClasses = new()
        { "RbsPipeCurve", "RbsDuctCurve", "RbsFlexPipeCurve", "RbsFlexDuctCurve", "CableTray", "Conduit", "RbsCableTray", "RbsConduit" };

    private static readonly HashSet<string> InstanceClasses = new()
    {
        "FamilyInstance", "Wall", "SWall", "Floor", "Ceiling", "RoofBase", "FootPrintRoof", "ExtrusionRoof", "Stairs", "StairsElement", "StairsRun", "StairsLanding",
        "Railing", "HostedSweep", "WallSweep", "DirectShape", "RbsConduitCurve", "RbsCableTrayCurve", "RbsPipeInsulation", "RbsDuctInsulation", "RbsDuctLining", "Rebar", "FabricSheet", "Text3dElem",
    };

    private static readonly PropertyInfo OwnerId = Internal("SerializedUnplacedOwnerId"), RootClass = Internal("RootClassName"), LightSource = Internal("LightSourceGeometry"),
        GroupTemplate = Internal("IsGroupTemplate"), DesignOption = Internal("NativeHeaderDesignOptionId"), PrimaryOption = Internal("NativePrimaryDesignOptionId"),
        IsSymbol = Internal("NativeIsSymbol"), ReadReferences = Internal("ReadReferences"), ConnectorSystems = Internal("SerializedConnectorSystems"), ConnectorGraph = Internal("SerializedConnectorGraph"), TypeThickness = Internal("ValidatedWallTypeThicknessFeet"), MepSystem = Internal("SerializedMepSystem"), OwningElement = Internal("SerializedOwningElementId"), StairLevel = Internal("SerializedStairBaseLevelId"), StairCopies = Internal("SerializedStairCopyLevelIds");

    private static readonly PropertyInfo FaceNode = InternalOf(typeof(GeoFace), "GeometryNode"), FaceStyle = InternalOf(typeof(GeoFace), "GeometryStyle"),
        FaceMaterial = InternalOf(typeof(GeoFace), "RenderStyleId"), FaceNestedMaterial = InternalOf(typeof(GeoFace), "NestedRenderStyleId");

    private readonly Dictionary<int, Element> byId = new();
    private readonly Dictionary<int, List<int>> nestedOf = new();

    private readonly HashSet<int> insulated = new();        // pipes, ducts and fittings with insulation or lining
    private readonly HashSet<int> curtainWalls = new();     // walls with at least one panel or mullion
    private readonly HashSet<int> primaryOptions = new();
    private readonly HashSet<int> conesRemoved = new();

    public int NamesCorrected { get; private set; }

    public ModelFix(RevitFileInfo info)
    {
        foreach (Element element in info.Elements)
            byId.TryAdd(element.Id, element);
        foreach (Element element in byId.Values)
        {
            if (PrimaryOption.GetValue(element) is int primary and > 0)
                primaryOptions.Add(primary);
            if (InsulatedBy(element) is Element carrier)
                insulated.Add(carrier.Id);
            if (element.CategoryId is CurtainPanels or CurtainMullions && element.HostId is int wall)
                curtainWalls.Add(wall);
            if (element.SuperInstanceId is int parent and > 0)
            {
                if (!nestedOf.TryGetValue(parent, out List<int> parts))
                    nestedOf[parent] = parts = new List<int>();
                parts.Add(element.Id);
            }
        }
    }

    public void Apply()
    {
        foreach (Element element in byId.Values)
        {
            // The reader gives many pipes and ducts the name of the pressure drop method instead of the name of their type.
            if (element.CategoryId is PipeCurves or DuctCurves or FlexPipe or FlexDuct or CableTray or Conduit
                && CurveClasses.Contains(ClassOf(element)) && element.TypeId > 0
                && byId.TryGetValue(element.TypeId, out Element type) && type.CategoryId == element.CategoryId
                && !string.IsNullOrWhiteSpace(type.Name) && type.Name != element.Name)
            {
                element.Name = type.Name;
                if (element.CategoryId == PipeCurves)
                    element.FamilyName ??= "Pipe Types";
                NamesCorrected++;
            }
            // The light cone of a lighting fixture is a symbol for renderings, not a part of the building.
            if (LightSource.GetValue(element) != null)
                LightSource.SetValue(element, null);
            if (element.CategoryId == LightingFixtures && RemoveLightCone(element.Geometry))
                conesRemoved.Add(element.Id);
        }
    }

    /// <summary>
    /// Some fixture families hold the light beam as a loose surface: faces without solid, material or style next to the real solids of
    /// the fixture. Revit does not export it. A fixture that has no solid at all keeps every face.
    /// </summary>
    private static bool RemoveLightCone(GeometryData geometry)
    {
        if (geometry?.BrepSolids is not { Count: > 0 } solids || solids.Any(s => !s.IsClosed) || geometry.Faces is not { Count: > 0 } faces)
            return false;
        int lastOfSolids = solids.Max(s => s.FaceIndices.Max());
        int first = faces.Count;
        while (first > lastOfSolids + 1 && Loose(faces[first - 1]))
            first--;
        // Only when every loose face is at the end of the list: the solids point into it by number.
        if (first == faces.Count || faces.Take(first).Any(Loose))
            return false;
        geometry.Faces = faces.Take(first).ToList();
        return true;

        static bool Loose(GeoFace face) => FaceNode.GetValue(face) is 0 && FaceStyle.GetValue(face) is <= 0
            && FaceMaterial.GetValue(face) is null or <= 0 && FaceNestedMaterial.GetValue(face) is null or <= 0;
    }

    /// <summary>Fixtures in the NWC whose light beam was left out.</summary>
    public IEnumerable<int> WithoutLightCone(ISet<int> written) => byId.Values
        .Where(e => written.Contains(e.Id) && (conesRemoved.Contains(e.Id) || conesRemoved.Contains(e.TypeId))).Select(e => e.Id);

    /// <summary>Inside a group definition the file keeps a master copy of every member. The placed groups have their own elements.</summary>
    public bool InGroupDefinition(Element element) =>
        (bool)GroupTemplate.GetValue(element) || byId.TryGetValue(Owner(element), out Element owner) && ClassOf(owner) == "ElementGroupType";

    /// <summary>
    /// The shape that a family type keeps around the origin of the model, and the topology that Revit keeps for its plan regions. The reader
    /// can give them as if they were placed. They are no objects in the building.
    /// </summary>
    public static bool NotPlaced(Element element) => (bool)IsSymbol.GetValue(element) || ClassOf(element) is "FamilySymbol" or "AllPlanTopologies";

    /// <summary>The type that the element itself refers to. Null when that is not a type of the same category.</summary>
    public Element TypeOf(Element element) => element.TypeId > 0 && byId.TryGetValue(element.TypeId, out Element type) && !string.IsNullOrWhiteSpace(type.Name)
        && (type.CategoryId == element.CategoryId || type.CategoryId == null && ClassOf(type) == ClassOf(element) + "Type") ? type : null;

    /// <summary>The stair that a run, a landing or a support belongs to.</summary>
    public Element StairOf(Element element) =>
        ClassOf(element) is "StairsRun" or "StairsLanding" or "StairsSupport" && byId.TryGetValue(OwningId(element), out Element stair) && ClassOf(stair) == "StairsElement" ? stair : null;

    /// <summary>The pipe, duct or fitting that this insulation or lining covers.</summary>
    public Element InsulatedBy(Element element) =>
        ClassOf(element) is "RbsPipeInsulation" or "RbsDuctInsulation" or "RbsDuctLining" ? byId.GetValueOrDefault(OwningId(element)) : null;

    public bool Insulated(Element element) => insulated.Contains(element.Id);

    /// <summary>
    /// Thickness in feet of the insulation on the nearest insulated pipes along the connections of this element. Half of what a pipe is wider with
    /// its insulation than its own size. Null when none is near or when they differ.
    /// </summary>
    public double? InsulationBeside(Element element)
    {
        var seen = new HashSet<int> { element.Id };
        var open = new List<Element> { element };
        for (int step = 0; step < 6 && open.Count > 0; step++)
        {
            open = open.SelectMany(Connected).Where(e => insulated.Contains(e.Id) && seen.Add(e.Id)).ToList();
            var found = open.Where(e => e.CategoryId == PipeCurves).Select(Thickness).ToList();
            if (found.Count > 0)
                return found.All(t => t is double each && Math.Abs(each - found[0].Value) < 1e-5) ? found[0] : null;
        }
        return null;
    }

    private static double? Thickness(Element pipe) =>
        pipe.Parameters?.FirstOrDefault(p => p.Id == OverallSize && p.HasRevitValue)?.Value is string size && size.StartsWith('ø') && size.EndsWith(" mm", StringComparison.Ordinal)
        && double.TryParse(size[1..^3], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double outside)
        && pipe.Parameters.FirstOrDefault(p => p.Id == PipeDiameter && p.HasRevitValue)?.Value is double inside && outside / 304.8 - inside is var both and > 0 ? both / 2 : null;

    private IEnumerable<Element> Connected(Element element)
    {
        if (ConnectorGraph.GetValue(element) is IReadOnlyList<(int Index, int Direction, IReadOnlyList<(int Id, int Index, int Type)> Refs)> connectors)
            foreach (var connector in connectors)
                foreach (var other in connector.Refs)
                    if (other.Id != element.Id && byId.TryGetValue(other.Id, out Element next))
                        yield return next;
    }

    /// <summary>
    /// Thickness in feet of the type of a wall with one layer, 0 for every other. The layers of a wall can end at different places in a corner, and
    /// then the area that Revit shows is not that of the side (up to 7 % apart in the comparison).
    /// </summary>
    public static double WallThickness(Element element) => element.Layers is { Count: 1 } ? TypeThickness.GetValue(element) as double? ?? 0 : 0;

    /// <summary>The piping and duct systems that the connectors of an element belong to: name and type of each, in the order of the connectors.</summary>
    public IReadOnlyList<(string Name, int Type)> SystemsOf(Element element)
    {
        var systems = new List<(string, int)>();
        if (ConnectorSystems.GetValue(element) is System.Collections.IEnumerable connectors)
            foreach (object connector in connectors)
                if (connector is int id and > 0 && byId.TryGetValue(id, out Element system) && MepSystem.GetValue(system) is ValueTuple<string, int> named && !systems.Contains(named))
                    systems.Add(named);
        return systems;
    }

    /// <summary>
    /// Heights in feet at which the shape stands. One, 0, for everything except the parts of a multi-storey stair: the file holds them for the
    /// lowest storey, with the list of the levels where the stair is repeated.
    /// </summary>
    public IEnumerable<double> StoreyHeights(Element element)
    {
        yield return 0;
        if (StairOf(element) is not Element stair || StairCopies.GetValue(stair) is not int[] { Length: > 0 } copies)
            yield break;
        double? start = Elevation(StairLevel.GetValue(stair) as int?);
        foreach (int level in copies)
            if (Elevation(level) - start is double height && Math.Abs(height) > 0.001)
                yield return height;
            else
                StoreysMissing.Add(stair.Id);
    }

    /// <summary>Multi-storey stairs with a level whose height is not known.</summary>
    public HashSet<int> StoreysMissing { get; } = new();

    private double? Elevation(int? level) => level is int id && byId.TryGetValue(id, out Element element)
        && element.Parameters?.FirstOrDefault(p => p.Id == LevelElevation && p.HasRevitValue)?.Value is double height ? height : null;

    /// <summary>
    /// Why the own shape of an element is not drawn: a curtain wall keeps a solid box behind its panels, and an empty panel is an opening.
    /// Null for everything else.
    /// </summary>
    public string EmptyHost(Element element)
    {
        if (element.FamilyName == "Empty System Panel")
            return "Empty panel of a curtain wall: an opening";
        return ClassOf(element) is "SWall" or "Wall" && curtainWalls.Contains(element.Id) && byId.TryGetValue(element.TypeId, out Element type) && ClassOf(type).Contains("CurtainWall")
            ? "Curtain wall: its panels and mullions are separate elements" : null;
    }

    /// <summary>The railing in the NWC whose shape already holds this rail, support or baluster.</summary>
    private bool InRailing(Element element, ISet<int> written)
    {
        for (int depth = 0; depth < 5 && element != null; depth++)
        {
            if (ClassOf(element) == "BaseRailing")
                return written.Contains(element.Id);
            element = byId.GetValueOrDefault(OwningId(element)) ?? byId.GetValueOrDefault(element.SuperInstanceId ?? 0) ?? byId.GetValueOrDefault(element.HostId ?? 0);
        }
        return false;
    }

    /// <summary>Why a placed element is not in the NWC. Null for types, settings, views and everything else that is not an object in the building.</summary>
    public (string Finding, string Why)? Missing(Element element, MasterView view, ISet<int> written)
    {
        string kind = ClassOf(element);
        if (kind == "RvtLinkInstance")
            return (Findings.Link, view.Hides(element));
        if (kind == "ImportInstance")
            return (Findings.Rule, view.Hides(element));
        if (!(InstanceClasses.Contains(kind) || CurveClasses.Contains(kind)) || view.Hides(element) != null)
            return null;
        if (DesignOption.GetValue(element) is int option and > 0 && !primaryOptions.Contains(option))
            return (Findings.Rule, "Belongs to a design option that is not the primary one: hidden in a 3D view, as in Revit");
        if (InGroupDefinition(element))
            return (Findings.Rule, "Master copy inside the definition of a group, not an object in the building");
        if (EmptyHost(element) is string empty)
            return (Findings.Rule, empty);
        if (InRailing(element, written))
            return (Findings.Rule, "Its shape is in the NWC as a part of the railing");
        if (NestedWritten(element.Id, written) is int parts and > 0)
            return (Findings.Rule, "Parent of a nested family without a 3D shape of its own. Its " + parts + " nested parts are in the NWC");
        if (kind == "Wall" || kind == "SWall" || kind is "Stairs" or "StairsElement" or "Railing")
            return (Findings.NoShape, "No shape of its own in the file. Normal for the host of a stacked wall, a curtain wall or a stair, whose parts are separate elements");
        return element.Geometry?.Faces is not { Count: > 0 }
            ? (Findings.NoShape, "No 3D shape found in the file: an opening, a clearance zone or a 2D symbol. Check it if it should be a real object")
            : (Findings.NotWritten, "The shape in the file could not be built");
    }

    /// <summary>Nested parts of this element that are in the NWC, at any depth.</summary>
    public int NestedWritten(int id, ISet<int> written)
    {
        int count = 0;
        var seen = new HashSet<int> { id };
        var open = new Stack<int>(seen);
        while (open.TryPop(out int parent))
            foreach (int part in nestedOf.GetValueOrDefault(parent) ?? new List<int>())
                if (seen.Add(part))
                {
                    count += written.Contains(part) ? 1 : 0;
                    open.Push(part);
                }
        return count;
    }

    /// <summary>The numbers of the elements that an element names in the file.</summary>
    public static IEnumerable<int> References(Element element) => ReadReferences.GetValue(element) as IEnumerable<int> ?? Array.Empty<int>();

    private static int OwningId(Element element) => (int?)OwningElement.GetValue(element) ?? 0;

    private static int Owner(Element element) => (int?)OwnerId.GetValue(element) ?? 0;

    public static string ClassOf(Element element) => (string)RootClass.GetValue(element) ?? "";

    private static PropertyInfo Internal(string name) => InternalOf(typeof(Element), name);

    private static PropertyInfo InternalOf(Type type, string name) =>
        type.GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
        ?? throw new InvalidOperationException(name + " is not available in this version of RvtIO.");
}

/// <summary>The words in the first column of the check list, in the order of importance.</summary>
public static class Findings
{
    public const string NotWritten = "NOT IN NWC", NoShape = "No shape of its own", Link = "Linked model", Rule = "Left out by rule";

    public static int Order(string finding) => finding switch
    { NotWritten => 0, "Incomplete shape" => 1, Link => 2, NoShape => 3, "Light beam left out" => 4, _ => 5 };
}
