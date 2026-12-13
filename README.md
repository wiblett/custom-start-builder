# Custom Start Builder v1.0.0

Requires Kenshi and stable MeitouClient v0.27.0. No additional mod is needed.

## Install

1. Close the game and extract the release ZIP.
2. Copy the entire `Custom Start Builder` folder into `Kenshi/mods`. Keep the .mod, DLL and meitou.json together. Leave source.zip compressed.
3. Enable Custom Start Builder in the mod list, launch MeitouClient and choose CUSTOM START on the title screen.

Choose walkable ground with room for the squad. Blocked pins can move the leader to nearby ground. Profile limits apply and large squads may take longer to load. The native v0.27.0 squad bar can show blank portraits after member 30. Checked equipment edits skip incompatible members. Clear slot affects the checked group. Supplies and Stats use the focused character.

## License and source

Custom Start Builder code and build scripts are free software under the GNU General Public License, version 3 or any later version at your option (**GPL-3.0-or-later**). You may redistribute and modify them under those terms. They come without warranty, including any implied warranty of merchantability or fitness for a particular purpose. See [LICENSE](LICENSE).

The release includes the builder source in `source.zip`. Extract it to a new folder outside the game to build. Project repository [wiblett/custom-start-builder](https://github.com/wiblett/custom-start-builder). Use the source shipped with your release for an exact version.

### Upstream credits

This mod integrates with [MeitouClient v0.27.0 by its contributors](https://github.com/VlcekM/MeitouClient/tree/v0.27.0) (GPL-3.0-or-later). The [upstream exception](LICENSE-EXCEPTION.md) applies to MeitouClient's specified NVIDIA libraries only. The builder grants no additional exception.

Integration work as of 2026-12-12 includes a custom spawn picker following the client's ConnectWorldMap town selection (SpawnMap.cs), manufacturer filtering (Quality.cs), inventory move tokens (Backpacks.cs) and UI control construction (Review.cs and TitleControls.cs). See the [tagged client source archive](https://github.com/VlcekM/MeitouClient/archive/refs/tags/v0.27.0.zip) and its [modding guide](https://github.com/VlcekM/MeitouClient/blob/v0.27.0/docs/modding.md).

MeitouClient supplies [Harmony by Andreas Pardeike](https://github.com/pardeike/Harmony/tree/b18fbc7562836f38acb4fd4563456cde2c130414) (MIT, Lib.Harmony 3.0.0-rc.7). See the [client's dependency notices](https://github.com/VlcekM/MeitouClient/blob/v0.27.0/THIRD_PARTY_NOTICES.md). The builder package contains no client or Harmony binaries, Kenshi records or game art. Kenshi content belongs to its respective rights holders.

## Rebuild on Windows

Use PowerShell 5.1, the .NET 11 SDK (verified with 11.0.101) and the extracted stable Windows MeitouClient v0.27.0 release. Set GameDir to the folder containing MeitouClient.dll, Meitou.Core.dll, Meitou.Data.dll, Meitou.Simulation.dll and 0Harmony.dll. Run from a clean source directory and choose a new output directory for each build.

```powershell
powershell.exe -NoProfile -ExecutionPolicy RemoteSigned -File .\build.ps1 -GameDir '..\MeitouClient' -OutputDirectory .\out
```

Replace the example relative client path as needed. Review the script before running it. RemoteSigned applies to this process only. The script builds Release with DebugType=None, generates the empty .mod from its complete header data, copies meitou.json and creates the mod folder and licensed ZIP. No game files are modified. The expected v1.0.0 DLL SHA-256 is `7A6B2E3AEF6B7B304351E76A3ADFF842E475D929BD3C3DA39731D830AE5AFE96`. ZIP timestamps can vary.

For historical verification only, add `-HistoricalRC2` with a different output directory to reconstruct the four original RC2 files. Its archived README predates the license and source notices. Distribute the licensed package.
