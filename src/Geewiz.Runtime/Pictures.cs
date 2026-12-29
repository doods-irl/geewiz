using System.Numerics;

namespace Geewiz;

/// <summary>A picture of the game that was asked for: it is taken at the end of the frame and written in the background.</summary>
public sealed class Picture
{
    public string Path { get; }
    /// <summary>The file is written (or couldn't be: see <see cref="Error"/>).</summary>
    public bool IsDone { get; internal set; }
    public string? Error { get; internal set; }
    internal Picture(string path) => Path = path;
}

/// <summary>Pictures of the game as the player sees it, saved as PNG files.</summary>
public static class Pictures
{
    static readonly Queue<Picture> Waiting = new();

    /// <summary>Where they go unless a path says otherwise: a folder named for the game in the player's own Pictures.</summary>
    public static string Folder
    {
        get => _folder ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures, Environment.SpecialFolderOption.DoNotVerify) is { Length: > 0 } own ? own
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Pictures"), Path.GetFileName(SavedGame.Folder.TrimEnd('/', '\\')));
        set => _folder = value;
    }
    static string? _folder;

    /// <summary>Takes a picture at the end of this frame. With no path it is named for the moment and put in <see cref="Folder"/>.</summary>
    public static Picture Take(string? path = null)
    {
        if (path is null)
        {
            var name = $"{DateTime.Now:yyyy-MM-dd HH.mm.ss}";
            path = Path.Combine(Folder, name + ".png");
            for (var n = 2; File.Exists(path) || Waiting.Any(w => w.Path == path); n++) path = Path.Combine(Folder, $"{name} {n}.png");
        }
        var picture = new Picture(path);
        Waiting.Enqueue(picture);
        return picture;
    }

    /// <summary>For the program that shows the game: whether this frame's pixels are wanted.</summary>
    public static bool Wanted => Waiting.Count > 0;

    /// <summary>For the program that shows the game: this frame's pixels (red, green, blue and alpha, top row first), and the part of them the game is in.</summary>
    public static void Deliver(byte[] rgba, int width, int height, Vector2 from, Vector2 size)
    {
        var (x0, y0) = (Math.Clamp((int)MathF.Round(from.X), 0, width), Math.Clamp((int)MathF.Round(from.Y), 0, height));
        var (w, h) = (Math.Clamp((int)MathF.Round(size.X), 0, width - x0), Math.Clamp((int)MathF.Round(size.Y), 0, height - y0));
        while (Waiting.TryDequeue(out var picture))
        {
            if (w == 0 || h == 0) { (picture.Error, picture.IsDone) = ("The game isn't showing.", true); continue; }
            var pixels = new byte[w * h * 4];
            for (var y = 0; y < h; y++) Buffer.BlockCopy(rgba, ((y0 + y) * width + x0) * 4, pixels, y * w * 4, w * 4);
            for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            Task.Run(() =>
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(picture.Path))!);
                    GroundImages.SavePng(new Texture(Path.GetFileName(picture.Path), w, h, pixels), picture.Path);
                    Core.Log.Info($"Picture saved: {picture.Path}");
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException)
                {
                    picture.Error = e.Message;
                    Core.Log.Error($"Couldn't save the picture {picture.Path}: {e.Message}");
                }
                picture.IsDone = true;
            });
        }
    }
}
