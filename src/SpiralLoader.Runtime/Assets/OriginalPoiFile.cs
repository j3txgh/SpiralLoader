// SPDX-License-Identifier: AGPL-3.0-only
// Independent original-only writer for the public Imcodec.POI format,
// pinned 58022ba25c36a9be6132c6f044b6dc9ba7220f0f (BSD-3-Clause).
// Does not create game quests, teleporters, NPCs, or server-side objects.
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace SpiralLoader.Runtime.Assets;

internal static class OriginalPoiFile
{
    static void Need(bool ok,string reason){if(!ok)throw new InvalidDataException(reason);}
    static void Fields(JsonElement item,params string[] names)
    {
        Need(item.ValueKind==JsonValueKind.Object,"Expected original POI object.");
        var seen=new HashSet<string>(StringComparer.Ordinal);
        foreach(var p in item.EnumerateObject())Need(seen.Add(p.Name)&&names.Contains(p.Name,StringComparer.Ordinal),"Unknown or duplicate original POI field.");
        Need(seen.SetEquals(names),"Missing original POI field.");
    }
    static ulong Identifier(JsonElement value)
    {
        Need(value.ValueKind==JsonValueKind.String,"Original identifiers must be decimal strings.");
        string text=value.GetString()!;
        Need(ulong.TryParse(text,NumberStyles.None,CultureInfo.InvariantCulture,out ulong id)&&id>0&&id.ToString(CultureInfo.InvariantCulture)==text,"Invalid original identifier.");
        return id;
    }
    static byte[] ZoneName(JsonElement value)
    {
        Need(value.ValueKind==JsonValueKind.String,"Zone name must be an original string.");
        string name=value.GetString()!;
        Need(name.Length is >0 and <=256&&!name.Any(char.IsControl)&&name.Trim()==name,"Invalid original zone name.");
        return new UTF8Encoding(false,true).GetBytes(name);
    }
    internal static byte[] Build(byte[] originalJson)
    {
        Need(originalJson.Length is >0 and <=8*1024*1024,"Original POI JSON exceeds bounds.");
        using var doc=JsonDocument.Parse(originalJson,new JsonDocumentOptions{MaxDepth=8});
        var root=doc.RootElement;Fields(root,"schema","zones","markers");
        var version=root.GetProperty("schema");Need(version.ValueKind==JsonValueKind.Number&&version.TryGetInt32(out int n)&&n==1,"Unsupported original POI schema.");
        var zones=root.GetProperty("zones");var markers=root.GetProperty("markers");
        Need(zones.ValueKind==JsonValueKind.Array&&zones.GetArrayLength() is >0 and <=256,"Expected up to 256 original zones.");
        Need(markers.ValueKind==JsonValueKind.Array&&markers.GetArrayLength()<=4096,"Expected up to 4096 original marker records.");
        using var output=new MemoryStream();using var w=new BinaryWriter(output,Encoding.UTF8,true);
        w.Write((uint)zones.GetArrayLength());
        var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var zone in zones.EnumerateArray())
        {
            byte[] label=ZoneName(zone);
            Need(names.Add(zone.GetString()!),"Duplicate original zone name.");
            w.Write((uint)label.Length);w.Write(label);
        }
        w.Write((uint)markers.GetArrayLength());
        var ids=new HashSet<ulong>();
        foreach(var marker in markers.EnumerateArray())
        {
            Fields(marker,"id","zone","templateId","position");
            ulong id=Identifier(marker.GetProperty("id")),template=Identifier(marker.GetProperty("templateId"));
            var zone=marker.GetProperty("zone");var position=marker.GetProperty("position");
            Need(ids.Add(id)&&zone.ValueKind==JsonValueKind.Number,"Duplicate marker or invalid zone index.");
            Need(zone.TryGetUInt16(out ushort index)&&index<zones.GetArrayLength(),"Original marker zone index out of range.");
            Need(position.ValueKind==JsonValueKind.Array&&position.GetArrayLength()==3,"Expected three original marker coordinates.");
            w.Write(id);
            // Passive marker records only: no quest-helper reference or
            // interaction/collection semantics inferred from original IDs.
            w.Write(true);w.Write(index);w.Write(template);
            foreach(var coordinate in position.EnumerateArray())
            {
                Need(coordinate.ValueKind==JsonValueKind.Number,"Marker coordinate must be numeric.");
                Need(coordinate.TryGetSingle(out float f)&&float.IsFinite(f)&&Math.Abs(f)<=10_000_000,"Marker coordinate exceeds bounds.");
                w.Write(f);
            }
            w.Write(false);w.Write(false);
        }
        w.Write(0u);w.Write(0u);w.Write(0u);w.Write(0u); // interactive, teleporter, adjective, mob counts
        byte[] result=output.ToArray();
        var check=ClientPoiFile.Parse(result).Describe(0);
        Need(check.Zones==zones.GetArrayLength()&&check.Goals==markers.GetArrayLength(),"Original POI readback mismatch.");
        return result;
    }
}
