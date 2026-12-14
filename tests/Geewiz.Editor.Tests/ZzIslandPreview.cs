using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Tests;

// THROWAWAY: previews island seeds as one picture.
public class ZzIslandPreview
{
    [Fact]
    public void Preview()
    {
        if (Environment.GetEnvironmentVariable("GEEWIZ_GEN") != "1") return;
        const int cell = 256, columns = 4, rows = 2;
        var width = cell * columns;
        var picture = new byte[width * cell * rows * 3];
        for (var i = 0; i < columns * rows; i++)
        {
            var settings = TerrainSimulationSettings.For(TerrainStyle.Islands, int.Parse(Environment.GetEnvironmentVariable("SEEDBASE") ?? "1") + i);
            settings.Resolution = 257;
            settings.Size = new System.Numerics.Vector3(800, 130, 800);
            var map = TerrainSimulator.Run(settings);
            var pixels = TerrainSimulationInspector.Pixels(map, TerrainPresets.Materials(TerrainStyle.Islands), SimulationView.Result, cell);
            var (cx, cy) = (i % columns, i / columns);
            for (var y = 0; y < cell; y++)
                for (var x = 0; x < cell; x++)
                {
                    var from = (y * cell + x) * 4;
                    var to = (((cy * cell + y) * width) + cx * cell + x) * 3;
                    (picture[to], picture[to + 1], picture[to + 2]) = (pixels[from + 2], pixels[from + 1], pixels[from]);   // BMP wants BGR
                }
        }
        var file = new List<byte>();
        void Int(int v) => file.AddRange(BitConverter.GetBytes(v));
        file.AddRange("BM"u8.ToArray());
        Int(54 + picture.Length); Int(0); Int(54); Int(40); Int(width); Int(-cell * rows); file.AddRange(new byte[] { 1, 0, 24, 0 }); Int(0); Int(picture.Length); Int(2835); Int(2835); Int(0); Int(0);
        file.AddRange(picture);
        File.WriteAllBytes("/private/tmp/claude-501/-Users-maxvinten-Desktop-geewiz/a1b4e1d9-89cc-48e0-a2c5-96a67b4231d0/scratchpad/islands.bmp", [.. file]);
    }
}
