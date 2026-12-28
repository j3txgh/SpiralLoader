# Development roadmap

SpiralLoader is an Ahziael-first mod loader, public mod API and client-facing development workbench for the existing private-server ecosystem. [Ahziael](https://github.com/Niduus/Imlight) is the sole supported server. Upstream Imlight insights remain useful research; its old compatibility targets are retired.

## Current milestone

The full 1.2.0 server integration patch series has been rebased to current Ahziael QA, replayed exactly, and compiled locally against the existing matching generated dependencies. Its public modding API matches the prior baseline. The workbench supports original data-only resource authoring, reversible edits, local portable pack ZIPs, verified staging, standalone original-only WAD-format output, directory-name matching/reference pinning, texture preview and bounded PNG-to-DDS conversion. It can export a disabled loader configuration plan. Complete local BYOD WAD texture replacement now produces a full archive, independently parsed against the actual local client data format. No complete connected gameplay session, in-game rendering, or native client code extension is verified.

## Next milestones

1. Demonstrate a real ordinary mod through an independently isolated, private Ahziael test environment using the existing original client.
2. Stabilize Ahziael-specific extension APIs, packaging, diagnostics and version compatibility.
3. Add documented game-system extension hooks for zones, NPCs, spells, combat and progression where source evidence supports them.
4. Investigate supported client-facing interfaces and original resource customization; use the [client capability evidence](client-compatibility.md) and obtain a documented authorized test route before making native compatibility claims.
5. Add dataset overlays and asset conflict management, with explicit BYOD and rollback boundaries.
6. Improve developer SDKs, example mods and AI-assisted review workflows.

These are directions, not claims of completed features. No proprietary executable or assets are bundled; never connect to official game services. A private environment must be independently isolated before gameplay testing. Keep the historical upstream evidence separately identified, not as a current supported target.
