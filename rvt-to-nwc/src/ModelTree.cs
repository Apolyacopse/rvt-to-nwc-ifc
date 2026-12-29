using System.Globalization;
using System.Text.Json;
using NwcIO;
using NwcIO.Model;
using RvtIO;
using RvtIO.Gltf;
using RvtIO.Meshes;
using RvtIO.Model;

namespace AvaTools.RvtToNwc;

/// <summary>
/// The selection tree as Navisworks builds it from a Revit file: model, level, category, family, type, element. Every element has
/// its Revit parameters, its type has the type parameters, and the shapes have the colours of the Revit materials.
/// </summary>
public sealed class ModelTree
{
    private static readonly int[] LevelParameters =
    {
        // Reference level of a beam, base level of a column, wall, stair, railing or roof, start level of a pipe, then the general ones.
        -1001383, -1001350, -1001107, -1007200, -1008620, -1001708, -1114000, -1001952, -1002062, -1001365, -1001352,
    };

    // Results that Revit calculates for a duct or pipe network when the model is open. The numbers stored in the file are old ones or those
    // of another section (found by comparison with Navisworks), so they are left out.
    private static readonly HashSet<string> Calculated = new()
    {
        "Flow", "Velocity", "Velocity Pressure", "Pressure Drop", "Friction", "Friction Factor", "Reynolds number", "Reynolds Number", "Loss Coefficient", "Section",
        "Fixture Units", "Relative Roughness",
    };

    // Values that Revit works out again when it opens the model. In part of the elements the stored value differed from Navisworks, so they are left out.
    private static readonly HashSet<string> Recalculated = new()
    {
        "Room Bounding", "Top is Attached", "Base is Attached", "Related to Mass", "Calculate Coefficient of Utilization", "End with Riser", "Elevation at Top", "Elevation at Bottom", "Start Extension", "End Extension",
        "Rebar Cover - Top Face", "Rebar Cover - Bottom Face", "Rebar Cover - Other Faces", "Rebar Cover - Exterior Face", "Rebar Cover - Interior Face",
    };

    // The same for one category only.
    private static readonly HashSet<(int Category, string Name)> RecalculatedIn = new()
        { (-2000170, "Width"), (-2000170, "Height"), (-2000151, "Width"), (-2000023, "Width"), (-2000023, "Height"), (-2000014, "Width"), (-2000014, "Height"),
          (-2000032, "Perimeter"), (-2000038, "Perimeter") };

    private const int StructuralUsage = -1001381, PipeMaterial = -1140202, Topography = -2001340, PipingSystemType = -1140334, DuctSystemType = -1140333, SystemTypeMaterial = -1002107, PhaseCreated = -1012100, MaterialNameParameter = -1140355, LevelElevation = -1007102, OverallSize = -1150434;

    // Description, manufacturer, model, cost, URL, type comments, type mark, keynote, type image, assembly code and description, OmniClass number and title, fire rating.
    private static readonly HashSet<int> TypeOnly = new()
        { -1010103, -1010108, -1010109, -1001205, -1010104, -1010105, -1001405, -1002108, -1010110, -1002500, -1002501, -1002502, -1002503, -1001206 };

    // Classes of the file and the words that Navisworks uses for them in a value that names another element.
    private static readonly Dictionary<string, string> ReferenceKinds = new()
    {
        ["Level"] = "Level", ["ProjectPhase"] = "Phase", ["MaterialElem"] = "Material", ["RbsPipingSystemType"] = "PipingSystemType", ["RbsHvacSystemType"] = "MechanicalSystemType",
        ["RbsFluidType"] = "FluidType", ["RbsPipeScheduleType"] = "PipeScheduleType", ["PipeSegment"] = "PipeSegment", ["FamilySymbol"] = "FamilySymbol", ["CoverType"] = "RebarCoverType",
        ["ElectricalLoadClassification"] = "ElectricalLoadClassification",
    };

    private static readonly string[] StructuralUsages =
        { null, "Wall", "Column", "Girder", "Joist", "Purlin", "Other", "Vertical Bracing", "Horizontal Bracing", "Kicker Bracing", "Automatic", "Truss Chord", "Truss Web" };

    private readonly RvtDocument document;
    private readonly RevitFileInfo info;
    private readonly MasterView view;
    private readonly ModelFix fix;
    private readonly IReadOnlyDictionary<int, IReadOnlyList<TriangleMesh>> symbols;
    private readonly List<NwcMesh> shapes = new();
    private readonly NwcFileInfo file;
    private readonly NwcNode root;
    private readonly Dictionary<string, NwcNode> branches = new();
    private readonly Dictionary<int, NwcMaterial> materials = new();
    private readonly Dictionary<(int, string), NwcPropertyTab> referenceTabs = new();
    private readonly Dictionary<int, HashSet<int>> typeParameters = new();
    private readonly Dictionary<int, List<NwcPropertyTab>> typeTabs = new();
    private readonly HashSet<int> bound;            // the project parameters: those that the project binds to categories
    private readonly double[] shared;
    private readonly double basePointHeight;        // of the project base point above the internal origin, in feet
    private readonly ShownParameters parameters;
    private readonly Worksets worksets;
    private int nextId = 1;

    public HashSet<int> Written { get; } = new();
    public List<(Element Element, int Faces)> Incomplete { get; } = new();
    public IReadOnlyCollection<string> WithoutUnit => parameters.WithoutUnit;
    public long Triangles { get; private set; }

    public ModelTree(RvtDocument document, string model, MasterView view, ModelFix fix, IReadOnlyDictionary<int, IReadOnlyList<TriangleMesh>> symbols)
    {
        this.symbols = symbols;
        this.document = document;
        this.view = view;
        this.fix = fix;
        info = document.RawData;
        shared = info.SharedTransform;
        basePointHeight = shared is { Length: 12 } && Site("SiteLatitudeRadians") is double && Site("SiteElevationFeet") is double height ? height - shared[11] : 0;
        worksets = new Worksets(model);
        var byId = new Dictionary<int, Element>();
        foreach (Element element in info.Elements)
            byId.TryAdd(element.Id, element);
        parameters = new ShownParameters(info, byId);
        bound = info.Elements.Where(e => ModelFix.ClassOf(e) == "ParamBinding").SelectMany(e => ModelFix.References(e).Where(id => id != e.Id)).ToHashSet();
        root = new NwcNode { Id = 0, Name = Path.GetFileNameWithoutExtension(model), Class = "Model" };
        file = new NwcFileInfo
        {
            SourcePath = Path.GetFileName(model), SourceTimestampUtc = File.GetLastWriteTimeUtc(model),
            SourceByteSize = new FileInfo(model).Length, LoaderPlugin = "LcOpRevitExport", LengthUnit = NwcLengthUnit.Feet,
        };
    }

    /// <summary>A value of the active project location. Without a latitude the reader did not find the location, and its other values are empty.</summary>
    private object Site(string name) => typeof(RevitFileInfo).GetProperty(name)?.GetValue(info);

    public NwcDocument Build()
    {
        Sort(root);
        AddProjectTab();
        return NwcDocument.Create(file, shapes, shapes.Select(s => s.Transform), null, null, null, materials.Values, root, null, null, null, null, null);
    }

    public void Add(ElementMesh shape)
    {
        Element element = document.GetElement(shape.ElementId);
        if (element == null || ModelFix.NotPlaced(element) || view.Hides(element) != null || fix.InGroupDefinition(element) || fix.EmptyHost(element) != null)
            return;
        Quaterniond turned = Rotation(element.Transform);
        var placed = (shape.Meshes ?? Array.Empty<TriangleMesh>()).Where(m => m.Indices is { Length: > 0 }).Select(m => (Mesh: m, Rotation: turned)).ToList();
        foreach (SymbolPlacement placement in shape.Placements ?? Array.Empty<SymbolPlacement>())
            foreach (TriangleMesh mesh in symbols[placement.SymbolId].Where(m => m.Indices is { Length: > 0 }))
                placed.Add((InPlace(mesh, placement.Transform), Rotation(placement.Transform)));
        var meshes = placed.Select(p => p.Mesh).ToList();
        List<MeshVector> lines = Lines(shape);
        if (meshes.Count == 0 && lines.Count == 0)
            return;
        if (materials.Count == 0)
            ReadMaterials();

        var (type, category, family, typeName) = Names(element);
        Element level = Level(element);
        NwcNode typeNode = TypeNode(element, type, level, category, family, typeName);

        NwcNode node = Node(typeNode, family, "LcRevitComposite");
        node.IsElement = true;
        node.ElementGuid = ExportGuid(element);
        AddElementTab(node, element, category, family, typeName, "Element", "LcRevitData_Element", new ShapeSize(meshes, element.CategoryId ?? 0, ModelFix.WallThickness(element)));
        AddReferenceTab(node, level, "Level");
        AddReferenceTab(node, SystemType(element), "System Type");
        AddReferenceTab(node, Reference(element, PhaseCreated), "Phase Created");
        if (type != null)
            AddTypeTab(node, type, category, family, typeName);
        AddIdTab(node, element);
        // A pipe has the material of its segment. Revit colours the pipe with it, the file does not repeat it on the shape.
        int material = Reference(element, PipeMaterial)?.Id ?? 0, system = SystemMaterial(element);
        var heights = fix.StoreyHeights(element).ToList();
        foreach (var group in placed.GroupBy(p => system > 0 ? system : p.Mesh.MaterialId > 0 ? p.Mesh.MaterialId : material))
        {
            NwcNode part = MaterialNode(node, group.Key);
            foreach (double height in heights)
                foreach (var (mesh, rotation) in group)
                    AddMesh(part, mesh, height, group.Key, rotation);
        }
        if (lines.Count > 0)
            AddLines(node, lines);
        Written.Add(element.Id);
        if (shape.UntriangulatedFaces > 0 || shape.Coverage != MeshCoverage.Complete)
            Incomplete.Add((element, shape.UntriangulatedFaces));
    }

    /// <summary>
    /// The branch for the type of an element. A part of a nested family stands below the type of the family that holds it, on the level of that
    /// family, as in Navisworks.
    /// </summary>
    private NwcNode TypeNode(Element element, Element type, Element level, string category, string family, string typeName, int depth = 0)
    {
        NwcNode above;
        if (depth < 8 && element.SuperInstanceId is int holder and > 0 && document.GetElement(holder) is Element outer && outer.Id != element.Id && view.Hides(outer) == null)
        {
            var (outerType, outerCategory, outerFamily, outerTypeName) = Names(outer);
            above = TypeNode(outer, outerType, Level(outer), outerCategory, outerFamily, outerTypeName, depth + 1);
        }
        else
        {
            NwcNode layer = Branch(root, "L" + level?.Id, Text(level?.Name) ?? "<No level>", "LcRevitLayer", level, null);
            above = Branch(layer, "C" + category, category, "LcRevitCollection", null, null);
        }
        NwcNode familyNode = Branch(above, "F" + family, family, "LcRevitCollection", null, null);
        return Branch(familyNode, "T" + (type?.Id ?? 0), typeName, "LcRevitCollection", type, "Type");
    }

    private (Element Type, string Category, string Family, string TypeName) Names(Element element)
    {
        // A toposurface has no type: the number stored in its place leads to an unrelated record.
        Element type = element.CategoryId == Topography ? null : fix.TypeOf(element) ?? parameters.TypeOf(element);
        var (systemFamily, systemType) = type == null ? (null, null) : parameters.Names(type);
        string category = view.CategoryName(element);
        return (type, category, Text(element.FamilyName) ?? Text(type?.FamilyName) ?? systemFamily ?? category, TypeName(type) ?? systemType ?? category);
    }

    private NwcNode Node(NwcNode parent, string name, string kind)
    {
        var node = new NwcNode { Id = nextId++, Name = name, Class = kind, Parent = parent };
        parent?.Children.Add(node);
        return node;
    }

    private NwcNode Branch(NwcNode parent, string key, string name, string kind, Element source, string tab)
    {
        key = parent.Id + "/" + key;
        if (branches.TryGetValue(key, out NwcNode node))
            return node;
        branches[key] = node = Node(parent, name, kind);
        if (source != null && tab != null)
            AddElementTab(node, source, view.CategoryName(source), parent.Name, name, tab, "lcldrevit_tab_type");
        if (source != null)
            AddIdTab(node, source);
        return node;
    }

    private static void Sort(NwcNode node)
    {
        if (node.Children.Count == 0 || node.Children[0].IsElement)
            return;
        node.Children.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase));
        foreach (NwcNode child in node.Children)
            Sort(child);
    }

    /// <summary>The stored type name parameter. The name field of the reader can hold another text of the type, for example its Uniformat code.</summary>
    private static string TypeName(Element type) =>
        Text(type?.Parameters?.FirstOrDefault(p => p.Id == -1002001 && p.HasRevitValue)?.Value as string) ?? Text(type?.Name);

    private Element Level(Element element)
    {
        for (int depth = 0; element != null && depth < 4; depth++)
        {
            foreach (int id in LevelParameters)
                if (Reference(element, id) is Element level && ModelFix.ClassOf(level) == "Level")
                    return level;
            element = fix.StairOf(element) ?? fix.InsulatedBy(element) ?? (element.HostId is > 0 ? document.GetElement(element.HostId.Value) : null);
        }
        return null;
    }

    /// <summary>The material of the piping or duct system type. Where it is set, Revit shows every element of the system with it.</summary>
    private int SystemMaterial(Element element)
    {
        Element system = SystemType(element);
        // Equipment holds no system type. Revit colours it when all its connectors are in systems of one type.
        if (system == null && fix.SystemsOf(element).Select(s => s.Type).Distinct().ToList() is { Count: 1 } types)
            system = document.GetElement(types[0]);
        return system == null ? 0 : Reference(system, SystemTypeMaterial)?.Id ?? 0;
    }

    private Element SystemType(Element element)
    {
        Element carrier = fix.InsulatedBy(element) ?? element;
        return Reference(carrier, PipingSystemType) ?? Reference(carrier, DuctSystemType);
    }

    private Element Reference(Element element, int parameterId)
    {
        Parameter parameter = element.Parameters?.FirstOrDefault(p => p.Id == parameterId && p.HasRevitValue);
        return parameter is { StorageType: StorageType.ElementId } && parameter.AsElementId() is int id and > 0
            ? document.GetElement(id) : null;
    }

    // ---------------------------------------------------------------- properties

    private void AddElementTab(NwcNode node, Element element, string category, string family, string typeName, string tab, string internalName, ShapeSize size = null)
    {
        var records = new List<NwcPropertyRecord>();
        void Property(string name, string id, ShownValue value)
        {
            if (!string.IsNullOrEmpty(value.Text))
                records.Add(Record(tab, internalName, name, id, value));
        }
        Property("Name", "LcRevitPropertyElementName", typeName);
        Property("Type", "LcRevitPropertyElementType", tab == "Level" ? Text(fix.TypeOf(element)?.Name) ?? typeName : typeName);
        Property("Family", "LcRevitPropertyElementFamily", family);
        Property("Category", "LcRevitPropertyElementCategory", category);
        Property("Category Id", "LcRevitPropertyElementCategoryId", view.CategoryId(element) is int number ? Integer(number) : null);
        Property("Id", "LcRevitPropertyElementId", Integer(info.GetSourceElementId(element.Id)));
        Property("UniqueId", "LcRevitPropertyElementUniqueId", element.UniqueId);
        var values = new SortedDictionary<string, (string Id, ShownValue Value)>(StringComparer.OrdinalIgnoreCase);
        var custom = new HashSet<string>();
        HashSet<int> ofType = tab == "Element" ? TypeParameters(element) : null;
        foreach (var (name, stored, id, internalKey) in parameters.Of(element, family + ":" + typeName, tab != "Element"))
        {
            ShownValue value = stored;
            if (ofType?.Contains(id) == true)
                continue;       // description, manufacturer and the like are values of the type: they are on its own tab
            if (id < 0 && tab is not ("Element" or "Type" or "Revit Type") && (name is "Name" or "Level" or "Phase Created" || name.EndsWith(" Symbol", StringComparison.Ordinal)))
                continue;       // on the tabs of level, system type and phase: names that are there already, and symbols that the file holds as a number
            if (name == "Slope" && id < 0 && element.CategoryId is -2008044 or -2008000 && double.TryParse(value.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double slope))
            {
                if (Math.Abs(slope) > 1e4)
                    continue;       // a vertical pipe or duct has no slope
                value = Math.Round(slope * 100, 4).ToString("0.####", CultureInfo.InvariantCulture) + "%";
            }
            if (id < 0 && (Calculated.Contains(name) || Recalculated.Contains(name) || RecalculatedIn.Contains((element.CategoryId ?? 0, name)) || size?.Contradicts(name, value.Text) == true ||
                name == "Elevation from Level" && element.HostId is > 0))      // of an element that follows its host the stored elevation can be an old one
                continue;
            if (id == StructuralUsage)
            {
                // The names of beam uses. The reader has those of walls for this number.
                int use = element.Parameters.FirstOrDefault(p => p.Id == id && p.HasRevitValue)?.Value is int stated and > 0 && stated < StructuralUsages.Length ? stated : 0;
                if (use == 0)
                    continue;
                value = StructuralUsages[use];
            }
            else if (id == LevelElevation && value.Type == 6)
            {
                // Stored from the internal origin. Revit shows it from the project base point.
                double feet = value.Number - basePointHeight;
                value = new ShownValue(Math.Round(feet * 304.8, 3).ToString("0.###", CultureInfo.InvariantCulture) + " mm", 6, feet);
            }
            else if (value.Type == 4 && Reference(element, id) is Element other && ReferenceName(other) is string reference)
                value = new ShownValue(reference, 8);
            // Two parameters can have one name. The second is written too when its value differs.
            string key = name;
            for (int copy = 2; values.TryGetValue(key, out var same) && same.Value != value; copy++)
                key = name + " (" + copy + ")";
            values[key] = (internalKey, value);
            if (bound.Contains(id))
                custom.Add(key);
        }
        foreach (string head in new[] { "Category", "Family", "Type", "Family and Type", "Type Id", "Family Name", "Type Name" })
            values.Remove(head);
        if (tab is "Element" or "Level" && ExportGuid(element) is Guid guid && !values.ContainsKey("IfcGUID"))
            values["IfcGUID"] = ("lcldrevit_parameter_-1019000", IfcId(guid));
        if (tab is "Type" or "Revit Type" && ExportGuid(element) is Guid own && !values.ContainsKey("Type IfcGUID"))
            values["Type IfcGUID"] = ("lcldrevit_parameter_-1019001", IfcId(own));
        if (Text(worksets.NameOf(element)) is string workset)
            values["Workset"] = ("lcldrevit_parameter_-1002053", workset);
        if (fix.InsulatedBy(element) is Element carrier)
            AddFromCarrier(values, carrier);
        if (tab == "Element" && !values.ContainsKey("Size") && SizeInInsulation(element) is string bare)
            values["Size"] = ("lcldrevit_parameter_-1114240", bare);
        // Revit works out the area and volume of a wall, and not every file holds them.
        if (size?.WallArea is double side && !values.ContainsKey("Area"))
            values["Area"] = ("lcldrevit_parameter_-1012805", new ShownValue(Math.Round(side, 6).ToString("0.######", CultureInfo.InvariantCulture) + " m²", 10, side / 0.09290304));
        if (size?.WallVolume is double content && !values.ContainsKey("Volume"))
            values["Volume"] = ("lcldrevit_parameter_-1012806", new ShownValue(Math.Round(content, 6).ToString("0.######", CultureInfo.InvariantCulture) + " m³", 11, content / 0.028316846592));
        if (tab == "Element" && !values.ContainsKey("System Name") && fix.SystemsOf(element) is { Count: > 0 } systems)
            values["System Name"] = ("lcldrevit_parameter_-1140324", string.Join(",", systems.Select(s => s.Name)));
        // Revit names an electrical panel after its Panel Name.
        if (values.TryGetValue("Panel Name", out var panel))
            records[0] = Record(tab, internalName, "Name", "LcRevitPropertyElementName", panel.Value);
        // Project parameters stand on a tab of their own.
        string customTab = tab switch { "Element" => "Custom", "Revit Type" => "Type Custom", _ => null };
        foreach (var (name, (id, value)) in values)
            if (customTab == null || !custom.Contains(name))
                Property(name, id, value);
        AddTab(node, tab, internalName, records);
        if (customTab != null && custom.Count > 0)
            AddTab(node, customTab, tab == "Element" ? "LcRevitData_Custom" : "LcRevitData_TypeCustom",
                values.Where(v => custom.Contains(v.Key)).Select(v => Record(customTab, tab == "Element" ? "LcRevitData_Custom" : "LcRevitData_TypeCustom", v.Key, v.Value.Id, v.Value.Value)).ToList());
    }

    /// <summary>
    /// The size of an insulated fitting or valve. The file holds only its size with the insulation, on every end. The insulation of a fitting is
    /// as thick as that of the pipes that it joins. Null when these are not all equal.
    /// </summary>
    private string SizeInInsulation(Element element)
    {
        if (element.CategoryId is not (-2008049 or -2008055) || !fix.Insulated(element) || fix.InsulationBeside(element) is not double thickness
            || element.Parameters?.FirstOrDefault(p => p.Id == OverallSize && p.HasRevitValue)?.Value is not string overall)
            return null;
        var ends = new List<string>();
        foreach (string end in overall.Split('-'))
        {
            if (!end.StartsWith('ø') || !end.EndsWith(" mm", StringComparison.Ordinal) || !double.TryParse(end[1..^3], NumberStyles.Float, CultureInfo.InvariantCulture, out double outside))
                return null;
            double inside = Math.Round(outside - 2 * thickness * 304.8, 2);
            if (inside <= 0)
                return null;
            ends.Add("ø" + inside.ToString(CultureInfo.InvariantCulture) + (parameters.PipeSizeWithoutUnit ? "" : " mm"));
        }
        return string.Join("-", ends);
    }

    /// <summary>Insulation and lining show the system and the size of the pipe, duct or fitting that they cover. The file holds them only there.</summary>
    private void AddFromCarrier(SortedDictionary<string, (string Id, ShownValue Value)> values, Element carrier)
    {
        bool pipe = carrier.CategoryId is -2008044 or -2008049 or -2008050 or -2008055;
        foreach (var (name, stored, id, _) in parameters.Of(carrier, null, false))
        {
            string shown = id switch
            {
                -1140324 or -1140325 or -1140333 or -1140334 or -1150468 => name,       // system name, classification, type and abbreviation
                -1114240 => pipe ? "Pipe Size" : "Duct Size",
                _ => null,
            };
            ShownValue value = shown != null && Reference(carrier, id) is Element other && ReferenceName(other) is string reference ? new ShownValue(reference, 8) : stored;
            if (shown != null)
                values.TryAdd(shown, ("lcldrevit_parameter_" + id.ToString(CultureInfo.InvariantCulture), value));
        }
        if (pipe && SizeInInsulation(carrier) is string size)
            values.TryAdd("Pipe Size", ("lcldrevit_parameter_-1114240", size));
    }

    /// <summary>The level, system type and phase of an element as tabs of their own, as in an NWC of Navisworks. One tab is shared by all elements.</summary>
    private void AddReferenceTab(NwcNode node, Element source, string tab)
    {
        if (source == null)
            return;
        if (!referenceTabs.TryGetValue((source.Id, tab), out NwcPropertyTab shared))
        {
            var holder = new NwcNode { Id = 0, Name = tab, Class = "" };
            AddElementTab(holder, source, view.CategoryName(source), tab == "Level" ? "Level" : null, Text(source.Name) ?? tab, tab, "LcRevitData_Parameter");
            referenceTabs[(source.Id, tab)] = shared = holder.PropertyTabs[0];
        }
        node.PropertyTabs.Add(shared);
        node.Properties.AddRange(shared.Properties);
    }

    /// <summary>The parameters of the type on the element too, as Navisworks does: a search or an export of the elements finds them there.</summary>
    private void AddTypeTab(NwcNode node, Element type, string category, string family, string typeName)
    {
        if (!typeTabs.TryGetValue(type.Id, out List<NwcPropertyTab> tabs))
        {
            var holder = new NwcNode { Id = 0, Name = typeName, Class = "" };
            AddElementTab(holder, type, category, family, typeName, "Revit Type", "LcRevitData_Type");
            typeTabs[type.Id] = tabs = holder.PropertyTabs.ToList();
        }
        foreach (NwcPropertyTab shared in tabs)
        {
            node.PropertyTabs.Add(shared);
            node.Properties.AddRange(shared.Properties);
        }
    }

    /// <summary>The numbers of the Revit parameters that the type of this element has, without those that an element has as well.</summary>
    private HashSet<int> TypeParameters(Element element)
    {
        Element type = Names(element).Type;
        if (type == null)
            return null;
        if (!typeParameters.TryGetValue(type.Id, out HashSet<int> numbers))
            typeParameters[type.Id] = numbers = parameters.Of(type, null, true).Select(p => p.Id).Where(TypeOnly.Contains).ToHashSet();
        return numbers;
    }

    /// <summary>Another element as Navisworks names it in a value: Level "L01", #1610. Null for kinds that were not compared.</summary>
    private string ReferenceName(Element element) =>
        ReferenceKinds.TryGetValue(ModelFix.ClassOf(element), out string kind) && Text(TypeNameOf(element)) is string name
            ? kind + " \"" + name + "\", #" + info.GetSourceElementId(element.Id).ToString(CultureInfo.InvariantCulture) : null;

    private string TypeNameOf(Element element) => materials.TryGetValue(element.Id, out NwcMaterial material) ? material.Name
        : ModelFix.ClassOf(element) == "FamilySymbol" ? TypeName(element) : element.Name;

    private static ShownValue Integer(long number) => number is >= int.MinValue and <= int.MaxValue
        ? new ShownValue(number.ToString(CultureInfo.InvariantCulture), 2, number) : new ShownValue(number.ToString(CultureInfo.InvariantCulture));

    private static NwcPropertyRecord Record(string tab, string internalName, string name, string id, ShownValue value) => new()
    {
        FirstInt = 0, Tag = 0, Name = name, InternalName = id, TabInternalName = internalName, Class = tab, ValueType = value.Type, Value = value.Text,
        IntValue = value.Type is 2 or 3 ? (long)value.Number : null, DoubleValue = value.Type is 1 or 6 or 7 or 10 or 11 ? value.Number : null,
        ReferenceClass = value.Type == 8 ? "LcRevitElement" : null,
    };

    /// <summary>On the model itself: the project information of the Revit file and the rules this file was made with.</summary>
    private void AddProjectTab()
    {
        var records = new List<NwcPropertyRecord>();
        void Property(string tab, string name, string value)
        {
            if (Text(value) is string text)
                records.Add(new NwcPropertyRecord { FirstInt = 0, Tag = 0, Name = name, InternalName = tab + "_" + name, TabInternalName = tab, Class = tab, ValueType = 4, Value = text });
        }
        if (info.Elements.FirstOrDefault(e => ModelFix.ClassOf(e) == "ProjectInfo") is Element project)
            foreach (var (name, value, _, _) in parameters.Of(project, null, false).DistinctBy(p => p.Name))
                Property("Project Information", name, value.Text);
        if (records.Count > 0)
            AddTab(root, "Project Information", "Project Information", records);
        records = new List<NwcPropertyRecord>();
        Property("Conversion", "Program", "AVA RVT to NWC " + Job.ProgramVersion);
        Property("Conversion", "Revit version", info.Metadata?.RevitVersion);
        Property("Conversion", "View rules", MasterView.Rules);
        AddTab(root, "Conversion", "Conversion", records);
    }

    private void AddIdTab(NwcNode node, Element element) => AddTab(node, "Element ID", "LcRevitId", new List<NwcPropertyRecord>
    {
        Record("Element ID", "LcRevitId", "Element ID", "LcRevitId", Integer(info.GetSourceElementId(element.Id))),
    });

    private static void AddTab(NwcNode node, string name, string internalName, List<NwcPropertyRecord> records)
    {
        node.PropertyTabs.Add(new NwcPropertyTab { Name = name, InternalName = internalName, Properties = records });
        node.Properties.AddRange(records);
    }

    /// <summary>The GUID that Navisworks and the IFC export give an element: the unique ID with the element number mixed in.</summary>
    private static Guid? ExportGuid(Element element)
    {
        string id = element.UniqueId;
        if (id is not { Length: 45 } || !Guid.TryParse(id[..36], out _) ||
            !uint.TryParse(id[28..36], NumberStyles.HexNumber, null, out uint tail) || !uint.TryParse(id[37..], NumberStyles.HexNumber, null, out uint number))
            return null;
        return Guid.Parse(id[..28] + (tail ^ number).ToString("x8"));
    }

    /// <summary>The same GUID in the 22 characters that IFC uses.</summary>
    private static string IfcId(Guid guid)
    {
        const string digits = "0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz_$";
        var number = new System.Numerics.BigInteger(guid.ToByteArray(true), true, true);
        var text = new char[22];
        for (int i = 21; i >= 0; i--, number /= 64)
            text[i] = digits[(int)(number % 64)];
        return new string(text);
    }

    private static string Text(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    // ---------------------------------------------------------------- shapes

    /// <summary>To the shared coordinates of the project. The transform holds the three axes and then the origin, in feet.</summary>
    private Vector3d Place(double x, double y, double z) => shared is not { Length: 12 } m ? new Vector3d(x, y, z) : new Vector3d(
        m[0] * x + m[3] * y + m[6] * z + m[9], m[1] * x + m[4] * y + m[7] * z + m[10], m[2] * x + m[5] * y + m[8] * z + m[11]);

    /// <summary>A direction in the shared coordinates.</summary>
    private Vector3d Turn(double x, double y, double z) => shared is not { Length: 12 } m ? new Vector3d(x, y, z) : new Vector3d(
        m[0] * x + m[3] * y + m[6] * z, m[1] * x + m[4] * y + m[7] * z, m[2] * x + m[5] * y + m[8] * z);

    /// <summary>The solids of one Revit material below their element, with the name and the colour of the material as properties. The element itself when it has none.</summary>
    private NwcNode MaterialNode(NwcNode element, int id)
    {
        if (id <= 0 || !materials.TryGetValue(id, out NwcMaterial material) || Text(material.Name) is not string name)
            return element;
        NwcNode node = Node(element, name, "LcRevitSolid");
        if (!referenceTabs.TryGetValue((id, "Material"), out NwcPropertyTab tab))
        {
            static string Level(float part) => Math.Round(part * 255).ToString(CultureInfo.InvariantCulture);
            var records = new[] { ("Name", name), ("Color", string.Join(", ", Level(material.Color.R), Level(material.Color.G), Level(material.Color.B))),
                                  ("Transparency", Math.Round((1 - material.Color.A) * 100).ToString(CultureInfo.InvariantCulture)) }
                .Select(p => new NwcPropertyRecord { FirstInt = 0, Tag = 0, Name = p.Item1, InternalName = "revit_" + p.Item1, TabInternalName = "LcRevitMaterialProperties",
                                                     Class = "Material", ValueType = 4, Value = p.Item2 }).ToList();
            AddTab(node, "Material", "LcRevitMaterialProperties", records);
            referenceTabs[(id, "Material")] = node.PropertyTabs[0];
            return node;
        }
        node.PropertyTabs.Add(tab);
        node.Properties.AddRange(tab.Properties);
        return node;
    }

    /// <summary>
    /// The rotation of a placed family in the shared coordinates, as a unit quaternion. Its shapes are stored along the axes of the family: two families
    /// of one type then have equal shapes in every direction, and the NWC holds them once. Without a usable rotation the axes of the project are used.
    /// </summary>
    private Quaterniond Rotation(InstanceTransform placed) => placed is { BasisX: { Length: 3 } x, BasisY: { Length: 3 } y, BasisZ: { Length: 3 } z }
        ? Rotation(Turn(x[0], x[1], x[2]), Turn(y[0], y[1], y[2]), Turn(z[0], z[1], z[2])) : Quaterniond.Identity;

    private Quaterniond Rotation(MeshTransform placed) => Rotation(Turn(placed.BasisX.X, placed.BasisX.Y, placed.BasisX.Z),
        Turn(placed.BasisY.X, placed.BasisY.Y, placed.BasisY.Z), Turn(placed.BasisZ.X, placed.BasisZ.Y, placed.BasisZ.Z));

    private static Quaterniond Rotation(Vector3d a, Vector3d b, Vector3d c)
    {
        if (Vector3d.Dot(Vector3d.Cross(a, b), c) < 0)
            a = a * -1;         // mirrored: a rotation has no mirror, the points hold it
        const double exact = 1e-9;
        bool square = Math.Abs(a.Length - 1) < exact && Math.Abs(b.Length - 1) < exact && Math.Abs(c.Length - 1) < exact
            && Math.Abs(Vector3d.Dot(a, b)) < exact && Math.Abs(Vector3d.Dot(b, c)) < exact && Math.Abs(Vector3d.Dot(a, c)) < exact;
        if (!square)
            return Quaterniond.Identity;
        double w = Math.Sqrt(Math.Max(0, 1 + a.X + b.Y + c.Z)) / 2, i = Math.Sqrt(Math.Max(0, 1 + a.X - b.Y - c.Z)) / 2,
               j = Math.Sqrt(Math.Max(0, 1 - a.X + b.Y - c.Z)) / 2, k = Math.Sqrt(Math.Max(0, 1 - a.X - b.Y + c.Z)) / 2;
        // The largest part is exact. The others follow from it with their signs.
        double most = Math.Max(Math.Max(w, i), Math.Max(j, k));
        if (most == w)
            (i, j, k) = ((b.Z - c.Y) / (4 * w), (c.X - a.Z) / (4 * w), (a.Y - b.X) / (4 * w));
        else if (most == i)
            (w, j, k) = ((b.Z - c.Y) / (4 * i), (b.X + a.Y) / (4 * i), (c.X + a.Z) / (4 * i));
        else if (most == j)
            (w, i, k) = ((c.X - a.Z) / (4 * j), (b.X + a.Y) / (4 * j), (c.Y + b.Z) / (4 * j));
        else
            (w, i, j) = ((a.Y - b.X) / (4 * k), (c.X + a.Z) / (4 * k), (c.Y + b.Z) / (4 * k));
        return w > 1 - 1e-14 ? Quaterniond.Identity : new Quaterniond(i, j, k, w);
    }

    /// <summary>The shape of a family at the place of one element.</summary>
    private static TriangleMesh InPlace(TriangleMesh mesh, MeshTransform placed)
    {
        var positions = new double[mesh.Positions.Length];
        var normals = new double[mesh.Normals.Length];
        MeshTransform direction = placed with { Origin = default };
        void Move(MeshTransform by, double[] from, double[] to)
        {
            for (int i = 0; i + 2 < from.Length; i += 3)
            {
                MeshVector p = by.Apply(new MeshVector(from[i], from[i + 1], from[i + 2]));
                (to[i], to[i + 1], to[i + 2]) = (p.X, p.Y, p.Z);
            }
        }
        Move(placed, mesh.Positions, positions);
        Move(direction, mesh.Normals, normals);
        int[] indices = mesh.Indices;
        if (placed.Determinant < 0)         // mirrored: the front of a triangle is where its corners turn counterclockwise
        {
            indices = (int[])indices.Clone();
            for (int i = 0; i + 2 < indices.Length; i += 3)
                (indices[i + 1], indices[i + 2]) = (indices[i + 2], indices[i + 1]);
        }
        return new TriangleMesh { Positions = positions, Normals = normals, Indices = indices, MaterialId = mesh.MaterialId };
    }

    /// <summary>The three axes of a rotation in the shared coordinates.</summary>
    private static (Vector3d X, Vector3d Y, Vector3d Z) Axes(Quaterniond q) => (
        new Vector3d(1 - 2 * (q.Y * q.Y + q.Z * q.Z), 2 * (q.X * q.Y + q.W * q.Z), 2 * (q.X * q.Z - q.W * q.Y)),
        new Vector3d(2 * (q.X * q.Y - q.W * q.Z), 1 - 2 * (q.X * q.X + q.Z * q.Z), 2 * (q.Y * q.Z + q.W * q.X)),
        new Vector3d(2 * (q.X * q.Z + q.W * q.Y), 2 * (q.Y * q.Z - q.W * q.X), 1 - 2 * (q.X * q.X + q.Y * q.Y)));

    private void AddMesh(NwcNode node, TriangleMesh mesh, double height, int material, Quaterniond rotation)
    {
        int count = mesh.Positions.Length / 3;
        var points = new Vector3d[count];
        for (int i = 0; i < count; i++)
            points[i] = Place(mesh.Positions[3 * i], mesh.Positions[3 * i + 1], mesh.Positions[3 * i + 2] + height);
        Vector3d[] normals = null;
        if (mesh.Normals.Length == mesh.Positions.Length)
        {
            normals = new Vector3d[count];
            for (int i = 0; i < count; i++)
                normals[i] = Turn(mesh.Normals[3 * i], mesh.Normals[3 * i + 1], mesh.Normals[3 * i + 2]);
        }
        AddShape(node, points, mesh.Indices, null, Material(material), rotation, normals);
        Triangles += mesh.Indices.Length / 3;
    }

    private void AddLines(NwcNode node, List<MeshVector> lines) =>
        AddShape(node, lines.Select(p => Place(p.X, p.Y, p.Z)).ToArray(), Array.Empty<int>(), Enumerable.Range(0, lines.Count).ToArray(), Material(0), Quaterniond.Identity);

    private void AddShape(NwcNode node, Vector3d[] points, int[] triangles, int[] lines, NwcMaterial material, Quaterniond rotation, Vector3d[] normals = null)
    {
        var (x, y, z) = Axes(rotation);
        Vector3d Local(Vector3d p) => rotation == Quaterniond.Identity ? p : new Vector3d(Vector3d.Dot(p, x), Vector3d.Dot(p, y), Vector3d.Dot(p, z));
        // Turned around the first point, so that the distance from the origin of the project costs no accuracy.
        Vector3d first = points[0];
        points = points.Select(p => Local(p - first)).ToArray();
        normals = normals?.Select(n => Local(n)).Select(n => new Vector3d(Math.Round(n.X, 4) + 0.0, Math.Round(n.Y, 4) + 0.0, Math.Round(n.Z, 4) + 0.0)).ToArray();
        // Points are stored as float32 around the middle of the shape, the position of the middle as float64: no rounding far from the origin.
        var middle = new Vector3d((points.Min(p => p.X) + points.Max(p => p.X)) / 2, (points.Min(p => p.Y) + points.Max(p => p.Y)) / 2,
                                  (points.Min(p => p.Z) + points.Max(p => p.Z)) / 2);
        var transform = new NwcTransform { Id = nextId, Rotation = rotation, Scale = 1,
            Translation = first + x * middle.X + y * middle.Y + z * middle.Z };
        var shape = new NwcMesh
        {
            Id = nextId++, Name = node.Name, Node = node, Transform = transform, Material = material, Indices = triangles, Normals = normals, LineIndices = lines ?? Array.Empty<int>(),
            Vertices = points.Select(p => new Vector3d(Near(p.X - middle.X), Near(p.Y - middle.Y), Near(p.Z - middle.Z))).ToArray(),
        };
        node.Meshes.Add(shape);
        shapes.Add(shape);
    }

    // To 0.003 mm: equal shapes at different places then have equal numbers, and the NWC holds them once.
    private static double Near(double feet) => Math.Round(feet, 5) + 0.0;      // + 0.0 turns -0 into 0

    /// <summary>Pairs of points: model lines and arcs, and the centre lines of reinforcement.</summary>
    private static List<MeshVector> Lines(ElementMesh shape)
    {
        var pairs = new List<MeshVector>();
        if (shape.Line is var (start, end))
            pairs.AddRange(new[] { start, end });
        for (int i = 1; i < (shape.Arc?.Count ?? 0); i++)
            pairs.AddRange(new[] { shape.Arc[i - 1], shape.Arc[i] });
        if (shape.LinePairs != null)
            pairs.AddRange(shape.LinePairs);
        return pairs;
    }

    // ---------------------------------------------------------------- colours

    private NwcMaterial Material(int id) => materials.TryGetValue(id, out NwcMaterial material) ? material : materials[0];

    /// <summary>The reader gives the colour of a material only in its glTF output, so one small triangle per material is written there and read back.</summary>
    private void ReadMaterials()
    {
        materials[0] = new NwcMaterial { Id = 0, Name = "Default", Color = new RgbaColor(1, 1, 1, 1) };
        var ids = info.Elements.Where(e => ModelFix.ClassOf(e) == "Material" || e.CategoryId == -2000700).Select(e => e.Id).Distinct().ToList();
        if (ids.Count > 0)
        {
            var triangles = ids.Select(id => new TriangleMesh { Positions = new double[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 }, Indices = new[] { 0, 1, 2 },
                Normals = new double[] { 0, 0, 1, 0, 0, 1, 0, 0, 1 }, MaterialId = id }).ToList();
            byte[] glb = GlbExporter.ExportToBytes(document, new MeshSet
            {
                Elements = new[] { new ElementMesh { ElementId = ids[0], Meshes = triangles } },
                Symbols = new Dictionary<int, IReadOnlyList<TriangleMesh>>(),
            }, new GlbExportOptions());
            using JsonDocument json = JsonDocument.Parse(glb.AsMemory(20, BitConverter.ToInt32(glb, 12)));
            foreach (JsonElement item in json.RootElement.GetProperty("materials").EnumerateArray())
            {
                if (!item.TryGetProperty("extras", out JsonElement extras) || !extras.TryGetProperty("materialId", out JsonElement id))
                    continue;
                var c = item.GetProperty("pbrMetallicRoughness").GetProperty("baseColorFactor").EnumerateArray().Select(v => v.GetDouble()).ToArray();
                materials[id.GetInt32()] = new NwcMaterial { Id = id.GetInt32(), Name = MaterialName(id.GetInt32()) ?? (item.TryGetProperty("name", out JsonElement name) ? name.GetString() : ""),
                    Color = new RgbaColor(Screen(c[0]), Screen(c[1]), Screen(c[2]), (float)c[3]) };
            }
        }
    }

    /// <summary>The name of the material. The reader takes the manufacturer for it when the material has one.</summary>
    private string MaterialName(int id) =>
        Text(document.GetElement(id)?.Parameters.FirstOrDefault(p => p.Id == MaterialNameParameter && p.HasRevitValue)?.Value as string);

    /// <summary>glTF colours are linear, Revit and Navisworks colours are sRGB.</summary>
    private static float Screen(double value) => (float)(value <= 0.0031308 ? 12.92 * value : 1.055 * Math.Pow(value, 1 / 2.4) - 0.055);
}
