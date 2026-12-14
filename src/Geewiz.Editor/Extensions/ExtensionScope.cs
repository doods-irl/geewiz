using System.Reflection;
using System.Text.Json;
using Geewiz.Editor.Host.Panels;
using Geewiz.Editor.Host.Services;

namespace Geewiz.Editor.Host.Extensions;

/// <summary>
/// One extension's view of the editor. It forwards to the shared services but records every command and
/// panel the extension registers, so unloading can remove exactly those.
/// </summary>
public sealed class ExtensionScope : IEditorContext
{
    readonly HashSet<string> _commandIds = new(StringComparer.Ordinal);
    readonly HashSet<string> _panelIds = new(StringComparer.Ordinal);

    internal ExtensionScope(EditorContext host, string name, Assembly? assembly)
    {
        Host = host;
        Name = name;
        Assembly = assembly;
        Commands = new ScopedCommands(host.Commands, _commandIds);
        Panels = new ScopedPanels(host.Panels, this, _panelIds);
        Preferences = new Preferences(host.PreferenceStore, Json);
        Graphics = new ScopedGraphics(host.Graphics);
    }

    public string Name { get; }

    /// <summary>The extension's assembly; null for the editor core.</summary>
    public Assembly? Assembly { get; }

    /// <summary>
    /// Serializer options used for this extension's [Persist] fields and preferences. Per-extension so the
    /// metadata cache dies with the extension instead of pinning its types.
    /// </summary>
    public JsonSerializerOptions Json { get; } = new() { IncludeFields = true };

    internal EditorContext Host { get; }
    internal IReadOnlyCollection<string> CommandIds => _commandIds;
    internal IReadOnlyCollection<string> PanelIds => _panelIds;

    public ICommandRegistry Commands { get; }
    public IPanelService Panels { get; }
    public UndoStack Undo => Host.Undo;
    public ISelection Selection => Host.Selection;
    public IPreferences Preferences { get; }
    public IEditorEvents Events => Host.Events;
    public IGraphics Graphics { get; }
    public IPlayMode PlayMode => Host.PlayMode;
    public IProject Project => Host.Project;
    public IScenes Scenes => Host.Scenes;
    public IComponentInspectors Inspectors => Host.Inspectors;
    public bool IsPlayer => Host.IsPlayer;

    /// <summary>Frees GPU resources the extension created and didn't dispose.</summary>
    internal void ReleaseResources() => ((ScopedGraphics)Graphics).DisposeAll();

    /// <summary>Tracks render textures so they're freed when the extension unloads.</summary>
    sealed class ScopedGraphics(IGraphics inner) : IGraphics
    {
        readonly List<RenderTexture> _textures = [];

        public float PixelDensity => inner.PixelDensity;

        public RenderTexture CreateRenderTexture()
        {
            var texture = inner.CreateRenderTexture();
            _textures.Add(texture);
            return texture;
        }

        public RenderTexture CreateGameTexture()
        {
            var texture = inner.CreateGameTexture();
            _textures.Add(texture);
            return texture;
        }

        public void DisposeAll()
        {
            foreach (var texture in _textures) texture.Dispose(); // Dispose is idempotent
            _textures.Clear();
        }
    }

    sealed class ScopedCommands(ICommandRegistry inner, HashSet<string> owned) : ICommandRegistry
    {
        public IReadOnlyCollection<EditorCommand> All => inner.All;

        public event Action? Changed
        {
            add => inner.Changed += value;
            remove => inner.Changed -= value;
        }

        public void Register(EditorCommand command)
        {
            inner.Register(command);
            owned.Add(command.Id);
        }

        public bool Unregister(string id)
        {
            if (!inner.Unregister(id)) return false;
            owned.Remove(id);
            return true;
        }

        public EditorCommand? Find(string id) => inner.Find(id);
        public bool TryExecute(string id) => inner.TryExecute(id);
    }

    sealed class ScopedPanels(PanelManager inner, ExtensionScope scope, HashSet<string> owned) : IPanelService
    {
        public IReadOnlyCollection<PanelDescriptor> Descriptors => inner.Descriptors;
        public IReadOnlyList<EditorPanel> OpenPanels => inner.OpenPanels;

        public event Action? Changed
        {
            add => inner.Changed += value;
            remove => inner.Changed -= value;
        }

        public void Register(PanelDescriptor descriptor)
        {
            inner.Register(descriptor, scope);
            owned.Add(descriptor.Id);
        }

        public EditorPanel Open(string descriptorId) => inner.Open(descriptorId);
        public void Close(EditorPanel panel) => inner.Close(panel);
        public bool IsOpen(string descriptorId) => inner.IsOpen(descriptorId);
        public void Focus(EditorPanel panel) => inner.Focus(panel);
    }
}
