// DayCycle: moves the sun through the day while playing (the scene's Environment must have
// "Sun From Time Of Day" on). Hold T to fast-forward.

float hoursPerSecond = 0.25f;

void Update()
{
    var environment = Entity!.Scene!.Environment;
    var speed = Input.Down(Key.T) ? hoursPerSecond * 8 : hoursPerSecond;
    environment.TimeOfDay = (environment.TimeOfDay + Time.Delta * speed) % 24;
}
