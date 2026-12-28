# Spiral Observatory Trial (first-party data-only content)

This is an original, disabled **private area variant** and distinct battle
arrangement for Ahziael. It reuses the existing Hall of Heroes arena and
existing enemy visuals. It is not a brand-new client map or world.

The numeric template references and battle-circle placement were verified
against the open Ahziael source at QA base `fd9cde3d8ff6f9192e48483753dcc208ac156f63`,
specifically `data/imlight/ZoneObjects/Lemuria-Interiors-LM_Z00_I08_HallofHeroesInner.json`.
The original challenge reduces the starting team to two selected opponents
and disables reinforcements; the other ordinary spawns are excluded so the
variant does not change the shared base zone. The format and the private-variant
contract come from `CustomShare.cs` and `ZoneObjects.cs` in the same source.
The file contains no proprietary models, textures, code, or game assets.

The sample `.ahziael` file is intentionally **disabled**. It is a real custom
content definition for the manager's existing Share feature. It does not
automatically install, change a shared area, create an entrance, grant a quest,
or run on a live server. Test only in a dedicated private setup after reviewing
the variant and providing an appropriate existing, authorized entrance through
the manager. Verify the battle arrangement and revert by removing or disabling
the isolated variant. No official game services.

Evidence: manager-format validation is distinct from actual server zone
loading, client rendering, collision and gameplay. Until those are observed,
the sample must not be described as playable or native client mod support.

## Verified 2026-12-27

The exact locally built Ahziael Manager managed assembly from the deployed-source revision
`969cc46d87032f410ca1a501d28bf894fa1cf6cc` accepted this file through its actual
read-only `CustomShare.Read` parser: one area, zero skipped entries, no existing
entry, and the target was entirely inside an empty isolated install directory.
The preflight wrote no files. This is an actual manager import-format check,
not a server launch or client gameplay pass.
The actual manager import was also exercised in a fresh empty isolated
install root. It wrote exactly the disabled variant JSON and a local import
backup ZIP. No existing install, characters, database, game files or running
server was accessed by the importer.

To reproduce using the trusted locally built manager DLL (not a downloaded
arbitrary assembly):

```powershell
pwsh -File tools/Verify-AhziaelContentSample.ps1 -ManagerAssembly <trusted-local-ImlightManager.dll>
```

This creates a new workbench-owned isolated import folder under artifacts and
never starts the server or client.