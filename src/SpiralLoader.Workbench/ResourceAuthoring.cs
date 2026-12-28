// SPDX-License-Identifier: AGPL-3.0-only
using SpiralLoader.Runtime.Manifest;

namespace SpiralLoader.Workbench;

static partial class Workbench
{
    static int CreateResourcePack(string workspace,string id,string archive)
    {
        Require(ID.IsMatch(id)&&id is not ("spiralloader" or "imlight" or "dotnet"),"Choose a unique lowercase pack id (2-64 letters, digits, '-' or '_').");
        Require(PathRules.IsSafeRelativePath(archive)&&archive.EndsWith(".wad",StringComparison.OrdinalIgnoreCase),"Choose a relative .wad archive target, for example GameData/Root.wad.");
        // Reject platform-dependent paths rather than allowing a pack to behave differently on Windows/Linux.
        archive=PathRules.Normalize(archive);
        Require(archive.Split('/').All(s=>s.IndexOfAny(['<','>','"','|','?','*'])<0&&!s.EndsWith('.')&&!s.Any(char.IsControl)),"Archive target contains an invalid path segment.");
        string authored=CreateOwnedDir(workspace,"authored");
        string folder=Path.Combine(authored,id);
        Require(!Directory.Exists(folder)&&!File.Exists(folder),"A pack with this id already exists. Its files were not changed.");
        Directory.CreateDirectory(folder); folder=SafeDir(folder);
        CreateOwnedDir(folder,"assets");
        var manifest=new{schemaVersion=1,id,version="0.1.0",name=id,description="Original client resource pack.",
            assets=new[]{new{kind="wad",source="assets",target=archive}}};
        WriteStageJson(Path.Combine(folder,"spiralmod.json"),manifest);
        Manifest(folder);
        string guide="Add only original or appropriately licensed resources in assets/, using the entry paths within "+archive+".\n"+
            "Add this folder to a profile, enable, stage and preview resources. After editing, refresh the package's reviewed bytes before enabling again.\n"+
            "Do not copy proprietary game files. This workspace does not install mods into the game or launch the client.\n";
        File.WriteAllText(Path.Combine(folder,"HOW-TO.txt"),guide);
        Print(new{created=true,folder,assetsFolder=Path.Combine(folder,"assets"),archive,scope="authoring template only; not added, enabled or installed",next="Add original files to assets, then add the folder to a profile."});return 0;
    }
}
