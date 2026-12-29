# RVT to NWC Converter 1.3.0

Pick RVT files and get NWC files. The program reads the RVT files itself and writes the NWC itself. Neither Revit nor
Navisworks is started, and neither has to be installed. The models stay on the PC.

**Use it for viewing and coordination. Do not price from its values until you have compared one NWC with your own Revit
model.** Autodesk publishes neither the RVT nor the NWC format, so both sides rest on community libraries.

## Steps

1. Start `AVA_RVT_to_NWC.exe` from the [download](../download) folder. Windows may warn that the publisher is unknown.
2. **Add files...** or **Add folder...**, choose the output folder, then **Run**.
3. Read the CSV log and the `_check.csv` file next to each NWC. An existing NWC is never replaced: a new number is added.

Without the window: `AVA_RVT_to_NWC.exe --run --output "D:\NWC" "D:\A.rvt" "D:\B.rvt"`

**Models at the same time.** "Automatic" converts up to one model per four processors, four at most. A further model starts only when the free
memory is enough for it, about 2 GB plus 22 times the size of the RVT. The rest waits. 1 to 4 sets another maximum; without the window it is
`--parallel 2`. A model that fails beside others is tried once more alone at the end.

## Fixed master 3D view

| Setting | Value |
|---|---|
| Detail level, discipline | Fine, Coordination |
| Phases | All phases, demolished elements stay visible (phase filter None) |
| Parts | Original elements, no parts |
| Categories | Model categories on, Mass included. Annotation and analytical categories off |
| Section box, crop, temporary modes, view template | None |
| Design options | Main model and primary options, as a normal {3D} view shows |
| Revit parameters | On, for element and type |
| DWG and other CAD | Never written |
| Grids, levels, rooms, spaces | Not written |
| Linked models | Not written. Convert each linked file and append its NWC |
| Coordinates | Shared |

No 3D view of the model is read: filters, hidden elements and worksets of a saved view have no effect.

## What an element carries

| Place | Content |
|---|---|
| Selection tree | Level, category, family, type, element. A part of a nested family stands below its parent family |
| Tabs Element, Custom | Parameters of the element with its workset name. Project parameters stand on "Custom" |
| Tabs Revit Type, Type Custom | Parameters of its type, on every element. The type node in the tree has them too, on "Type" |
| Tabs Level, System Type, Phase Created | The parameters of that level, piping or duct system type and phase |
| Element ID | As in Navisworks's own files |
| Material | Below the element, one node per material: name, colour, transparency |
| Colour | Colour of the piping or duct system type when that type has a material, as in Revit. Otherwise the material of the face |

Tabs and parameters have the internal names of a Navisworks export. Lengths, areas, volumes and angles are numbers, shown in the units set
in Navisworks. Other quantities are text.

## New in 1.3

| Change | Result |
|---|---|
| Several models at the same time, faster reading of large trimmed surfaces | Shorter runs with more than one model |
| "Size" of valves and fittings with insulation, "Pipe Size" of their insulation | Were missing, now written |
| "Area" and "Volume" of walls | Worked out from the shape, for walls with one layer |

Walls with several layers have no calculated area or volume. Their layers can end at different places in a corner, and the area was more than 5 %
away from Revit on some walls of the sample models.

## Compared with NWC files made by Navisworks

**Autodesk sample models.** Element ID, GUID, size and position of each element were compared with a second reader.

| Model | Saved in Revit | Elements in both | Size and position within 5 mm | GUID equal |
|---|---|---|---|---|
| Architecture (rac advanced) | 2023 | 5,519 | 5,460 (1) | 5,519 |
| MEP (rme advanced) | 2023 | 6,754 | 5,597 of 5,729 (2) | 6,754 |
| Snowdon Electrical | 2024 to 2027 | 1,052 | 1,052 | 1,052 |
| Snowdon Structural | 2024 to 2026 | 1,221 | 1,221 | 1,221 |
| Snowdon Plumbing | 2024 | 6,414 | 6,414 | 6,414 |
| Snowdon Architectural | 2024 | 5,850 | 5,748 (1) | 5,850 |
| Golden Nugget MEP | 2024 | 6,438 | 6,398 of 6,398 (3) | 6,438 |
| Snowdon HVAC | 2026, 2027 | 2,627 | 2,627 | 2,627 |
| Snowdon Site | 2026 | 85 | 82 (4) | 85 |

1. Multi-storey stairs: 51 parts (2023) and 39 parts (2024). Both files show them on every storey, the comparison counts one storey only.
   Railings: 53 (2024), because handrails and supports are inside the railing here and separate elements in Navisworks. Walls: 8 and 10
   have another end or another sweep. One of them is 5.6 m longer than in Navisworks and is listed as "Incomplete shape".
2. Navisworks used a coarser view: pipes and conduits are single lines there, doors have fewer details. Here everything is Fine.
3. The other 40 have no surfaces in the Navisworks file.
4. Two railings (see 1) and one site element 12 mm off. One toposolid has another type name than in Navisworks.

The main colour was equal on 14,456 of 14,537 elements in the four Snowdon 2024 models with version 1.1. Version 1.2 has the
same area of each colour on every element of all 15 sample files.

## Known limits

- **Values left out on purpose.** Revit works these out when a model is open; the numbers in the file can be old: flow, velocity and
  pressure results, panel load totals, rebar cover, room bounding, area of slabs when it does not match the shape, perimeter of floors
  and ceilings, instance width and height of doors, windows and curtain panels, elevation of elements that follow a host.
- **Values the reader does not find:** Export to IFC, OmniClass number and title, switches that nobody set, circuit number, Supply From, Critical Path, host in a linked model.
- Flow, pressure, power, temperature and weight are text in L/s, Pa, W, °C and kg, not rounded and not in the units of the project. Slope of
  pipes and ducts is in %.
- The tabs with internal Revit data that Navisworks adds (Document, Category, Element Properties, Symbol, Location...) are not written.
- Balusters, handrails, top rails and their supports are one element with the railing. Model text is not written.
- The tree has one level more at the top. A part of a nested family that has no level of its own stays with its parent here; Navisworks
  puts it under "<No level>".
- Faces where two solids of one element touch are not written. They cannot be seen from outside.
- "Incomplete shape" in the check list: one or a few faces of the element are missing.
- Curved shapes have more triangles than in Navisworks, mostly 1.5 to 3 times.
- Not tested: central files of worksharing with several users, cloud models, password-protected files.
- The NWC is format 448. It was opened in Navisworks 2027 only.

## Build

`Build.ps1` needs the .NET 10 SDK. `src/lib/RvtIO.dll` is RvtIO commit 4b21413 with `src/RvtIO_correction.patch`,
`src/lib/NwcIO.dll` is NwcIO commit bf51cf9 with `src/NwcIO_changes.patch`. Licences: `../licences`.
