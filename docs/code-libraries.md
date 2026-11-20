# Code libraries

Game scripts automatically import `System.Numerics` and the Geewiz runtime. These helpers use ordinary `Vector2`, `Vector3`, `Quaternion`, and `Matrix4x4` values, so there is no engine-specific vector type to convert.

## Maths

`Maths` contains everyday scalar, vector, angle, interpolation, curve, spring, and geometry operations. Angles are degrees unless a method explicitly says otherwise.

```csharp
var speed = Maths.Remap(stamina, 0, 100, 2, 8);
var heading = Maths.SignedAngle(Forward, wantedDirection, Up);
velocity = Maths.SmoothDamp(velocity, wantedVelocity, ref acceleration, 0.15f, Time.Delta);
var safeDirection = Maths.Normalize(target - WorldPosition); // zero stays zero
```

## Quaternions

`Quaternions` is the readable front end for `System.Numerics.Quaternion`. It consistently accepts degrees and treats Geewiz forward as local `-Z`.

```csharp
var facing = Quaternions.Look(target - WorldPosition);
var bank = Quaternions.AngleAxis(20, Forward);
var final = Quaternions.Then(facing, bank); // facing first, bank second
var smooth = Quaternions.RotateTowards(Transform.WorldRotation(), final, 180 * Time.Delta);
Transform.SetWorldRotation(smooth);
```

Use `Euler`, `ToEuler`, `FromTo`, `Slerp`, `Lerp`, `Inverse`, `Angle`, `Rotate`, `Right`, `Up`, and `Forward` for the common operations. The returned value is still a normal `Quaternion`, so physics and animation accept it directly.

## Time

```csharp
Move(velocity * Time.Delta);          // scaled game time
uiTimer += Time.UnscaledDelta;        // continues during pause/slow motion
var realAge = Time.UnscaledElapsed;
var displayDelta = Time.SmoothDelta;
var fps = Time.FrameRate;
```

`Time.Elapsed` follows `Time.Scale`; `Time.UnscaledElapsed` does not. `Frame` counts simulation frames.

## Transforms

Every entity's `Transform` supports local/world conversion without hand-building matrices:

```csharp
var muzzleWorld = Transform.TransformPoint(localMuzzle);
var localHit = Transform.InverseTransformPoint(hit.Point);
var worldAim = Transform.TransformDirection(Ahead);
var localVelocity = Transform.InverseTransformVector(worldVelocity); // includes scale

var forward = Transform.Forward();
var right = Transform.Right();
var up = Transform.Up();
var worldScale = Transform.WorldScale();
```

Points include translation, directions ignore scale and translation, and vectors include scale but ignore translation.

## Debugging

```csharp
Debug.Log($"Target: {target.Name}");
Debug.Warning("No patrol route assigned");
Debug.Assert(health >= 0, "Health went below zero");

Debug.DrawRay(WorldPosition, Forward * 4, Color.Blue);
Debug.DrawSphere(destination, 0.4f, Color.Green, duration: 2);
Debug.DrawText(WorldPosition + Up * 2, $"HP {health}");
```

Debug shapes appear in the Scene and Game views when their Debug toggle is enabled. They are omitted from built games.
