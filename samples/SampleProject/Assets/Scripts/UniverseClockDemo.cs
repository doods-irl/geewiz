// Advances the scene's astronomical date while playing. Space pauses and resumes it.

float minutesPerSecond = 30;
bool animate = true;

void Update()
{
    if (Input.Pressed(Key.Space)) animate = !animate;
    if (animate) Entity!.Scene!.Universe.JulianDate += Time.Delta * minutesPerSecond / 1440.0;
}
