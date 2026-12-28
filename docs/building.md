# Building and testing

## Prerequisites

- **.NET 10 SDK** (`global.json` pins `10.0.100` with `rollForward: latestFeature`).
- **Git**.
- Windows is the primary platform; everything below except the full Ahziael build also runs on Linux and macOS.
- PowerShell 7 (`pwsh`) is recommended on Windows; the `.ps1` scripts avoid PowerShell-7-only APIs, but they
  are tested under `pwsh`.

## SpiralLoader itself (no game data needed)

```powershell
dotnet build SpiralLoader.sln
dotnet test SpiralLoader.sln
```

`dotnet build` also assembles the example mods into installable folders under `artifacts/mods/`.
The test suite (175 tests) covers versioning, manifests, dependency resolution and ordering, assembly loading
and failure isolation (with mods compiled at test time by Roslyn), events, registries, asset planning,
compatibility pins, the Imlight bootstrap, an out-of-process run of the headless host, the public API baselines
(`ApiCompatibilityTests`) and external-mod compatibility (`ExternalModCompatibilityTests`: a mod built outside the
repository with the plain `dotnet` CLI, a committed prebuilt binary, API-version mismatches, disabling an incompatible
mod, the `--check` command, diagnostics quality). See [compatibility-testing.md](compatibility-testing.md). One test runs
`dotnet build` on `examples/standalone-mod`; skip it with `--filter "Category!=ExternalBuild"`.

### Headless host

Boots mods exactly as the Imlight integration does, without Imlight:

```powershell
dotnet run --project src/SpiralLoader.Host -- --mods artifacts/mods --run "hello world" --plan-assets
dotnet run --project src/SpiralLoader.Host -- --help
```

Exit codes: `0` success, `1` a mod failed (or a `--run` command was not found, or assets conflict), `2` bad
arguments.

### Checking a mod (no game data)

```powershell
dotnet run --project src/SpiralLoader.Host -c Release -- --check --mod path\to\my-mod --imlight-api 1.2.0
```

Loads without aborting at the first failure, runs the lifecycle events, prints a PASS/FAIL verdict with each failure's
diagnostic code and a `fix:` line. Options and CI usage: [compatibility-testing.md](compatibility-testing.md).

### Public API baselines

`tools/SpiralLoader.ApiSurface` prints and compares public API surfaces against `api-baseline/`:

```powershell
dotnet build src/SpiralLoader.Api -c Release; dotnet build tools/SpiralLoader.ApiSurface -c Release
dotnet tools/SpiralLoader.ApiSurface/bin/Release/net10.0/SpiralLoader.ApiSurface.dll check src/SpiralLoader.Api/bin/Release/net10.0/SpiralLoader.Api.dll api-baseline/1.2.0/SpiralLoader.Api.txt --strict
```

See [api-compatibility.md](api-compatibility.md) for what the baselines mean and how to update them.

## Ahziael integration

The only supported server repository is [Niduus/Imlight (Ahziael)](https://github.com/Niduus/Imlight), pinned QA commit `fd9cde3d8ff6f9192e48483753dcc208ac156f63`. The internal Imlight names and manifest dependency ID are retained for compatibility.

```powershell
pwsh -File integration/ahziael/Setup-Ahziael.ps1 -NoSubmodules
```

This prepares a fresh isolated checkout and verifies the reviewed source tree, with no game data or execution. The script refuses to overwrite a checkout. Omit the switch only if you want to initialize the public source submodules. See [active integration evidence](../integration/ahziael/README.md).

A complete, isolated server build is a separate step requiring the matching, locally supplied Imcodec generator inputs and public dependencies. These are not included. Use a separately authorized local source workspace, not your live installation. When building with a SpiralLoader checkout elsewhere, explicitly set the SpiralLoaderRoot property with a trailing directory separator. Never distribute generated game data. The migration's real Release build used already compiled local Imcodec assemblies; no fresh generator build or live startup was claimed.

The [legacy upstream Imlight scripts and verification harness](../integration/imlight/README.md) are historical reference, not active support or CI. Preserve them when researching prior behavior and compatibility.

## Continuous integration

CI builds/tests SpiralLoader on Windows and Ubuntu and independently checks the exact pinned Ahziael source patch replay. A source replay is not a full server build or gameplay acceptance. No official services or proprietary client code/assets are required.

## Troubleshooting

- Current Ahziael dependencies report a critical Akka.Remote advisory; do not deploy or expose an unisolated server. See [historical research](audit.md) and the current integration evidence.
- Keep the MSBuild barrier files in external so a third-party checkout uses its own build settings.
- The setup script requires a new destination and exact base/tree; if the upstream source moves, review and rebase deliberately rather than forcing patches.