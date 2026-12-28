// SPDX-License-Identifier: AGPL-3.0-only
namespace SpiralLoader.Workbench;

static partial class Workbench
{
    record StoreSummary(string name,long bytes,int files,int directories,long? capBytes,bool overCap);
    static StoreSummary MeasureStore(string workspace,string name,long? cap)
    {
        string path=Path.Combine(workspace,name);
        if(!Directory.Exists(path)){
            Require(!File.Exists(path),"Expected a workspace directory: "+name);
            return new(name,0,0,0,cap,false);
        }
        var pending=new Stack<string>();pending.Push(SafeDir(path));int files=0,dirs=0;long bytes=0;
        while(pending.Count!=0)foreach(string item in Directory.EnumerateFileSystemEntries(SafeDir(pending.Pop()))){
            Require(files+dirs<100000,"Workspace inventory exceeds entry cap.");
            var attr=File.GetAttributes(item);Require((attr&FileAttributes.ReparsePoint)==0,"Linked workspace inventory entry.");
            if((attr&FileAttributes.Directory)!=0){dirs++;pending.Push(item);}
            else{files++;bytes=checked(bytes+new FileInfo(SafeFile(item)).Length);}
        }
        return new(name,bytes,files,dirs,cap,cap!=null&&bytes>cap.Value);
    }
    static int WorkspaceStatus(string workspace)
    {
        var stores=new[]{MeasureStore(workspace,"authored",null),MeasureStore(workspace,"staged",StageLimit),MeasureStore(workspace,"authored-exports",StageLimit),MeasureStore(workspace,"authoring-backups",StageLimit)};
        int profileCount=Directory.EnumerateFiles(workspace,"*.json").Take(1025).Count();
        Require(profileCount<=1024,"Workspace profile inventory exceeds cap.");
        Print(new{workspace,profileCount,stores,
            totalOwnedBytes=stores.Sum(s=>s.bytes),scope="Read-only inventory of workbench-owned files. No deletion, game or server access."});return 0;
    }
}
