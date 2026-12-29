# Halo 2 GPU Lightmapper

A GPU re-implementation of the Halo 2 (MCC H2EK) lightmapper. It reproduces the CPU `tool_fast` bake, with the Osoyoos
Plücker and scenery fixes, on the GPU in minutes instead of hours, and it is packaged as one standalone Windows exe: no
Python or other runtime to install, and no PowerShell.

> **Unofficial fan tool.** Halo, Halo 2 and the Halo 2 Editing Kit belong to Microsoft / 343 Industries / Bungie. This project
> is not affiliated with or endorsed by them. See [Credits and thanks](#credits-and-thanks) and
> [Transparency](#transparency-this-project-was-vibecoded).

**Release status: release 1.7.9** (what changed in each version: [CHANGELOG.md](CHANGELOG.md)). It is validated on one PC (an RTX 4090 with 24 GB), on the author's own H2EK and on
the unmodified tags of a Steam H2EK. It is not code-signed and has not been run on a clean Windows install. Read
[Known issues](#known-issues-fix-in-progress) and [Limits](#limits) before you bake a big map. What changed in each version is in
[CHANGELOG.md](CHANGELOG.md).

## Contents

- [Highlights](#highlights)
- [Accuracy against the CPU](#accuracy-against-the-cpu)
- [Speed](#speed)
- [Requirements](#requirements)
- [Download and first start](#download-and-first-start)
- [Windows Security (Defender)](#windows-security-defender)
- [How to use](#how-to-use)
- [Command line](#command-line)
- [Safety: backups, restore, nothing touches your tags until install](#safety)
- [Limits](#limits)
- [Known issues (fix in progress)](#known-issues-fix-in-progress)
- [FAQ](#faq)
- [Building from this repository](#building-from-this-repository)
- [Credits and thanks](#credits-and-thanks)
- [Transparency: this project was vibecoded](#transparency-this-project-was-vibecoded)
- [License](#license)

## Highlights

- **Matches the CPU bake.** Same photon mapping, final gather, sun, sky and emissive lighting as `tool_fast`, run on the GPU.
  On four of the seven tested maps the result is at, or within, the CPU's own run-to-run noise, and on the others it is within
  about two percentage points (see the table below).
- **Minutes, not hours.** chronopolis: 7.7 minutes on the GPU against 92 minutes on the CPU.
- **One exe.** The window and a command line are the same file. It carries Python 3.10.5 with numpy and the GPU engine inside
  itself and unpacks them on first start. It uses no PowerShell.
- **Quality:** Low, Super (the stock CPU quality levels) and Custom (Experimental: your own photon and gather-ray counts).
- **Ray tracing, automatic (0.6.9).** On a GPU with RT cores the final-gather rays run on them, which makes whole bakes about 1.7-2x
  faster; the engine uses RT only when a short self-check shows it is clearly faster and agrees with the normal tracer, and otherwise bakes
  the old way. Nothing to switch on. Tested on an RTX 4090 only.
- **Repeatable (0.6.9).** Baking an unchanged map again gives the same lightmap.
- **No more dark splotches along creases (fixed in 1.2.0).** Texels whose samples all looked like they were inside geometry stayed
  black; they are now filled from their lit neighbours, as the original tool does in a single process.
- **Original Halo 2 Vista maps (fixed in 1.0.2).** A `.map` bake of a map made with the original Halo 2 Vista tools, the game's own
  maps included, was refused at the very end, after the bake itself had finished. Such a map now bakes and comes back as a Vista map.
- **Instanced geometry at the world origin (fixed in 1.0.1).** A `%` object left exactly at position 0, 0, 0 with no rotation and scale 1
  was not recognised as an instance, and the bake fell back to an older model for the sky lights. It now bakes on the validated path
  like every other level. Levels without such an object are byte-identical to 1.0.0.
- **A small exe, no PowerShell (1.0.0).** The exe is about 26 MB (it was 167.6 MB). The bake is driven by a small native program, so
  the app uses no PowerShell at all. Results are unchanged: on the release's test maps the lightmap tags are byte-identical to 0.6.12's.
- **Many surface lights, large search distance (0.6.12).** A map with thousands of surface lights and a large lightmap search
  distance bakes in minutes instead of hours (a test map: cancelled after about 2 hours before, about 9 minutes now).
- **Extra direct light samples (0.6.12, opt-in).** In Custom quality the sun, sky-light and surface-light passes can run several
  times and be averaged, which smooths grain in direct light (×4 halves it). Off by default: it is not the original tool's noise
  pattern.
- **Seam stitch (1.5.0, experimental, opt-in).** Removes the hard straight lines a coarse lightmap shows where two lightmap patches meet on a
  flat surface, without making shadows sharper: "Stitch lightmap seams" for a bake, or the mode "Seam stitch only" for the lightmap already
  in your tags. Not the original tool's output.
- **Ambient occlusion with a copied scenario (1.4.2).** A scenario whose lightmap reference still names another map's lightmap is
  repointed to the new lightmap (as the original tool does) instead of losing ambient occlusion and light probes; restore puts it back.
- **Photons on scenery as the original tool casts them (1.4.2).** On the test maps the photon cast now matches the original tool's
  own cast photon for photon.
- **A much faster photon cast (1.4.1).** The step that casts the photons of sky and surface lights the way the original tool does takes
  about 10 s on the test maps (it took 25-60 s), and a map with thousands of lights bakes in minutes (one with 6,485 lights: 1,288 s of
  cast down to 82 s). Which triangle a photon hits now follows the original tool's own rules more closely.
- **Cards with about 4 GB (1.4.1).** A 4 GB card used to be refused; it now bakes in more, smaller parts (checked with a pretend card only).
- **Light probes in seconds (1.4.0).** The probe pass reuses the lightmap bake's capture, photon cast and lattice instead of making its own;
  the probe values are unchanged.
- **Geometry import (1.7.6).** **Import geometry…** runs `tool` / `tool_fast` on a level's `.ASS` with the output in a panel, several
  times faster than in a console window, after backing up the BSP tag and the scenario.
- **Closer to the original tool (1.7.4).** Exact vertex lighting is on by default and takes seconds; bump-map light directions, light
  probes, surfaces the lightmapper ignores and P8 pallets were matched more closely against the original tool.
- **Bump mapping closer to the CPU tool (0.6.11).** The per-vertex light direction (what drives bump mapping) now matches
  the original tool much more closely, especially on maps with surface lights; lightmap colours are unchanged.
- **8 GB cards (0.6.10).** Bakes are sized to fit 8 GB and 6 GB graphics cards, with the same lightmap (checked with a pretend
  smaller card; see [Limits](#limits)).
- **Modes:** Lightmap Standard (lightmaps, plus light probes on a BSP that has probe points), Lightmap Lightprobes (probes
  only), Lightmap Only, AO only (0.6.8: adds ambient occlusion to the lightmap already in your tags), and Seam stitch only (1.5.0,
  experimental: stitches the seams of the lightmap already in your tags).
- **Any GPU with Direct3D 11.** NVIDIA and AMD cards bake at full FP64 precision; a GPU without FP64 (Intel, Qualcomm Adreno)
  switches to Compatibility mode (DF64) by itself (new in 0.6.4, experimental).
- **Hard to time out.** The default path asks the GPU for small, measured pieces of work (photons that can pause and resume, tiny
  first submissions, an immediate shrink after an overshoot), so Windows' 2-second GPU timeout is much harder to hit (new in
  0.6.5; written after a Snapdragon / Adreno laptop lost the GPU, not yet tried on one). Since 1.7.9 the sunlight step follows the
  speed of your card too.
- **Ambient occlusion** (optional, off by default): a GPU AO pass for an extra artistic look. It is *not* CPU-faithful.
- **Capture reuse.** Skip the slow `tool_fast` capture step when you re-bake the same map.
- **Custom scenery just works.** The scenery fix needs each scenery model's compression bounds. Before every bake the app scans
  the scenery your scenario places and adds any model that is missing to `SceneryFixDependencies.db` in your H2EK folder (the
  log says so); **Advanced > Scan and Build Scenery Fix Dependencies** scans your whole tags folder on demand.
- **Safe by design.** Every install is backed up and md5-verified first; Restore and Undo are built in; a crash or power loss
  is recovered at the next start. Temporary files live in one folder you can delete at any time (0.6.8).

## Accuracy against the CPU

Each score compares the GPU lightmap with a lightmap baked by the CPU `tool_fast` (Super quality, Plücker and scenery fixes
on) for the same map. 100% would be identical.

Two numbers are given for every map:

- **Floored.** The CPU lightmapper is itself noisy: two CPU bakes of the same map differ from each other, because photon
  mapping is stochastic. The *floored* score takes that noise into account. A value **above 100%** means the GPU differs
  from the CPU reference by less than the CPU differs from itself, that is, the GPU is within the CPU's own noise.
- **Un-floored.** The raw agreement with one CPU reference bake, with no allowance for the CPU's noise. This is the strict
  number, and it cannot reach 100% because the reference itself contains noise.

| Map | Floored | Un-floored | Notes |
|---|---|---|---|
| chronopolis | 100.28% | 99.01% | Pearson 0.9997 |
| headlong | 99.99% | 98.72% | |
| earthcity_1 | 100.11% | 98.84% | |
| cyclotron | 99.96% | 98.69% | |
| needle | 98.25% | 96.98% | |
| high_10 | 98.26% | 96.99% | |
| mainmenu | 98.39% | 97.11% | |

Super quality, on the author's PC (RTX 4090), measured with 1.0.x. The lower rows (needle, high_10, mainmenu) are the maps with the largest
remaining gap to the CPU. Since 1.2.0 the reference farm's black hole texels are filled, as a single tool process does, and the per-texel
noise differs from the CPU's: Accuracy against the CPU farm reference, Super, one fresh capture per map: headlong 99.73% floored / 98.46% un-floored (1.0.2 on the same capture: 100.00% / 98.73%; 1.2.0 with the farm fill: 99.99% / 98.72%), cyclotron 99.72% / 98.45% (1.0.2: 99.96% / 98.69%; farm fill: 99.96% / 98.69%). Light probes: the spherical-harmonics light of the triplicate probes matches the CPU super bake at
99.79% (1.7.6; `waterworks` 99.5%, `containment` 99.63%).

Ambient occlusion is **not** part of these numbers. It is an artistic layer the CPU lightmapper does not have, so a lightmap
baked with AO no longer matches the CPU result. With AO off the app reproduces the validated lightmap. A fresh capture is not
bit-for-bit reproducible, in the CPU tool either, so two GPU bakes of the same map differ very slightly.

## Speed

| Map | GPU | CPU | Hardware |
|---|---|---|---|
| chronopolis (Super) | 7.7 min | 92 min | GPU: RTX 4090. CPU: `tool_fast` farm of 28 workers |
| headlong (Super) | about 5-6 min | 49.7 min | GPU: RTX 4090. CPU: `tool_fast` farm of 28 workers |

Whole-bake times through the app, Super quality, fresh capture, RTX 4090, nothing else on the GPU:

| Map | 0.6.8 | 0.6.9 |
|---|---|---|
| cyclotron | 230 s | 134 s |
| earthcity_1 | 591 s | 302-343 s |

Other examples on the same GPU (Super, before 0.6.9): mainmenu about 10 minutes. These are measurements from
one PC. Another GPU will be slower or faster; no full bake has been timed on a slower card (see
[Known issues](#known-issues-fix-in-progress)).

## Requirements

- **Windows 10 version 1903 or later, or Windows 11, 64-bit.** .NET Framework 4.8 is part of Windows from 1903 on. Nothing else
  has to be installed.
- **A GPU with Direct3D 11 feature level 11_0.** The app checks the GPU before every bake and shows the result in the
  **Graphics card** group:
  - **NVIDIA and AMD GPUs** have double-precision (FP64) support and bake at **full precision**.
  - **GPUs without FP64** (Intel integrated and Intel Arc graphics, Qualcomm Adreno) run in **Compatibility mode (DF64)**
    automatically: the engine uses FP32 "double-single" maths instead. It is **experimental**: it matched full precision in
    testing (on an RTX 4090 with the mode forced on), it may be slower, and it has not been run on a real Intel or Qualcomm GPU
    or on Windows on ARM.
  - On a laptop with two GPUs, the bake must run on the NVIDIA/AMD one (the app tells you how). Only an RTX 4090 with 24 GB has
    been tested for real. Since 0.6.10 bakes are sized to fit 8 GB and 6 GB cards; this was checked with a pretend 8 GB and 6 GB card
    on the RTX 4090 (every tested map fit, with the same lightmap), not on a real one.
- **The stock MCC Halo 2 Editing Kit (H2EK)** from Steam, with `tool_fast.exe` build 2023.06.20 (md5
  `3a889d370a7be537af47ff8035acd201`). Other builds are refused, because the GPU hooks are address-specific.
- **The H2EK's own prerequisites** (the app checks them and names any that is missing; it never installs anything): a `data`
  folder, `libfbxsdk.dll`, the x86 Visual C++ 2015-2022 runtime and the DirectX End-User Runtime (June 2010).
- An **NTFS** drive with at least 8 GB free, and about 3 GB per map for the work folders. The H2EK folder may be at the root of a
  drive (new in 0.6.2, not yet tested with a real bake there), must use plain ANSI characters, and the working paths must stay
  under 240 characters.

## Download and first start

1. Download `H2 GPU Lightmapper.exe` from the **Releases** page of this repository. **That one file is all you need**: it
   carries the engine, Python and the licence texts inside itself. The other release files are optional
   (`.exe.config` only names .NET Framework 4.8, which Windows 10 1903+ and Windows 11 already have; `SHA256SUMS.txt`,
   `NOTICES.txt` and `build_record.json` are for checking and reference). Check the download with
   `certutil -hashfile "H2 GPU Lightmapper.exe" SHA256` and compare it with the SHA-256 in the release notes.
2. **SmartScreen.** The exe is **not code-signed**, so Windows SmartScreen will probably show "Windows protected your PC".
   Click **More info**, then **Run anyway**. Do this only for a file whose SHA-256 matches the one published with the release.
   If Smart App Control is on, Windows may block the exe outright (not tested).
3. On the first start of a new version the app unpacks its runtimes (Python 3.10.5 with numpy, the map converter and the licence texts; about 80 MB) to `%LOCALAPPDATA%\H2GpuLightmapper\rt\`. That takes a few
   seconds, a few seconds longer than in 0.6.12 because the files are stored more compactly; later starts are not affected. Before every bake it re-checks every unpacked file and repairs any that changed.

## Windows Security (Defender)

Windows Security may flag one of the engine files inside the app (`fullgpu.exe`, `fullgpu_rt.exe`, the AO engine's `fullgpu.exe`,
`tw_native.exe`, `h2lm-bake.exe`, `H2GpuLightmapper.ToolLoader.exe`) as suspicious. They are small, new, unsigned programs, and the detection is a
behaviour / heuristic one (for example `Behavior:Win32/DefenseEvasion.A!ml`), not a named virus.

What you will see: the bake stops before it writes anything to your tags and says "Windows Security (Defender) removed <file> ...",
with the path of the file. Nothing was written to your tags.

What to do:
1. Open Windows Security > Virus & threat protection > Protection history, pick the entry, and choose **Restore** (or **Allow on device**).
2. Bake again. The app also puts back a removed runtime file once by itself before a bake; if it is removed a second time it stops with
   the same message instead of looping.
3. Optional: add an exclusion for `<H2EK>\GPU Work` so it does not happen again (an exclusion made for the old name
   `GPU Lightmap Work` no longer applies). The app never changes Windows Security
   settings itself.

## How to use

Start the exe. The H2EK folder and the map are remembered between launches; the bake options go back to their defaults.

1. **Halo 2 Editing Kit.** Pick a detected H2EK or **Browse...**. The status line shows whether its `tool_fast.exe` is
   supported and any missing prerequisite. The folder's name is shown in large type, and the full path is repeated right above the
   Bake button, in the window title and in the confirm dialog, so you can see which H2EK a bake writes to.
2. **Map.** Pick the **Scenario**, then the **BSP**. The BSP list shows every BSP the scenario references; one that lives in
   another folder is labelled with it, for example `01_bsp_1  (from scenarios\solo\01a_tutorial)`. Its lightmap is written beside
   the scenario. Ambient occlusion and light probes work for such a BSP too (0.6.5).
   **Browse...** beside the scenario box (1.7.3) is a second way to pick: a window like Windows Explorer that opens at the H2EK
   folder and shows only the folders that have scenarios in them. You can type or paste a folder or a scenario into its address bar,
   search the current folder and everything below it, and see the full path of what you are about to pick. Backup copies (the word
   "backup" in the path, or a name that ends in `$`) are hidden there until you untick **Hide backups**. However the scenario was
   picked, the main window and the question before the bake say so when it looks like a backup copy.
   Tick **Bake all BSPs of this scenario** (1.7.1) to bake every BSP in the list, one after another, with the same options: each
   is backed up and installed on its own, a BSP that is refused or fails is skipped, and Cancel stops the whole run.
3. **Quality**
   - **Low:** quicker, lower quality.
   - **Super** (default): the high quality, the one that is validated against the CPU.
   - **Custom (Experimental):** your own photon count (1,000,000 to 100,000,000, default 50,000,000) and gather rays
     (1 to 64, default 16). **Only Super's own values (20,000,000 photons, 8 rays) are validated.** Anything else is untested,
     there is no CPU reference for it, and large values mean very long bakes (100,000,000 photons with 64 rays took about
     1.4 hours on cyclotron on an RTX 4090). The window shows an ETA and a note.
     With **Extra direct light samples** ticked under Advanced settings, a third box, **Direct light samples ×**, appears here.

   **Graphics card** (under Quality) shows your GPU and the precision it will bake at: `Precision: Full FP64`, or
   `Precision: Compatibility mode (DF64)` on a GPU without FP64. There is nothing to choose: the app picks it.
4. **Mode**
   - **Lightmap Standard** (default): lightmaps, plus light probes if the BSP has probe points.
   - **Lightmap Lightprobes:** probes only.
   - **Lightmap Only:** lightmaps only. On a BSP with probe points this resets its probes to zero, exactly as `tool lightmaps`
     does.
   - **AO only** (0.6.8): adds ambient occlusion to the lightmap that is already in your tags (made by this program, the stock tool
     or Bungie) without baking the lighting again. The layout is kept; the current lightmap is backed up first. It stops, writing
     nothing, when the lightmap does not match the geometry or already has AO (`--force` adds it again). Not available for a `.map` bake.
   - **Seam stitch only** (1.5.0, experimental): evens out the texels along the seams of the lightmap that is already in your tags, so
     the hard straight lines where two lightmap patches meet on a flat surface go away. No capture and no GPU; only the two lightmap
     bitmaps change, and the current lightmap is backed up first. Not available for a `.map` bake. Command line: `--mode stitch`.
5. **Ambient Occlusion** (off by default). **Strength** (default 1.0) and **Exponent** (default 0.5). This is an artistic
   layer and is *not* CPU-faithful. The author's favourite look is strength 1.25, exponent 0.5.
6. **Reuse existing capture** (off by default = make a new capture). Offered only when the map's last capture matches the
   same quality and binaries. If your tags changed since the capture, the app lists them and asks first.
7. **Advanced:** Stage only (bake without touching your tags), the work folder, **Undo last install**, **Repair
   runtime**, **Scan and Build Scenery Fix Dependencies** (adds every render model of your tags folder to
   `SceneryFixDependencies.db` and lists the models it added; sky models are skipped; bakes already do this automatically for
   the scenery of their own scenario).
   **Advanced settings** (all off by default except the temp settings):
   - **Temp folder** (0.6.8): temporary files live in `<H2EK>\GPU Work\Temp\`. You can delete it, or anything in it,
     at any time, even during a bake: your tags are never written from it. It trims itself (newest 3 captures kept, 40 GB cap); the
     settings show its size with **Open** and **Clean now**, and **Free space from earlier versions** removes the folders 0.6.7 and older
     left behind and, since 1.0.0, the unused PowerShell runtime folder (about 257 MB) of earlier versions.
   - **Re-bake speedup** (0.6.8): with Reuse existing capture, the photon cast starts where the previous bake found each light. Command
     line: `--rebake-hint`.
   - **Extra direct light samples** (0.6.12, opt-in): shows a **Direct light samples ×** box (1 to 64, default 4) under Custom
     quality. Every sun, sky-light and surface-light pass then runs that many times with different random numbers and the average is
     stored, which smooths grain in direct light: ×4 halves it, ×16 quarters it. Those passes take that many times as long (a test
     map went from 309 s to 479 s at ×4). The brightness does not change, but the result is not the original tool's noise pattern,
     which is why it is off by default. It does not affect bounce light (raise the Custom gather rays for that). Command line:
     `--direct-samples K` with `--quality custom`.
   - **Keep PC responsive - Slower Bakes!** Splits the GPU work into short pieces (about 10 ms) and leaves the GPU idle between
     them (busy about 60% of the time), at low priority, so your desktop, videos and games stay smooth while it bakes. The
     lightmap is identical; the bake takes longer (about 1.5-1.8x on the tested maps). Command line: `--responsive`.
   - **2004 Exact Vertex Lighting?** (on by default since 1.7.4) Gives the per-vertex lit geometry (instanced objects lit per vertex)
     the original tool's per-vertex visibility test while the tags are written, so it matches much more closely. It adds a few
     seconds; the lightmap pictures do not change. Not used by Draft Super. Command line: `--no-exact-vertex-lighting` turns it off.
   - **Stitch lightmap seams (Experimental)** (1.5.0, off by default). The same seam stitch as the mode "Seam stitch only", run on the
     lightmap this bake writes (the ambient occlusion layer too). Shadows elsewhere keep their sharpness; with it off, the lightmap is
     exactly what it was. Not the original tool's output. Command line: `--stitch-seams`.
   - **Also Write P8 Pallets?** (1.7.2, off by default). A bake writes two lightmap bitmaps: the truecolor one, which Sapien and MCC
     draw, and `_lightmap_bitmaps`, an 8-bit palette copy that nothing in MCC, Sapien or `build-cache-file` reads (the game cannot even
     make a texture from it, and it is never packed into a `.map`). Off, that copy is a placeholder with the same pages (every index 0,
     one grey palette), which takes no time; the truecolor lightmap is the same either way. Tick it to write the exact palette copy
     the original tool writes (byte for byte; it adds up to a minute on a high-resolution map). Command line: `--write-p8`.
   - **Scenery Multi Permutation Fix (Experimental Improvement).** A fallback for scenery that draws more than one shape from
     one tag, for example a rock whose shape changes when you move it, or a lifepod placed with a named variant like "crashed".
     Only the shape the game actually draws casts shadows, ground buried inside scenery is filled from its surroundings, and a
     variant's own pieces get lit instead of rendering black. It differs from the 2004 tool on purpose. Most maps never need
     it: giving each shape its own scenery tag avoids the problem. Ambient occlusion and light probes do not take it. Command
     line: `--scenery-permutation-fix`.
   - **Fill wide dark holes (goes beyond the original tool)** (1.4.0). Where every sample of a lightmap texel looks like it is
     inside geometry (creases, where two surfaces meet), the texel gets no light of its own. The original tool fills such
     texels from their lit neighbours in two passes and leaves a wider patch black, and so does this app by default. Tick this
     to keep filling inward: up to 16 more passes, each texel gets the average of its filled neighbours. On triplicate it fills
     6,787 of the 9,749 texels the two passes leave black and changes no lit texel; surfaces with no lit texel at all stay
     black. It is not what the original tool does, so it is off by default. Command line: `--fill-wide-holes`.
8. **Bake**, **Cancel**, **Restore previous lightmap...**, **Open logs**.

**Before you bake:** close the map in Sapien and Guerilla. A bake that will install is refused while one of its lightmap files is
open in another program; the window then offers **Retry**.

The progress row shows Preflight, Back up, Capture, Derive, GPU bake, Tag writer, AO, Probe capture, Probes, Install and Verify,
with a progress bar that moves during the long GPU steps, a time-left estimate (0.6.12; rough on the first bake of a map, then
taken from your earlier bakes of it) and a live log. The logs of every run are in `<H2EK>\GPU Work\standalone\runs\`.

### Baking straight from a .map (new in 0.6.7)

Under **Map**, choose **.map file** instead of **Scenario** and pick a compiled map. The app reads the map, bakes its lightmap
with the same engine, and writes a lightmapped **copy** next to it (`<name>_gpulm.map`); the input map is never modified. Only
the lightmap and its bitmap change in the copy. Temporary work files are cleaned up after the run.

- **Supported:** MCC maps built with the Halo 2 Editing Kit, and Halo 2 Vista maps. A Vista map is converted for the bake and,
  with **Convert result back to Vista** (on by default), written back as a Vista map. Ambient occlusion and light probes work.
- **Sky cube map:** compiling a map drops the sky's cube-map reference, and the cube map is what gives the sky its ambient fill.
  For every sky that needs one, a dropdown lists the cube-map bitmaps in your Editing Kit (and any inside the map). A matching
  stock sky's cube map is chosen automatically when there is one; otherwise pick one, or choose **Leave empty** (the bake then
  lacks that ambient fill and comes out darker). Since 0.6.12, when your Editing Kit holds the very same sky tag, its own
  cube-map reference decides, and an empty one stays empty, as a bake from your tags would have it.
- **Not supported yet:** stock compressed MCC maps (the ones that keep their textures in a separate `textures.dat`).
- A map with several BSPs asks which BSP to bake.
- **Fixed in 1.0.2:** an original Halo 2 Vista map (one without a true-colour lightmap bitmap, like the maps that came with the game)
  was refused at the end of the bake with "the injection touched more than the lightmap and its bitmap". The baked bitmap is now
  added to such a map. Tested on the stock map triplicate; the result loads and looks right in Halo 2 Vista.
- **Fixed in 1.0.0:** a Vista map that was baked and converted back to a Vista map could lose a small number of sounds on a PC that
  had never run the standalone map converter, while the bake reported success. The conversion now resamples those sounds itself,
  and a result that lost any sound is refused instead of being handed over.

## Command line

The same exe works from a terminal, and no window opens.

```
"H2 GPU Lightmapper.exe" --cli bake --h2ek DIR --scenario S --bsp B
      [--quality low|super|custom] [--photons N --rays M [--direct-samples K]] [--mode standard|probes|lightmap|ao|stitch]
      [--ao [--ao-strength X] [--ao-exponent Y]] [--reuse-capture [--rebake-hint]] [--yes] [--no-install]
"H2 GPU Lightmapper.exe" --cli bake --h2ek DIR --map FILE.map [--map-out OUT.map] [--bsp B]
      [--sky-cubemap SKY=BITMAP|none|auto] [--vista-out yes|no] [same quality / mode / AO options]
"H2 GPU Lightmapper.exe" --cli import-structure --path ASS-OR-FOLDER [--tool tool|tool_fast] [--h2ek DIR] [--bsp B] [--no-backup]
"H2 GPU Lightmapper.exe" --cli restore --h2ek DIR --scenario S --bsp B [--list | --from BACKUP | --undo-last-install]
"H2 GPU Lightmapper.exe" --cli doctor [--h2ek DIR]
"H2 GPU Lightmapper.exe" --cli cleanup --h2ek DIR [--dry-run] [--legacy]
"H2 GPU Lightmapper.exe" --cli help
```

Example: a Super lightmap of cyclotron with AO, written to the tags after the usual backup:

```
"H2 GPU Lightmapper.exe" --cli bake --h2ek "D:\Games\H2EK" --scenario scenarios\multi\cyclotron\cyclotron --bsp cyclotron ^
      --quality super --mode lightmap --ao --ao-strength 1.25 --ao-exponent 0.5
```

Add `--dry-run` to print every step without starting or writing anything, and `--no-install` to bake into the work folder
only. Exact vertex lighting is on unless you give `--no-exact-vertex-lighting`. The other Advanced settings are `--responsive`, `--scenery-permutation-fix`, `--fill-wide-holes`, `--write-p8` and `--direct-samples K`
(1 to 64, Custom quality only); `--force-compat`
runs the Compatibility mode (DF64) kernels on a GPU that has FP64 (for testing). Exit codes: 0 ok, 2 refused before anything
was written, 3 failed, 4 cancelled.

<a id="safety"></a>
## Safety

- **Nothing touches your tags until the install step.** The GPU bake works in its own work folder
  (`<H2EK>\GPU Work\`), and only the final install writes your lightmap tags. **Stage only** never installs.
- **Backups.** Before every bake that installs, the BSP's lightmap files are copied to
  `<H2EK>\GPU Work\_TAGBAK_ui\<scenario>_<bsp>_<time>\` and md5-verified. The install keeps a second copy and a
  progress marker.
- **Restore previous lightmap...** (window) or `--cli restore` puts the newest differing backup back. **Undo last install**
  puts back exactly what the last install replaced. Reload the map in Sapien afterwards.
- **Sapien or Guerilla holding a file:** the install is refused with nothing changed, and the window asks you to **Retry** once
  you have closed the map (CLI: `--install-retries N`). The bake is not lost.
- **Crash or power loss:** the next start finds an unfinished install and restores the files from the install's own backup.
- **Cancel** stops the bake at once, except during a tag write, which is finished and verified first.
- The app never deletes your files, never changes Windows settings, and never writes the radiance bitmaps.

**Folder names (0.6.12):** the work folder is `GPU Work` (it was `GPU Lightmap Work`) and its temporary folder is `Temp` (it was
`Temp (safe to delete)`). An existing folder is renamed at the first start, never while a bake is running.

**Temporary files (0.6.8):** the workers, the temporary folders of `.map` bakes and map queries live in
`<H2EK>\GPU Work\Temp\`. Delete it or anything in it whenever you like, even during a bake: a bake whose
temporary files disappear stops with "Nothing was written to your tags. Bake again." The app creates no links inside it. Outside it,
**never delete `GPU Work`, a `farm_w...` folder or `_gpulm_skel` with a recursive delete tool** (`rmdir /s`, Windows
PowerShell 5.1 `Remove-Item -Recurse`, disk cleaners): a skeleton folder of an earlier version can hold links (junctions) into your
live `tags` folder. Use **Advanced settings > Free space from earlier versions** or `--cli cleanup --h2ek DIR --legacy` instead; they
list exactly what this app made and remove links without following them.

## Limits

How big a map can it bake? This is a summary; the full study (with sources and the numbers behind each row) is in
[docs/LIMITS.md](docs/LIMITS.md). Every count is per BSP. **HARD** is a fixed limit, **SOFT** moves with your hardware.
Measurements come from one RTX 4090 PC; anything about other hardware is extrapolated, not tested.

| Question | Short answer | Kind |
|---|---|---|
| Geometry in a BSP | Whatever `tool_fast` can import (512 clusters, 32,767 vertices and 65,535 triangles per section, 1,024 instances...). Largest tested: 98,314 traced triangles, 620 instances. | HARD (Halo 2's) |
| BSP width | No fixed limit since 0.6.2: past about 510 x R world units per axis (R = the photon search radius) the occlusion grid grows its cells instead of dropping walls, and the log says so. No map that wide has been baked yet. | SOFT |
| Lightmap texels | No fixed limit; the work is split into parts automatically. Largest tested: 10.9 M covered texels (mainmenu, 11.4 min). | SOFT |
| One chart | At Super about 1.73 M covered texels (about 1,713 x 1,713 grid); bigger is refused with a message. Since 0.6.9 a chart larger than one part is split exactly instead of refused (checked with forced splits). | HARD |
| Photons | Low 5 M, Super 20 M, Custom 1-100 M. | HARD |
| Gather rays | Per shading call: Low 72, Super 128, Custom 2 x MC^2 (MC 1-64). | HARD |
| Lights | Halo 2 allows 500 lights, 500 fixtures, 32 skies per scenario. | HARD |
| Light probes | Up to 1,024 probe points per BSP (Halo 2's limit). Since 0.6.9 the probe pass runs in batches of up to 281 points and joins the results exactly; above 1,024 the app refuses before anything runs, with a message to use Lightmap Only. Only 11 points were baked for real; 300 were checked in batches. | HARD (Halo 2's) |
| Video memory | 24 GB held every tested map. The engine reads the card's dedicated memory and sizes the bake's parts and largest buffers to fit, keeping 1.5 GiB free for Windows and your desktop (0.6.10; it was 1 GiB). Since 0.6.10 the photon lattice pass needs about 2-3.5 GiB at Super (it used to need 6-14 GB). With a pretend 8 GB card the most video memory a whole Super bake used was 4.7-5.7 GiB (cyclotron, headlong, earthcity_1, mainmenu; 3.3-3.9 GiB with a pretend 6 GB card), with the same lightmap as on 24 GB. Custom quality above what the card holds is refused before the bake starts. Not tested on a real 6, 8 or 12 GB card. | SOFT, not tested on a real card below 24 GB |
| Ray tracing | Used automatically on GPUs with RT cores (0.6.9); tested only on an RTX 4090. Other GPUs bake the old way. No setting turns it off. | SOFT |
| Bake time | Super: 22 s to 17.4 min on the tested maps (RTX 4090). | SOFT |
| GPU timeout (TDR) | Every long GPU step is paced by measured time and starts with a tiny submission. Since 0.6.5 the photons of the sky chain, the exact sun and the photon cast are resumable (the smallest unit is one trace, not one photon), the photon lattice is resumable (0.6.4), and the exact-sun batch size no longer reads only the dedicated memory of an integrated GPU. None of the tested bakes on the RTX 4090 printed the 1.5 s warning. Since 1.7.9 the sunlight, surface light and AO steps follow the speed of the card too; the heaviest steps of 08a were run on a slow GPU with shared memory (AMD processor graphics). | SOFT |

## Known issues (fix in progress)

These are open problems in this build.

1. **GPU-timeout risk (TDR): should be fixed in 1.7.9, not confirmed on the cards that had it.** Windows resets a graphics card when one piece
   of work takes longer than 2 seconds. All long GPU steps are paced by measured time, and since 1.7.9 the sunlight step, which could still
   go over the limit on a slow card (a GTX 1650, for example), follows the speed of your card. The heaviest steps of 08a (delta control
   room) stayed under 2 seconds in normal mode on a much slower chip, the graphics built into an AMD processor; in responsive mode two
   steps there still went over. **It has not been tried on a GTX 1650 or on the
   Surface laptop (Snapdragon X2 Elite, Adreno X2-85) that lost the GPU in an earlier version.** If a bake fails with a GPU reset,
   the app says so in plain words; please report the level and your card.
2. **Cards below 24 GB are tested only with a pretend card.** Since 0.6.10 the photon-lattice step needs about 2-3.5 GiB at Super
   (it used to need 6-14 GB) and the main pass is cut into parts that fit, with 1.5 GiB kept free for Windows. With a pretend 8 GB
   or 6 GB card on the RTX 4090 every tested map baked with the same lightmap, but no real 6, 8 or 12 GB card has run it. Still
   needing more memory: a very large lightmap chart that cannot be split, and Custom quality above what the card holds (refused
   before the bake, with the number of photons that fits). Since 1.4.1 a card with about 4 GB is planned for as well (more,
   smaller parts), checked with a pretend 3,935 MiB card only; no real card under 6 GB has run a bake.
3. **Compatibility mode (DF64) is new and experimental.** GPUs without FP64 now run the engine's FP32 kernels instead of being
   refused. They matched full precision in testing, but only on an RTX 4090 with the mode forced on: **no real Intel or
   Qualcomm GPU and no Windows on ARM PC has run it**, and it may be slower. Please report what you see.
4. **Light probes: up to 1,024 points per BSP** (Halo 2's limit), baked in batches of 281. No real BSP with more than 281 points
   has been baked end to end yet; a BSP with more than 1,024 is refused up front (use Lightmap Only).
5. **Drive-root H2EK folders** (for example `D:\`) are accepted but no real bake has been run from one yet.
6. **Corner texels (fixed in 0.6.6).** A lightmap UV can land exactly on a chart-corner texel the GPU bake left uncovered (seen on
   triplicate). 0.6.6 fills such texels from their covered neighbours and logs a warning instead of refusing the bake.
7. **0.6.4 and 0.6.5: a refused stage could still be accepted.** In those versions a Lightmap Only bake could end DONE, and an install
   without light probes could install a lightmap, even when the final check had refused it. 0.6.6 fixes this; update if you use those modes.
8. **Ray tracing was run only on an RTX 4090.** The fall-back to the normal tracer on GPUs without RT cores is proven by forcing it on
   that card, not on a real GeForce 10 series or AMD card. There is no setting to turn RT off. The giant-chart split and the AO trace split
   were checked with forced splits, not on a map that really needs them.
9. **Windows Security** may flag an engine file; see [Windows Security (Defender)](#windows-security-defender).

Maps with several cubemap skies (for example 07a_highcharity high_0) are accepted since 0.6.5; that bake was not compared with a CPU bake.
Light probes on such a map stopped with an error before 1.4.0; they bake now, and their colours have not been compared with a CPU bake either.

Other limits: Custom quality and the Scenery Multi Permutation Fix are Experimental; ambient occlusion is not CPU-faithful; the
app has not been tested on a clean Windows install, with Smart App Control, or on a second PC or GPU.

## FAQ

**Does it change my tags?** Only when you bake with install on (the default) and the install step succeeds. Before that, the
app backs up the BSP's lightmap files, and **Restore previous lightmap...** puts them back. With **Stage only** (or
`--no-install`) your tags are never written.

**How close to the CPU is it?** On the tested maps the lightmap agrees with the CPU `tool_fast` bake at 97.0-99.0% un-floored,
which is 98.3-100.3% once the CPU's own run-to-run noise is allowed for (see [Accuracy](#accuracy-against-the-cpu)). On
chronopolis the per-texel correlation is 0.9997.

**Does AO change accuracy?** Yes, on purpose. AO darkens occluded corners using a GPU ray trace, something the CPU lightmapper
never does, so an AO lightmap no longer matches the CPU result. Leave AO off if you want the CPU-faithful lightmap.

**Why does Windows warn me?** The exe is unsigned. See [Download and first start](#download-and-first-start). If Windows Security removes an engine file, see [Windows Security (Defender)](#windows-security-defender).

**Does it work with Halo 2 Vista?** Vista maps, yes: a compiled Halo 2 Vista `.map` can be baked and written back as a Vista
map (see [Baking straight from a .map](#baking-straight-from-a-map-new-in-067)). The bake itself still needs the MCC Halo 2
H2EK and its `tool_fast` build named above.

## Building from this repository

This repository holds the source of the app (the WPF shell and command line), the build tooling and the tests. It does **not**
hold the GPU engine: the engine binaries, kernels and capture DLL are shipped inside the release exe, and their source is not
part of this snapshot. See [docs/BUILDING.md](docs/BUILDING.md) for what is needed and what is missing, and
[docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for how the pieces fit.

## Credits and thanks

- **Bungie, 343 Industries and Microsoft** for Halo 2 and the Halo 2 Editing Kit. Halo is a trademark of Microsoft. This is an
  unofficial fan tool and is not affiliated with them.
- **The Osoyoos Launcher project and its authors** (num0005 and the Osoyoos Launcher contributors) for the Plücker and
  scenery fixes and the `H2ToolHooks` hook DLL, which this tool ships under their MIT license (and the scenery-bounds database
  that goes with it). Their license is reproduced in [THIRD_PARTY_NOTICES](docs/THIRD_PARTY_NOTICES.txt).
- **h2conv** ([Halo2-Map-Converter](https://github.com/harctheshark/Halo2-Map-Converter), GPL-3.0-or-later), the converter that
  reads and writes `.map` files for the .map source. It is bundled in the exe's runtime as a separate program; this repository
  holds none of its code. It reads tag layouts at runtime from separate data files: the
  [Assembly](https://github.com/xboxchaos/assembly) plugin layouts (GPL-3.0) and the blam-tags project's definitions (HABT's
  layouts, MIT).
- **Unreal Engine Lightmass** (Epic Games) for the ambient-occlusion formula that the AO layer follows.
- **CPython** (Python Software Foundation) and **numpy** (the NumPy developers), which are
  bundled inside the exe under their own licenses.

## Transparency: this project was vibecoded

This project was built with heavy AI assistance: Anthropic's Claude, used through Claude Code, including AI agents for
research, reverse engineering and testing. The author directed the work, tested it in game, judged the results, and made the
decisions about what to accept. It has been in the works since April 2026. The code and the numbers in this README were
checked against real bakes, but treat it as what it is: a fast-moving hobby tool with the known issues listed above.

## License

The code in this repository is released under the **MIT license** (see [LICENSE](LICENSE)), Copyright (c) 2026 Harc
(harctheshark). Third-party components (CPython, numpy, the Osoyoos hook DLL and database, and others) keep their
own licenses; see [THIRD_PARTY_NOTICES](docs/THIRD_PARTY_NOTICES.txt).

The application icon (`src/H2GpuLightmapper/app.ico`, the Master Chief helmet with Halo 2's lens flares in its visor) uses
assets from Halo 2 and is **not** covered by the MIT license. Halo 2 © Microsoft Corporation. H2 GPU Lightmapper was
created under Microsoft's "[Game Content Usage Rules](https://www.xbox.com/en-US/developers/rules)" using assets from
Halo 2, and it is not endorsed by or affiliated with Microsoft.
