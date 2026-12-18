using System.Numerics;
using Geewiz;

if (args.Length != 2) throw new ArgumentException("Expected input.scene output.bin");
var scene = SceneFile.Load(Path.GetFullPath(args[0]));
var active = scene.All().Where(e => e.IsActiveInHierarchy()).ToArray();
var camera = active.Select(e => e.Get<Camera>()).First(c => c is { Enabled: true })!;
var view = camera.Entity!.Transform;
using var output = new BinaryWriter(File.Open(args[1], FileMode.CreateNew));
void Write(Vector3 v) { output.Write(v.X); output.Write(v.Y); output.Write(v.Z); }
Vector3 Rgb(Vector4 v) => new(v.X, v.Y, v.Z);
output.Write("GPT1"u8);
Write(view.WorldPosition());
Write(view.Forward());
Write(view.Right());
Write(view.Up());
output.Write(camera.VerticalFieldOfView);
int count = 0;
foreach (var e in active)
{
    if (e.Get<MeshRenderer>() is not { Enabled: true } renderer) continue;
    if (!string.IsNullOrEmpty(renderer.Model))
        throw new NotSupportedException($"Only built-in meshes are supported ({e.Name}).");
    var mesh = renderer.Mesh();
    var world = renderer.DrawMatrix();
    if (!Matrix4x4.Invert(world, out var inv)) continue;
    var normals = Matrix4x4.Transpose(inv);
    var emission = e.Get<Light>() is { Enabled: true, Kind: LightType.Mesh } light
        ? Rgb(light.Color) * light.Intensity : Vector3.Zero;
    var positions = mesh.Positions;
    var shading = mesh.Normals;
    for (int i = 0; i < mesh.Indices.Count; i += 3)
    {
        for (int j = 0; j < 3; j++)
        {
            int index = (int)mesh.Indices[i+j];
            Write(Vector3.Transform(positions[index], world));
            Write(shading.Count > index ? Vector3.TransformNormal(shading[index], normals) : Vector3.Zero);
        }
        Write(Rgb(renderer.Color));
        Write(emission);
        output.Write(renderer.Get("Metallic")?.X ?? 0);
        output.Write(renderer.Get("Smoothness")?.X ?? 0);
        count++;
    }
}
Console.WriteLine($"{scene.Name} · {count} triangles");
