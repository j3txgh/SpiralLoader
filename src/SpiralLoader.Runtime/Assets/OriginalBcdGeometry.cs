// SPDX-License-Identifier: AGPL-3.0-only
// Original-data authoring only. Binary layout referenced from Imcodec.BCD,
// BSD-3-Clause, exact pin 58022ba25c36a9be6132c6f044b6dc9ba7220f0f.
// Produces new geometry files, never patches an existing game's collision data.
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace SpiralLoader.Runtime.Assets;

internal static class OriginalBcdGeometry
{
    const int MaxInput=8*1024*1024,MaxShapes=128,MaxVertices=100_000,MaxFaces=100_000;
    const uint StaticFlags=1u|2u|128u; // Named Object, Walkable, ClientObject in pinned public enum.
    static void Need(bool ok,string reason){if(!ok)throw new InvalidDataException(reason);}
    static void Fields(JsonElement value,params string[] expected)
    {
        Need(value.ValueKind==JsonValueKind.Object,"Expected original geometry object.");
        var names=new HashSet<string>(StringComparer.Ordinal);
        foreach(var p in value.EnumerateObject())Need(names.Add(p.Name)&&expected.Contains(p.Name,StringComparer.Ordinal),"Unexpected or duplicate geometry field.");
        Need(names.SetEquals(expected),"Missing geometry field.");
    }
    static float Coordinate(JsonElement value)
    {
        Need(value.ValueKind==JsonValueKind.Number,"Geometry coordinates must be numbers.");
        Need(value.TryGetSingle(out float v)&&float.IsFinite(v)&&Math.Abs(v)<=1_000_000,"Geometry coordinate exceeds bounds.");
        return v;
    }
    static float[] Vector(JsonElement value,int n)
    {
        Need(value.ValueKind==JsonValueKind.Array&&value.GetArrayLength()==n,"Invalid geometry vector length.");
        return value.EnumerateArray().Select(Coordinate).ToArray();
    }
    static string Label(JsonElement value)
    {
        Need(value.ValueKind==JsonValueKind.String,"Geometry labels must be strings.");
        string text=value.GetString()!;
        Need(text.Length is >0 and <=128&&!text.Any(c=>char.IsControl(c)||c is '/' or '\\' or ':'),"Invalid original geometry label.");
        return text;
    }
    static uint Flags(JsonElement value)
    {
        Need(value.ValueKind==JsonValueKind.Number,"Static geometry flags must be a number.");
        Need(value.TryGetUInt32(out uint flags)&&flags!=0&&(flags&~StaticFlags)==0,"Use only explicit static Object, Walkable or ClientObject flags.");
        return flags;
    }
    static void WriteLabel(BinaryWriter writer,string label)
    {var data=new UTF8Encoding(false,true).GetBytes(label);writer.Write((uint)data.Length);writer.Write(data);}
    static void WriteVec(BinaryWriter w,IEnumerable<float> vector){foreach(float f in vector)w.Write(f);}

    internal static byte[] Build(byte[] originalJson)
    {
        Need(originalJson.Length is >0 and <=MaxInput,"Original geometry JSON exceeds bounds.");
        using var doc=JsonDocument.Parse(originalJson,new JsonDocumentOptions{MaxDepth=12});
        Fields(doc.RootElement,"schema","shapes");
        var schema=doc.RootElement.GetProperty("schema");Need(schema.ValueKind==JsonValueKind.Number&&schema.TryGetInt32(out int version)&&version==1,"Unsupported geometry schema.");
        var shapes=doc.RootElement.GetProperty("shapes");
        Need(shapes.ValueKind==JsonValueKind.Array&&shapes.GetArrayLength() is >0 and <=MaxShapes,"Expected up to 128 original static shapes.");
        using var stream=new MemoryStream();using var w=new BinaryWriter(stream,Encoding.UTF8,true);
        w.Write((uint)shapes.GetArrayLength());
        int totalVertices=0,totalFaces=0;var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var shape in shapes.EnumerateArray())
        {
            Need(shape.ValueKind==JsonValueKind.Object,"Expected original shape object.");
            Need(shape.TryGetProperty("kind",out var kindValue)&&kindValue.ValueKind==JsonValueKind.String,"Shape kind missing.");
            string kind=kindValue.GetString()!;
            string[] common=["name","kind","material","position","categoryFlags","collisionFlags"];
            uint type=kind switch{"box"=>0u,"sphere"=>2u,"mesh"=>6u,_=>throw new InvalidDataException("Only original box, sphere and mesh shapes are supported.")};
            Fields(shape,kind=="box"?[..common,"size"]:kind=="sphere"?[..common,"radius"]:[..common,"vertices","triangles"]);
            string name=Label(shape.GetProperty("name")),material=Label(shape.GetProperty("material"));
            Need(names.Add(name),"Duplicate original geometry name.");
            var position=Vector(shape.GetProperty("position"),3);
            w.Write(type);w.Write(Flags(shape.GetProperty("categoryFlags")));w.Write(Flags(shape.GetProperty("collisionFlags")));
            if(type==6)
            {
                var vertices=shape.GetProperty("vertices");var triangles=shape.GetProperty("triangles");
                Need(vertices.ValueKind==JsonValueKind.Array&&vertices.GetArrayLength()>=3&&vertices.GetArrayLength()<=MaxVertices-totalVertices,"Mesh vertex count exceeds bounds.");
                Need(triangles.ValueKind==JsonValueKind.Array&&triangles.GetArrayLength()>0&&triangles.GetArrayLength()<=MaxFaces-totalFaces,"Mesh face count exceeds bounds.");
                var points=vertices.EnumerateArray().Select(v=>Vector(v,3)).ToArray();
                totalVertices+=points.Length;totalFaces+=triangles.GetArrayLength();
                w.Write((uint)points.Length);w.Write((uint)triangles.GetArrayLength());
                foreach(var point in points)WriteVec(w,point);
                foreach(var triangle in triangles.EnumerateArray())
                {
                    Need(triangle.ValueKind==JsonValueKind.Array&&triangle.GetArrayLength()==3,"Expected original triangle indices.");
                    var ids=new uint[3];int i=0;
                    foreach(var index in triangle.EnumerateArray())
                    {
                        Need(index.ValueKind==JsonValueKind.Number,"Triangle index must be an integer.");
                        Need(index.TryGetUInt32(out uint n)&&n<points.Length,"Triangle index outside mesh.");
                        ids[i++]=n;
                    }
                    Need(ids.Distinct().Count()==3,"Degenerate triangle indices.");
                    Vector3 Point(uint index){var v=points[index];return new(v[0],v[1],v[2]);}
                    var cross=Vector3.Cross(Point(ids[1])-Point(ids[0]),Point(ids[2])-Point(ids[0]));
                    float length=cross.Length();
                    Need(float.IsFinite(length)&&length>=1e-8f,"Degenerate original triangle.");
                    var normal=cross/length;
                    foreach(uint id in ids)w.Write(id);WriteVec(w,[normal.X,normal.Y,normal.Z]);
                }
            }
            WriteLabel(w,name);
            WriteVec(w,[1,0,0,0,1,0,0,0,1]); // identity; explicit translation, no assumed Euler convention
            WriteVec(w,position);w.Write(1f);WriteLabel(w,material);w.Write(type);
            if(type==0)
            {
                var size=Vector(shape.GetProperty("size"),3);
                Need(size.All(v=>v>0),"Box dimensions must be positive.");WriteVec(w,size);
            }
            else if(type==2)
            {
                float radius=Coordinate(shape.GetProperty("radius"));Need(radius>0,"Sphere radius must be positive.");w.Write(radius);
            }
        }
        Need(stream.Length<=16*1024*1024,"Original geometry output exceeds bounds.");
        return stream.ToArray();
    }
}
