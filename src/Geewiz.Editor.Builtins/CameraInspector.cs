namespace Geewiz.Editor.Builtins;

/// <summary>The Camera's Inspector: how wide it sees (with a drawing of the view and what lens that is), what it shows behind things, and the clip planes.</summary>
public static class CameraInspector
{
    /// <summary>Lenses worth naming, as the angle they see top to bottom (a full-frame camera).</summary>
    public static string LensName(float verticalFov) => verticalFov switch
    {
        < 14 => "a long telephoto lens",
        < 30 => "a telephoto lens",
        < 50 => "a standard lens",
        < 75 => "a wide-angle lens",
        < 110 => "a very wide lens",
        _ => "a fisheye lens",
    };

    [ComponentInspector(typeof(Camera))]
    public static void Draw(Gui gui, IEditorContext editor, Camera camera, MemberEditor members)
    {
        var all = ReflectionInspector.Members(typeof(Camera)).ToDictionary(m => m.Name);
        void Field(string name, float? min = null, float? max = null, FieldStyle style = FieldStyle.Auto) => members.Draw(gui, editor, camera, all[name], min: min, max: max, style: style);

        Field(nameof(Camera.FieldOfView), 1, 179);
        gui.Text($"{InspectorDiagrams.HorizontalFov(camera.FieldOfView, 16f / 9):0}° across at 16:9 · like {LensName(camera.FieldOfView)} (about {InspectorDiagrams.FocalLength(camera.FieldOfView):0} mm)", TextTone.Muted);

        Field(nameof(Camera.NearClip));
        Field(nameof(Camera.FarClip));
        if (camera.NearClip >= camera.FarClip) gui.Callout("The near plane must be closer than the far plane, or nothing is drawn.", TextTone.Warning);
        else if (camera.FarClip / MathF.Max(camera.NearClip, 1e-4f) > 100000) gui.Callout("A very big far-to-near ratio costs depth precision: distant things may flicker where they overlap. Raise Near Clip or lower Far Clip.", TextTone.Warning);

        Field(nameof(Camera.Clear), style: FieldStyle.Segmented);
        if (camera.Clear == CameraClear.Color) Field(nameof(Camera.Background));
        Field(nameof(Camera.Antialiasing), style: FieldStyle.Segmented);
    }
}
