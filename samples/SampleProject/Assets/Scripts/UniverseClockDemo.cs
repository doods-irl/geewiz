// Advances the scene's astronomical date while playing, at the Universe's Time Scale (1800 = half an hour of sky per second).
// Space pauses and resumes it.

bool animate = true;

void Update()
{
    var universe = Entity!.Scene!.Universe;
    if (Input.Pressed(Key.Space)) animate = !animate;
    if (animate) universe.JulianDate += Time.Delta * universe.TimeScale / 86400.0;
}
