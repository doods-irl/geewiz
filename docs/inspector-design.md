# Inspector design

How component Inspectors are built, what the reusable templates are, and what's planned.

## Principles

1. **Show the effect, not just the number.** If a value has a shape (an angle, a slope, a falloff, a range), draw it next to the field, live.
2. **Show every choice at once** when there are few (segmented), and only the settings the current choice uses.
3. **Explanations and warnings stand apart** from fields (callouts), so they aren't read as another row.
4. **Templates keep the engine's behaviour**: every template goes through `MemberEditor`, so undo (one step per gesture), prefab-override marks and per-field highlighting come for free.
5. **Leave out decoration.** A drawing, callout or read-out earns its place only if it helps a decision or catches a mistake; if it only shows that a template exists, cut it. Anything big that isn't needed on every visit (a live preview, a picture of what the object sees) lives in a section that is closed until asked for and draws nothing while closed.
6. **Everything works headless**: each template is a `Gui` method with a `FakeGui` twin, and diagram geometry is pure functions, so it's covered by tests.

## Built (tranche 1)

| Template | Layer |
|---|---|
| Segmented, RangeSlider, Meter, Callout, Canvas, OverlayPolygon | `Gui` primitives (ImGui + FakeGui) |
| `FieldStyle.Segmented`, `MemberEditor.DrawRange` | Undo-aware field templates |
| SpotCone, Walkable, HingeRange, ColliderShapeDiagram | `InspectorDiagrams` |
| Axis-coloured X/Y/Z | Every Vector2/Vector3 field |

Reworked: Light, Collider, Joint, Character Controller.

## Built (tranche 2: curves and gradients)

| Template | Layer |
|---|---|
| `Curve` and `Gradient` types (saved with scenes, usable as script fields) | Runtime |
| `CurveField`, `GradientField` | `Gui` primitives: one undo step per gesture (drag, menu choice) |
| `MemberEditor.Draw(..., whenNull:)` | A missing curve/gradient is shown as what it stands for until edited |
| RolloffGraph | `InspectorDiagrams` |

Used by: Particle System (Size Over Life, Color Over Life, Min/Max range sliders), Audio Source (Custom rolloff + graph).

## Built (tranche 3: Volume and Camera)

| Template | Layer |
|---|---|
| Look card, tonemap curve, bloom curve, focus plot, fog plot | `VolumeDiagrams`, over `PostSettings.Grade/Tonemap/BloomFeed/FocusBlur/FogCover` (the shaders' sums) |
| Frustum, focal length | `InspectorDiagrams` |
| `PostSettings.FromVolume` | One volume's active effects, for previews |
| `MemberEditor.Draw(custom:)`, `DrawToggleSegments` | Any widget bound to a field, with undo |

Callout text wraps properly now (it passed a screen coordinate where ImGui wants a window one).

## Built (tranche 4: slots and pickers)

| Template | Layer |
|---|---|
| `Slot` + `SlotOptions` (drops, picker items, thumbnail, detail, reveal) | `Gui` primitive; ImGui draws the box, drop highlight and the searchable list |
| `AssetSlots.Image / Model / Clip / Shader / Scene / Object / ImageToUse` | Ready-made options, one place |
| Image thumbnails in slots | The GPU copy of the texture, shown straight in the Inspector |
| Object picker | Search by name or path; drags from the Hierarchy; filters (a Joint's Connected Body offers only other objects with a Rigidbody) |

Replaced: the Model, Shader, Add Layer, Texture, Particle texture, Terrain layer texture, Heightmap, Audio Clip and Scene Link slots, and the all-objects dropdown.

Dev hooks: `GEEWIZ_OPEN_PICKER=Label` opens that slot's list once (for captures).

## Built (tranche 5: Transform and Rigidbody)

| Template | Layer |
|---|---|
| Reset buttons on vectors, proportional scale, Reset All, Select Parent | `TransformInspector` |
| ~~Orientation drawing~~ | Removed again (principle 5): it showed which way an object faces, which the gizmo in the Scene view already does |
| Body type segments, mass comparison, drag plot, live readouts | `RigidbodyInspector`, `InspectorDiagrams.DragPlot` |

A negative `NextItemWidth` now leaves that much room on the right for fields with labels on the left (it was ignored before).

## Built (tranche 6: Mesh Renderer)

| Template | Layer |
|---|---|
| Live material preview, in a **Preview** section closed by default | `MaterialPreview` + `SceneRenderer.RenderPreview` (isolated from the real scene's history and reflection captures) |
| Shape as segments; Shadows as one choice (None / Cast / Receive / Both) | `FieldStyle.Segmented`; one undo step for the two switches |

## Built (tranche 7: Terrain)

| Template | Layer |
|---|---|
| `gui.CanvasButton`, `gui.OverlayTexture` | New primitives (both in `ImGuiGui` and the test `FakeGui`): a whole-row button that carries its own drawing, and a CPU image inside a canvas. |
| Map of the ground (Both / Paint / Height) | `TerrainMap.Pixels` (pure; tested) cached in one texture per terrain, redrawn only when `Terrain.Version`, the size, or a layer's colour/image changes |
| Previews of **Generate Hills** and **Auto Paint** before applying | The same map drawn from a scratch `Terrain` (hills from `Generate`; a copy of the real ground and paint run through `AutoPaint`), so the picture is exactly the result |
| Brush profile | `TerrainInspector.BrushProfile`, built on `Terrain.BrushFalloff`, which `Terrain.Brush` itself now uses, so the drawing cannot drift from the tool |
| Layer cards with coverage; the chosen card is the paint layer | `gui.CanvasButton` + `Terrain.Coverage()`; one place to choose, replacing the separate "Paint layer" radio buttons and four collapsing sections |
| Edit as one row (Off / Raise / Lower / Smooth / Flatten / Paint); Resolution as Coarse / Medium / Fine with metres between points | `gui.Segmented` |
| Auto Paint bands, rock slope wedge, and a sand-and-snow range in metres | `TerrainInspector.AutoPaintBands / SlopeWedge`, `gui.RangeSlider` |
| Inner ring in the Scene view | The brush ring shows a second, fainter ring where it is at full strength |

## Built (tranche 8: UI elements)

| Template | Layer |
|---|---|
| `gui.CanvasPointer` | New primitive (`ImGuiGui` and `FakeGui`): the mouse inside the last canvas, so a drawing can be the control (with `CanvasButton`'s click) |
| Layout drawing with clickable anchor dots | `UIDiagrams.Preview` (the game's `UISystem.Place` on the reference screen, without laying out the real UI), `AnchorAt`, `Reanchor` (snap, or Shift: keep place), one undo step for anchor and offset |
| Live look of each element | `UISystem.Preview` draws with the game's own painter code into the canvas: a Button's three states, a Toggle on and off, Text in its box, a Panel over dark and light |
| Text alignment 3×3 grid | `UIDiagrams.CellAt` + `gui.CanvasButton`; alignment and vertical alignment change as one undo step |
| Button: Method list and warning | `UIDiagrams.ButtonMethods` (reflection over the target's scripts, minus engine callbacks) |
| Canvas scale diagram | `UIDiagrams.ScaleOn` for the same button on 720 / 1080 / 2160 high screens |
| Fit as segments (Anchored / Stretch), showing only the fields that apply | `gui.Segmented` |

## Built (tranche 9: Reflection Probe)

| Template | Layer |
|---|---|
| Plan of the box from above and the side, with shiny objects coloured by influence | `ProbeDiagrams.Plan / Frame / FullStrength / WeightColor`; weights come from `ReflectionProbe.InfluenceAt`, the same function the renderer uses to pick a probe |
| "What It Sees": the probe's six views | `ProbeCapturePreview`: six render textures, drawn by `SceneRenderer.RenderPreview` (so no reflection captures or history resets) from the probe's position, only while the section is open, about once a second or at once when the probe's `Signature` changes |
| Resolution and Refresh as segments; memory and refresh cost in words; Reflections (box projection) as two named choices | `FieldStyle.Segmented`, `DrawToggleSegments`, `ProbeDiagrams.MemoryText / RefreshText` |
| Warnings: no shiny object in reach, blend wider than half the box | `ProbeDiagrams.Plan`, `BlendTooWide` |

## Built (tranche 10: Audio)

| Template | Layer |
|---|---|
| Waveform you can click to listen from there | `AudioWaveform.Peaks` (min and max per slice and channel, cached per clip), drawn with `gui.CanvasButton` + `CanvasPointer`; `AudioSystem.PreviewSeek` |
| Measurements and warnings: peak, average, clipping, silence at either end, a loop that clicks | `AudioWaveform.Measure / LoopJump` (cached per clip), `gui.Meter`, `gui.Callout` |
| Pitch and volume in words | `AudioWaveform.PitchText / Effective` (volume × bus × master; a muted bus is silent) |
| Range from above with the listener | `AudioReading` (`AudioSystem.ListenerOf`, `AudioSystem.Attenuation`: the sound's own maths), and a listener marker on `InspectorDiagrams.RolloffGraph` |

Also fixed: the Mesh Renderer preview cut off a turning cube's corners. It now fits the farthest vertex (`MaterialPreview.RadiusOf`) inside the preview camera's view; a test turns a cube through every pose and checks every vertex stays on screen.

## Inspectors are files

The editor's own Inspectors are registered with `[ComponentInspector(typeof(T))]`, the same attribute a project uses, so one in `Assets/Editor/` replaces any of them: the more specific component type wins, then a project's over the editor's. **Right-click a component's title > Edit Inspector...** copies the editor's own source into `Assets/Editor/Inspectors/` (the source is embedded in the editor, so copies always match the running version) and opens it. Rules that keep this safe:

- **A copy has to compile as a project script.** A test copies every built-in Inspector into a project and compiles it, so a template or helper that is not public (or an Inspector that reaches into the editor's internals) fails the build, not the user.
- **Copies go stale; say so.** A copy begins with a fingerprint of the class it came from. When the editor's class changes, the menu offers **Update Inspector from Built-in...**, which keeps the old file as `.old`.
- **Failure is local.** An Inspector that throws is reported and the editor's own draws instead; compile errors keep the last good build.
- **Only this component's menu changes.** Nothing is hidden for the sake of it: the extra menu items are on the right-click, not on the title.

**Presets use the same rule.** A `.preset` file (a component's values as JSON) in the project replaces the editor's preset of the same component and name; the particle effects were the first to move out of code. Applying one swaps in a new component made from the current one's values with the preset's laid over them, so one code path (and one undo step) serves Reset, Apply and any future component. A preset may name only some values.

Next in the same direction: sky and volume presets, the Create menu as files, commands and shortcuts as data, and safe rename and move of project files.

## Sweep (principle 5): what was cut

After the tranches above, every Inspector was reviewed for anything that was there only to show a template off. Cut, because the Scene view or Game view already show it or it never changes a decision:

| Where | Cut |
|---|---|
| Light | Spot cone drawing; explanations of Area, soft shadows, the physical sky, cascades and the sun's disc |
| Collider | Shape outline; the trigger explanation |
| Camera | Frustum drawing; "shows the sky" and "select a camera" lines |
| Rigidbody | Drag plot, half-life line, mass comparison ("about like a child"), kinematic and freeze explanations |
| Volume | Applies explanation, tonemap and bloom curves, the auto-exposure note, the footer; the test card moved to a closed **Preview** section |
| Audio | Range-from-above drawing; two level meters became one line; "Played as recorded" and "Heard at 100%" only show when they say something |
| Terrain | Brush profile, auto-paint bands and slope wedge, tiling and "no image" lines |
| Reflection Probe | Box-projection and refresh explanations, the What It Sees captions |
| UI elements | The picture of how an element looks (the Game view shows it), the canvas scale diagram |

Kept, because each catches a mistake or shows what nothing else does: the Hinge range and Walkable slope drawings, the rolloff graph (with the listener on it), focus and fog plots, the waveform, the terrain map and previews of Generate and Auto Paint, the reflection probe plan, the UI layout drawing with its anchor dots, slots with thumbnails, curves and gradients, and every warning.

## Planned

**More primitives**

- **More uses of curves**: particle speed and rotation over life, light falloff, fog height falloff; **gradients** for the gradient sky.
- **Preview**: reflections in the material preview; pick the preview shape (sphere, cube, plane) and lighting; the same preview as a thumbnail for shader slots and `.shader` files in the Project panel.
- **Slots**: image thumbnails inside the picker's list (loaded on demand), a model preview, a waveform for sounds, an `[Asset]` attribute so script string fields can be slots too, and component references (a field typed `Rigidbody`).
- **Dial**: an angle as a draggable dial with limits (spot angle, slope, joint limits, light direction).
- **Vector with link and reset**: a lock to keep Scale proportional, and a per-row reset to default.
- **Flags grid**: a set of toggles as a grid (collision layers, masks).
- **Foldout "Advanced"** and a **component search/filter** for long Inspectors.
- **Sparkline / live graph** for Play-mode read-outs (speed, strain, particle count).

**Components still showing plain rows**: Volume (vignette and white-balance strips). Particle System keeps no emitter drawing (the Scene view shows the shape); Outline and Scene Link are short lists on purpose.

**Script fields**: map attributes and layout keywords to the templates (`segmented`, `range`, `curve`, `gradient`, `dial`, `meter`) so game scripts can use them.
