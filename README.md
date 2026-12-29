# RVT to NWC and RVT to IFC

Two small Windows programs that convert Revit files without opening Revit. Pick the RVT files, choose a folder, click Run.

![A Revit sample model converted to NWC and shown in Navisworks](docs/rvt-to-nwc-ifc.png)

[Watch the video (76 seconds, with voice and subtitles)](docs/rvt-to-nwc-ifc.mp4). It shows Autodesk sample models.

| Program | Writes | Version |
|---|---|---|
| [**RVT to NWC**](rvt-to-nwc/README.md) | A Navisworks cache file with the selection tree, colours, Revit parameters, element IDs and GUIDs | 1.3.0 |
| [**RVT to IFC**](rvt-to-ifc/README.md) | IFC4 or IFC2x3 with classes, storeys, Revit parameters as property sets, and base quantities | 0.6.0 (test version) |

Both read the RVT file themselves. Neither Revit nor Navisworks is started or has to be installed. The models stay on your PC and are only
read. An existing file is never replaced.

## Download

| File | Size | SHA-256 |
|---|---|---|
| [AVA_RVT_to_NWC.exe](https://github.com/Apolyacopse/rvt-to-nwc-ifc/raw/main/download/AVA_RVT_to_NWC.exe) | 58.7 MB | `b8f28e7652d26ee4055cca57b39f819958091de911d7bc13e7834628b1d8d9e2` |
| [AVA_RVT_to_IFC.exe](https://github.com/Apolyacopse/rvt-to-nwc-ifc/raw/main/download/AVA_RVT_to_IFC.exe) | 58.3 MB | `7e82abedb49c783f494ae5e2c274209e11a40f03e61679cf07b59a15cad6ba06` |

One file each, for 64-bit Windows. Nothing has to be installed. The files are not signed, so Windows may warn that the publisher is unknown.
You can also build them from the source: run `Build.ps1` in the folder of the program. It needs the
[.NET 10 SDK](https://dotnet.microsoft.com/download).

## Use

1. Start the program and add RVT files, or a folder.
2. Choose the output folder, then **Run**.
3. Read the CSV log and the `_check.csv` file next to each result. It lists elements that are missing, incomplete or simplified.

Both also run without a window, for example from the Windows Task Scheduler:

    AVA_RVT_to_NWC.exe --run --output "D:\NWC" "D:\A.rvt" "D:\B.rvt"
    AVA_RVT_to_IFC.exe --run --output "D:\IFC" --ifc IFC4DTV "D:\A.rvt" "D:\B.rvt"

## One run on one PC

The five Snowdon Towers sample models of Revit 2024 (architectural, structural, HVAC, plumbing, electrical), 228.8 MB of RVT files together,
on a laptop with 16 logical processors and 32 GB of memory:

| Program | Time for all five | Elements written | Reported as missing | Reported as incomplete or approximate |
|---|---|---|---|---|
| RVT to NWC 1.3.0, up to four models at the same time | 54 to 55 s in two runs | 18,727 | 13 | 47 |
| RVT to IFC 0.6.0 (IFC4 Design Transfer View), one after the other | 201 s | 18,924 | 9 | 607 |

All ten results had the status "EXPORTED - CHECK", which means that the check list has entries to read. The five NWC files were opened together in Navisworks Manage 2027.

## Before you rely on it

| Topic | State |
|---|---|
| File formats | Autodesk publishes neither the RVT nor the NWC format. Both programs rest on community libraries, and some shapes are rebuilt or missing |
| Purpose | Viewing and coordination. Compare one model with your own Revit export before you use quantities or prices |
| Comparisons made | [RVT to NWC](rvt-to-nwc/README.md#compared-with-nwc-files-made-by-navisworks) and [RVT to IFC](rvt-to-ifc/README.md#public-models-compared-with-revits-own-ifc-export), with the differences found |
| Linked models | Not included. Convert each linked file as well |
| Navisworks | The NWC files were opened in Navisworks Manage 2027 only |
| Memory | Large models need much of it: allow about 2 GB plus 22 times the size of the RVT for the NWC converter |
| Language | English windows and logs |

Found a problem? Open an issue with the version of the program, the Revit version of the model and the line of the log. Remove project names first.

## Licence

[MIT](LICENSE). The programs contain RvtIO and NwcIO by mahach666 (MIT), with changes that are in the source as patch files, and other
components: see [licences](licences/README.md). Not affiliated with or endorsed by Autodesk. Revit and Navisworks are trademarks of Autodesk, Inc.
