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

## First native-format content sample

Ahziael's current source supports custom area variants over existing zone geometry,
custom creatures and battles, vendor/trainer NPCs, quest-template copies and
server-side custom cards. Custom cards use an existing client-visible card
appearance. New independent map geometry, worlds, spell animations and dialogue
presentation remain separate client-content work. The current movement service
relays jump events; it does not implement vertical movement physics.

[Spiral Observatory Trial](../examples/SpiralObservatoryTrial/README.md) is a
first-party original battle arrangement in a disabled private variant of an
existing arena. The actual managed Ahziael Manager share parser accepted the
file in an empty isolated preflight (1 accepted, 0 skipped; no files written by parsing). Actual isolated import then wrote the disabled variant and a backup ZIP; no existing install was touched.
No native gameplay test, entrance or new map/world is claimed.
A second first-party example, [Meridian Mend](../examples/MeridianMend/README.md),
defines a custom two-pip self-heal and a stat-free amulet carrying the
card. The actual manager import and actual CoreLib card/gear parsers
preserved the definition in an isolated directory. This is an authored
server effect using existing Pixie client presentation, not a novel
client asset or a verified in-game cast.

Native local testing must use a separate install/database and stay private.
The manager's `GameDataServer` supports already installed BYOD files
via loopback; however the pinned Director's `TcpListenerActor` explicitly
binds game listeners to all IPv4 interfaces, so setting an advertised
address alone does not prove an isolated listener. Do not start a test
instance until network isolation and normal account setup are verified.
