# Third-party notices

ArtifactX includes work from the following projects.

## nms_namegen

ArtifactX's star system generator (`src/ArtifactX.Core/Universe/`: star colour,
economy, wealth, conflict, dominant race, system flags, planet layout, and
region/system/planet names) is a C# port of **nms_namegen**, and its letter
data (`namegen-data.json.gz`) comes from that project.

- Project: https://github.com/hadsh/nms_namegen
- Authors: Stuart Coyle, had.sh, GoodGuysFree
- Licence: MIT

```
MIT License

Copyright (c) 2026 Stuart Coyle & had.sh & GGF

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.
```

The C# port was checked against nms_namegen's own golden test vectors (443
systems, every field identical) and its 1,000-system hand-recorded ground
truth (same accuracy as the original: star colour 99.1%, race 99.1%,
economy 99.0%, wealth 98.9%, conflict 99.0%, region names 100%).
ArtifactX and nms_namegen are fan projects and are not associated with
Hello Games.

## NMS Shipwright

How ArtifactX works out a starship's parts from its seed
(`src/ArtifactX.Core/Procedural/ShipParts.cs`: the game's random generator as
seeded for models, weighted part picks, nested part seeds) is a C# port of the
part selector in **NMS Shipwright**'s `nms_procgen/generator.py`. No code from
it runs in ArtifactX and no files from it are included; the part trees come
from the player's own game files.

- Project: https://github.com/S-T-0-7/NMS-Shipwright
- Author: Shikhar Tiwari
- Licence: MIT

```
MIT License

Copyright (c) 2026 Shikhar Tiwari

Permission is hereby granted, free of charge, to any person obtaining a copy
of this software and associated documentation files (the "Software"), to deal
in the Software without restriction, including without limitation the rights
to use, copy, modify, merge, publish, distribute, sublicense, and/or sell
copies of the Software, and to permit persons to whom the Software is
furnished to do so, subject to the following conditions:

The above copyright notice and this permission notice shall be included in all
copies or substantial portions of the Software.

THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR
IMPLIED, INCLUDING BUT NOT LIMITED TO THE WARRANTIES OF MERCHANTABILITY,
FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE
AUTHORS OR COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER
LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR OTHERWISE, ARISING FROM,
OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE
SOFTWARE.

---

This software is not affiliated with, endorsed by or connected to Hello Games.
No Man's Sky is a trademark of Hello Games. No game files are included in this
repository or in the released application; everything the app needs is read
from the user's own installed copy of the game at runtime.
```

The port was checked against the original on 2,000 seeds across 8 ship types
(every part identical) and against starships seen in game.

The starship paint colours (`src/ArtifactX.Core/Procedural/ShipColours.cs`) are
a C# port of the palette picker in NMS Shipwright's `nms_procgen/textures.py`,
checked against the original on 3,000 seeds (every colour identical, bit for
bit).

Which paint pattern and colour each ship surface gets
(`src/ArtifactX.Core/Procedural/ShipLook.cs`) follows NMS Shipwright's
`nms_procgen/textures.py`, and building a ship's 3D model from the game's scene
and geometry files (`src/ArtifactX.GameData/ShipModels.cs`) follows its
`nms_procgen/model3d.py`. The models are read from the player's own game files
at runtime; none are stored or shipped.

## MBINCompiler / libMBIN

ArtifactX's game-data reader (`src/ArtifactX.Tools/NMS.Tools.libMBIN`) is
libMBIN from MBINCompiler. It reads the game's own data files.

- Project: https://github.com/monkeyman192/MBINCompiler (originally emoose/MBINCompiler)
- Authors: monkeyman192, emoose and contributors
- Licence: GNU LGPL 3.0. Full text in `licenses/LGPL-3.0.txt`, with the GNU
  GPL 3.0 it builds on in `licenses/GPL-3.0.txt`; both ship with the app.

ArtifactX keeps its own copy of libMBIN and may change it (for example to
add game data structures newer than the upstream release). Any changes are
part of this repository's public source, so the modified library's source is
always available under the LGPL.

ArtifactX's copy is upstream **libMBIN 7.07.0** (MBINCompiler tag
`v7.07.0-pre1`, game build 25800958), updated 2026-10-15.

Changes made by ArtifactX to its copy of libMBIN:
- `Source/MBIN/MBINFile.cs`, `Source/Template/NMSTemplate.cs` and
  `TemplateException.cs` (2026-10-31):
  preserve the header hash in unknown-root diagnostics and reject missing
  template names and unknown nonempty generic-component hashes
  with a template diagnostic instead of passing null into name lookup. Unknown
  hash lookups return no template; empty component placeholders still decode.
  Hash diagnostics include hexadecimal and decimal values. Checked with synthetic
  component records and the installed game's planet-generation extraction.
- **Forsaken 7.10 (game build 183791), 2026-10-28**: 205 data structure files
  (198 changed, 7 new) regenerated by ArtifactX's own generator
  (`scripts/libmbin/gen.py`) from the structure metadata inside NMS.exe, because
  the upstream release for 7.10 wasn't out yet; `Version.cs` set to 7.10.0.1.
  The generator reproduces 2,697 of the 2,702 unchanged libMBIN classes line for
  line. With it every game data file the app reads decodes again (the old copy
  failed on 79, and silently misread some others).
- **Forsaken 7.14 (game build 185034), 2026-11-10**: five data structure
  files regenerated by `scripts/libmbin/gen.py` (`Globals/GcBuildingGlobals.cs`,
  `GcDeliverableSpawnerComponentData`, `GcMissionConditionDeliverableStatus`,
  `GcMoveableObjectComponentData`, `GcNetworkOwnershipPriority`); `Version.cs` set
  to 7.10.0.2. The new `MinNodesBufferFree` field in GcBuildingGlobals moved
  `MinRadius` and the fields after it; the old copy read 25 instead of 10.
- **Upstream 7.14.0-pre1 (MBINCompiler tag `v7.14.0-pre1`, 2026-11-03), compared 2026-11-13**: same structures and
  offsets as ArtifactX's generated 7.14 copy; 16 files taken from upstream for what it has and ours lacked - 16-byte
  alignment on GcMultiColouriseComponentData and GcScanEffectComponentData, the audio event / RTPC enums with the
  game's hash values, enum base types and names (GcDebugOptions, TkTestMetadata, GcStaticTag flags).
- **Game build 186923, 2026-11-25**: 28 data structure files regenerated by
  `scripts/libmbin/gen.py` (expedition `GcSeasonalGameModeData`/`GcSeasonalMilestone`/`GcSeasonalStage`, the base
  building part tables, settlement colour tables, `GcPlayerStateData`, `GcGraphicsGlobals`, graphics settings
  structures); `GcDebugOptions`' new GUID taken from upstream `v7.15.0-pre1` (same fields and offsets as ours);
  `Version.cs` set to 7.10.0.3. `gen.py` now writes enum values starting with a digit as `_1`, `_4K`. Field names and offsets match upstream 7.15.0-pre1 for every class compared.
- **Game build 187408, 2026-12-02**: 12 data structure files regenerated by `scripts/libmbin/gen.py` (`GcScanEventData` gained`r
  `CanBeGalaxyMapTargetEvenIfHidden`, `GcUserSettingsData` gained `PS5QSSR`; the scan event table, mission tables, player`r
  state, expedition data, graphics globals and settings carry new GUIDs); `GcCreatureGlobals` (field list only in the`r
  running game) taken from upstream `v7.15.2-pre1`: one new float `SpawnDistanceModifierForCaveOutside` at 0x218C.`r
  All 13 GUIDs match upstream v7.15.2-pre1 and NMS.exe. `Version.cs` set to 7.10.0.4.
- `Globals/GcDebugOptions.cs`: removed `HmdShowEyeAimTarget`, absent from
  installed build 180836 and its native serializer, and corrected subsequent
  offset comments. The extra byte shifted the legacy-station override and
  following flags; 457 captured native field offsets match (2026-10-25).
- `Toolkit/TkGlobals.cs`: removed `HmdVRSRateOverride`, absent from installed
  build 180836 and its native serializer. Corrected following offset comments
  there and in `Globals/GcDebugOptions.cs`; the four-byte mismatch shifted
  decoded debug options, including BootMode. Verified against the installed
  debug-options MBIN and native field offsets (2026-10-25).
- `Common/Async.cs`: one null-forgiving operator (`null!`) to silence a
  nullable-reference warning; no change in behaviour.
- The DataCataloger tool's `dumpfile` command prints the full error chain when a
  file can't be decoded (ArtifactX code, not libMBIN).

## NMS-Tools

The half-precision float helpers in libMBIN's `BinaryStreamExtensions.cs`
come from NMS-Tools.

- Project: https://github.com/HugoPeters/NMS-Tools
- Author: Hugo Peters
- Licence: MIT

## NMS systems ground truth

The 1,000 hand-recorded systems used to check the generator come from
had.sh's corpus (https://glyphs.had.sh), recorded by players on the No Man's
Sky community wiki.

## Fonts

- **Exo 2**: Copyright 2013 The Exo 2 Project Authors
  (https://github.com/googlefonts/Exo-2.0). SIL Open Font License 1.1, full
  text in `src/ArtifactX.WinUI3/Assets/Fonts/Exo2-OFL.txt`.
- **Titillium Web**: Copyright (c) 2009-2011 by Accademia di Belle Arti di
  Urbino and students of MA course of Visual design. SIL Open Font License
  1.1, full text in `src/ArtifactX.WinUI3/Assets/Fonts/TitilliumWeb-OFL.txt`.

## Packages

App:

| Package | Licence | Project |
|---|---|---|
| Microsoft.WindowsAppSDK (WinUI 3) | MIT | https://github.com/microsoft/WindowsAppSDK |
| .NET runtime, System.Text.Json, System.IO.Hashing | MIT | https://github.com/dotnet/runtime |
| CommunityToolkit.Mvvm, CommunityToolkit.WinUI.Controls.Primitives | MIT | https://github.com/CommunityToolkit |
| Newtonsoft.Json | MIT | https://github.com/JamesNK/Newtonsoft.Json |
| K4os.Compression.LZ4 (+ Streams) | MIT | https://github.com/MiloszKrajewski/K4os.Compression.LZ4 |
| Microsoft.Data.Sqlite | MIT | https://github.com/dotnet/efcore |
| SQLitePCLRaw | Apache-2.0 | https://github.com/ericsink/SQLitePCL.raw |
| SQLite | Public domain | https://sqlite.org |
| Velopack | MIT | https://github.com/velopack/velopack |
| CameraMaui | MIT | https://github.com/janusw/CameraMaui |
| Xamarin.Google.MLKit.TextRecognition and Android bindings | MIT (bindings); underlying Google ML Kit binaries subject to Google's ML Kit terms | https://github.com/dotnet/android-libraries and https://developers.google.com/ml-kit/terms |
| ZXing.Net (CameraMaui dependency) | Apache-2.0 | https://github.com/micjahn/ZXing.Net |

Game-data tool (DataCataloger, not shipped in the app):

| Package | Licence | Project |
|---|---|---|
| Pfim | MIT | https://github.com/nickbabcock/Pfim |
| SkiaSharp | MIT | https://github.com/mono/SkiaSharp |
| ZstdNet | BSD-3-Clause | https://github.com/skbkontur/ZstdNet |
| Entity Framework Core | MIT | https://github.com/dotnet/efcore |

No Man's Sky is a trademark of Hello Games. ArtifactX is a fan-made tool and
is not made by, or associated with, Hello Games.
