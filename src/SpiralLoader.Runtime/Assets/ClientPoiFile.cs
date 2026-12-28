// SPDX-License-Identifier: AGPL-3.0-only
// Independent bounded POI layout validation based on Imcodec.POI (BSD-3-Clause),
// pinned source 58022ba25c36a9be6132c6f044b6dc9ba7220f0f.
// Only existing goal-marker position fields are changed. Other sections
// (including teleporters, zone membership and interaction flags) remain exact.
using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace SpiralLoader.Runtime.Assets;

internal sealed record ClientPoiMarker(string Id,ushort ZoneId);
internal sealed record ClientPoiTarget(string Entry,string BaseSha256,string PoiSha256,bool Compressed,int Zones,int Goals,
    IReadOnlyList<ClientPoiMarker> Markers,int? NextOffset);

internal sealed class ClientPoiFile
{
    const int MaxBytes=16*1024*1024,MaxRows=200_000;
    readonly byte[] bytes;
    readonly Dictionary<ulong,(ushort Zone,int Offset)> markers=new();
    readonly UTF8Encoding utf8=new(false,true);
    int pos,rows,zones;
    static void Need(bool ok,string text){if(!ok)throw new InvalidDataException(text);}
    ClientPoiFile(byte[] source)=>bytes=source;
    ReadOnlySpan<byte> Take(int size)
    {
        Need(size>=0&&size<=bytes.Length-pos,"Truncated POI section.");
        var result=bytes.AsSpan(pos,size);pos+=size;return result;
    }
    uint U32()=>BinaryPrimitives.ReadUInt32LittleEndian(Take(4));
    ulong U64()=>BinaryPrimitives.ReadUInt64LittleEndian(Take(8));
    ushort U16()=>BinaryPrimitives.ReadUInt16LittleEndian(Take(2));
    int Count()
    {
        uint n=U32();Need(n<=MaxRows&&n<=MaxRows-rows,"POI table count exceeds bounds.");
        rows+=(int)n;return (int)n;
    }
    void StringField()
    {
        uint size=U32();Need(size<=4096,"POI string exceeds bounds.");
        _=utf8.GetString(Take((int)size));
    }
    void Boolean()=>Need(Take(1)[0]<=1,"Invalid POI boolean.");
    void Vector()
    {
        for(int i=0;i<3;i++)Need(float.IsFinite(BinaryPrimitives.ReadSingleLittleEndian(Take(4))),"Invalid POI position.");
    }
    internal static string? TargetForPatch(string path)
    {
        const string suffix=".poi.patch.json";
        if(!path.EndsWith(suffix,StringComparison.Ordinal))return null;
        string target=path[..^".patch.json".Length];
        return Manifest.PathRules.IsSafeRelativePath(target)?target:null;
    }
    internal static ClientPoiFile Parse(byte[] bytes)
    {
        Need(bytes.Length is >=24 and <=MaxBytes,"Expected a bounded POI file.");
        var r=new ClientPoiFile(bytes);
        r.zones=r.Count();for(int i=0;i<r.zones;i++)r.StringField();
        int goals=r.Count();
        for(int i=0;i<goals;i++)
        {
            ulong id=r.U64();r.Boolean();ushort zone=r.U16();_=r.U64();
            int offset=r.pos;r.Vector();r.Boolean();r.Boolean();
            Need(r.markers.TryAdd(id,(zone,offset)),"Duplicate POI goal ID.");
        }
        // Interactive goal lists, teleporters, adjectives, and flattened mob rows.
        // Validate every section boundary; the byte representation is not reserialized.
        int interactive=r.Count();var interactiveKeys=new HashSet<uint>();
        for(int i=0;i<interactive;i++){Need(interactiveKeys.Add(r.U32()),"Duplicate POI interactive key.");r.Take(checked(r.Count()*8));}
        int teleporters=r.Count();var teleporterKeys=new HashSet<uint>();
        for(int i=0;i<teleporters;i++)
        {
            Need(teleporterKeys.Add(r.U32()),"Duplicate POI teleporter key.");int n=r.Count();
            for(int j=0;j<n;j++){r.StringField();r.Vector();}
        }
        int adjectives=r.Count();var adjectiveKeys=new HashSet<ulong>();
        for(int i=0;i<adjectives;i++){Need(adjectiveKeys.Add(r.U64()),"Duplicate POI adjective key.");r.Take(checked(r.Count()*4));}
        int mobs=r.Count();for(int i=0;i<mobs;i++){_=r.U32();r.StringField();}
        Need(r.pos==bytes.Length,"Unexpected POI trailing bytes.");
        return r;
    }
    internal (int Zones,int Goals,ClientPoiMarker[] Markers,int? Next) Describe(int offset)
    {
        Need(offset>=0&&offset<=markers.Count,"Invalid POI marker page offset.");
        var page=markers.OrderBy(x=>x.Key).Skip(offset).Take(128)
            .Select(x=>new ClientPoiMarker(x.Key.ToString(CultureInfo.InvariantCulture),x.Value.Zone)).ToArray();
        return(zones,markers.Count,page,offset+page.Length<markers.Count?offset+page.Length:null);
    }
    internal byte[] Apply(byte[] patch)
    {
        Need(patch.Length is >0 and <=1024*1024,"POI marker patch exceeds bounds.");
        using var doc=JsonDocument.Parse(patch,new JsonDocumentOptions{MaxDepth=8});
        static void Fields(JsonElement item,params string[] expected)
        {
            Need(item.ValueKind==JsonValueKind.Object,"Expected POI patch object.");
            var names=new HashSet<string>(StringComparer.Ordinal);
            foreach(var prop in item.EnumerateObject())Need(names.Add(prop.Name)&&expected.Contains(prop.Name,StringComparer.Ordinal),"Unknown or duplicate POI patch field.");
            Need(names.SetEquals(expected),"Missing POI patch field.");
        }
        Fields(doc.RootElement,"schema","markers");
        var schema=doc.RootElement.GetProperty("schema");Need(schema.ValueKind==JsonValueKind.Number&&schema.TryGetInt32(out int version)&&version==1,"Unsupported POI patch schema.");
        var list=doc.RootElement.GetProperty("markers");
        Need(list.ValueKind==JsonValueKind.Array&&list.GetArrayLength() is >0 and <=128,"Expected up to 128 original marker positions.");
        var edited=bytes.ToArray();var seen=new HashSet<ulong>();
        foreach(var item in list.EnumerateArray())
        {
            Fields(item,"id","position");var name=item.GetProperty("id");
            Need(name.ValueKind==JsonValueKind.String,"POI goal ID must be an exact decimal string.");
            string idText=name.GetString()!;
            Need(ulong.TryParse(idText,NumberStyles.None,CultureInfo.InvariantCulture,out ulong id)&&id.ToString(CultureInfo.InvariantCulture)==idText&&seen.Add(id)&&markers.ContainsKey(id),"POI goal ID must be exact, existing and unique.");
            var vector=item.GetProperty("position");Need(vector.ValueKind==JsonValueKind.Array&&vector.GetArrayLength()==3,"Expected three original coordinates.");
            int at=markers[id].Offset;
            foreach(var coord in vector.EnumerateArray())
            {
                Need(coord.ValueKind==JsonValueKind.Number,"POI coordinate must be numeric.");
                Need(coord.TryGetSingle(out float f)&&float.IsFinite(f)&&Math.Abs(f)<=10_000_000,"POI coordinate out of bounds.");
                BinaryPrimitives.WriteSingleLittleEndian(edited.AsSpan(at),f);at+=4;
            }
        }
        _=Parse(edited);
        return edited;
    }
}
