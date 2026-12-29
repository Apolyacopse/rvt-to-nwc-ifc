using System.Reflection;
using RvtIO;
using RvtIO.Model;

namespace AvaTools.RvtToIfc;

/// <summary>
/// Corrects what the reader gets wrong before the IFC is written, and explains why some records are rightly not in the IFC.
/// Every correction uses the element's own stored type or owner. Nothing is guessed from names.
/// </summary>
public sealed class ModelFix
{
    private const int PipeCurves = -2008044, DuctCurves = -2008000, FlexPipe = -2008050, FlexDuct = -2008020, CableTray = -2008130, Conduit = -2008132;
    private const int SecurityDevices = -2008079, FireAlarmDevices = -2008085, NurseCallDevices = -2008077, CommunicationDevices = -2008081, LightingFixtures = -2001120;

    private static readonly HashSet<string> CurveClasses = new()
        { "RbsPipeCurve", "RbsDuctCurve", "RbsFlexPipeCurve", "RbsFlexDuctCurve", "CableTray", "Conduit", "RbsCableTray", "RbsConduit" };

    private static readonly HashSet<string> InstanceClasses = new()
    {
        "FamilyInstance", "Wall", "Floor", "Ceiling", "RoofBase", "FootPrintRoof", "ExtrusionRoof", "Stairs", "StairsRun", "StairsLanding",
        "Railing", "HostedSweep", "WallSweep", "DirectShape", "RbsConduitCurve", "RbsCableTrayCurve", "RbsPipeInsulation", "RbsDuctInsulation", "RbsDuctLining", "Rebar", "FabricSheet",
    };

    private static readonly PropertyInfo OwnerId = Internal("SerializedUnplacedOwnerId"), RootClass = Internal("RootClassName"), LightSource = Internal("LightSourceGeometry");

    private static readonly PropertyInfo FaceNode = InternalOf(typeof(GeoFace), "GeometryNode"), FaceStyle = InternalOf(typeof(GeoFace), "GeometryStyle"),
        FaceMaterial = InternalOf(typeof(GeoFace), "RenderStyleId"), FaceNestedMaterial = InternalOf(typeof(GeoFace), "NestedRenderStyleId");

    private readonly Dictionary<int, Element> byId = new();
    private readonly Dictionary<int, int> placedGroups = new();
    private readonly Dictionary<int, List<int>> nestedOf = new();

    private readonly HashSet<int> conesRemoved = new();

    public int NamesCorrected { get; private set; }

    public ModelFix(RevitFileInfo info)
    {
        foreach (Element element in info.Elements)
            byId.TryAdd(element.Id, element);
        foreach (Element element in byId.Values)
        {
            if (ClassOf(element) == "ElementGroup" && Owner(element) <= 0)
                placedGroups[element.TypeId] = placedGroups.GetValueOrDefault(element.TypeId) + 1;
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
            // The exporter has no IFC class for these devices and drops the ones with a simple shape. They are written like the
            // communication devices next to them: as IfcBuildingElementProxy. The category text of the element is not changed.
            if (element.CategoryId is SecurityDevices or FireAlarmDevices or NurseCallDevices && ClassOf(element) == "FamilyInstance")
                element.CategoryId = CommunicationDevices;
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

    /// <summary>Fixtures in the IFC whose light beam was left out.</summary>
    public IEnumerable<int> WithoutLightCone(ISet<int> written) => byId.Values
        .Where(e => written.Contains(e.Id) && (conesRemoved.Contains(e.Id) || conesRemoved.Contains(e.TypeId))).Select(e => e.Id);

    /// <summary>Null when the element is a real loss, otherwise why it is rightly not in the IFC on its own.</summary>
    public string NotALoss(int id, string reason, ISet<int> written)
    {
        if (!byId.TryGetValue(id, out Element element))
            return null;
        if (byId.TryGetValue(Owner(element), out Element owner) && ClassOf(owner) == "ElementGroupType")
        {
            int placed = placedGroups.GetValueOrDefault(owner.Id);
            return "Master copy inside the definition of group '" + owner.Name + "', not an object in the building. " + (placed > 0
                ? "The group is placed " + placed + " times and those copies are separate elements"
                : "The group is not placed in the model");
        }
        if (Reasons.IsNoShapeReason(reason) && NestedWritten(id, written) is int parts and > 0)
            return "Parent of a nested family without a 3D shape of its own. Its " + parts + " nested parts are in the IFC";
        return null;
    }

    public const string Link = "Linked model", CadImport = "CAD import", ModelLine = "Model line";

    /// <summary>
    /// Something that can be visible in a 3D view but is not in the IFC, for a reason that is otherwise not listed: a linked model,
    /// a CAD import, a model line, or a placed-looking element that belongs to a definition. Null for types, settings and views.
    /// </summary>
    public (string Finding, string Why)? Hidden(int id, string category, string reason, ISet<int> written)
    {
        if (!byId.TryGetValue(id, out Element element))
            return null;
        string kind = ClassOf(element);
        if (kind == "RvtLinkInstance")
            return (Link, "Elements of linked Revit models are not in this IFC. Convert the linked file as well");
        if (kind == "ImportInstance")
            return (CadImport, "Geometry of imported or linked CAD files is not written. It can also be on a sheet or in a 2D view only");
        if (kind == "CurveElem" && category == "OST_Lines" && reason == "no-ifc-class-for-category")
            return (ModelLine, "Lines drawn in the model are not written. Revit's own export can write them as IfcBuildingElementProxy");
        if (reason is "type-element" or "owned-by-family-nonspatial" || !Reasons.IsModelCategory(category) || element.Geometry == null
            || !(InstanceClasses.Contains(kind) || CurveClasses.Contains(kind)))
            return null;
        return ("Left out by rule", NotALoss(id, reason, written) ?? (category == "OST_RailingSupport"
            ? "Support of a railing, not an object of its own. Revit's own export does not list it either"
            : reason is "group-template" or "level-is-not-a-project-level" ? "Master copy inside the definition of a group, not an object in the building"
            : "Has no phase or level of the project, so it is not placed in the building (" + reason + ")"));
    }

    /// <summary>Nested parts of this element that are in the IFC, at any depth.</summary>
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

    private static int Owner(Element element) => (int?)OwnerId.GetValue(element) ?? 0;

    private static string ClassOf(Element element) => (string)RootClass.GetValue(element) ?? "";

    private static PropertyInfo Internal(string name) => InternalOf(typeof(Element), name);

    private static PropertyInfo InternalOf(Type type, string name) =>
        type.GetProperty(name, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)
        ?? throw new InvalidOperationException(name + " is not available in this version of RvtIO.");
}
