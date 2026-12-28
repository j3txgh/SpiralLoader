# SpiralLoader (now back in development!)

**An experimental, Fabric-inspired mod loader, API and development workbench for [Ahziael](https://github.com/Niduus/Imlight). Ahziael is the sole actively supported private-server target.**

SpiralLoader gives server mods a defined entry point and API and integrates with Ahziael through a maintained patch series. The current Ahziael QA source has been built with the 1.2.0 API surface preserved exactly. A complete client gameplay session has **not** been verified. Upstream Revive101/Imlight work remains available as historical research, not an actively supported target.

SpiralLoader is not affiliated with the upstream server project or any game publisher. It does not include or provide client files, game assets, extracted game data, or Imcodec's client-derived generator inputs.

## AI-Assisted Development

SpiralLoader is directed and maintained by a human, with substantial AI assistance from **various AI models** for implementation, debugging, testing, and documentation. AI assistance contributed substantially to the work; this project does not claim that every line was independently human-authored. Maintainers review and remain responsible for the project and its releases.

## What it provides

- **Manifest-based mods.** A `spiralmod.json` manifest declares a mod's identity, entry point, assemblies, dependencies, compatibility pins, and asset declarations.
- **Dependency-aware loading.** Semantic version requirements, optional recommendations, incompatibilities, explicit load ordering, cycle detection, and deterministic resolution.
- **A small public API.** Lifecycle and gameplay events, commands, namespaced registries, and mod logging are exposed through `SpiralLoader.Api`.
- **Per-mod loading contexts.** Each mod gets its own .NET `AssemblyLoadContext`; dependencies share types as needed. Failed initialization rolls back that mod's registrations and is reported according to the configured failure policy.
- **Client-process messages.** With the Ahziael 1.2.0 integration series, a separately built mod can claim client-process job IDs, start processes, and receive only the replies belonging to its claims through `ModMessageService`.
- **A headless development host.** Build and exercise mods without an Ahziael server, and run `SpiralLoader.Host --check` for a PASS/FAIL compatibility verdict with diagnostic codes and fixes.

Mods are native .NET code and run inside the server process with its permissions. Load contexts and fault handling help organize mods and contain ordinary failures; **they are not a security sandbox**. Mods load at startup and changes require a server restart.

The workbench supports original data-only resource authoring, local staging, WAD-directory metadata matching, original-only WAD-format test archives, complete local BYOD archives for supported texture, PCM sound-effect and English locale changes, and verified portable ZIPs. It does not merge resources into installed game archives, serve client WAD overlays, or apply SpiralDB overlays. Native client integration and in-game compatibility remain unverified. Spiral Shuffle is an example of a possible third-party integration; no port is planned or promised by this project.

## Architecture and documentation

The code is split into a dependency-free mod API, a host-agnostic runtime, an Ahziael bootstrap, and a headless host. The active patch series is under `integration/ahziael/patches`. Existing Imlight-named assemblies and public API identifiers are retained for mod compatibility.

- [Architecture and runtime behavior](docs/architecture.md)
- [Mod authoring guide](docs/mod-authoring.md)
- [Testing your mod's compatibility](docs/compatibility-testing.md) (no game files needed)
- [API compatibility contracts and SemVer expectations](docs/api-compatibility.md)
- [Building, testing, and Ahziael setup](docs/building.md)
- [Ahziael patch series and verification details](integration/ahziael/README.md)
- [Historical upstream Imlight research](docs/audit.md)
- [Development roadmap](docs/next-milestone.md)
- [Client capability and native compatibility evidence](docs/client-compatibility.md)
- [Historical Windows integration evidence](MILESTONE3_LOCAL_TEST_RESULTS.md)

## Supported environment and Ahziael revision

- .NET 10 SDK; the repository pins its SDK feature band in `global.json`.
- Sole supported server repository: [Niduus/Imlight (Ahziael)](https://github.com/Niduus/Imlight), `quality-assurance` at `fd9cde3d8ff6f9192e48483753dcc208ac156f63`.
- Integration API 1.2.0, preserving the existing `imlight` manifest dependency ID and `Imlight.CoreLib.Modding` public surface.
- Windows is the primary verified build platform. The new CI source-replay step targets only the pinned Ahziael revision, not upstream Imlight.
- The loader is explicitly opt-in. Missing or malformed Enabled settings leave it disabled.

The source patch replay needs no game data. A full Ahziael server build needs matching, user-supplied Imcodec generator inputs or the explicitly reviewed local compiled dependencies. Never publish proprietary game assets, generated client data, accounts or credentials. Private servers only; no connection to official game services.

## Mod workbench

The local Workbench discovers existing mods, manages isolated profiles, checks declared dependency requirements, and creates verified staged package copies with rollback. It uses the existing manifest parser and version types, and does not execute mods or install them into a live server. See [Mod Workbench](docs/workbench.md) for the verified workflow. This is client-facing tooling for the original gameplay client, not a replacement client or a demonstrated native client plugin API.

## Build and test SpiralLoader

Install the .NET 10 SDK, then run from the repository root:

```powershell
dotnet build SpiralLoader.sln -c Release
dotnet test SpiralLoader.sln -c Release --no-build
```

The current suite contains 175 automated tests. The build also places ready-to-load example mod folders under `artifacts/mods/`.

## Build and run HelloSpiral

`HelloSpiral` demonstrates a manifest, a server entry point, lifecycle events, a command, a mod API, and an asset declaration.

```powershell
dotnet build examples/HelloSpiral/HelloSpiral.csproj -c Release
dotnet run --project src/SpiralLoader.Host -- --mods artifacts/mods --run "hello world" --plan-assets
```

To prepare it for an isolated Ahziael test server, build and patch a separate Ahziael checkout as described in the [Ahziael build guide](docs/building.md), then copy `artifacts/mods/hello-spiral` into the `mods/` folder beside `Imlight.Director`. The example asset is a declaration for planning; it is not merged into or served as a client WAD by this release.

## Apply and verify Ahziael patches

From this repository, prepare a new, isolated checkout with the exact supported source and patch tree:

```powershell
pwsh -File integration/ahziael/Setup-Ahziael.ps1 -NoSubmodules
```

This source-only verification does not start a server or modify the original game. For a separately authorized full build, refer to [Ahziael integration](integration/ahziael/README.md). The old upstream Imlight patch series and harness remain in [integration/imlight](integration/imlight/README.md) as historical material and are not run by active CI.

## Build your own mod

`examples/standalone-mod` is a complete mod project that builds outside this repository with the plain `dotnet` CLI; [the mod authoring guide](docs/mod-authoring.md) walks through referencing `SpiralLoader.Api`, writing `spiralmod.json`, declaring the minimum Ahziael integration API (retaining the manifest key `imlight`) (`"imlight": "^1.2.0"`), and loading the result. Check any mod without game files:

```powershell
dotnet run --project src/SpiralLoader.Host -c Release -- --check --mod path\to\my-mod --imlight-api 1.2.0
```

SpiralLoader managed code mods are server-side. Complete local BYOD texture/PCM WAV sound-effect/English locale text-modified WAD output and target-matched original PNG-to-DDS authoring are implemented; installing new client scripts, GUI or code is not implemented; see [the authoring guide](docs/mod-authoring.md#what-a-mod-can-do-today-server-side-versus-client-assets).

## Verification status

The current pinned Ahziael QA patch series replayed independently into a fresh source checkout. Actual Release builds of the patched server, Director and bots compiled against separately provided local Imcodec assemblies, and the real CoreLib public modding surface matched the existing 1.2.0 API baseline exactly. The local workbench and its real headless loader workflow are tested, including the actual final QA-built adapter consuming a staged configuration (disabled by default). These checks do not establish live startup, authenticated gameplay, or client message round trips on the current target. Older Imlight integration results are preserved as historical evidence.

No installed client or live server was launched or modified for the Ahziael support migration. This is experimental, not a production-readiness claim.

### Known dependency advisory

The pinned Ahziael QA build still reports Akka.Remote vulnerability warnings for versions below 1.5.52. Upstream advisory [GHSA-jhpv-4q4f-43g5 / CVE-2025-61778](https://github.com/advisories/GHSA-jhpv-4q4f-43g5) describes a critical certificate-authentication flaw affecting TLS-enabled Akka.Remote connections before 1.5.52. This is an upstream dependency issue; review the advisory and Ahziael's deployment before exposing remoting endpoints. More detail is in [docs/audit.md](docs/audit.md).

## Roadmap

The roadmap focuses on stable extension APIs, broader server gameplay hooks, asset and database overlays, developer tooling, and compatibility testing. SpiralLoader actively targets Ahziael only; reusable design insights may still be valuable to upstream Imlight or other independent projects, but no support or compatibility is promised. See [the development roadmap](docs/next-milestone.md).

## Contributing

Contributions are welcome. Start with [CONTRIBUTING.md](CONTRIBUTING.md), read the relevant design and build docs, and include focused verification results. Do not submit client-derived inputs, game assets, proprietary files, credentials, or local build output.

## License and acknowledgments

SpiralLoader's original project code is offered under **AGPL-3.0-only** (`SPDX-License-Identifier: AGPL-3.0-only`); see [LICENSE](LICENSE). The active Ahziael patch series is based on [Niduus/Ahziael](https://github.com/Niduus/Imlight) and retains all applicable upstream [Revive101/Imlight](https://github.com/Revive101/Imlight) copyright and license notices; historical Imlight integration is preserved separately. Third-party dependencies retain their own licenses. No copyright ownership over third-party code is claimed here. See [third-party notices](THIRD-PARTY-NOTICES.md) for the licensing boundaries.

Thanks to **Niduus** for Ahziael, **Revive101** for Imlight and **ljste** for [Spiral Shuffle](https://github.com/ljste/spiral-shuffle), whose architecture and extension needs informed compatibility research. Spiral Shuffle remains an independent project; any future integration would be undertaken by its maintainer or another contributor, with no commitment implied.

### Original resource archive export

After creating/importing an original resource pack, enabling and staging it, and reviewing its resource conflicts, the Workbench CLI accepts `build-wad <profile> <declared-target>` and `verify-wad <profile> <declared-target>`. The desktop keeps workspace and profile selection visible across four task views: **Stage** for review and recovery, **Packs** for pack identity and metadata, **Files** for original file and portable ZIP authoring, and **WAD** for staged resource review and archive metadata. In the **WAD** view, choose **Load staged archive targets**, select the target, then choose **Build original test WAD** or **Verify original test WAD**. A changed stage requires reloading targets; the export checks the selected revision under the workspace lock. This creates a deterministic uncompressed KIWAD v1 test artifact in the selected stage, containing only the target's staged mod-contributed resources. It verifies exact entry names, offsets, lengths, CRC-32 and SHA-256 against the reviewed plan; an existing artifact is never overwritten. Stage again for a new revision. This is **not** a replacement for an installed game archive, a client installer, or evidence of native compatibility. No original game archive is read or copied by this export.
Choose an authored pack in **Packs**, then open **Files**, select an original file, and choose its relative entry; **Add original resource** copies and verifies it without touching any stage. The Workbench CLI also accepts `add-original-resource <pack-id> <absolute-file> <relative-entry>` to copy a user-selected original or appropriately licensed data file into a pack created by the workbench. It checks portable paths, package bounds, case collisions and hashes, refuses archive/executable inputs and existing entries, and does not enable or stage changed packages. Use Review edits before enabling an updated pack.
Use **Find authored packs** to reopen a workbench-created pack, then **Add pack to profile** to admit its reviewed bytes as disabled. The CLI equivalents are `list-authored` and `add-authored <profile> <pack-id>`.
Open **Edit pack details** in the Packs view to load, edit and save display metadata with stale-manifest protection. For authored data-only packs, `read-authored <id>` and `edit-authored <id> <version> <name> <description>` inspect and update display metadata using the manifest validator. Identity, asset target and other fields are retained; existing stages and profiles are not changed.
In the WAD view, open **Inspect staged resource**, filter the original entries for the selected archive target and inspect one of them. For original staged resources, `inspect-original <profile> <target> <entry> [expected-revision]` reports an exact verified resource winner and bounded PNG/DDS texture header information, including dimensions and mip count. This is header inspection only, not a full image decoder or a client compatibility test.
Open **Portable mod ZIP** in the Files view to export and verify a selected authored pack. Use `package-authored <id>` and `verify-authored-package <id>` to create and verify a local portable data-only mod ZIP. This preserves original resource entries and authored manifest metadata, refuses unrelated files, linked paths, archives, executables and overwrites, and never changes the profile, stage or installed game. Only distribute contents that you are entitled to redistribute.
In **Portable mod ZIP**, choose a trusted local archive using **Browse local mod ZIP**, then select **Import local mod ZIP**. The CLI equivalent is `import-authored-package <absolute-zip>`. The workbench validates all entries and the manifest before writing, blocks path collisions, links, executable files and destination overwrites, and imports only into the authored workspace. It never enables or executes imported mods automatically.
For a complete local client texture-modified archive, use [the BYOD texture materialization workflow](docs/client-compatibility.md#complete-local-texture-modified-wad). It produces a verified new archive, never changes the installed client, and contains local game data that must not be redistributed.
