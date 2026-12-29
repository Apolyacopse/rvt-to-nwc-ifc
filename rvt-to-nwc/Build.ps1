# src/lib/RvtIO.dll is RvtIO commit 4b21413 (https://github.com/IOExtend/RvtIO) with src/RvtIO_correction.patch applied.
# src/lib/NwcIO.dll is NwcIO commit bf51cf9 (https://github.com/IOExtend/NwcIO) with src/NwcIO_changes.patch applied.
# Needs the .NET 10 SDK. Writes one self-contained program file to .\dist
dotnet publish "$PSScriptRoot\src" -c Release -f net10.0-windows -r win-x64 --self-contained -p:PublishSingleFile=true `
    -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -o "$PSScriptRoot\dist"
