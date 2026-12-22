using Geewiz.Editor.Builtins;

namespace Geewiz.Editor.Host.Services;

/// <summary>A scene on its way in: read and made ready on another thread while the window shows how far it has got (see <see cref="SceneService.Tick"/>).</summary>
public sealed class SceneLoad : IDisposable
{
    readonly CancellationTokenSource _cancel = new();
    readonly long _since = Environment.TickCount64;
    volatile string _stage = "Reading the scene";
    float _progress;

    public SceneLoad(string file, string relative)
    {
        Path = relative;
        Name = System.IO.Path.GetFileNameWithoutExtension(relative);
        Work = Task.Run(() =>
        {
            var scene = SceneFile.Load(file);
            const float Read = .08f;
            ScenePreparation.Run(scene, (done, stage) =>
            {
                Volatile.Write(ref _progress, MathF.Max(Volatile.Read(ref _progress), Read + (1 - Read) * done));
                _stage = stage;
            }, _cancel.Token);
            return scene;
        }, _cancel.Token);
    }

    public string Path { get; }
    public string Name { get; }
    /// <summary>0 to 1; never goes back.</summary>
    public float Progress => Volatile.Read(ref _progress);
    public string Stage => _stage;
    /// <summary>How long it has been going, in milliseconds: a scene that opens at once needs no window about it.</summary>
    public long Elapsed => Environment.TickCount64 - _since;
    public Task<Scene> Work { get; }

    /// <summary>Lets go of it: the work stops at the next piece and its scene is never shown.</summary>
    public void Dispose()
    {
        _cancel.Cancel();
        _ = Work.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
    }
}
