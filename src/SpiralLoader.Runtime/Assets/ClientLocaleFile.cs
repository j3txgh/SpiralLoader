// SPDX-License-Identifier: AGPL-3.0-only
// Independent local locale-file editing. Format observations: WizWalker
// file_readers/cache_handler.py at 12e64737c5a1a6bc83daf17cbde3f649ce716ff5:
// Locale/English/*.lang, UTF-16, CRLF, header and three-line records.
// No upstream code or original strings are exported.
using System.Text;
using System.Security.Cryptography;
using System.Text.Json;

namespace SpiralLoader.Runtime.Assets;

internal sealed record ClientLocaleTarget(string Entry, string BaseSha256, string LocaleSha256,
    bool Compressed, string LanguageName, bool BigEndian, int EntryCount, int MatchedCount, IReadOnlyList<string> Ids, int? NextOffset);

internal sealed class ClientLocaleFile
{
    const int MaxBytes = 16 * 1024 * 1024;
    const int MaxRecords = 200_000;
    const int MaxPatch = 1024 * 1024;
    readonly UnicodeEncoding encoding;
    readonly string[] lines;
    readonly Dictionary<string, int> records;
    readonly string name;
    readonly bool bigEndian;
    ClientLocaleFile(UnicodeEncoding encoding, string[] lines, Dictionary<string,int> records, string name, bool bigEndian)
        => (this.encoding,this.lines,this.records,this.name,this.bigEndian)=(encoding,lines,records,name,bigEndian);
    static void Need(bool ok,string reason){if(!ok)throw new InvalidDataException(reason);}
    internal static bool IsLocalePath(string name)
    {
        const string prefix="Locale/English/";
        return name.StartsWith(prefix,StringComparison.Ordinal) && name.EndsWith(".lang",StringComparison.Ordinal)
            && name.Length>prefix.Length+5 && !name[prefix.Length..].Contains('/') && Manifest.PathRules.IsSafeRelativePath(name);
    }
    static string Filename(string entry)=>entry[(entry.LastIndexOf('/')+1)..^5];
    static byte[] Encode(UnicodeEncoding encoding,string[] lines)
    {
        byte[] body=encoding.GetBytes(string.Join("\r\n",lines)); byte[] bom=encoding.GetPreamble();
        Need(body.Length<=MaxBytes-bom.Length,"Modified locale exceeds resource bounds.");
        byte[] output=new byte[bom.Length+body.Length];bom.CopyTo(output,0);body.CopyTo(output,bom.Length);return output;
    }
    internal static ClientLocaleFile Parse(byte[] bytes,string entry)
    {
        Need(IsLocalePath(entry),"Locale edits are limited to an exact Locale/English/*.lang entry.");
        Need(bytes.Length is >= 4 and <= MaxBytes && bytes.Length%2==0,"Expected bounded UTF-16 locale data.");
        bool big=bytes[0]==0xfe&&bytes[1]==0xff;
        Need(big||bytes[0]==0xff&&bytes[1]==0xfe,"Locale requires an explicit UTF-16 byte-order mark.");
        var encoding=new UnicodeEncoding(big,true,true);
        string text=encoding.GetString(bytes,2,bytes.Length-2);
        int separators=0,at=0;
        while((at=text.IndexOf("\r\n",at,StringComparison.Ordinal))>=0){Need(++separators<=MaxRecords*3+1,"Locale record count exceeds bounds.");at+=2;}
        string[] lines=text.Split("\r\n",StringSplitOptions.None);
        Need(lines.Length<=MaxRecords*3+2&&lines.Length>=4,"Invalid locale record count.");
        string[] header=lines[0].Split(':');
        Need(header.Length==2&&!string.IsNullOrWhiteSpace(header[0])&&header[1]==Filename(entry),"Locale header does not match the exact entry name.");
        int end=lines.Length;
        if((end-1)%3==1&&lines[^1].Length==0)end--; // Optional final CRLF outside records.
        Need((end-1)%3==0,"Locale record table is incomplete.");
        var records=new Dictionary<string,int>(StringComparer.Ordinal);
        for(int i=1;i<end;i+=3)
        {
            string id=lines[i];
            Need(ValidId(id)&&records.TryAdd(id,i),"Invalid or duplicate locale record id.");
        }
        Need(Encode(encoding,lines).AsSpan().SequenceEqual(bytes),"Locale encoding cannot round-trip exactly.");
        return new(encoding,lines,records,header[1],big);
    }
    static bool ValidId(string id)=>id.Length is >0 and <=128&&!id.Any(c=>char.IsControl(c)||char.IsWhiteSpace(c));
    static void ExactFields(JsonElement obj,params string[] fields)
    {
        Need(obj.ValueKind==JsonValueKind.Object,"Expected a locale patch object.");
        var names=new HashSet<string>(StringComparer.Ordinal);
        foreach(var p in obj.EnumerateObject())Need(names.Add(p.Name)&&fields.Contains(p.Name,StringComparer.Ordinal),"Duplicate or unknown locale patch field.");
        Need(names.SetEquals(fields),"Missing locale patch field.");
    }
    // A shard has exactly one original record. Its canonical path makes the
    // existing per-file dependency resolver detect two independent edits to
    // that same ID, while allowing unrelated record edits to coexist.
    internal static string? ShardTarget(string path)
    {
        const string separator=".lang.patches/";
        int i=path.IndexOf(separator,StringComparison.Ordinal);
        if(i<0)return null;
        string target=path[..(i+5)],suffix=path[(i+separator.Length)..];
        return IsLocalePath(target)&&suffix.Length==69&&suffix.EndsWith(".json",StringComparison.Ordinal)
            &&suffix[..64].All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f')?target:null;
    }
    internal static string? TargetForPatch(string entry)
    {
        if(entry.EndsWith(".lang.patch.json",StringComparison.Ordinal))
        {
            string target=entry[..^".patch.json".Length];
            return IsLocalePath(target)?target:null;
        }
        return ShardTarget(entry);
    }
    internal static string ShardPath(string target,byte[] patch)
    {
        Need(IsLocalePath(target),"Expected an exact English locale target.");
        var replacements=ReadPatch(patch);
        Need(replacements.Count==1,"A locale shard must define exactly one record.");
        string id=replacements.Single().Key;
        var hash=Convert.ToHexString(SHA256.HashData(new UTF8Encoding(false,true).GetBytes(id))).ToLowerInvariant();
        return target+".patches/"+hash+".json";
    }

    internal static Dictionary<string,string> ReadPatch(byte[] patch)
    {
        Need(patch.Length is >0 and <=MaxPatch,"Locale patch exceeds the 1 MiB bound.");
        using var doc=JsonDocument.Parse(patch,new JsonDocumentOptions{MaxDepth=8});var root=doc.RootElement;
        ExactFields(root,"schema","replacements");
        Need(root.GetProperty("schema").ValueKind==JsonValueKind.Number&&root.GetProperty("schema").TryGetInt32(out int schema)&&schema==1,"Unsupported locale patch schema.");
        var changes=root.GetProperty("replacements");
        Need(changes.ValueKind==JsonValueKind.Array&&changes.GetArrayLength() is >0 and <=256,"Expected up to 256 original locale replacements.");
        var result=new Dictionary<string,string>(StringComparer.Ordinal);
        foreach(var item in changes.EnumerateArray())
        {
            ExactFields(item,"id","text");var idValue=item.GetProperty("id");var newText=item.GetProperty("text");
            Need(idValue.ValueKind==JsonValueKind.String&&newText.ValueKind==JsonValueKind.String,"Locale id and original text must be strings.");
            string id=idValue.GetString()!,value=newText.GetString()!;
            Need(ValidId(id)&&result.TryAdd(id,value),"Locale id must be exact and unique.");
            Need(value.Length<=4096&&!value.Any(c=>char.IsControl(c)||c is '\u2028' or '\u2029'),"Original locale text must be a single bounded line without control characters.");
        }
        return result;
    }
    internal static byte[] MergeShards(IEnumerable<(string Path,byte[] Patch)> shards,string target)
    {
        var merged=new SortedDictionary<string,string>(StringComparer.Ordinal);
        foreach(var shard in shards)
        {
            Need(ShardPath(target,shard.Patch)==shard.Path,"Locale shard path does not match its exact record ID.");
            var entry=ReadPatch(shard.Patch).Single();
            Need(merged.TryAdd(entry.Key,entry.Value)&&merged.Count<=256,"Duplicate locale shard ID or too many replacements.");
        }
        var patch=JsonSerializer.SerializeToUtf8Bytes(new{schema=1,replacements=merged.Select(x=>new{id=x.Key,text=x.Value})});
        Need(patch.Length<=MaxPatch,"Combined locale shards exceed the 1 MiB bound.");
        return patch;
    }
    internal byte[] Apply(byte[] patch)
    {
        var edited=(string[])lines.Clone();
        foreach(var (id,value) in ReadPatch(patch))
        {
            Need(records.ContainsKey(id),"Locale id must already be present.");
            edited[records[id]+2]=value;
        }
        return Encode(encoding,edited);
    }
    internal (string Name,bool BigEndian,int Total,int Matched,string[] Ids,int? Next) Describe(string filter,int offset)
    {
        Need(filter.Length<=128&&!filter.Any(char.IsControl)&&offset>=0,"Invalid locale id filter or offset.");
        var ids=records.Keys.Where(id=>id.Contains(filter,StringComparison.Ordinal)).ToArray();
        Need(offset<=ids.Length,"Locale page offset is outside matches.");
        string[] page=ids.Skip(offset).Take(128).ToArray();
        return (name,bigEndian,records.Count,ids.Length,page,offset+page.Length<ids.Length?offset+page.Length:null);
    }
}
