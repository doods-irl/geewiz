namespace Geewiz.Editor.Builtins;

/// <summary>The Outline's Inspector: ink settings with sensible ranges.</summary>
public static class OutlineInspector
{
    [ComponentInspector(typeof(Outline))]
    public static void Draw(Gui gui, IEditorContext editor, Outline outline, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(Outline)).ToDictionary(m => m.Name);
        void Field(string name, float? min = null, float? max = null) => members.Draw(gui, editor, outline, all[name], min: min, max: max);
        Field(nameof(Outline.Color));
        Field(nameof(Outline.Width), 0.5f, 12);
        Field(nameof(Outline.Strength), 0, 1);
        Field(nameof(Outline.ThinWithDistance));
        Field(nameof(Outline.InnerLines));
        if (outline.InnerLines)
        {
            Field(nameof(Outline.CreaseAngle), 1, 180);
            gui.Tooltip("Edges sharper than this get a line (lower: more lines; 180: none)");
            Field(nameof(Outline.DepthSensitivity), 0, 1);
            gui.Tooltip("Higher draws lines where parts pass just in front of others");
        }
    }
}
