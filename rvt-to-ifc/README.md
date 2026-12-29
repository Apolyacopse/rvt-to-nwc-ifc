# RVT to IFC Converter 0.6 (test version)

Pick RVT files in a small window and get IFC files. The program reads the RVT files itself. Revit is not started and does
not have to be installed. The models stay on the PC.

**Use it for viewing and coordination. Do not price from its quantities until you have compared it with a Revit export of
the same model.** Autodesk does not publish the RVT format, so some shapes are rebuilt and some elements are not written.

## Steps

1. Start `AVA_RVT_to_IFC.exe` from the [download](../download) folder. Nothing has to be installed. Windows may warn that the publisher is unknown.
2. **Add files...** or **Add folder...**, choose the output folder and the IFC version, then **Run**.
3. Read the CSV log, and the `_check.csv` file next to each IFC.

## Results

| Status | Meaning |
|---|---|
| EXPORTED | Written, and the program found nothing to report |
| EXPORTED - CHECK | Written, but elements are missing or simplified. They are listed one by one in `<model>_check.csv` |
| FAILED | No IFC. The reason is in the Notes column of the log |

| Finding in `_check.csv` | Meaning |
|---|---|
| NOT IN IFC | A model element the program could not write |
| NOT IN IFC - no 3D shape | Usually a symbol only. Revit left out all of these in the compared models |
| BOX ONLY | Size and position only |
| Approximate shape | Rebuilt from partial data, for example joined walls. The volume can differ |
| No geometry | An assembly such as a curtain wall or stair; its parts carry the shape |
| Linked model | A linked Revit file. Its elements are not in this IFC: convert that file as well |
| CAD import | A DWG or other CAD file placed in the model, on a sheet or in a view. Not written |
| Model line | A line drawn in the model. Not written |
| Left out by rule | Demolished, later phase, secondary design option, Export to IFC = No, a wall without a shape of its own, a master copy inside a group definition, a parent whose nested parts are written, or a shape under 1 cm |

## Is everything in the model exported?

The program does not use a 3D view, so nothing is lost through view settings, filters or hidden categories. What can be seen in a 3D view but
is not written (links, CAD imports, model lines, reinforcement, parts without a readable shape) is in `_check.csv`. Types, settings, views,
tags, rooms and sketch lines are left out without a line.

## Public models compared with Revit's own IFC export

27 public models that come with an IFC exported by Revit: 23 architectural, structural and landscape models, and one
building in four disciplines. Elements were matched by Revit element ID.

| Subject | Result |
|---|---|
| Revit versions compared | 2022, 2024, 2025, 2026, 2027 |
| Elements in Revit's IFC files | 15,382 |
| Also in this program's IFC files | 11,656 |
| Missing: reinforcement | 3,646 (all 3,290 mesh sheets, 356 of 896 bars). Listed in `_check.csv` |
| Missing: model lines | 43. Listed since 0.4 |
| Missing: walls, coverings, doors, windows, roofs, one air terminal | 37. One is listed; for the other 36 the reader finds no such element in the RVT. All 36 are in models whose IFC was not exported at the time the RVT was saved, so the two files may differ; not proven |
| Written, but position differs by more than 10 mm or volume by more than 1% | 835 in 0.5; the shapes in 0.6 are the same in all 27 models. Most of them not marked in `_check.csv` |
| Shapes with an open surface | 17 of 13,223 (0.5; same shapes in 0.6) |
| Electrical model, 49 elements | All present: panel, receptacles, junction boxes, switches, lights, detectors. The two LED lights with a wrong shape in 0.2 are now right |
| Mechanical, 74 elements, and plumbing, 123 elements | All present and in position. 15 duct transitions are about 17% too large in volume |

The IFC files of the public models hold almost no Revit parameters, so this comparison says nothing about property values.

**Never tested:** cable trays, cables, transformers and switchgear; Revit 2023; Revit 2021 and older.
A model from a version that was never compared is always marked CHECK.

## Limits

- IFC versions: IFC2x3 Coordination View 2.0, IFC4 Reference View, IFC4 Design Transfer View.
- No view settings: the "3D IFC" view and its category ticks are not used. Everything in the last phase is written.
- Linked models are not included; add them to the list as files of their own. Families (.rfa) are refused.
- Grids are written when the model has them. The master settings expect none; there is no switch for this yet.
- IFC2x3 files showed 1 to 29 schema remarks (records that no object uses, or one type written several times with the same
  GUID). The IFC4 files checked had none.
- Large models need much memory: a 339 MB electrical model needed about 11 GB. Close Revit first when the PC has 16 GB.
- The author and organisation names of the model are not written in the IFC header or its owner record. They can still
  appear as model parameters when Revit parameters are written.

## Without the window

    AVA_RVT_to_IFC.exe --run --output "D:\IFC" --ifc IFC2x3CV2 "D:\Models\A.rvt" "D:\Models\B.rvt"

`--ifc` takes IFC2x3CV2, IFC4RV or IFC4DTV. Other options: `--no-revit-parameters`, `--no-quantities`, `--rooms`,
`--limit-minutes 120`. Exit code 0 = no remarks, 1 = see the log, 2 = wrong arguments.

## Build

`Build.ps1` needs the .NET 10 SDK. `src/lib/RvtIO.dll` is RvtIO commit 4b21413 with `src/RvtIO_correction.patch`. Licences: `../licences`.
