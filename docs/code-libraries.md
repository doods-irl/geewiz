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

## Timers and scheduling

```csharp
Scheduler schedule = new();
schedule.After(2, Explode, id: "fuse");
schedule.Every(0.5f, ScanForTargets, id: "radar");

void Update() => schedule.Tick(Time.Delta);
void OnDestroy() => schedule.Dispose();
```

`Timer` supports one-shot and repeating countdowns, including frames longer than one interval. `Cooldown.TryUse()` is the compact choice for abilities.

## Deterministic random

```csharp
RandomStream random = new(seed: 42);
var spawn = random.InsideCircle() * 20;
var loot = random.Weighted(new[] { (common, 80f), (rare, 18f), (legendary, 2f) });
random.Shuffle(deck);
```

Save `RandomStream.State` when a run must resume with exactly the same future results.

## State machines

Implement `IState<TContext>`, register states, and add guarded transitions:

```csharp
machine.Add("idle", idle).Add("chase", chase)
       .Transition("idle", "chase", guard => guard.CanSeePlayer);
machine.Start("idle");
machine.Update(Time.Delta);
```

`Push` and `Pop` handle temporary states such as stun, pause, or modal interaction.

## Collections, pooling, and spatial lookup

- `ObjectPool<T>` reuses reference objects with an optional reset action.
- `RingBuffer<T>` keeps a bounded history and discards the oldest item when full.
- `SpatialHash<T>` updates moving items and returns nearby candidates without scanning the world.

## Signals and reactive values

```csharp
Subscriptions lifetime = new();
lifetime.Own(health.Changed.Listen(change => RefreshHealth(change.After)));
lifetime.Own(onDamage.Once(PlayFirstDamageTutorial));
void OnDestroy() => lifetime.Dispose();
```

`Signal`, `Signal<T>`, and `ObservableValue<T>` use disposable subscriptions, preventing forgotten event handlers from retaining dead screens and objects.

## Save data

```csharp
Saves.Save("autosave", progress, version: 3, compressed: true);
var progress = Saves.Load<Progress>("autosave");
var upgraded = Saves.Load("old-slot", (version, json) => Migrate(version, json));
```

Writes are atomic, slots are versioned, and compressed and plain JSON use the same API. `Saves.Root` can be redirected for profiles or tests.

## Runtime commands

`CommandHistory` executes `IGameCommand` values and provides bounded undo/redo. `GameCommand` wraps two actions for small operations.

## IDs and tags

`GameId` normalizes stable IDs once. `TagSet` provides `Has`, `HasAny`, and `HasAll` without repeated string comparisons.

## Geometry

`Geometry` contains ray/plane and ray/sphere intersection, triangle barycentrics and containment, bounds tests, and closest segment points. `SpatialHash<T>` complements it for broad-phase searches.

## Text and units

`Texts` formats plurals, durations, compact numbers, code identifiers, and fuzzy matches. `Units` makes metre/kilometre, scene/astronomical, speed, temperature, and angle conversions explicit.
