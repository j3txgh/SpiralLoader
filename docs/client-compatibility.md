# Client capability and compatibility evidence

## Supported target and evidence

SpiralLoader targets the private Ahziael server, upstream `Niduus/Imlight` QA base
`fd9cde3d8ff6f9192e48483753dcc208ac156f63`, with the reviewed 13-patch tree
`f0280d3e8bcf9dad781c7da7b2cb53af2469fe49`. The integration API remains 1.2.0;
the real server assemblies were built and the public surface compared. See
[the integration receipts](../integration/ahziael/README.md). The owner's local
deployed source at review was `969cc46d87032f410ca1a501d28bf894fa1cf6cc`;
that is an integrated local source revision, not the upstream QA pin.

These are different capabilities, with different evidence:

| Capability | Evidence | State |
|---|---|---|
| Native managed server extensions | Actual server build, API baseline, isolated first-party adapter and host tests | Verified within the recorded server-only scope |
| Existing client-facing server behavior | The upstream server source and docs describe built-in client object-state tags and ordinary session messages | Source-backed, not a new native client mod loader |
| Original resource authoring | Real workbench commands and Avalonia headless interaction tests: pack, inspect, review, stage, replace/restore, portable ZIP, original-only WAD-format output, PNG/DDS preview and conversion | Verified locally/offline |
| Local game archive targeting | Bounded WAD directory name matching and reference pinning; actual authorized local Root.wad directory test, original file size and modification time unchanged | Metadata only |
| Complete local BYOD texture materialization | Actual Root.wad copy with an original BC3 replacement; independent Imcodec parser loaded 180,713 entries and exact new texture bytes | Verified archive format; not installed or rendered in game |
| Native client resource loading | No connected original client with a newly authored SpiralLoader resource has been observed | Not verified |
| Native client plugin/code interface | No documented independently verified native client extension SDK found in the reviewed source | Not implemented/verified |

The [Ahziael quickstart](https://github.com/Niduus/Imlight/blob/fd9cde3d8ff6f9192e48483753dcc208ac156f63/docs/docs/modules/imlight/quickstart.md)
and README document a self-hosted patch server for the existing private-server
ecosystem. That is evidence of ordinary asset transport, **not** evidence of
an approved arbitrary mod installation or native plugin interface. The
[DynaMod command documentation](https://github.com/Niduus/Imlight/blob/fd9cde3d8ff6f9192e48483753dcc208ac156f63/docs/docs/modules/imlight/commands.md)
describes server-controlled object state, not loading a new texture, model,
or arbitrary client-side implementation. The public server-side mod API is
not an execution or isolation guarantee for the original client.

## What an author can verify today

In the workbench, create or import your own data-only pack, explicitly review
its metadata and original files, then enable and stage the profile. Use the
archive tools to check conflicts and local BYOD directory names; record the
directory identity when needed. Build and verify an original-only test
archive or portable ZIP. See [the full workflow](workbench.md).

The standalone test WAD has only the mod-contributed files. It must not be
treated as a replacement for a complete game archive. Archive directory
identity checks do not validate payload compatibility. Original PNG/DDS
previews demonstrate the workbench's decoder, not the game's renderer.

## Complete local texture-modified WAD

SpiralLoader now materializes a **complete client resource archive** from a
user-supplied local BYOD WAD and a conflict-free staged texture pack. The
source remains read-only. No game code, process injection, script execution,
new directory entries or installed-archive mutation is involved. A replacement
must match an existing legacy 2D DDS name, decoded size, dimensions, mip chain
and pixel format. Uncompressed entries keep their offsets; compressed KIWAD
entries append a new zlib member and repoint only that entry. Source and
replacement hashes, the source checksum convention, output checksum, size
and every otherwise unchanged byte are checked. Unsupported layouts,
ambiguous names, aliases and mismatched checksums fail closed.

After staging a profile and pinning its reviewed WAD directory:

```powershell
dotnet SpiralLoader.Workbench.dll <workspace> record-wad-reference <profile> <target.wad> <absolute-local-base.wad> <revision>
dotnet SpiralLoader.Workbench.dll <workspace> build-client-textures <profile> <target.wad> <absolute-local-base.wad> <base-sha256> <revision>
```

Supply the exact SHA-256 of your own local base WAD. The output is a new
artifact inside the staging store, bounded by its existing storage cap,
never written over the installed game file. The complete output contains
your local game data: **do not share, commit, or redistribute it**. Only
your original texture pack is portable. No installation, launcher change or
client process is performed by this operation.

On 2026-12-28 a local authorized Root.wad (302,978,791 bytes, 180,713
entries) was materialized with one independently created 512×16 BC3
experience-bar texture. The resulting 302,979,214-byte copy was accepted by
the actual trusted Imcodec.Wad parser, which returned all 180,713 entries
and the 8,320-byte new texture with exact expected SHA-256. The original
archive's SHA-256 remained unchanged. This is actual complete-archive
materialization and independent decoding evidence, **not in-game rendering
proof**. Client testing still requires an isolated private setup and normal
launch.

## Acceptance boundary for native client support

A supported route requires independently documented authorization and an
isolated private test setup in which an original first-party test resource
can be loaded through a supported interface. That test must establish an
observable in-game visual difference and restored original behavior, with
exact version identification, no public game service connections, and no
proprietary data distributed. It must not depend on executable modification,
injection, authentication bypass, or an invented client API.

No such native evidence has been obtained. Do not mark a locally verified
resource archive or a server-side message hook as a successful client mod.

## Next engineering priority

Keep the original-resource tools reliable and clearly distinguish evidence
of readiness from native compatibility. Investigate only documented supported
interfaces in the available authorized source. If no such interface is
available, explicitly report that limitation rather than substituting mock
execution or publishing a purported native loader.

## Ahziael built-in customs versus SpiralLoader

Ahziael already supports private area variants, custom creatures and battles,
vendor/trainer NPCs, quest-template copies and server-authored custom cards
using an existing client-visible appearance. These features do not require
SpiralLoader. The two standalone data-only examples formerly in this
repository were moved to [Ahziael's upstream example-customs PR](https://github.com/Niduus/Imlight/pull/1864).
They are not SpiralLoader extension demonstrations.

New independent map geometry, worlds, spell animations and dialogue
presentation remain separate client-content work. The current Ahziael
movement service relays jump events; it does not implement vertical
movement physics. Native client extension support is unverified.

Native local testing must use a separate install/database and stay private.
The manager's `GameDataServer` supports already installed BYOD files
via loopback; however the pinned Director's `TcpListenerActor` explicitly
binds game listeners to all IPv4 interfaces, so setting an advertised
address alone does not prove an isolated listener. Do not start a test
instance until network isolation and normal account setup are verified.

To author a replacement from an original local PNG rather than importing an
already compressed DDS, select the matching BC1/BC2/BC3 format in the Files
editor or use the CLI:

```powershell
dotnet SpiralLoader.Workbench.dll <workspace> convert-original-png <pack> <absolute-original.png> <existing-entry.dds> bc3
```

Add `mipmaps` when the reviewed target has a complete mip chain. Compression
is lossy, not a claim of equivalent game rendering. The existing matching
and immutable base checks still apply, and only original art is portable.

### Author directly against an exact local client texture

The original PNG authoring path can now derive the exact target DDS layout from
a user's own explicitly selected local WAD. Supply its reviewed SHA-256 and the
case-sensitive existing entry path. The inspection verifies the bounded archive
directory, target checksum, and DDS layout before reporting metadata only: no
original pixels or archive contents are saved or exported.

```powershell
dotnet SpiralLoader.Workbench.dll <workspace> inspect-client-texture <absolute-local-Root.wad> <base-sha256> <existing-entry.dds>
dotnet SpiralLoader.Workbench.dll <workspace> convert-client-png <pack> <absolute-original.png> <absolute-local-Root.wad> <base-sha256> <existing-entry.dds>
```

The conversion accepts the matching source dimensions, generates the verified
number of mip levels (even a partial chain), encodes original RGB/RGBA pixels to
the target's BC1/BC2/BC3 or supported 32-bit channel layout, and validates the
result against the target's exact decoded size, pitch, flags and masks. It rejects
wrong dimensions, stale hashes, wrong archive filenames, unknown entries,
unsupported layouts, nonopaque art for a target without alpha, and overwrites.
Compressed formats remain lossy; no automatic resizing. Only the new original
DDS is added to the authored pack. The original archive is opened read-only.
You must still review and stage the pack, record the local WAD reference, and run
`build-client-textures` to create the separate complete local client archive.
No game installation or in-game rendering is implied.

### Original PCM sound-effect resource packs

A local data-only pack can also replace an **existing PCM16 RIFF/WAVE sound
effect** alongside texture replacements. This is an archive delivery feature, not
a sound downloader, soundtrack generator, or installed-client hook. Supply your
own original local WAV and the exact local BYOD WAD identity.

```powershell
dotnet SpiralLoader.Workbench.dll <workspace> inspect-client-sound <absolute-local-base.wad> <base-sha256> <existing-effect.wav>
dotnet SpiralLoader.Workbench.dll <workspace> add-original-resource <pack> <absolute-original-effect.wav> <existing-effect.wav>
dotnet SpiralLoader.Workbench.dll <workspace> build-client-resources <profile> <target.wad> <absolute-local-base.wad> <base-sha256> <revision>
```

The last command accepts a conflict-free staged DDS/WAV pack after the same
reviewed WAD-directory reference step. The sound parser admits little-endian
16-bit integer PCM, one or two channels, 8–96 kHz, and up to 30 seconds. The
original and replacement must have identical sample rate, channel count and
frame count. No automatic resampling, padding or transcoding is performed.
Only the new sample data is copied; the base RIFF header and ancillary chunks
remain intact. Compression and CRC handling use the same verified local archive
writer, rejecting mismatched checksums, unsafe entries and unsupported formats.
The output contains local base game data; do not redistribute it. Existing
`build-client-textures` stays DDS-only. Synthetic PCM fixture delivery is tested;
this release does **not** establish that a specific installed game's WAV is
loaded or heard. No audio was played during the tests.

### Existing English client text entries (original locale patches)

An original locale patch can change existing on-client string records, such as
spell names or descriptions, UI labels, or available dialogue text. The local
format is grounded in the [published WizWalker locale reader](https://github.com/StarrFox/wizwalker/blob/12e64737c5a1a6bc83daf17cbde3f649ce716ff5/wizwalker/file_readers/cache_handler.py):
UTF-16 with BOM, CRLF-separated header and three-line records under
`Locale/English/`. SpiralLoader's implementation is independent and verifies
round-trip encoding, unique IDs and exact header/entry match. It preserves the
unknown record metadata and every unedited original line without exporting
original text. It is not a server quest, spell-engine or executable modification.

```powershell
dotnet SpiralLoader.Workbench.dll <workspace> inspect-client-locale <absolute-local-Root.wad> <base-sha256> Locale/English/Spells.lang <id-filter> <offset>
dotnet SpiralLoader.Workbench.dll <workspace> add-original-resource <pack> <absolute-original-patch.json> Locale/English/Spells.lang.patch.json
dotnet SpiralLoader.Workbench.dll <workspace> build-client-resources <profile> <target.wad> <absolute-local-Root.wad> <base-sha256> <revision>
```

Omit filter and offset for the first 128 IDs. Inspection returns metadata and
record IDs, not the original string values. The portable mod holds only the
IDs and your new original text, for example:

```json
{ "schema": 1, "replacements": [{ "id": "00001", "text": "My original spell description." }] }
```

The ID is illustrative; inspect the owner-provided exact target to select an
existing one. Duplicate/unknown IDs or fields, unsupported encoding/path, bad
checksums and multiline/control-character text fail closed. When a new string
changes the byte length, the local writer appends and repoints the entry while
retaining the original member and all unrelated archive bytes. It preserves the
original compression mode and checksum convention. DDS and PCM WAV can be
staged with locale patches in the same output. The output includes local base
data and must not be redistributed. Tests use original synthetic locale text
and the actual archive materializer; installed-client behavior is unverified.

### Deliver a complete, multi-archive client resource pack

A staged mod profile can contribute original resources to more than one WAD.
Use the exact stage revision and supply one explicit local base path and SHA-256
for **every** declared WAD target. Record each WAD reference first as above.
For example, with staged contributions targeting two existing archives:

```text
dotnet SpiralLoader.Workbench.dll <workspace> build-client-pack <profile> <revision> GameData/Root.wad <absolute-local-Root.wad> <sha256> GameData/Zone.wad <absolute-local-Zone.wad> <sha256>
dotnet SpiralLoader.Workbench.dll <workspace> verify-client-pack <profile> <revision> <receipt-sha256>
```

The build verifies the complete profile, rejects missing/duplicate/unknown targets,
checks each local base identity, and writes each complete patched archive into
a temporary directory within the existing staging cap. Only when all archives,
the recorded receipt, and the stage pass verification does the complete directory
become available as `client-resource-pack`. A failed target does not publish a
partial pack. Use the returned receipt hash to check the exact file set and all
output hashes before any later, explicitly authorized local use. The receipt maps
opaque archive filenames back to their precise game-data target paths. This
output contains local base data and is **not redistributable**. This command does
not install, launch, or demonstrate native client acceptance; it does not add
new game object IDs or executable logic.

### Independent locale records from multiple mods

Each mod can contribute a single original locale-record JSON file with the same
`schema: 1` and `replacements` array as above (exactly one entry). Use the
authoring command to generate its stable record-specific path:

```text
dotnet SpiralLoader.Workbench.dll <workspace> add-client-locale-record <pack-id> <absolute-original-json> Locale/English/Spells.lang
```

The file is stored as `Locale/English/Spells.lang.patches/<SHA256-of-exact-ID>.json`.
Distinct records coexist without whole-file overrides; two unordered mods
editing the same ID trigger the usual asset conflict. Explicit load ordering
retains the normal same-resource override rule. Review the staged profile and
record the local WAD reference as usual, then build the resource archive or
complete client pack. The builder independently validates every shard's content
hash and exact ID-derived path, combines selected records deterministically,
and patches the existing locale file once. The legacy aggregate
`Spells.lang.patch.json` and individual records cannot mix for the same base
entry. Missing original IDs and malformed or conflicting contributions fail
before publication. No new game IDs or native gameplay capability are implied.

### Fit an original sound effect to a client WAV target

For an original local PCM16 WAV sound effect with a different channel count or
sample rate, use the target-aware authoring command:

```text
dotnet SpiralLoader.Workbench.dll <workspace> convert-client-wav <pack-id> <absolute-original.wav> <absolute-local-base.wad> <base-sha256> <Sound/Existing.wav> [exact|pad|trim]
```

The command independently validates the explicitly selected base archive and
existing target, uses only its layout metadata, and converts the supplied
original PCM16 samples to the target sample rate and channel count. It uses
rational area averaging for downsampling and linear interpolation for
upsampling; mono is duplicated to stereo, stereo downmixed by averaging.
`exact` (default) rejects a duration mismatch. `pad` permits only a shorter
source, adding silence, and `trim` permits only a longer source, cutting it
at the target duration. Both explicit duration adjustments use a short tail
fade. The original remains unchanged. Review the generated resource, stage
the profile, record the WAD reference, and build the pack normally. No base
sample extraction, music generation, playback or installation is performed.

### Pin an authored resource against game updates

An exact original entry identity can travel with a texture, sound or locale mod.
After adding its original contribution to a pack, use:

```text
dotnet SpiralLoader.Workbench.dll <workspace> pin-client-resource <pack-id> <absolute-local-base.wad> <base-sha256> <contribution-path>
```

Use the authored resource path, including the generated record-specific JSON
path for a locale record. SpiralLoader verifies the selected local archive,
reads the supported existing entry, and records only its decoded SHA-256
in the pack's `client-target-pins.json`. The metadata travels with authored
exports/imports and is included in the reviewed staged package hash. It is
not a native WAD entry. An existing pin is not overwritten automatically.
Refresh/re-enable the pack after pinning.

The client materializer fails before publishing if the selected local
original entry differs from a winning contribution's pin, even when the
whole-archive SHA was explicitly updated. Conversely, unrelated archive
changes or compression differences can pass when the pinned decoded entry
remains identical and the new archive itself is explicitly reviewed.
Multiple locale record pins for the same entry must agree. Unpinned legacy
packs retain their previous behavior; inspect staged asset metadata for pins.
The pin is a compatibility guard, not a signature or a native playtest.

### Original zone marker position edits (POI)

The source-backed POI format describes zone names, goals, interactable data,
teleporters, adjectives and mobs. SpiralLoader supports a narrow original
position-edit subset for existing POI goal markers. It does not modify
teleporters, movement, server state, goal identity, zone membership, or
interaction/collection flags. Inspect an explicit locally supplied existing
`.poi` entry:

```text
dotnet SpiralLoader.Workbench.dll <workspace> inspect-client-poi <absolute-local-base.wad> <base-sha256> <existing.poi> [offset]
```

This returns existing goal and zone identifiers, counts, and hashes.
Author a JSON file using original coordinates (example synthetic goal ID):

```json
{"schema":1,"markers":[{"id":"42","position":[12.25,-4,3]}]}
```

Import via `add-original-resource` at the exact existing entry path plus
`.patch.json` (for example `Maps/Example.poi.patch.json`), optionally pin it
with `pin-client-resource`, then stage, record the WAD reference and build
the client resource pack as usual. The parser checks the complete known
layout and preserves every byte apart from the selected 12-byte position
fields. This is **source-backed format and synthetic-fixture support**, not
native acceptance of any particular game zone or evidence of working
custom quests. Reference: [Imcodec.POI pinned source](https://github.com/Jooty/Imcodec/tree/58022ba25c36a9be6132c6f044b6dc9ba7220f0f/src/Imcodec.POI).

For independently compatible marker mods, use the same JSON with exactly
one marker and `add-client-poi-marker <pack-id> <absolute-original-json>
<existing.poi>` instead of the aggregate import. The generated contribution
path is `<existing.poi>.patches/<canonical-decimal-goal-ID>.json`. Distinct
goal positions can be combined; overlapping unordered mods conflict, and
explicit load ordering selects the winning position. If pinned, all
contributing goal patches must agree on the original entry hash. Aggregate
and individual marker patches cannot mix for the same entry.

Independent compatibility check (synthetic data): the three exact pinned
Imcodec.POI source files were compiled separately. The upstream writer
generated a 265-byte POI with two zones, two goals (including the maximum
unsigned 64-bit ID), interactive goals, a teleporter, adjectives, and mobs.
SpiralLoader built a compressed WAD with two independent original marker
mods. The upstream parser and writer both verified the resulting complete
POI against the independently edited upstream object, with exact byte
equality. Original SHA-256:
`72a162d7a16ea59e094b3dbbd17ff0c403805036f72f494fdb8e622126d1fad3`;
patched SHA-256:
`85a5e39517854c01f0128a15e32e83233536c437b30bc32ff35d6d53a4f93fdd`.
No proprietary POI was used, so native acceptance remains separate.

### Create entirely original static geometry for future custom areas

`build-original-bcd` converts original local JSON geometry into a new BCD
asset using the published [Imcodec.BCD binary layout](https://github.com/Jooty/Imcodec/tree/58022ba25c36a9be6132c6f044b6dc9ba7220f0f/src/Imcodec.BCD).
It is not a replacement mechanism for existing game collision files.
Example original, standalone shape:

```json
{"schema":1,"shapes":[{"name":"floor","kind":"box","material":"OriginalStone","position":[0,0,0],"categoryFlags":1,"collisionFlags":3,"size":[10,8,1]}]}
```

Shapes can be `box` (positive three-axis size), `sphere` (positive radius),
or `mesh` (original XYZ vertices and zero-based triangle indices).
The authoring subset uses identity orientation and unit scale, explicit
translation, and only the published static Object/Walkable/ClientObject
flag bits 1/2/128. Mesh triangle normals are computed from the declared
winding; degenerate faces and out-of-range indices are rejected.

```text
dotnet SpiralLoader.Workbench.dll <workspace> build-original-bcd <pack-id> <absolute-original-geometry.json> Maps/OriginalArea.bcd
```

The result is an original data asset that can be exported in an original-only
mod WAD. It contains no copied base geometry. The client resource materializer
does not allow BCD replacements, and this authoring support does not prove
that the real game will load a new area, support jumping, or accept any
particular flag combination. Native integration is still a separate task.

Independent synthetic compatibility check: all fourteen exact pinned
Imcodec.BCD source files were separately compiled. The original-only WAD
export contained a 367-byte BCD (three shapes: one box, one sphere, one
three-vertex/one-face mesh). The upstream parser checked the shape types,
flags, dimensions, translation, identity transforms, triangle indices and
normal; its writer reproduced the complete payload byte-for-byte
(SHA-256 `8c165153c732ac8f17b908bc8a73199699a4480932102152d049708bf952d5e6`).
This is original file-format compatibility, not a live collision or map test.

### Check complete client packs without allocating archive copies

Use `check-client-pack` with exactly the same revision and target/base/SHA
triples as `build-client-pack`, before materializing the pack. It runs the
same resource validation, conflict/pin checks, replacement encoding and
storage limits, then streams the projected complete output SHA-256 rather
than writing an archive. It reports the exact projected pack bytes (including
the receipt), per-archive hashes and projected receipt hash. No output path,
archive or receipt is created. A later build on the same reviewed inputs and
runtime must match these projections; verify the actual receipt after the
build. Add `--expected-receipt <projected-sha256>` after the build
command's triples to require the reviewed preflight receipt exactly; a
mismatch fails before publishing any completed pack. This allows early validation without spending disk space on an
incompatible pack. It does not substitute for output verification or a live
client test.

### Create original passive POI data for custom area assets

Alongside original BCD geometry, `build-original-poi` authors new original
zone and marker metadata without reading a base archive. Example (original
synthetic IDs and zone labels, not existing game content):

```json
{"schema":1,"zones":["Original area"],"markers":[{"id":"42","zone":0,"templateId":"1001","position":[1,2,3]}]}
```

Supply decimal string IDs and zero-based zone indices. This deliberately
creates passive marker records: no quest-helper reference, interactions,
collection flags, teleporters, adjectives or mobs. The tool does not allocate
actual game IDs or create server-side quests/objects.

```text
dotnet SpiralLoader.Workbench.dll <workspace> build-original-poi <pack-id> <absolute-original-markers.json> Maps/OriginalArea.poi
```

The new file is compatible with the original-only WAD export workflow and
the existing bounded POI parser. A complete playable new area still needs
actual client/server integration and native acceptance.

Independent compatibility check: the previously pinned and separately
compiled Imcodec.POI parser and writer verified an original-only WAD
containing a 129-byte POI with two original zones and two passive markers,
including the maximum unsigned 64-bit ID. All non-marker sections were
empty, and the upstream writer reproduced the complete payload exactly
(SHA-256 `f535979f5dca862a7ef4804ea3b757c067268152eef654ed24602bae97f52eea`).
No existing game data was opened.

### Desktop complete-client-pack workflow

In the existing desktop workbench, open **WAD → Complete local client pack**.
Stage the profile, **Load staged archive targets**, then select a target and
choose its explicit local WAD in the complete-pack base field. **Review selected
client base** records or verifies the directory reference and hashes the
whole selected archive. Repeat for every staged target. **Check complete
client pack** performs the no-copy preflight and shows storage, output hashes
and the projected receipt SHA. **Build reviewed client pack** requires that
projection and binds publication to it. **Verify completed client pack**
checks the actual receipt and output files; the receipt hash can also be
pasted after returning to an existing stage. Profile, source selection and
stage changes invalidate stale build review. The pack is still local staged
output only, not an installer or native game session.

For target-aware authoring in the desktop, select an authored pack and your
original file under **Files**, enter the exact existing resource path and
open **Existing client target authoring**. Browse its local base WAD and
inspect the target. The result shows DDS layout, PCM dimensions, locale IDs,
or POI marker IDs; record lists support paging. The **Author matching client
resource** action invokes the corresponding vetted texture/sound converter
or single-record author command, and **Pin reviewed original entry** records
the original entry identity for the generated contribution. Changing pack,
target or base path invalidates review. **Original area assets** exposes
original-only BCD and POI authoring from local JSON separately. Finish by
reviewing, staging, and checking the complete pack as described above.
