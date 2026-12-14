// The Camera Rig demo: one camera rig, every way of following the player.
// 1-6 pick the mode (third person, orbit, first person, vehicle chase, rail, fixed); C blends to the overview camera and back; X shakes the view.
// Move with WASD, jump with Space; in third person and orbit, hold the right mouse button to swing the camera round.

void Update()
{
    var rig = Get<CameraRig>();
    if (rig == null) return;
    Key[] keys = [Key.Number1, Key.Number2, Key.Number3, Key.Number4, Key.Number5, Key.Number6];
    for (var i = 0; i < keys.Length; i++)
        if (Input.Pressed(keys[i])) rig.Mode = (CameraRigMode)i;
    if (rig.Mode == CameraRigMode.Rail && rig.Rail == null) rig.Rail = Find("Track");
    if (rig.Mode == CameraRigMode.Fixed) Position = new Vector3(-6, 6, 12);   // a corner to watch from

    if (Input.Pressed(Key.C) && Find("Overview Camera")?.Get<Camera>() is { } overview)
    {
        overview.Priority = overview.Priority > 0 ? -1 : 1;
        Get<Camera>().BlendIn = 1.5f;                     // and blend back the same way
    }
    if (Input.Pressed(Key.X)) Get<Camera>().AddShake(0.6f);

    if (Find("Label")?.Get<UIText>() is { } label)
        label.Text = $"{rig.Mode}{(Camera.Main != Get<Camera>() ? "  (overview camera)" : "")}\n1 third person  2 orbit  3 first person  4 vehicle  5 rail  6 fixed   C overview   X shake   WASD move   right mouse swing";
}
