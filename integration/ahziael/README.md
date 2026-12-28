# Ahziael integration (active supported target)

[Ahziael](https://github.com/Niduus/Imlight) is the only actively supported server for SpiralLoader. The repository retains Imlight's internal project/namespace names and the existing `imlight` dependency ID for mod compatibility. Historical upstream Revive101/Imlight integration and evidence are retained in [integration/imlight](../imlight/README.md); they are not a supported target or active CI job.

## Pin and source review

- Repo: https://github.com/Niduus/Imlight
- Branch: `quality-assurance`
- Base commit: `fd9cde3d8ff6f9192e48483753dcc208ac156f63`
- Reviewed patched tree: `f0280d3e8bcf9dad781c7da7b2cb53af2469fe49`
- Integration API: **1.2.0** (exact public baseline unchanged).
- Thirteen source patches rebased onto current QA. The base game/client remains externally supplied and unchanged.

```powershell
pwsh -File integration/ahziael/Setup-Ahziael.ps1 -NoSubmodules
```

The script creates a **new** isolated checkout under `external/Ahziael` by default, applies the 13 patches and verifies its exact tree. It refuses an existing destination. A local source checkout containing the exact base commit can be selected with `-LocalSource`; neither that source nor the production installation is changed. No game files, server launch or deployment are involved. Omitting `-NoSubmodules` also initializes the public Imcodec submodule.

## Migration decisions and actual evidence

- Patches 1–3 needed source-context repair: preserve QA bot build/publish targets, live-patch metadata, Crown Shop/resource startup and readiness, all existing INI sections and all built-in service registrations.
- Patches 7–13 preserve the previous integration features. QA uses a dynamic message-handler table to support live patches; ordinary actors retain that dynamic lookup. The existing mod-service host uses its separately discovered per-instance handler table. This makes no claim that arbitrary changes to mods can be live-patched; restart remains required for mod changes.
- The new `[SpiralLoader]` section is disabled by default. Missing or malformed Enabled settings also disable it, so an old server configuration does not inadvertently activate installed mods. Explicit opt-in is required.
- Exact replay of all 13 patches from the base succeeded in an independent local checkout and a fresh clone of the public Ahziael repository. The actual patched CoreLib, Director and bots compiled in Release on Windows with matching, already-built local Imcodec dependencies; no client extraction was performed. The full build reported 82 warnings and zero errors; after the default-off bootstrap change, the incremental rebuild reported 10 warnings and zero errors. Warnings include the critical Akka.Remote advisory. Do not expose a server with unresolved critical dependencies.
- The real compiled `Imlight.CoreLib.dll` was checked with `SpiralLoader.ApiSurface check ... --namespace Imlight.CoreLib.Modding --strict` against `api-baseline/1.2.0/Imlight.CoreLib.Modding.txt`: exact match.
- The historical separately compiled ClientProcessVerifyMod also compiled against the real Ahziael candidate assemblies without errors or warnings; it was not executed. 175 SpiralLoader tests passed, including the local workbench/desktop workflows, actual loader adapter configuration and the missing-config disabled regression. A separate local adapter demonstration using the final candidate build consumed an actual staged workbench plan: missing, invalid and disabled settings did not load mods; an explicit isolated test opt-in initialized two reviewed first-party examples and ran their ordinary local command; shutdown and disabling succeeded. This was not a Director or client session.

A real Ahziael launch, ordinary client session, remote message round-trip, live-patch behavior and gameplay change remain **UNVERIFIED** on this pin. Existing upstream integration results are not substituted for them. No live server configuration or installation was changed. The current CI step verifies exact source replay and normal SpiralLoader tests, not a complete server build or gameplay.

## Full build requirements

For a properly isolated, explicitly authorized development checkout, supply the normal matching, locally obtained Imcodec generator inputs. Follow the Ahziael/Imcodec build documentation for the input format; never commit client-derived inputs, executable files, game assets, player data, credentials or build output. Build with an explicit SpiralLoader root if necessary. Compilation never constitutes permission to deploy, start or connect to servers. The review used exact prebuilt local generated assemblies in an isolated build override; it was not a fresh generator build.

## Future maintenance

Update only the Ahziael target. Preserve the actual public API baseline: any added/removed surface needs the project's deliberate SemVer process. Rebase in a new checkout, verify the exact target and patched tree, build and test the real server when authorized inputs exist. Do not rewrite historical upstream patches or claim their tests prove current Ahziael behavior.
