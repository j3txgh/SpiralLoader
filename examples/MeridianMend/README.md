# Meridian Mend (first-party spell and item-card pack)

Original custom content for a dedicated, private Ahziael test environment.
The authored spell has two pips, 90% accuracy and a 160-point self-heal.
Observatory Lens is an amulet with no added stats, carrying the new card.
Import alone does not grant items or cards to any account.

The source contract is the actual Ahziael QA source
`fd9cde3d8ff6f9192e48483753dcc208ac156f63`:
`CustomShare.cs` (customcard/customgear),
`Game/Spells/CustomCards.cs` (spell overrides and item-card marks), and
`Game/Equipment/CustomGear.cs` (gear carrier and card references).
`data/imlight/QuestSpellRewards.json` identifies spell 74836240 as Pixie.
The local custom identifiers 9150501 and 9150502 are sample identifiers,
not existing game template IDs; import must be reviewed for collisions.

This is a new server-authored card effect using the client's existing
Pixie presentation and the supported existing amulet carrier. It is not
a new client asset or animation; the client can still display the original
card/item name and tooltip. No game resources are shipped.

The manager import and server configuration parser can be tested without
starting the server, writing to existing installs, or granting items.
A real in-game equip/cast test is a separate gate. Reproduce the isolated
check with trusted local assemblies from the same deployed source:

```powershell
pwsh -File tools/Verify-AhziaelCardGearSample.ps1 -ManagerAssembly <trusted-ImlightManager.dll> -CoreAssembly <trusted-Imlight.CoreLib.dll>
```

## Verified 2026-12-28

The actual locally built manager read and imported precisely the two entries
into a new empty isolated installation (no collisions or skipped entries,
no parser writes before import), creating a backup ZIP. The actual deployed
CoreLib's `CustomCards.Read` and `CustomGear.Read` then parsed the saved
files and preserved the authored effects, pip cost, accuracy, school,
amulet slot and matching item-card ID. The exported JSON hashes were:

- CustomCards.json: `285477f3f9dbeedc97d4ed4a340bc2a394a448f3ca58839548dce3a702cc884f`
- CustomGear.json: `aee8235b37da7baba46867f82b493e3c972253289d5b6d89b084e9e9c4e86ebf`

No equipment grant, game launch, real spell template instantiation, cast,
or visual acceptance was performed. The existing install was untouched.
