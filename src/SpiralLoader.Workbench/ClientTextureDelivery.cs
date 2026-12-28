// SPDX-License-Identifier: AGPL-3.0-only
using System.Security.Cryptography;
using System.Text;
using SpiralLoader.Runtime.Assets;
using SpiralLoader.Runtime.Manifest;

namespace SpiralLoader.Workbench;

static partial class Workbench
{
    static int BuildClientTextures(string workspace, string profile, string target, string archive,
        string baseSha, string? expectedRevision)
    {
        Require(PathRules.IsSafeRelativePath(target) && target.EndsWith(".wad", StringComparison.OrdinalIgnoreCase),
            "Select a staged WAD target.");
        target = PathRules.Normalize(target);
        Require(Path.IsPathFullyQualified(archive) &&
            Path.GetFileName(archive).Equals(Path.GetFileName(target), StringComparison.OrdinalIgnoreCase),
            "Select an explicit local BYOD archive matching the target filename.");
        string root = SafeDir(Path.Combine(workspace, "staged", profile));
        var pointer = ReadPointer(root);
        Require(pointer != null, "Stage the profile first.");
        string revision = pointer!.Current;
        Require(expectedRevision == null || revision == expectedRevision, "Stage changed; review dependencies again.");
        var plan = BuildAssetPreview(root, revision, profile);
        Require(plan.valid, "Resolve staged conflicts first.");
        var entries = plan.entries.Where(e => e.kind == "Wad" && e.target == target).ToArray();
        Require(entries.Length is > 0 and <= 128 && entries.All(e => e.entryPath.EndsWith(".dds", StringComparison.OrdinalIgnoreCase)
            && e.bytes is >= 128 and <= 16 * 1024 * 1024) && entries.Sum(e => e.bytes) <= 64L * 1024 * 1024,
            "Client materialization admits only bounded DDS replacements; other resource kinds are not materialized.");
        string stage = SafeDir(Path.Combine(root, revision)), mods = SafeDir(Path.Combine(stage, "mods"));
        string token = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(target.ToUpperInvariant()))).ToLowerInvariant();
        string referencePath = Path.Combine(stage, "wad-reference-" + token + ".json");
        var pinned = ReadStageJson<WadReference>(referencePath);
        Require(pinned.schema == 1 && pinned.profile == profile && pinned.revision == revision && pinned.target == target
            && pinned.directory != null, "Expected a matching recorded WAD reference.");
        using var original = File.OpenRead(SafeFile(archive));
        var directory = ReadWadDirectory(archive, _ => { });
        Require(pinned.directory == directory && directory.ambiguousNames == 0, "Base directory differs from reviewed reference.");
        string destination = Path.Combine(stage, "client-textures-" + token + ".wad");
        Require(!File.Exists(destination) && !Directory.Exists(destination), "Materialized client archive already exists; use a fresh stage.");
        long headroom = StageLimit - StoreBytes(SafeDir(Path.Combine(workspace, "staged")));
        Require(original.Length <= headroom,
            "Not enough bounded stage storage for a local BYOD archive copy.");
        var replacements = entries.Select(e =>
        {
            Require(PathRules.IsSafeRelativePath(e.source), "Invalid staged source path.");
            string file = SafeFile(Path.Combine(mods, e.source));
            Require(new FileInfo(file).Length == e.bytes, "Staged DDS size changed.");
            return new ClientTextureReplacement(PathRules.Normalize(e.entryPath), File.ReadAllBytes(file), e.sha256);
        }).ToArray();
        string temp = Path.Combine(stage, "client-textures-" + Guid.NewGuid().ToString("N") + ".tmp");
        ClientTextureReceipt receipt;
        try
        {
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                receipt = ClientTextureArchive.Build(original, output, baseSha, replacements, headroom);
                output.Flush(true);
            }
            VerifyStage(root, revision);
            StoreBytes(SafeDir(Path.Combine(workspace, "staged")));
            File.Move(temp, destination, overwrite: false);
        }
        finally
        {
            if (File.Exists(temp)) File.Delete(SafeFile(temp));
        }
        Print(new { valid = true, profile, revision, target, archivePath = destination,
            receipt.Bytes, receipt.BaseSha256, receipt.OutputSha256, receipt.Changes,
            scope = "Local BYOD texture-replaced client archive, unchanged bytes and CRC verified; contains user-local base data. Do not redistribute. No installation or in-game claim." });
        return 0;
    }
}
