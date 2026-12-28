# Third-party code and licensing

SpiralLoader's original code, tests, examples, and documentation are offered under the GNU Affero General Public License, version 3 only (AGPL-3.0-only), unless a file or component says otherwise.

## Imlight patch series

`integration/ahziael/patches/` contains active patches for [Ahziael (Niduus/Imlight)](https://github.com/Niduus/Imlight), an AGPL-3.0 project; `integration/imlight/patches/` contains historical patches for [Revive101/Imlight](https://github.com/Revive101/Imlight). The patch files preserve upstream copyright and license notices present in the modified source. When applying or redistributing the resulting Imlight source, retain the notices and comply with the applicable Imlight license. SpiralLoader does not claim ownership of upstream Imlight code.

## Dependencies

NuGet packages are declared in project files and restored during builds; this repository does not vendor their package source. Each package remains under the license published by its authors. Check the restored package metadata and the package's upstream license before redistributing a build that includes it. The Akka.Remote security advisory affecting the audited Imlight revisions is recorded in [the security policy](SECURITY.md) and [the dependency audit](docs/audit.md).

## Referenced projects and excluded material

The independent bounded WAD directory reader uses the public format documented by [Imcodec](https://github.com/Jooty/Imcodec/tree/58022ba25c36a9be6132c6f044b6dc9ba7220f0f), BSD-3-Clause (Copyright 2024 Revive101; ArchiveParser source credits Jooty). No Imcodec source or game assets are vendored by the workbench.

[Spiral Shuffle](https://github.com/ljste/spiral-shuffle) is acknowledged as an independent project whose technical needs informed compatibility research; its source and assets are not included here, and no integration commitment is implied. No proprietary client files, game assets, extracted game data, or client-derived Imcodec generator inputs are distributed by this repository.

For SpiralLoader contributions, see [CONTRIBUTING.md](CONTRIBUTING.md). Preserve third-party attribution and licensing when adding dependencies or derived code; do not apply SpiralLoader's default license to material you do not own.

The independent English locale-file reader and patcher uses the published format observations in [WizWalker’s locale reader](https://github.com/StarrFox/wizwalker/blob/12e64737c5a1a6bc83daf17cbde3f649ce716ff5/wizwalker/file_readers/cache_handler.py) (GPL-3.0 project). No WizWalker implementation code or original game locale text is vendored.

The independent bounded POI marker-field reader uses the layout described by [Imcodec.POI](https://github.com/Jooty/Imcodec/tree/58022ba25c36a9be6132c6f044b6dc9ba7220f0f/src/Imcodec.POI) (BSD-3-Clause, Copyright 2024 Jooty). Its source is not vendored; tests independently construct synthetic data, and no game POI payloads are distributed.

Original-only BCD geometry authoring follows the public [Imcodec.BCD layout](https://github.com/Jooty/Imcodec/tree/58022ba25c36a9be6132c6f044b6dc9ba7220f0f/src/Imcodec.BCD) (BSD-3-Clause, Copyright 2024 Jooty). No actual game collision geometry or upstream implementation is vendored.
