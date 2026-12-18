# Code libraries

Game scripts automatically import `System.Numerics` and the Geewiz runtime. These helpers use ordinary `Vector2`, `Vector3`, `Quaternion`, and `Matrix4x4` values, so there is no engine-specific vector type to convert. Whole-number `Vector2Int` and `Vector3Int` are the exception, for grids (below).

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

## Vector shortcuts

The vector and rotation types themselves have game-style members. These are C# extension members: the values stay ordinary .NET `Vector2`, `Vector3`, `Vector4` and `Quaternion`. Up is `+Y`, right is `+X` and forward is `-Z`.

```csharp
var ahead = Quaternion.Euler(Rotation).Forward.Flat.Normalized;   // forward along the ground
Position += ahead * speed * Time.Delta;
var aim = Position.DirectionTo(target).WithY(0);
var onMap = Position.XZ;                       // and back: onMap.OnGround(height)
if (Position.DistanceTo(target) < 2) Jump(Vector3.Up * 5);
```

- `Vector2`, `Vector3`: static `Up`, `Down`, `Left` and `Right`, plus `Forward` and `Back` for `Vector3`.
- Every vector:
  - `Normalized` (zero stays zero);
  - `WithX`/`WithY`/`WithZ` and `ClampLength`;
  - `DistanceTo` and `DirectionTo`;
  - `RoundToInt`/`FloorToInt`/`CeilToInt`.
- `Vector3` only: `Flat` (Y zeroed), `XZ`, `XY` and `ProjectOnPlane`.
- `Vector2` only: `Perpendicular`, `Angle` and `OnGround(y)`.
- `Vector4`: `XYZ`.
- `Quaternion`:
  - static `Euler`, `LookRotation` and `AngleAxis`;
  - `Forward`, `Right`, `Up`, `EulerAngles` and `Inverted`.

## Whole-number vectors

`Vector2Int` and `Vector3Int` are for grid cells, tiles, voxels and chunk coordinates. Like the .NET vectors they are plain structs with public `X`/`Y`/`Z` fields. They save in scenes as `{ "x": 3, "y": 4 }`, show as whole-number fields in the Inspector, and work as dictionary keys. Each one turns into a `Vector2`/`Vector3` wherever one is wanted.

```csharp
Dictionary<Vector2Int, Tile> tiles = new();
var cell = Vector2Int.Floor(Position.XZ, cellSize: 2);   // the 2 m cell under us (rounds down, also below zero)
foreach (var step in Vector2Int.Directions4)
    if (tiles.TryGetValue(cell + step, out var next)) Visit(next);
foreach (var c in Vector2Int.Range(Vector2Int.Zero, new(8, 8))) Spawn(c);
Vector3 centre = chunk * 16 + new Vector3(8, 8, 8);
```

They have:
- **Arithmetic:** `+`, `-` and `*` with whole numbers (`*` with a float gives a float vector), and `/` (whole-number division, towards zero).
- **Lengths:** `Length()` and `LengthSquared()`, plus `ManhattanLength()` (steps along grid lines) and `ChebyshevLength()` (steps when a diagonal counts as one).
- **Distances:** matching `Distance`, `ManhattanDistance` and `ChebyshevDistance`.
- **Component helpers:** `Dot`, `Cross` (`Vector3Int`), `Min`, `Max`, `Abs` and `Clamp`.
- **From float vectors:** `Floor`, `Round` and `Ceiling`.
- **Walking a grid:** `Range(min, max)` (max excluded), and `Directions4`/`Directions8` (`Vector2Int`) or `Directions6` (`Vector3Int`).
- **Other members:**
  - an indexer;
  - `Deconstruct`;
  - `XY` and `XZ` on `Vector3Int`;
  - the named directions, where `Vector3Int.Forward` is `(0, 0, -1)`.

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

---

# Second wave: procedural content, search, simulation and gameplay

These libraries are plain C# (no scene types), so they work in scripts, in components, in editor tools and on background threads. Each exists because a component or an upcoming plan needs it; the list of what was deliberately left out is at the end.

## Noise and hashing

`NoiseSource(seed)` is seeded coherent noise: `Perlin`, `Simplex` (2D and 3D), `Value`, `Cellular` (Worley: `F1`, `F2`, `Edge`), tileable `PerlinTiled`, and layered `Fbm`, `Ridged`, `Billow`, `Warped` and a divergence-free `Curl` for wind and flow. The same seed gives the same field everywhere; different seeds are different worlds, not shifted copies. It holds no shared state, so it is safe to call from `Jobs.ParallelFor`.

```csharp
var noise = new NoiseSource(seed: 7);
var hills = noise.Fbm(x * 0.01f, z * 0.01f, octaves: 6) * 0.5f + 0.5f;
var mountains = noise.Ridged(x * 0.004f, z * 0.004f);
var cracks = noise.Cellular(x, z).Edge;                      // 0 on the borders between cells
var wind = noise.Curl(x * 0.02f, z * 0.02f);
```

`Hashing` gives repeatable "random" numbers for a cell and seed (`Hashing.Hash01(cellX, cellY, 0, seed)`), plus `Hashing.Stable("text")` and `SeedFrom` for seeds that never change between runs (unlike `string.GetHashCode()`). The older static `Noise.Perlin` is still there for quick wobble.

## Sampling

`Sampling.PoissonDisc(width, height, minDistance, seed)` places points that never clump and never form a grid (trees, rocks, spawn points); give it a radius function to thin out where a density map says so. `JitteredGrid`, `Halton`, `SunflowerDisc` and `FibonacciSphere` cover even-coverage sampling.

## Jobs and the main thread

```csharp
Jobs.Run(token => BuildTerrainTile(x, z))        // runs on a background thread
    .Then(tile => ApplyToScene(tile));            // runs on the game thread, next frame
Jobs.ParallelFor2D(width, height, (x, y) => heights[y * width + x] = noise.Fbm(x * s, y * s));
```

Never touch scenes or components inside a job: compute plain data and hand it back with `Then`. The game loop and the editor pump `MainThread` every frame (`MainThread.Pump()` stops after a few milliseconds so one frame is never swallowed).

## FFT

`Fft.Forward` / `Inverse` (1D, power-of-two lengths) and `Forward2D` / `Inverse2D`, on `System.Numerics.Complex`. For ocean waves, filtering, convolution, and synthesising noise with a chosen spectrum.

## Meshes, polygons and paths

- `MeshBuilder`: `AddBox`, `AddCylinder`, `AddFlatQuad`, `AddPolygonXZ`, `Append(mesh, transform)`, `RecalculateNormals`, and `Sweep(profile, frames)` for roads, rails, pipes and rivers; `ToMesh()` makes a `Mesh`.
- `MeshSimplifier.Reduce(mesh, detail)`: a coarser copy of a mesh by vertex clustering (a quarter of the triangles, say), for far-away copies; the same mesh back when there's nothing to gain. `MeshInstances` uses it for its levels of detail.
- `PathFrames.Build(points, up, closed)`: axes along a curve that do not spin where a path goes vertical or loops (double-reflection frames). `SplineMesh` tubes use it.
- `Polygon2D` (area, centroid, contains, convexity), `Triangulation.EarClip` (concave polygons into triangles), `ConvexHull.Compute`.

```csharp
var road = new MeshBuilder();
road.Sweep(new[] { new Vector2(-2, 0), new Vector2(2, 0) }, PathFrames.Build(centreLine), metresPerV: 4);
```

## Spatial queries, search and detail

- `Octree<T>`: boxes in, overlaps and ray hits out, without testing every item (`SpatialHash<T>` is still the cheaper choice for many same-sized moving points).
- `Pathfinding.AStar` (any graph: you give the neighbours and costs), `CostMap` (how far is every cell from the door?) and `Flood`. Walking over 3D ground still belongs to the navigation mesh.
- `LevelOfDetail.Select(distance, current, thresholds)` with hysteresis so objects at a boundary don't flicker, plus `ScreenCoverage` and `Fade`.

## Fields

`Field2D` is a grid of numbers with `Sample` (smooth), `Gradient`, `Slope`, `Blur`, `Normalize`, `ThermalErode`, `HydraulicErode` and `FlowAccumulation` (where water would run: rivers show as bright lines). Heights, density maps, wetness and masks all use it.

## AI helpers

`Steering` has seek, flee, arrive, pursue, evade, wander, separation, cohesion, alignment and sphere avoidance, blended with `Steering.Blend` and applied with a limited acceleration by `Steering.Steer`. `Perception.CanSee` (view cone, range, line-of-sight callback) and `Hears`.

## Gameplay systems

- `Stat`: a number with layered modifiers (`Add`, `PercentAdd`, `Multiply`), optional durations, removal by source, clamping and a `Changed` event. Value order never depends on the order modifiers were applied.
- `InputBuffer` (a press still counts a moment later), `GraceTimer` ("coyote time") and `CameraShake` (trauma-based, noise-driven).
- `Colors`: HSV, linear light, OKLab blends that stay even instead of muddy, contrast, and cosine palettes.

## Simulation helpers

- `Ik.TwoBone` (arms and legs with a pole target) and `Ik.Fabrik` (chains of any length).
- `VerletChain`: ropes, chains, hair and tails, pinned at any point, with collision by callback.

---

## Where the components use them now

| Component | What changed | Library |
|---|---|---|
| **Terrain** | `Generate` gives each seed its own world (before, a seed only slid one noise field sideways) and builds rows in parallel. New **Erode** (rain and crumbling cliffs, repeatable by seed) with an **Erode** button in the Terrain inspector's Generate section. | `NoiseSource`, `Field2D`, `Jobs` |
| **SplineMesh** (tubes) | The tube's private frame code is replaced by the shared, more accurate one. | `PathFrames` |
| **GridGenerator** | One shared stable hash instead of its own mixer. | `Hashing` |
| **Camera** | `AddShake(trauma)`: the view shudders and settles by itself. The shake never changes the camera's transform, only the view. | `CameraShake` |
| **CharacterController** | New `CoyoteTime` (default 0.1 s): a jump just after walking off an edge still works, once, and only after having been on the ground. | the `GraceTimer` idea |
| **Game loop and editor** | Pump the main-thread queue every frame, so background jobs can hand results back. | `MainThread` |

## Components that could use them next (not changed yet, and why)

- **CloudNoise** has its own tiling Perlin, Worley and hash. Replacing them needs a tiling `Cellular` first, and would re-roll the cloud textures; do it together with the Universe cloud shells.
- **ParticleSystem** turbulence uses three offset Perlins: `NoiseSource.Curl` would make divergence-free swirls, but it changes how existing effects look, so it should be an option.
- **Joint (Rope)** has no visual rope. `VerletChain` is the natural basis for a Rope renderer component.
- **Tween shake** and the sample **FollowCamera** could call `Camera.AddShake`.
- **Spline.Look** flips where the path is vertical; it could take its up direction from `PathFrames`.
- **NavMeshAgent / HTN** could use `Steering` for local avoidance and `Perception` for senses.
- **Nature painter, trees, grass, roads (planned)** are the main consumers of `Sampling`, `Field2D`, `MeshBuilder`, `PathFrames` and `Octree`. **Water (planned)** uses `Fft` and `NoiseSource`.

## Left out on purpose

No library was added only to feed a component that doesn't exist yet. These need a decision first, not code: **networking** (transport, replication, rollback; a big architecture choice), **dialogue and quest graphs** (belong on the node-graph editor as components), **replay recording**, and **SIMD-heavy maths**. `Stat`, `InputBuffer` and `Steering` are small enough to earn their place without a component.
