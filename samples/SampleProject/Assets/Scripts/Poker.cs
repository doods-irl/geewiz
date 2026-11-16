// Poker: click a physics object to knock it away from the camera. Hold the right mouse button to look
// around with the cursor locked (Escape also lets go). Put it on the camera.

float strength = 6;
float lookSpeed = 0.15f;

void Update()
{
    // What's under the mouse: a ray from the camera through the mouse position.
    var ray = Camera.Main!.ScreenPointToRay(Input.MousePosition);
    var overSomething = Physics.Raycast(ray, out var hit) && !Input.PointerOverUI;

    if (Input.MousePressed(0) && overSomething && hit.Entity.Get<Rigidbody>() is { } body)
        body.AddImpulse((ray.Direction + Vector3.UnitY * 0.5f) * strength * body.Mass);

    // Mouse look while the right button is held.
    if (Input.MousePressed(1)) Cursor.Locked = true;
    if (Input.MouseReleased(1)) Cursor.Locked = false;
    if (Cursor.Locked) Rotation += new Vector3(Input.MouseDelta.Y, -Input.MouseDelta.X, 0) * lookSpeed;
}
