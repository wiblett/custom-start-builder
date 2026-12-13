# SPDX-License-Identifier: GPL-3.0-or-later
param(
    [Parameter(Mandatory)][string]$GameDir,
    [string]$OutputDirectory = (Join-Path $PSScriptRoot 'out'),
    [switch]$HistoricalRC2
)
$ErrorActionPreference = 'Stop'
$game = (Resolve-Path -LiteralPath $GameDir).ProviderPath
foreach ($name in 'MeitouClient','Meitou.Core','Meitou.Data','Meitou.Simulation','0Harmony') {
    if (!(Test-Path -LiteralPath (Join-Path $game "$name.dll") -PathType Leaf)) { throw "Missing $name.dll" }
}
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Choose a new output directory.' }
$project = Join-Path $PSScriptRoot 'CustomStartBuilder.csproj'
dotnet build $project -c Release "-p:GameDir=$game" -p:DebugType=None --nologo
if ($LASTEXITCODE) { throw 'Build failed.' }
$out = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$mod = (New-Item -ItemType Directory -Path (Join-Path $out 'Custom Start Builder')).FullName
Copy-Item -LiteralPath "$PSScriptRoot/bin/Release/net11.0/CustomStartBuilder.dll","$PSScriptRoot/meitou.json" -Destination $mod
# Complete RC2 empty mod stub. Little-endian integers and a length-prefixed UTF-8 name.
$title = [Text.Encoding]::UTF8.GetBytes('Custom Start Builder')
$writer = [IO.BinaryWriter]::new([IO.File]::OpenWrite("$mod/Custom Start Builder.mod"))
try {
    foreach ($value in 17,40,1,0,$title.Length) { $writer.Write([int]$value) }
    $writer.Write($title)
    foreach ($value in 0,0,1,0) { $writer.Write([int]$value) }
} finally { $writer.Dispose() }
Get-FileHash -LiteralPath "$mod/CustomStartBuilder.dll" -Algorithm SHA256
if ($HistoricalRC2) {
    Copy-Item -LiteralPath "$PSScriptRoot/packaging/README.rc2.md" -Destination "$mod/README.md"
    return
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$docs = 'README.md','LICENSE','LICENSE-EXCEPTION.md'
foreach ($file in $docs) { Copy-Item -LiteralPath "$PSScriptRoot/$file" -Destination $mod }
$source = [IO.Compression.ZipFile]::Open("$mod/source.zip",'Create')
try {
    $files = $docs + @('.gitattributes','.gitignore','build.ps1','CustomStartBuilder.csproj',
        'meitou.json','packaging/README.rc2.md','Backpacks.cs','CustomStartBuilder.cs','Faces.cs',
        'Quality.cs','Review.cs','Spawn.cs','SpawnMap.cs','Stats.cs','Supplies.cs','TitleControls.cs')
    foreach ($file in $files) {
        [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($source,"$PSScriptRoot/$file",$file)
    }
} finally { $source.Dispose() }
[IO.Compression.ZipFile]::CreateFromDirectory($mod,"$out/Custom-Start-Builder-v1.0.0-licensed.zip",'Optimal',$true)
