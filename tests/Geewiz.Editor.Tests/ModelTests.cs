using System.Numerics;
using Geewiz.Editor.Builtins;
using Geewiz.Editor.Host;
using Geewiz.Editor.Host.Extensions;

namespace Geewiz.Editor.Tests;

[Collection("Prefabs")] // Models.ProjectRoot is shared
public class ModelTests
{
    static string SampleCar => Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../samples/SampleProject/Assets/SM_Veh_Car_Damaged_01.fbx"));

    [Fact]
    public void Obj_ReadsGroupsFacesAndMaterialColours()
    {
        using var dir = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "box.mtl"), "newmtl Red\nKd 1 0 0\nnewmtl Blue\nKd 0 0 1\nd 0.5\n");
        File.WriteAllText(Path.Combine(dir.Path, "box.obj"), """
            mtllib box.mtl
            v 0 0 0
            v 1 0 0
            v 1 1 0
            v 0 1 0
            v 0 0 1
            vt 0 0
            vt 1 0
            vt 1 1
            vn 0 0 1
            o Front
            usemtl Red
            f 1/1/1 2/2/1 3/3/1 4/3/1
            o Side
            usemtl Blue
            f -5 -4 -3
            """);
        var model = Models.Read(Path.Combine(dir.Path, "box.obj"));
        Assert.Equal(["Front", "Side"], model.Parts.Select(p => p.Name));
        Assert.Equal(2, model.Parts[0].Mesh!.TriangleCount); // the quad, as a fan
        Assert.Equal(new Vector4(1, 0, 0, 1), model.Parts[0].Color);
        Assert.Equal(new Vector4(0, 0, 1, 0.5f), model.Parts[1].Color);
        Assert.Equal(Vector3.UnitZ, model.Parts[0].Mesh!.Normals[0]);
        Assert.NotNull(model.Parts[0].Mesh!.UVs);
        Assert.Equal(3, model.TriangleCount);
    }

    [Fact]
    public void Gltf_ReadsNodesMeshesAndColours()
    {
        // One triangle, moved up 2 by its node, in an embedded base64 buffer.
        var positions = new float[] { 0, 0, 0, 1, 0, 0, 0, 1, 0 };
        var indices = new ushort[] { 0, 1, 2, 0 }; // padded to 4 bytes
        var bytes = positions.SelectMany(BitConverter.GetBytes).Concat(indices.SelectMany(BitConverter.GetBytes)).ToArray();
        var json = $$$"""
            {"asset":{"version":"2.0"},"scene":0,"scenes":[{"nodes":[0]}],
             "nodes":[{"name":"Root","translation":[0,2,0],"children":[1]},{"name":"Tri","mesh":0,"scale":[2,2,2]}],
             "meshes":[{"primitives":[{"attributes":{"POSITION":0},"indices":1,"material":0}]}],
             "materials":[{"pbrMetallicRoughness":{"baseColorFactor":[0,1,0,1]}}],
             "buffers":[{"byteLength":{{{bytes.Length}}},"uri":"data:application/octet-stream;base64,{{{Convert.ToBase64String(bytes)}}}"}],
             "bufferViews":[{"buffer":0,"byteOffset":0,"byteLength":36},{"buffer":0,"byteOffset":36,"byteLength":6}],
             "accessors":[{"bufferView":0,"componentType":5126,"count":3,"type":"VEC3"},{"bufferView":1,"componentType":5123,"count":3,"type":"SCALAR"}]}
            """;
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "tri.gltf");
        File.WriteAllText(file, json);
        var model = Models.Read(file);
        Assert.Equal(["Root", "Tri"], model.Parts.Select(p => p.Name));
        Assert.Null(model.Parts[0].Mesh);
        Assert.Equal(new Vector4(0, 1, 0, 1), model.Parts[1].Color);
        Assert.Equal(new Vector3(0, 2, 0), Vector3.Transform(Vector3.Zero, model.WorldOf(1)));
        Assert.Equal(new BoundingBox(new Vector3(0, 2, 0), new Vector3(2, 4, 0)), model.Combined.Bounds);
        Assert.Equal(Vector3.UnitZ, model.Parts[1].Mesh!.Normals[0]); // worked out from the triangle
    }

    [Fact]
    public void AsciiFbx_ReadsAModelInCentimetres()
    {
        using var dir = new TempDir();
        var file = Path.Combine(dir.Path, "quad.fbx");
        File.WriteAllText(file, """
            ; FBX 7.4.0 project file
            GlobalSettings:  {
                Properties70:  {
                    P: "UpAxis", "int", "Integer", "",1
                    P: "UnitScaleFactor", "double", "Number", "",1
                }
            }
            Objects:  {
                Geometry: 10, "Geometry::Quad", "Mesh" {
                    Vertices: *12 {
                        a: 0,0,0,100,0,0,100,100,0,0,100,0
                    }
                    PolygonVertexIndex: *4 {
                        a: 0,1,2,-4
                    }
                }
                Model: 20, "Model::Panel", "Mesh" {
                    Properties70:  {
                        P: "Lcl Translation", "Lcl Translation", "", "A",0,0,500
                        P: "Lcl Rotation", "Lcl Rotation", "", "A",0,90,0
                    }
                }
                Material: 30, "Material::Paint", "" {
                    Properties70:  {
                        P: "DiffuseColor", "Color", "", "A",0.2,0.4,0.6
                    }
                }
            }
            Connections:  {
                C: "OO",10,20
                C: "OO",20,0
                C: "OO",30,20
            }
            """);
        var model = Models.Read(file);
        var part = Assert.Single(model.Parts);
        Assert.Equal("Panel", part.Name);
        Assert.Equal(2, part.Mesh!.TriangleCount);
        Assert.Equal(new Vector4(0.2f, 0.4f, 0.6f, 1), part.Color);
        var bounds = model.Combined.Bounds; // 1 m square, turned 90° about Y, 5 m along Z
        Assert.Equal(1, bounds.Size.Y, 3);
        Assert.Equal(1, bounds.Size.Z, 3);
        Assert.Equal(0, bounds.Size.X, 3);
        Assert.Equal(4, bounds.Min.Z, 3);
    }

    [FactWithSampleFiles("Assets/SM_Veh_Car_Damaged_01.fbx")]
    public void BinaryFbx_TheSampleCar_ReadsInMetres()
    {
        var model = Models.Read(SampleCar);
        Assert.Equal(5049, model.TriangleCount);
        var size = model.Combined.Bounds.Size;
        Assert.InRange(size.Z, 4, 5);   // a car is a few metres long...
        Assert.InRange(size.Y, 1.4f, 2); // ...and about as tall as a person
        Assert.NotNull(model.Combined.UVs);
        Assert.All(model.Combined.Normals, n => Assert.Equal(1, n.Length(), 2));
    }

    [FactWithSampleFiles("Assets/SM_Veh_Car_Damaged_01.fbx")]
    public void Renderers_DrawModels_AndSaveTheirPath()
    {
        Models.ProjectRoot = Path.GetDirectoryName(Path.GetDirectoryName(SampleCar));
        try
        {
            var renderer = new MeshRenderer { Model = "Assets/SM_Veh_Car_Damaged_01.fbx" };
            Assert.Equal(5049, renderer.Mesh().TriangleCount);
            renderer.ModelPart = "No such part";
            Assert.Equal(5049, renderer.Mesh().TriangleCount); // the whole model
            renderer.Model = "Assets/missing.fbx";
            Assert.Same(Primitives.Get(PrimitiveShape.Cube), renderer.Mesh()); // falls back to the shape
            Assert.NotNull(Models.ErrorOf("Assets/missing.fbx"));

            var scene = new Scene();
            var entity = new Entity { Name = "Car" };
            entity.Add(new MeshRenderer { Model = "Assets/SM_Veh_Car_Damaged_01.fbx" });
            scene.Attach(entity, null);
            var json = SceneFile.Serialize(scene);
            Assert.Contains("\"model\": \"Assets/SM_Veh_Car_Damaged_01.fbx\"", json);
            Assert.DoesNotContain("modelPart", json);
            Assert.Equal("Assets/SM_Veh_Car_Damaged_01.fbx", SceneFile.Deserialize(json).Roots[0].Get<MeshRenderer>()!.Model);
        }
        finally { Models.ProjectRoot = null; }
    }

    [Fact]
    public void PlacingAModel_MakesObjectsForItsParts_Undoably()
    {
        using var dir = new TempDir();
        File.WriteAllText(Path.Combine(dir.Path, "two.obj"), "v 0 0 0\nv 1 0 0\nv 0 1 0\no A\nf 1 2 3\no B\nf 3 2 1\n");
        Models.ProjectRoot = dir.Path;
        try
        {
            var editor = new EditorContext();
            new ExtensionHost(editor).LoadBuiltin(typeof(HierarchyPanel).Assembly, "Standard");
            var root = PrefabCommands.PlaceModel(editor, "two.obj", position: new Vector3(3, 0, 0))!;
            Assert.Equal("two", root.Name);
            Assert.Equal(["A", "B"], root.Children.Select(c => c.Name));
            Assert.Equal(("two.obj", "B"), (root.Children[1].Get<MeshRenderer>()!.Model, root.Children[1].Get<MeshRenderer>()!.ModelPart));
            Assert.Equal(new Vector3(3, 0, 0), root.Transform.Position);
            editor.Undo.Undo();
            Assert.Null(editor.Scenes.Active.Find(root.Id));
        }
        finally { Models.ProjectRoot = null; }
    }
}
