# SpiralLoader Workbench

> Supported server target: [Ahziael](https://github.com/Niduus/Imlight). See [the active pinned integration](../integration/ahziael/README.md). The existing manifest dependency key and bootstrap identifiers remain compatible.

The workbench is a local, data-only tool for mod authors and players preparing an isolated private-server profile. It uses the same public manifest parser and semantic version/range types as the loader. It does not execute packages, start or modify a server, launch the original gameplay client, or distribute game files.

## Desktop

Run `pwsh -File .\Launch-Workbench.ps1` from the checkout for the Avalonia desktop workbench. It uses the bundled CLI and the same profile/staging operations; all package loading is data-only. Use `-CheckOnly` to build and check the headless layout without opening desktop windows. Initialize a new folder or browse to an existing workbench, select/create a profile, add a reviewed package folder, then enable, stage and export a disabled loader plan. The profile and stage restore buttons are distinct. The desktop has no live-server or game launch action.

## First profile

Build the solution or run:

```powershell
dotnet build src/SpiralLoader.Workbench -c Release
$wb = Resolve-Path src/SpiralLoader.Workbench/bin/Release/net10.0/SpiralLoader.Workbench.dll
$work = Join-Path $PWD "artifacts/my-workbench"
New-Item -ItemType Directory -Force (Split-Path $work) | Out-Null
dotnet $wb $work init
dotnet $wb $work create first-mod
dotnet $wb $work discover "<directory containing mod folders>"
dotnet $wb $work add first-mod "<reviewed mod output folder>"
dotnet $wb $work enable first-mod standalone-mod
dotnet $wb $work plan first-mod
dotnet $wb $work stage first-mod
dotnet $wb $work stage-status first-mod
dotnet $wb $work stage-config first-mod
dotnet $wb $work disable first-mod standalone-mod
dotnet $wb $work stage first-mod
dotnet $wb $work stage-rollback first-mod
dotnet $wb $work rollback first-mod
```

The commands report structured JSON suitable for a future UI or automation. `add` records a read-only package path and digest, initially disabled. `enable` and `disable` validate required dependencies and incompatibilities and change only the local profile. `rollback` restores the previous profile metadata. Stage history is separate: `stage` makes a new verified local copy, `stage-status` verifies the selected copy, and `stage-rollback` selects an intact previous revision. Empty stages contain no mods. Staging has a 512 MiB retained-content cap including new metadata. A failed, unpublished revision is cleaned up only if it is unreferenced and contains no links; old retained revisions are never deleted automatically. Staged copies cannot be re-admitted as source packages. Reparse-point paths are rejected.

The preflight understands hard declared dependencies, built-in loader/runtime versions and incompatibilities, but is not a substitute for real loader validation, including soft ordering, optional dependencies, asset conflicts, assembly ABI, and target-specific compatibility. Build-specific target pins are blocked until target identity is actually verified. A changed package invalidates its plan or staged receipt. Local receipts are not signatures or protection from a party that can edit every workspace file.

For **reviewed first-party** mods only, the existing headless host can be pointed at the returned isolated `modsDirectory`. Its `--check` executes mod code with host privileges; do not treat it as a sandbox or static analyzer. Workbench does not invoke it automatically. An empty plan's arguments mean do not run the host with default mod directories.

## Scope

This is an initial client-facing development workbench for the existing private-server ecosystem, not a replacement game client or a native client plugin API. Native WGC extension interfaces and connected gameplay remain unverified. BYOD; never connect to official game services; keep original installations unchanged. The original server mod loader and API remain separate build projects.


The stage-config command exports a loader-plan.json for the verified staged revision, validated through the real ImlightLoaderSettings parser. Its settings are disabled by default and use relative mod/config/data paths inside that revision; no live server configuration is rewritten. The plan is suitable for a separately isolated, explicitly reviewed test environment. The workbench never starts that environment. Re-export after rollback to select the restored revision.

## Client resource preview

Data-only packages may declare `wad` or `spiraldb` assets without managed assemblies or entrypoints. Create a profile, add and enable the package, stage it, then choose **Preview resources** in the desktop or run:

```powershell
dotnet $wb $work stage-assets first-mod
```

This checks the selected stage's receipt before and after planning. It uses the runtime dependency resolver and overlay planner without loading assemblies. The JSON reports the exact staged revision, resolved order, archive/collection targets, entry paths, winning package, relative source path, byte count, SHA-256 and overridden packages. Unordered conflicts or ambiguous soft ordering fail the preview; missing directories, duplicate contributions and altered staged bytes also fail. Data-only resources remain original mod-authored files. There are no archive writes, client launch, proprietary asset extraction or server changes. The output is a preparation and review artifact, not a claim of client compatibility or an installer.

## Create your own resource pack

In the **Packs** view, enter a unique lowercase pack id and the relative `.wad` archive name, then choose **Create pack folder**. CLI equivalent:

```powershell
dotnet $wb $work create-resource my-resources GameData/Root.wad
```

The workbench creates a new `authored/my-resources` directory, a valid data-only manifest, an `assets/` directory and a short guide. It refuses to overwrite an existing pack. Add original resources into `assets/` using their intended relative entry names, then add that package folder to a profile, enable and stage. The selected archive is an author-provided target, not a verified compatibility claim.

Use **Review edits** (CLI `refresh <profile> <modid>`) after editing a package. It re-reads the same id and new digest, disables the package for review, and revalidates the profile before saving. Re-enable intentionally before creating a new stage. Old staged revisions remain independent; profile rollback and stage rollback do not replace authoring files.

## Search a local WAD archive

In **Inspect a local archive**, browse to a legally supplied local `.wad`, enter a filename substring such as `.dds`, and select **Search archive**. **Next archive page** continues the same search. CLI equivalent:

```powershell
dotnet $wb $work inspect-wad "C:\path\to\Root.wad" .dds
dotnet $wb $work inspect-wad "C:\path\to\Root.wad" .dds 200
```

The bounded KIWAD directory reader handles versions 1 and 2, reports metadata only, and returns at most 200 results per page. It rejects malformed directories and out-of-file offsets, flags case-insensitive duplicate names and marks paths unsuitable for a relative resource entry. No archive payloads are read, decoded, copied, repacked or verified against their CRC. Original installations remain unchanged. Metadata does not establish runtime compatibility or permission to redistribute assets. Reference: [Imcodec's BSD-3-Clause archive parser](https://github.com/Jooty/Imcodec/blob/58022ba25c36a9be6132c6f044b6dc9ba7220f0f/src/Imcodec.Wad/ArchiveParser.cs).

## Export client resources

For a verified stage with original mod-authored client contributions, choose **Export client resources** or run `dotnet $wb $work export-resources first-mod`. The workbench refuses ambiguous conflicts and exports only the winning WAD contributions, excluding SpiralDB data. Each staged revision can have one `client-resources.zip`; create a new stage for a new export. The bundle contains a JSON mapping of archive/entry names to numbered payload blobs, byte counts and SHA-256 hashes. It is written with a bounded size, read back and checked against the selected stage; the existing retained-content cap applies. It contains only the mod-contributed source files, never any original archive content. This is a portable resource handoff, not a KIWAD replacement or installer. Keep proprietary game files outside packages.

Use **Verify resource export** (`verify-resources <profile>`) at any time to re-open the selected revision's bundle and recompute its exact manifest and resource hashes from the staged inputs. Missing, altered, extra or malformed ZIP entries fail closed. Verification does not extract files or modify the bundle.

With a staged profile selected, load the reviewed archive targets, select the declared target (for example `GameData/Root.wad`), browse the corresponding local file and choose **Check staged targets**. CLI: `match-wad <profile> <target> <absolute-local-file>`. The report binds the local directory's SHA-256, size and selected staged revision, identifying exact replacements, new entries and case/ambiguity problems. Names are compared only; neither payload decoding nor in-game compatibility is proven. Case mismatch/ambiguity blocks the comparison; new entries are identified as unproven, not silently treated as supported.

The desktop presents a concise result headline and selectable resource/conflict rows. Technical JSON remains available in the expandable details view, including full results when the display list is capped. Validation failures with structured results show the actual conflicts rather than an undifferentiated command error.

## Desktop authoring workflow

1. Initialize or select a workspace and create/select a profile.
2. **Packs:** create a data-only pack or find an existing authored pack. Use **Edit pack details** to change its display name, version or description with stale-manifest protection.
3. **Files:** choose an original or appropriately licensed data file and its relative entry. **Add original resource** copies and verifies it without overwriting anything. Portable mod ZIP export, verification and local import are available here; imported packs remain unadmitted until you add them to a profile.
4. **Packs:** select **Add pack to profile**, then explicitly enable the disabled package. If you edit it later, select **Review edits**, re-enable intentionally and stage again.
5. **Stage:** verify and stage a copy; prior stages and profile history are independently recoverable.
6. **WAD:** preview winners, resolve conflicts, export or verify the original-only client resource bundle, and load/select a reviewed archive target. Build and verify a standalone original-only test WAD or inspect a selected staged resource (bounded PNG/DDS header metadata). Browse a local BYOD game archive for directory-name matching only.

The ZIP tools accept data-only packs with a validated manifest, portable bounded paths, no links or executables, no destination overwrites, and hash-verified local readback. Nothing is shared, installed, enabled, executed, or sent to a server automatically. The WAD test archive contains only staged mod resources; it cannot replace a complete original archive. No original game payload is included and there is no claim of native client compatibility.
The **Workspace storage** action (CLI: `workspace-status`) provides a bounded read-only inventory of authored files, retained stages and portable ZIP exports. The two retained-output stores have separate 512 MiB caps; no old stage or authored source is removed by this check.
**Compare profile and stage** (CLI: `stage-diff <profile>`) explains new, removed, disabled and changed packages relative to the selected verified stage. It separately checks whether enabled source bytes still match their reviewed profile receipt, so a matched stage is not confused with a modified source. It is read-only and does not substitute for dependency validation.
**Record archive directory** and **Verify archive directory** bind a user-selected local WAD directory hash, archive size and metadata to the reviewed staged target. A later directory change is reported as a mismatch, and an existing reference cannot be overwritten. CLI: `record-wad-reference <profile> <target> <absolute-file>` and `verify-wad-reference <profile> <target> <absolute-file>`. This is a metadata reference, not verification of file payloads or client compatibility.
After searching a local archive, select a directory result and choose **Use selected entry name**. The workbench checks the authored pack target filename, copies only the relative entry name to the Files view, and leaves you to choose your own original resource file. No original archive payload is copied or opened.
**List original files** (CLI: `list-authored-resources <id>`) inspects the selected authored pack before staging, reporting each relative resource entry, bytes and SHA-256. Empty packs are valid inventories; this does not change review, stage or profile state.
In the Files view, use **List original files**, select a resource in the result list, open **Replace or restore**, and choose **Select listed original**. The selected current SHA and entry are shown. Choose your replacement file and select **Replace selected original**, or list saved versions and explicitly select **Restore selected backup**. For intentional replacement of an original authored file, use `replace-original-resource <id> <absolute-source> <entry> <expected-current-sha>` after listing its current SHA. The workbench verifies and preserves previous bytes in a bounded local backup store before replacing. Use `list-resource-versions <id> <entry>` and `restore-original-resource <id> <entry> <expected-current-sha> <backup-sha>` for an explicit verified restore. Neither edits the reviewed profile or existing stage; review edits before enabling the changed pack.
For a verified original staged PNG, uncompressed 32-bit RGB/RGBA DDS, or legacy DXT1/DXT3/DXT5 DDS up to 2,048 by 2,048 and 8 MiB, the desktop resource inspector can display a bounded decoded texture thumbnail. It rechecks file path, length, SHA-256 and decoded dimensions; Other DDS formats remain header metadata only; compressed previews decode only the base mip, not the whole mip chain. This is the authored image, not an original archive extraction or game-render preview.
Choose your PNG source and a new .dds entry in Files, then select **Convert PNG to new DDS**. The CLI `convert-original-png <id> <absolute-png> <new-dds-entry>` converts a user-selected original non-interlaced 8-bit RGB/RGBA PNG (up to 2,048 by 2,048 and 8 MiB input) to a standalone uncompressed BGRA8 DDS resource. It validates PNG chunk checksums, bounds inflation and scanline filters, preserves raw channel values, and refuses overwrites. Optionally enable **Generate mip chain** (CLI final argument `mipmaps`) to create a complete 2D box-filtered, alpha-weighted mip chain. Base-level raw pixels are unchanged. Choose BC1, BC2, or BC3 to encode original art for a matching compressed client DDS target (CLI optional format `bc1`, `bc2` or `bc3` after the entry and optional `mipmaps`). BGRA8 stays the default and preserves exact base pixels. Compression is deterministic and lossy: BC1 thresholds alpha at 128, BC2 quantizes alpha to 4 bits, and BC3 interpolates alpha. Legacy client DDS uses zero linear-size metadata and exact block-chain payloads. Choose the format and mip count matching the local target; the archive materializer still rejects mismatched shapes. Source PNG and profile/stage remain unchanged.
For an existing client texture, use `inspect-client-texture <absolute-local-base.wad> <base-sha256> <entry.dds>` to verify its required layout without exporting game pixels. Then use `convert-client-png <pack> <absolute-original.png> <absolute-local-base.wad> <base-sha256> <entry.dds>` to encode your own art to that exact format, dimensions and mip count. See [Client compatibility](client-compatibility.md#author-directly-against-an-exact-local-client-texture) for the full local BYOD delivery workflow.
