# Geewiz

See [Code libraries](docs/code-libraries.md) for the script-facing maths, quaternion, time, transform, and debugging APIs.

A C# game engine editor: a dockable, user-extensible workspace. Currently at **M6**: scenes of entities with primitive shapes, cameras and lights, edited in a Unity-style workspace (Scene, Game, Hierarchy, Inspector, Project, Console, Play mode). Projects are folders or single `.geewiz` files, with `.gwpkg` packages, an extension API, and C# editor scripts that hot reload as you save them. There's no game code yet: objects don't move in Play mode.

## Run

Requires the .NET 10 SDK.

```bash
dotnet run --project src/Geewiz.Editor
dotnet test
```

With the sample project (its scripts compile inside the editor):

```bash
dotnet run --project src/Geewiz.Editor -- --project samples/SampleProject
```

**Reloading while you develop:** when Geewiz runs from a checkout of this repository, a circular arrow appears at the right end of the menu bar (also **Tools > Rebuild and Reload Geewiz**). It builds the latest changes in the background (the arrow turns), then closes the window and starts Geewiz again in the same process, with the same project and settings, so the terminal you started it from keeps showing it. If the build fails the arrow turns red, its tooltip names the first error, and the Console has them all. It saves the workspace and open scene the way quitting does. It isn't shown in an installed or built copy.

With the sample extension DLL:

```bash
dotnet build samples/HelloExtension
dotnet run --project src/Geewiz.Editor -- --extension samples/HelloExtension/bin/Debug/net10.0/HelloExtension.dll
```

If .NET is installed in `~/.dotnet` (not system-wide), set `DOTNET_ROOT=$HOME/.dotnet` to launch the built binary directly.

Command-line project tools (no window): `pack`, `unpack`, `list`, `export-package`, `import-package`. Run with no arguments after `--` to see usage.

Settings live in `~/Library/Application Support/Geewiz/`:
- `workspace.json`: open panels, their `[Persist]` state, and docking. Saved on exit.
- `Layouts/`: named layouts.
- `preferences.json`: preferences.
- `Extensions/<Name>/<Name>.dll`: extensions here load at startup.
- `WorkingCopies/`: open `.geewiz` projects, unpacked. Removed when a project is closed and saved.

The last opened project is reopened at startup.

### Command-line flags

| Flag | Effect |
|---|---|
| `PATH` or `--project PATH` | Open a project folder or `.geewiz` file |
| `--extension FILE.dll` | Load an extension DLL (repeatable) |
| `--settings-dir DIR` | Use DIR instead of your real settings (dev/test) |
| `--player` | Run the project as a game: only the Game view, filling the window, started at once (what File > Build Game's launchers use) |
| `--exec id[,id...]` | Run commands by id; repeat the flag for later steps (dev/test) |
| `--capture out.bmp` | After the steps, save a screenshot and exit; never overwrites your own workspace (dev/test) |
| `--exec select:Name` | A step that selects the first object called Name in the open scene, so a capture can show its Inspector (dev/test) |
| `--exec edit-terrain:Tool` | A step that turns Edit Terrain on with that brush (Raise, Lower, Smooth, Flatten or Paint) (dev/test) |

Environment variables for captures (dev/test): `GEEWIZ_COLLAPSE="A,B"` starts the named Inspector sections closed, `GEEWIZ_EXPAND` starts them open, `GEEWIZ_SCROLL_TO="Name"` scrolls that section to the top of its panel, `GEEWIZ_OPEN_PICKER="Label"` opens a slot's list, `GEEWIZ_OPEN_MENU="##componentMenu"` opens a component's right-click menu (`--exec edit-inspector:Light` does what its Edit Inspector... does), `GEEWIZ_NO_AUDIO=1` skips the sound device, `GEEWIZ_LOG_FPS=1` logs frame times (see Build Game).

Example: `--settings-dir /tmp/gw --exec palette.open --capture /tmp/palette.bmp`

## Projects

A project is a folder with a `project.json`, and it can be stored in two interchangeable forms:

| Form | Use it for | How it's edited |
|---|---|---|
| **Folder** | git and other version control | In place: every change is on disk immediately. |
| **`.geewiz` file** | Moving, copying, emailing, backing up: one self-contained file | Unpacked to a working copy while open. **Cmd+S** packs it back, and closing or quitting saves automatically. |

- **File > New Project…** creates either form, with `.gitignore` and `.gitattributes` and these folders:
  - `Assets/` holds everything you add: `Scenes/`, `Scripts/` (game scripts), `Editor/` (editor scripts), and anything else in any folders you like.
  - `ProjectSettings/` and `Packages/` hold supplementary files. `Library/` is a cache, rebuilt automatically and never packed or committed.
  - The Project panel shows the whole project, with `Assets/` first and the engine's **Built in** things beside it. Projects with the old root `Editor/` folder are moved to `Assets/Editor/` when opened.
- **File > Open Project…** (Cmd+O) opens either form; so does dropping a folder or `.geewiz` on the window, or passing a path on the command line. **Open Recent** lists the last 8.
- **File > Save a Copy…** converts between the forms, e.g. a `.geewiz` to send someone, or a folder to put under git.
- **What goes in a `.geewiz`:** everything except `.git`, `Library/`, `bin/`, `obj/` and OS clutter (`.DS_Store`).
- **`.geewiz` files are deterministic.** Entries are sorted, timestamps fixed and OS metadata dropped, so packing the same content always produces a byte-identical file. Nothing changes in git, Dropbox or rsync unless the project really changed.
- **Crash-safe:**
  - Unsaved changes to a `.geewiz` are recovered the next time you open it.
  - If the file was changed elsewhere in the meantime (e.g. synced), your edits are set aside in a `(recovered …)` folder next to it rather than lost.
  - A `.geewiz` can only be open in one editor window at a time.

### With git

Commit the **folder** form, which is what git can diff and merge. Use `.geewiz` to hand projects around. The command line converts between them without opening the editor:

```bash
dotnet run --project src/Geewiz.Editor -- pack MyGame MyGame.geewiz     # folder → single file
dotnet run --project src/Geewiz.Editor -- unpack MyGame.geewiz MyGame   # single file → folder
```

If `.geewiz` or `.gwpkg` files do end up in a repository, new projects' `.gitattributes` mark them as never-merge and point them at a `geewiz` diff driver. Enable it once per machine, and `git diff` shows which files inside them changed:

```bash
git config --global diff.geewiz.textconv "dotnet run --project /path/to/geewiz/src/Geewiz.Editor -- list"
```

### Merging scenes by what is in them

Two people editing one scene is where Unity projects fall over: a text merge of a scene sees lines, not objects, so moving one object while someone else tweaks its neighbour is a conflict. Geewiz scenes and prefabs merge by **object id** instead. Once, in each clone:

```bash
dotnet run --project src/Geewiz.Editor -- setup-git MyGame     # writes .gitattributes lines and this repository's merge driver
```

(New projects already have the `.gitattributes` lines; without the driver git quietly falls back to a text merge.) After that `git merge` and `git pull` use it for every `.scene` and `.prefab`:

- **Never a conflict:** different fields of one object (even two axes of one position), different components, an object added by each side (even in the same place: yours first), an object moved under another parent on one side while the other edits it, reordering on one side with edits on the other, a deletion the other side left alone, and the scene's own settings (sky, fog, loading).
- **A conflict only when it has to be:** the *same* field changed to two different values, or an object deleted on one side and edited on the other. The merge keeps your side (and the edited object), still writes a valid scene, and lists each conflict (`conflict: Lamp.components[Light].intensity: changed on both sides; kept ours`); git reports the file as conflicted so you look.
- **It never loses objects:** a child added under a parent the other side deleted comes to the top level, and two moves that would put objects inside each other are broken, each with a note.
- **Also on the command line:** `merge-scene <base> <ours> <theirs>` writes the result into `<ours>` and exits 1 on conflicts, which is what git runs.

## Packages

A `.gwpkg` is a bundle of project files with a manifest, the Geewiz equivalent of a `.unitypackage`. Files keep their project-relative paths, so they land where they came from.

- **Assets > Export Package…**: tick files and folders (pre-filled from the Project panel's selection), name it, save it. Exports are deterministic too.
- **Assets > Import Package…**, or drop a `.gwpkg` on the window: preview every file as *new*, *replaces the project's version* or *already in the project*, untick anything you don't want, and import.
  - Every file is checked against the manifest's hash before it's written.
  - Paths that would escape the project are refused.
  - A package never replaces `project.json`.
- **Packages can carry editor scripts** (`Editor/**/*.cs`). These compile and run as soon as they're imported, so the import dialog warns about them. Only import packages you trust.
- Command line: `export-package <project> <out.gwpkg> <path>...` and `import-package <in.gwpkg> <project> [--overwrite]` (changed files are skipped unless `--overwrite` is given).

## Scenes

A scene is a tree of **entities**, each with a **transform** (position, rotation in degrees, scale, relative to its parent) and **components**:

| Component | What it does |
|---|---|
| `MeshRenderer` | Draws a primitive shape (Cube, Sphere, Capsule, Cylinder, Plane, Quad) or a 3D model file (see 3D models below) with a shader (see Shaders below) |
| `Camera` | What the Game view shows (field of view, clip planes, Clear: the scene's sky or a background colour, and anti-aliasing) |
| `Volume` | Post-processing: exposure, tonemapping, bloom and more (see Post-processing and volumes below) |
| `ReflectionProbe` | Captures its surroundings for shiny surfaces nearby to reflect (see Reflections below) |
| `Light` | Directional (like the sun), Point (all around), Spot (a cone), Area (a glowing rectangle) or Mesh (glows from its object's shape). Colour, intensity, range; all of them can cast shadows (see Lights and shadows). |
| `Rigidbody`, `Collider`, `Joint` | Physics (see Physics below) |
| `Outline` | Comic-book ink lines (see Shaders below) |
| `SceneLink` | Goes to another scene (see Scene kinds and loading below) |

The primitives use Unity's sizes: 1-unit cube and sphere, 2-unit-tall cylinder and capsule, a 10×10 plane and a 1×1 quad. They're lit by the scene's lights, with gamma-correct shading.

- **Creating:** the **GameObject** menu or the Hierarchy's **Create…** list. New objects appear where the Scene view is looking.
- **Selecting:** click in the Scene view or the Hierarchy; Cmd/Ctrl-click adds to the selection. Selected objects get an orange outline. Cameras and lights show as **icons** in the Scene view (a camera, a sun, a bulb, a cone...; lights in their own colour): click one to select it, even with a mesh behind it. **Icons** in the Scene view's toolbar hides them.
- **Camera preview:** select a camera and the Scene view shows what it sees in the bottom-right corner (switch it off with **Preview** in the toolbar).
- **Moving the Scene view:** drag to orbit; **Shift+drag** (or middle-drag) pans; scroll zooms; F frames the selection.
- **Dragging values:** drag a number field to change it. The pointer hides and stays still while you drag (the field lights up), so you never run out of screen, and when you let go it's exactly where you pressed. Position, rotation and scale rows are separate fields, so only the one you drag lights up. A plain click still types the value. Sliders work both ways: drag to slide, or click without dragging and the slider becomes a box to type the value in (Enter accepts, Esc cancels).
- **Adding files:** drag files or folders in from Finder: they're copied into the folder the Project panel is showing (or `Assets/`), keeping what's already there (a name that exists gets " 1" added). Models, images, sounds and scripts all work. Dropping a project folder, a `.geewiz` or a `.gwpkg` still opens or imports it.
- **Dragging doesn't select:** a row in the Hierarchy or Project panel is selected when you click and let go, not when you start dragging it, so you can drag things into the Inspector without losing what it shows.
- **Turning objects on and off:** the tickbox at the end of each Hierarchy row (undoable; with several selected, it sets them all).
- **Transform tools:** **W** move (drag an arrow or a plane square), **E** rotate (drag a ring), **R** scale (drag an axis, or the centre box for all three). **X** switches between global and local axes. Hold **Cmd/Ctrl** to snap (1 unit, 15°, 0.1). Each drag is one undo step, and with several objects selected, rotation turns them around their shared centre. The handles keep a constant on-screen size and draw on top of the scene.
- **Editing:** the Inspector edits the name, active state, transform and component fields, adds components, and removes them with the × on a component's header. The checkbox on a header turns a component off without removing it: a renderer isn't drawn, a light doesn't light, a camera isn't used, and a script doesn't run (scripts can set `Enabled` too). Labels sit in a column on the left, with the fields lined up to their right. **Cmd+D** duplicates, **Cmd+Backspace** deletes, **F** frames the selection, and double-clicking in the Hierarchy frames too. Everything is undoable.
- **Parenting:** drag an object onto another in the Hierarchy to make it a child; it keeps its place in the world. Drop between rows to reorder (a line shows where), or on empty space to move it to the top level. Dragging a selected object moves the whole selection.
- **Right-click an object** in the Hierarchy for Create Empty Child, Duplicate, Delete, Unparent and Frame. **Edit > Select All** (Cmd+A) selects everything.
- **Saving:** scenes are `.scene` files: indented JSON with entities nested as in the Hierarchy, so they read, diff and merge reasonably in git. **Cmd+S** saves the scene (new scenes go in `Assets/Scenes/`) and, for a `.geewiz` project, packs the project. Switching scenes or projects, or quitting, saves first.
- **Opening:** a project opens `Assets/Scenes/Main.scene`, or else its first scene. **File > New Scene** (Cmd+N) starts another, and double-clicking a `.scene` in the Project panel opens it.
### Keeping what you changed in Play mode

Play runs on a copy of the scene and Stop throws it away, so tuning a value while the game runs normally means writing it down and typing it in again. Instead, while playing:

- **Right-click a component's title > Keep *Component* After Stop** gives the scene you are editing that component's current values. **Right-click the Transform's title > Keep Transform After Stop** does the same for position, rotation and scale, and **Keep Everything on This Object After Stop** takes the name, whether it is on, the transform and every component.
- The values are in the scene when you stop (marked as changed, so it asks to save), and **one undo step** takes them back. A component you added while playing is added too.
- It only works for objects that were in the scene before Play: one made while playing, or after the game goes to another scene, has nothing to be kept in, and the Console says so.

### Finding what uses what

- **Select a file in the Project panel and open Used By** (closed until you open it, and it reads nothing while closed) to see every file that refers to it, with a count; click one to go to it. Images, models, sounds, shaders and prefabs are found by path in scenes, prefabs, shaders, layouts, presets and scripts (a script that writes just `"Boom.wav"` counts too). A scene is found by name from Scene Links and `Game.LoadScene("Name")`; a script from the scenes that add it. "Nothing in the project refers to it" is the answer you were after.
- **Assets > Find Unused Assets** lists, in the Console, every image, model, sound, shader and prefab nothing refers to. Scenes and scripts are left out (they are started by hand or by the game), and a script that builds a name at run time, or a model's texture found by name, can't be seen, so treat the list as a short list to check.

### 3D models

- **FBX, OBJ, glTF and GLB files** in `Assets/` are read straight into the editor: meshes with normals and texture coordinates, the file's tree of parts with their positions, rotations and scales, and material colours. Everything's converted to metres and Y up using the file's own settings.
- **Placing one:** drag it from the Project panel into the Hierarchy or Scene view (or double-click it, or **Place in Scene** in the Inspector). A single-mesh model becomes one object; a model with parts becomes an object per part, arranged as in the file, each in its material's colour.
- **On any MeshRenderer:** drag a model onto its **Model** slot to draw it instead of the shape; the **Part** dropdown picks one part of it. × goes back to the shape.
- **The Project panel's Inspector** shows a model's triangles, size and parts, and (for a rigged one) its bones and animations.
- **Textures come along:** a model's colour image is found and put in its renderers' **Texture** slot. Models often name their image with a path from the artist's computer; Geewiz looks next to the model, then anywhere in `Assets/` by file name, then for a variant of it (`Texture_01.png` → `Texture_01_A.png`, as in asset packs). Images packed inside a .glb work too. Put the pack's images anywhere in `Assets/`.
- **Rigged and animated models** (glTF, GLB and FBX with a skeleton and animations) are placed as one object with an **Animator** (see Animation). The Project panel's Inspector lists a model's bones and animations.

### Scene kinds and loading

- **Each scene has a kind** (**Window > Scene Settings**; the Hierarchy shows it next to the scene's name):
  - **World:** gameplay.
  - **Menu:** the mouse is free and shown when it starts.
  - **Loading:** shown while another scene loads in the background. Its scripts and UI keep running (`Game.LoadProgress` is how far along it is) and it can show a progress bar. It stays at least **Show at least** seconds, carries on **Automatically** or **When a key is pressed**, and fades to black and back.
- **Going to another scene:** a **Scene Link** component, with the target scene (and an optional loading screen) picked from the project's scenes. It goes **when the scene starts** (after a delay: splash screens), **when a button on the same object is clicked** (menus), **when something enters a trigger on it** (level exits), or **when a script calls `Go()`**.
- **From scripts:** `Game.LoadScene("Level 2")`, or `Game.LoadScene("Level 2", via: "Loading")`. Also `Game.CurrentScene`, `Game.IsLoading`, `Game.LoadProgress`, `Game.Continue()` (for "press a key" screens) and `Game.Quit()` (stops Play mode in the editor).
- **Preloading:** while a scene plays, the scenes it links to (and their loading screens) are read in the background, with their models, so changing scene is quick; a loading scene loads its target the same way.
- **In the editor,** the Hierarchy and Scene view follow the game from scene to scene; Stop goes back to the scene you were editing.
- The samples' **Title** menu goes to the Physics Playground or Golden Hour through the **Loading** scene.
- **Menu buttons** can also go to a scene straight from the Inspector: a **UIButton**'s **Scene Target** (and **Loading Scene**, to show a loading screen while it loads) next to **Menu Target** (show another menu) and **Transition Id** (ask a loading screen for a named route). Scenes a button goes to are preloaded like links.

### Scene & menu flow

**Window > Scene & Menu Flow** draws how the game gets from place to place, and lets you change it by joining things up.

- **What's in it:** **Game Start** (where play begins), every scene (green menus, blue game scenes, amber loading screens), and each scene's **menus** as their own nodes with a port for every button. Curves show what leads where: scene links (labelled "on start", "on click via Loading", and so on), a button showing a menu, a button going to a scene or asking a loading screen for a route, a loading screen's routes. A dashed amber curve goes through a loading screen; a dashed red one goes to a scene that doesn't exist (shown as a red "NO SUCH SCENE" node).
- **Join things by dragging** from a dot on the right of a node to the dot on the left of another, from either end. While you drag, the places it can end light up and a refused one says why. What it does depends on the dots: **Game Start** to a scene sets the game's first scene; a scene's **go to** makes a Scene Link (starting as "on start": change it in the Inspector); a menu button to a menu shows it, to a scene loads it, to a loading screen makes a fresh route; a loading screen's **then load** or **route** dot to a scene says where it goes. Drop a link on empty space for a menu to make a new scene (or menu) right there and join it.
- **Select and change:** click a node or a link and the **Inspector** shows it: a scene's kind, Open Scene, Set as Game Start, what reaches it and what it goes to, its menus and routes; a menu's name (buttons that show it follow a rename), whether it shows at start, its buttons (rename, remove, add); a link's trigger, delay and loading screen. **Delete** removes a selected link (it undoes what made it: the Scene Link component, the button's target, the route). With nothing selected the Inspector shows the first scene and the **problems**: no first scene, scenes the game never reaches, links to scenes that don't exist, loading screens with nowhere to go.
- **Right-click** for what fits: new scenes on empty space; Open Scene, Set as Game Start, Add Menu or Add Route on a scene; Add Button on a menu; Delete Link on a link. Double-click a node to open its scene.
- **Moving around:** the wheel only zooms, around the pointer (the panel never scrolls and sideways scrolling is ignored); **dragging on empty space moves the view** (the **Grab** tool, the default), and the **Select** button next to it in the corner switches that drag to a selection box (Shift adds; hold Space to move the view meanwhile); middle or right drag also pans in either tool; **F** or **Frame All** shows everything; drag nodes to arrange them (they snap to the grid; hold Option to move freely). A small map in the corner shows where you are; click it to jump. **Auto Layout** arranges the nodes left to right by how the game gets to them. Where you put nodes is kept in `ProjectSettings/SceneFlow.json` and nodes never move by themselves.
- **Safe to use with scenes open:** the scene open in the editor is changed in memory (and marked unsaved, like any edit); other scenes are changed in their files.

- **The runtime model is in `Geewiz.Runtime`** (namespace `Geewiz`: `Scene`, `Entity`, `Transform`, `MeshRenderer`, `Camera`, `Light`, `Primitives`, `SceneFile`). Editor code changes scenes through `Editor.Scenes` (`IScenes`) so edits are undoable.

## Input

Scripts ask for **actions** by name, not for keys, so the same code works with keyboard, mouse and gamepad:

```csharp
var move = Input.Vector("Move");            // WASD, arrow keys or the left stick; at most 1 long
if (Input.Pressed("Jump")) Jump();          // Space or the gamepad's A button
if (Input.Down("Fire")) Shoot();            // left mouse button or the right trigger
var zoom = Input.Axis("Zoom");              // −1..1, for an action you add
```

- **Setting up actions:** **Edit > Project Settings… > Input** lists them, and they're saved in `ProjectSettings/Input.json`. Each action has a name, a type and any number of bindings:
  - **Button**: pressed, held or released.
  - **Axis**: −1..1.
  - **Vector**: a direction.
- **Every project starts with these actions:** Move, Look, Jump, Fire, Interact and Pause.
- **Bindings:**
  - **A key or gamepad button:** click it, then press the new key or button.
  - **Two keys** for an axis (− and +), or **four** for a vector (up, down, left, right).
  - **An analog control:** a gamepad stick or trigger, mouse movement or the scroll wheel.
  - When several bindings are active, the strongest wins.
- **Gamepads:** every connected gamepad is read (buttons, d-pad, triggers and sticks). Project Settings lists the ones plugged in and has a **Stick dead zone** (how far a stick must move before it counts; saved in `Input.json`). More in [Gamepads](#gamepads).
- **Raw input still works:**
  - `Input.Down(Key.Space)`, `Input.MouseDown(0)`, `Input.MousePosition`, `Input.MouseDelta` and `Input.Scroll`.
  - `Input.Raw("Gamepad Left Trigger")` for any control by name.
  - `Input.Horizontal` / `Input.Vertical` follow the Move action.
- **Mistakes:** asking for an action that doesn't exist logs a warning once, listing the actions the project has.

### Gamepads

```csharp
var move = Input.Vector("Move", player: 1);       // only the second gamepad (slots 0, 1, 2…); -1, the default, is everything
if (Input.Pressed("Jump", player: 0)) Jump();
if (Gamepad.DisconnectedThisFrame.Count > 0) ShowPause("Reconnect a controller");
Log(Input.Prompt("Jump"));                        // "Space", or "A" / "Cross" / "B" if the player is on a gamepad
Gamepad.Rumble(low: 0.6f, high: 0.2f, seconds: 0.3f);
```

- **Several gamepads:** `Gamepad.Count`, `Gamepad.IsConnected(slot)`, `Gamepad.Name(slot)` and `Gamepad.Kind(slot)` (Xbox, PlayStation, Nintendo or Generic, guessed from the name). A gamepad keeps its slot while it's plugged in, so a player keeps their pad when another is pulled out. `Gamepad.ConnectedThisFrame` and `DisconnectedThisFrame` list the slots that changed.
- **Local multiplayer:** give any action query a `player` (a slot) to read only that gamepad; with none, the keyboard, mouse and every gamepad all count. Players never read the keyboard.
- **Button prompts:** `Input.LastDevice` says whether the player last touched the keyboard and mouse or a gamepad. `Input.Prompt("Jump")` gives the name of the control to press on that device, labelled for the kind of gamepad (`Gamepad.Label` does one control). Empty if the action has nothing bound there.
- **Rumble:** `Gamepad.Rumble(low, high, seconds, player)` (the heavy and light motors, 0..1) and `Gamepad.StopRumble()`. Scripts can use it now, but the editor's input backend (GLFW) can't shake a gamepad, so nothing moves yet; it will once the backend can.

#### Using menus with a gamepad

While a menu (a `UIMenu`) is showing, the D-pad or left stick (or the arrow keys) moves a white ring between the buttons, sliders and toggles on screen, to the nearest one that way. **A** or **Enter** presses it (a button does what a click does; a toggle switches), **left / right** nudge a slider, **Tab** goes to the next, and **B** or **Escape** shows the menu's **Back Menu** (set on the `UIMenu`). Holding a direction repeats it. The first press only shows the ring; moving the mouse hides it again.

- On a `UIMenu`, **Navigable** (on by default) turns this off for menus that are really a HUD. With no navigable menu showing, nothing moves, so a HUD never steals the left stick from your `Move` action.
- `UINavigation.Focus(button)` picks where the ring starts, and `UINavigation.Focused` says where it is.
- Try it: play the sample project's **Title** scene and press the arrow keys, or plug in a gamepad.

### The mouse

Like Unity's, with positions in game pixels from the top-left of the game (the Game view's image, at any size or aspect):

```csharp
var ray = Camera.Main.ScreenPointToRay(Input.MousePosition);
if (Input.MousePressed(0) && Physics.Raycast(ray, out var hit)) Log($"Clicked {hit.Entity.Name} at {hit.Point}");

void OnMouseClick() => Log("Clicked me");   // on a script on an object with a collider
```

- **Buttons:** `Input.MouseDown(b)` (held), `Input.MousePressed(b)` and `Input.MouseReleased(b)` (this frame); 0 left, 1 right, 2 middle.
- **Where:** `Input.MousePosition`, `Input.MouseDelta` (right and up are positive), `Input.Scroll`, and `Input.MouseOverGame` (false when the mouse is elsewhere in the editor). `Screen.Width` / `Screen.Height` are the game's size.
- **Rays and points:** `Camera.Main` (the first active camera), `ScreenPointToRay`, `ViewportPointToRay` (0..1 across and down), `ScreenToWorldPoint(point, distance)` and `WorldToScreenPoint(world)` (its Z is the distance in front of the camera; negative is behind). `Physics.Raycast(ray, out hit)` takes a ray, and `Physics.MouseRaycast(out hit)` is the object under the mouse.
- **Events** on scripts of objects with colliders: `OnMouseEnter`, `OnMouseOver` (every frame), `OnMouseExit`, `OnMouseDown`, `OnMouseDrag` (every frame while held), `OnMouseUp`, and `OnMouseUpAsButton` / `OnMouseClick` (released over the same object). Game UI under the mouse blocks them.
- **The cursor:** `Cursor.Visible = false` hides it over the game; `Cursor.Locked = true` hides it and holds it still for mouse-look (`Input.MouseDelta` keeps working). **Escape** lets go while playing in the editor, and Stop always gives it back.
- The sample's **Physics Playground** camera has a `Poker` script: click a crate to knock it, hold the right button to look around.

- **The views switch for you:** Play brings the Game view forward, and Stop goes back to the Scene view. While playing, keys without Cmd/Ctrl go to the game.

## Game UI

UI is drawn over the game in the Game view. Build it from objects:

- **Canvas:** the root, made with **GameObject > UI > Canvas**. Its UI elements go on its children.
  - With **Scale With Screen**, sizes are pixels at a reference height (1080), so the UI looks the same at any resolution. **Constant Pixel Size** keeps screen pixels instead.
  - Several canvases draw in their **Order**.
- **Elements** (GameObject > UI, or Add Component):

  | Element | What it is |
  |---|---|
  | **Panel** | A rounded, coloured rectangle with an optional border. |
  | **Text** | Aligned and wrapped. Scripts set its `Text`. |
  | **Button** | Hover and pressed colours. |
  | **Slider** | Drag it; switch off **Interactable** to use it as a health or progress bar. |
  | **Toggle** | An on/off box with a label. |
- **Layout:** each element has an **Anchor**: a corner, an edge's middle, the centre, or **Stretch** (fill the parent, minus a **Margin**). It also has an **Offset** (right and down are positive) and a **Size**. Children are laid out inside their parent element.
- **In the Inspector:**
  - **Layout drawing:** every element shows its parent as a box with a dot at each corner, edge middle and the centre, the element in it (its siblings and children faint), a line from its anchor to where it holds on (the offset), and a line of words, e.g. "Top right. At 1920 × 1080: x 1800, y 20, 100 × 50 px". **Click a dot** to anchor there (it snaps to the point; **Shift+click** keeps it where it is on screen). **Fit** switches between **Anchored** (Offset and Size) and **Stretch** (just the Margin). Anchor changes are one undo step. An element not under a Canvas is flagged, since the game won't draw it.
  - **Text alignment** is a 3×3 grid (click a square) instead of two dropdowns.
  - **On Click** (Button): a **Target** slot and a **Method** list of what the target's scripts offer (methods with no parameters or one `UIButton`; engine callbacks like `Update` are left out), with a warning when the saved method isn't there.
  - **Canvas:** the scale mode as segments, with Reference Height only when scaling with the screen. How elements look is shown by the Game view itself.
- **Scripts:**
  - **Reading the UI:** `Get<UIButton>().Clicked`, `Get<UISlider>().Value` / `.Changed`, `Get<UIToggle>().IsOn` / `.Changed`. Each of these is true for the frame after it happens.
  - **Changing the UI:** `Get<UIText>().Text = $"Score: {score}"`.
  - **Calling a method:** a button can call a method on another object's scripts. Set its **Target** and **Method** in the Inspector.
  - **Ignoring UI clicks:** `Input.PointerOverUI` tells the game a click is for the UI.
- **The mouse** works the UI while playing. Selected UI elements get an orange outline in the Game view.
- The sample's **Physics Playground** has a HUD: help text, a bonk counter, a **Reset Player** button, a **Gravity** slider and a **Slow motion** toggle, all run by the `Hud` script.

## Sky, ambient light and fog

Each scene has its own environment, edited in **Window > Environment** and saved with the scene:

- **Sky:**
  - A **gradient** (top, horizon and ground colours, plus how sharp the horizon is), or a flat colour.
  - **Suns and moons:** each directional light shows as a disc where its light comes from (up to four). How it looks is in the light's Inspector under **In Sky**: on or off, size (degrees across; the real sun is 0.53), surface tint and brightness, limb darkening (a darker edge), and a glow (flare) with its size, falloff, tint and strength. Clouds pass in front.
  - **Volumetric clouds** (the **Clouds** section): a 3D layer of cloud, lit by the main light (gold at sunset), with silver linings towards the sun and grey undersides. Coverage, density, base height, thickness, size, wispy detail and wind (they drift); their **shadows** sweep across the scene. Sky resolution and cloud quality are in **Edit > Project Settings > Graphics** (the sky is worked out at a quarter of the view's resolution by default and smoothly stretched; suns and moons stay sharp). The **Cloudy Day** and **Overcast** presets use them.
  - A **physical** sky, like HDRP's: sunlight scattering through the layers of a planet's atmosphere, worked out per pixel.
    - **Air** scatters blue light: the blue sky, and red sunsets as the light crosses more of it. **Haze** (dust and droplets) makes the bright glow around the sun and pale horizons. **Ozone** absorbs orange light, which keeps twilight skies blue and purple. Each has a density and how quickly it thins with height.
    - The **planet** is round (its radius and the atmosphere's thickness are settings), so the sun sets behind it: the sky and light fade through golden hour into twilight, then a faint **night sky** glow.
    - **Atmospheric refraction** lifts the sun near the horizon (about half a degree, so it's still visible just after it has set) and flattens its disc.
    - The same sums colour the **main light** (white overhead, gold then red low down) and the **ambient light**, so the whole scene changes with the sun. **Exposure** sets the sky's brightness.
  - Cameras show the sky, unless their **Clear** is set to Color, in which case they use their Background colour.
  - The Scene view shows it too; turn it off with **Effects** in its toolbar.
- **Sun position:** turn on **Sun From Time Of Day** and the main directional light points from where the sun is at a **Time Of Day** (hours, 12 is noon), **Latitude**, **Day Of Year** and **North Heading**. The panel says when it's golden hour. Scripts can animate `Scene.Environment.TimeOfDay` while playing; the sample's `DayCycle` script does (hold T to fast-forward).
- **Ambient light** fills shadows. It can come from the sky (surfaces facing up take the sky's colour, facing down the ground's) or be one colour, with an intensity.
- **Fog:**
  - Linear (between a start and end distance), Exponential or Exponential Squared, by density.
  - **Atmosphere** fog (with the physical sky) is aerial perspective: the air dims blue first, so distant things turn hazy blue, and the haze is warmer looking towards the sun. **Atmosphere Fog Scale** makes the air thicker than real (real air only shows over kilometres).
  - By default its colour matches the sky's horizon, so distant things fade into the sky.
  - Every shader gets fog automatically: solid and see-through surfaces fade into it, glows fade out, and multiply tints fade away.
- **Presets:** Day, Sunset, Physical Day, Golden Hour, Cloudy Day, Night and Overcast. They're undoable.
- The sample's **Lights** scene uses a night sky with fog; **Golden Hour** uses the physical sky at sunset, with `DayCycle` moving the sun while playing.

## Post-processing and volumes

A Volume's Inspector has plots under Depth Of Field (where it is sharp) and Volumetric Fog (how it builds with distance), and a closed **Preview** section with a test card (greys and colours) run through its ticked effects; Automatic exposure's limits are one two-handle slider. The Camera's Inspector says what lens its field of view is like, and warns about clip planes that hide everything or lose depth precision.

Frames can be drawn the way HDRP draws them: as **light** (HDR, brighter than white allowed), then finished into the picture by a stack of effects. A **Volume** component turns effects on (**GameObject > Volume**):

- **Global** volumes apply everywhere. **Box** volumes apply while the camera is inside their box (shown when selected), fading in over the **Blend Distance** outside it: walk into a cave and the picture cools and darkens.
- **Priority** decides which volume wins where several apply; **Weight** fades one in and out (animate it from a script or a tween).
- Each effect has a tick box; only ticked effects count, so one volume can set just the bloom and leave the rest to another:

  | Effect | What it does |
  |---|---|
  | **Exposure** | Brighter or darker in stops, fixed, or **Automatic**: adapting to the view over time like an eye, between a minimum and maximum. |
  | **Tonemapping** | How bright light is squeezed into the screen: **None** (clips), **Neutral**, or **ACES** (filmic: rich contrast, highlights fade to white). |
  | **Bloom** | A soft glow around bright things: lights, the sun, emissive surfaces, sharp highlights. Intensity, threshold, scatter, tint. |
  | **Color Adjustments** | Post exposure, contrast, saturation and a colour filter. |
  | **White Balance** | Temperature (cool to warm) and tint (green to magenta). |
  | **Vignette** | Darker corners: intensity, smoothness, colour. |
  | **Film Grain** | Animated noise. |
  | **Ambient Occlusion** | Darkens creases, corners and where things meet (screen-space, from the solid surfaces the camera sees). |
  | **Screen Space Reflections** | Polished surfaces (PBR smoothness above 0.7) reflect what's on screen: a glossy floor shows the car standing on it. Intensity and maximum distance. See Reflections below. |
- **Anti-aliasing** is on the Camera: **FXAA** smooths jagged edges.
- **Scenes without volumes look exactly as before** and skip the extra passes. With a tonemapper on, a physical sky hands over its light itself (so the sun and bright clouds bloom) and the tonemapper shapes sky and scene together.
- The Scene view shows volumes too (from where its camera is); its **Effects** toggle turns them off with the sky and fog. Grids, gizmos and icons are drawn after, untouched.
- The sample's **HDRP Showcase** scene has rows of plastic and metal spheres from rough to mirror-smooth, a neon bar and a hot sphere that bloom, a chrome ball, the textured car, and a global volume with ACES, bloom, ambient occlusion and a vignette.
- **Not yet:** depth of field, motion blur, volumetric fog and decals.

### Reflections

Shiny (PBR) surfaces reflect their surroundings in three layers, each filling in where the one before has no answer:

1. **The sky.** The sky, clouds and sun are captured into a small cube map (refreshed four times a second, so moving suns and drifting clouds show), and surfaces reflect it: smooth ones sharply, rough ones as a blur of it.
2. **Reflection probes.** A **Reflection Probe** (GameObject > Light > Reflection Probe) captures the scene and sky around itself into a cube map. Shiny objects inside its box reflect it instead of the open sky, fading in over the **Blend Distance** at the box's edge. Put one in each room: a chrome ball in a room shows its walls, not the sky outside.
   - **Box Projection** treats the box as the room's walls, so reflections line up with them (off: as if everything were far away: outdoors).
   - **Resolution** (64, 128, 256), **Intensity**, and **Refresh**: **Once** (and again if you move it), **Timed** (every few seconds) or **Every Frame**. At most 2 probes are captured per frame, and 8 are used per scene.
   - Probes capture the scene as light with this frame's shadows, but don't reflect each other. Select one to see its box (and the fading edge inside it).
   - **In the Inspector:** a **plan** of the box from above and from the side (the whole box faint, the full-strength core inside it stronger, other probes' boxes thin) with every shiny object near it as a dot: green reflects it fully, amber is fading at the edge, grey is outside, and a line says how many of each. It warns when no shiny object is in reach and when the blend is wider than half the box. **Reflections** is "As if far away" or "Lined up with the box"; **Resolution** and **Refresh** are choices, with the video memory a probe takes. Open **What It Sees** for the six views the probe captures (left, front, right, back, up, down), drawn by the real renderer from its position and redrawn about once a second (or at once if you move it); it takes no part in the real scene's reflection captures.
3. **Screen-space reflections** (a Volume effect). Polished surfaces trace what's on screen, so a glossy floor shows what stands on it, where the screen has the answer: off-screen and hidden things fall back to the probe and sky. They read last frame's picture (so they trail a frame when the camera moves fast) and fade near the screen's edges.

- The sample's **Mirror Room** scene has coloured walls, a glossy floor and a chrome ball, with a probe in the room: remove the probe and the ball reflects the sky instead. **HDRP Showcase** has a polished floor with screen-space reflections.
- Custom shaders get the same reflections from `PBR(...)` or `SkyReflection(direction, roughness)`.

### Volumetric fog

Add **Volumetric Fog** to a Volume to make the air itself visible: light scattering through haze, with the sun's light falling in shafts between objects that cast shadows, and glowing halos around point and spot lights. It's different from the environment's fog (Window > Environment), which fades surfaces into a colour: this one is lit.

- **Density** is how thick the air is (0.01 a light haze, 0.05 fog, 0.1 thick). **Max Distance** is how far from the camera it reaches. **Base Height** and **Height Falloff** make it settle low, like mist in a valley (falloff 0: the same at every height).
- **Anisotropy** is how light bends as it scatters: above 0, looking towards a light glows (0.6 is typical, the way real haze looks); below 0 it glows when the light is behind you. **Intensity** brightens it, **Ambient** is how much the sky's light lights fog that's out of the sun, and **Tint** colours it.
- **What lights it:** the sun lights haze from every side, most strongly when you look towards it; the sky's ambient light and each point, spot, area and mesh light add theirs (a spot light shows as a visible cone, brighter the narrower it is; the others as glows). Brighter lights make brighter fog: against a sunlit haze, raise a spot's Intensity (a default spot of 3 shows as a faint cone; 10 or more is a clear beam).
- **The sun's shadows make the shafts:** the main directional light needs Shadows on, and objects need Cast Shadows. Tall objects with gaps (colonnades, windows, tree trunks) make the best shafts. With shadows off, the sun lights the haze evenly. **Local Lights** lets point, spot, area and mesh lights light the fog (without shadows: up to eight, the same as surfaces).
- **How it's drawn:** at half resolution, by stepping along each pixel's ray from the camera to the first surface (or Max Distance) and adding up the light scattered towards you; the result goes over the frame's light before bloom and exposure, so bright shafts bloom. **Edit > Project Settings > Graphics > Volumetric fog quality** sets the steps per ray (24, 40 or 64): more is smoother, and costs more. Terrain hides what's behind it from the fog like other solid objects.
- Local Volumes work too: a Box Volume with fog is a foggy room or a patch of marsh the camera walks into, fading in at its edge. The sample's **Fog Demo** scene has a wall of piers with a low sun behind it, and lanterns.
- Not here yet: fog that moves (wind, drifting banks), fog volumes that light only part of the scene, and shadows from point and spot lights in the fog.

### Depth of field

Add **Depth Of Field** to a Volume to blur what's nearer or farther than the focus, like a camera lens: a portrait with a soft background, or a close-up where only one thing is sharp.

- **Focus Distance** is where things are sharpest, in metres from the camera. **Focus Range** is how much depth around it stays sharp (small is shallow and cinematic). **Blur Size** is how blurry the most out-of-focus things get, as a share of the picture's height (0.02 soft, 0.05 very blurry).
- Both nearer and farther things blur, and the sky counts as far away. A blurred foreground spreads over what's behind it, but a sharp foreground doesn't smear: each pixel gathers neighbours in a disc as wide as its own blur, skipping sharper ones in front.
- **Pull focus from a script:** the settings are on the Volume component, so `Find("Global Volume").Get<Volume>().DepthOfField.FocusDistance = Vector3.Distance(Camera.Main.Entity.Transform.WorldPosition(), target.Transform.WorldPosition());` follows a target.
- It's applied before bloom and exposure (and after volumetric fog, so distant haze blurs too). The sample's **Depth Of Field Demo** has rows of coloured balls with the focus on the middle ones.
- Not here yet: bokeh shapes, separate near and far blur settings, and motion blur.

## Far from the centre

A float holds about seven digits, so a camera a million metres from the world's centre cannot place things to better than centimetres, and a view matrix that carries its position makes every vertex wobble. The renderer avoids that: each frame is drawn **relative to a render origin** (the camera's position snapped to a 256 m grid, so it holds still while you move).

- **Meshes, particles and shadows** are drawn from that origin, with the view built from the camera's own rotation and its exact position (`Camera.EyeView()`, `SceneView.From(...)`), so a cube 8,000 km out sits as steadily as one at the centre.
- **Lighting is done relative to it too:** local lights, probes, the camera and the cascaded shadow maps are given relative to the origin, so spotlight edges, shadows and specular highlights stay clean instead of streaking.
- **Surface shaders are unchanged:** `WorldPosition` is still the real world position (the origin added back), so world-space patterns keep working. At extreme distances it is only as exact as a float can be, so for tiling or noise far from the centre, prefer `LocalPosition` or `UV`.
- Not yet relative: screen-space reflections, volumetric fog, clouds and the sky's cloud noise (they still use absolute positions: fine to a few hundred kilometres), and positions you keep in your own scripts, which are floats like every transform. Things that must be exact at planetary scale need the Universe's double-precision positions (see `docs/universe-plan.md`).

## Lights and shadows

- **Kinds of light:**
  - **Directional** lights shine everywhere from one direction, like the sun. **A scene can have several** (a sun and a moon, a coloured fill): the first active one in the scene is the **main** light, which casts the shadows, gets the physical sky's tint and lights the fog; the next **three** add their light and colour from their own directions, without shadows and without the sky's tint (any more are left out). Each light's Inspector says which it is. Their highlights show on shiny surfaces too, and they light everything the main light does (built-in shaders, PBR, terrain).
  - **Point** lights shine all around and fade out by their **Range**.
  - **Spot** lights shine in a cone, **Spot Angle** wide.
  - **Area** lights shine from a rectangle (**Area Size**), from its front (−Z) side only: windows, panels, light boxes.
  - **Mesh** lights shine from their object's shape (and scale): put one on a glowing sphere, tube or box. **GameObject > Light > Glowing Sphere** makes one.
  - Up to 8 point, spot, area and mesh lights light the scene at once. Create them from **GameObject > Light** or the Hierarchy's Create… list.
- **Shadows:** every kind of light can cast them. Each light's Inspector has:
  - **Shadows:** None, Hard or Soft. Soft shadows from point, spot, area and mesh lights soften with the light's size (**Radius**, **Area Size** or its shape), sharp near the object and blurrier farther away. **Shadow Blur** scales how soft they are (1 is as large as the light; 0 is crisp; up to 6). The blur uses samples spread evenly over a disc and turned differently at each pixel, so a big area light gives one smooth soft shadow, not a row of copies; **Soft shadow quality** in Project Settings > Graphics sets how many (16, 28 or 48), and a higher **Shadow Resolution** on the light sharpens the shadow's start.
  - **Strength**
  - **Resolution:** 512 to 4096.
  - **Distance** (directional): how far from the camera shadows are drawn.
  - **Bias:** raise it if surfaces get stripes, lower it if shadows float away from objects.
  - Up to 4 point, spot, area and mesh lights cast shadows at once; the Inspector says when one doesn't.
- **Shadow detail by distance** (**Edit > Project Settings > Graphics**, saved in `ProjectSettings/Graphics.json`):
  - The main light's shadow is split into 1 to 4 **cascades**. Each has the same pixels, so near ones cover a little ground in sharp detail and far ones cover more. The **splits** set where each ends, as a percentage of the shadow distance (Unity's defaults: 6.7%, 20%, 46.7%).
  - **Blend between cascades** fades each one into the next so there's no line where detail changes, and **Fade out at the end** fades shadows away instead of stopping at the shadow distance.
  - Cascades are fitted to what the camera sees and keep their size as it turns, so edges don't shimmer. Objects outside a cascade aren't drawn into it.
  - **Soft shadow quality:** 2×2, 4×4 or 6×6 samples. Far cascades always use 2×2, where the difference can't be seen. The same setting picks how many samples point, spot, area and mesh lights' soft shadows take.
  - **Point, spot, area and mesh lights** farther than **Lower detail beyond** get half-size shadow maps, and a quarter beyond twice that.
- **Per object:** each MeshRenderer has **Cast Shadows** and **Receive Shadows**. See-through shaders (transparent, additive, multiply) don't cast shadows.
- **In shaders:** `Lit()` includes every light and the shadows, so all the built-in shaders get them. Custom shaders can also use:
  - `Shadow`: 1 lit, 0 shadowed.
  - `OtherLights()`: the light falling from point and spot lights.
  - `OtherSuns()`: the light falling from the scene's extra directional lights (no shadows). `Lit()` and `PBR()` include them; add it yourself when you build lighting by hand from `Diffuse()`.
  - `SunSpecular(smoothness)`: the highlights of every directional light, as a colour (`Specular()` is the main light's alone, shadowed, as a number).
  - `Diffuse()` and `Specular()`: these are shadowed.
- **Gizmos:** point lights show their range, spot lights their cone, and area lights their rectangle and which way it faces, when selected.
- The sample's **Lights** scene is a night scene: a dim moon with shadows, a campfire-coloured point light, a blue point light and a spot light.

## Prefabs

A prefab is a saved object (with its children and components) that you can place many times. Every copy follows the prefab, except for what that copy changed itself.

- **Make one:** drag an object from the Hierarchy onto a folder in the Project panel: a folder icon, a tree folder, or empty space in the icon view. It's saved as `Name.prefab`, and the object becomes its first copy.
- **Place copies:**
  - Drag a `.prefab` onto the Hierarchy: onto an object to make it a child, or onto empty space for the top level.
  - Drag it into the Scene view to place it where you point on the ground.
  - Select the `.prefab` and use **Place in Scene**.
  - From a script, `Spawn("Crate", position)` places a copy of `Crate.prefab` from anywhere in Assets.
- **Copies are blue** in the Hierarchy. The Inspector shows which prefab one comes from and how many changes it has, with these buttons:
  - **Select Prefab**
  - **Apply**: saves this copy's changes into the prefab, and every copy follows.
  - **Revert**: goes back to the prefab, keeping where the copy is placed.
  - **Unpack**: turns it into plain objects.
- **Overrides are automatic.** Any field a copy changes is overridden: it's drawn bold, and right-click reverts just that field. Everything else keeps following the prefab, including changes made while a scene was closed (each copy's overrides are saved with the scene).
- **A copy's own additions stay.** Components or child objects a copy adds, which the prefab doesn't have, are kept.
- **References inside a prefab work.** A script field pointing at another object in the same prefab points at that copy's own object.
- **Nested prefabs:** a prefab instance can be a child of another prefab. Its own link is preserved, so it can be applied, reverted and refreshed independently.
- **Prefab variants:** make a variant from an instance with `Prefabs.CreateVariant(instance, path)`. The variant file stores its base prefab plus only its overrides; base changes flow through unless the variant overrides that field.
- **Not yet:** editing a prefab on its own (edit a copy and Apply). Apply, Revert and Unpack aren't undoable.
- The sample's Physics Playground has five `Crate` copies and a "Heavy Crate" that overrides its name, size, colour and mass.

## Decals and baked lighting

- A `Decal` is a projected box with a texture, colour, opacity, size, angle fade and draw order. Use it for bullet marks, signs, leaks and surface detail without changing the receiving mesh.
- `LightmapAsset` stores baked-lighting textures and each renderer's UV scale/offset. A scene-level `BakedLighting` component selects the set and whether realtime lighting remains mixed on top.
- Lightmaps and decals are ordinary file/component data, so they survive scene copies, prefabs, builds and source control. Realtime sky, lights and shadows remain the default when no baked set is assigned.

## Localization

Localization tables are JSON files containing a default language and dictionaries by language code. `Localization.SetLanguage("mi")` switches immediately, with regional fallback (`fr-NZ` → `fr`), default-language fallback, missing-key fallback and named placeholders.

```csharp
Localization.Get("hud.score", ("score", 42));
Localization.SetLanguage("de");
```

Add `LocalizedText` beside a `UIText` and set its key to update that label automatically. `LanguageChanged`, `AvailableLanguages`, `Load`, `Use` and `Get` support custom menus and non-UI text.

## Physics

Physics runs in Play mode with [Jolt Physics](https://github.com/jrouwe/JoltPhysics) (through the JoltPhysicsSharp bindings, which bring their own native library for each platform):

| Component | What it does |
|---|---|
| `Rigidbody` | Moves under physics. Settings: mass, gravity on/off, drag, angular drag, freeze rotation, and kinematic (moved only by its transform, but still pushes other bodies). |
| `Collider` | The object's physical shape: pick a **Box**, **Sphere**, **Capsule** or **Cylinder** (capsules and cylinders stand along X, Y or Z). Each has a centre offset, friction, bounciness, and an Is Trigger switch. Changing the shape refits it to the mesh. Scenes from before the shapes were merged (BoxCollider, SphereCollider, CapsuleCollider) load as Colliders. |
| `Joint` | Joins the object to another (or to a point in the world). Kinds: **Fixed** (glued), **Hinge** (a door or wheel: angle limits and a motor), **Ball** (a shoulder, a chain link), **Slider** (a drawer: limits and a motor), **Spring** (rest length, bounciness, damping) and **Rope** (slack up to its length). Each has an anchor, a **Break Force**, and whether the joined objects collide. |

- **What moves:**
  - Objects with colliders but no Rigidbody are static scenery.
  - With a Rigidbody they move; several colliders on one object combine into one shape.
  - A Rigidbody with no collider still falls, but passes through things.
- **Primitives come with a matching collider.** Adding a collider to an object sizes it to wrap its mesh. Planes get a thin slab under the surface so fast objects don't slip through.
- **Selected objects show their colliders** as green wireframes in the Scene view (faint for triggers), and their joints in pink (anchor, axis, and a line to the other end).
- **Joints:** add a `Joint`, pick its kind, and set **Connected Body** (empty: pinned to the world). Both ends need colliders, and the moving ones Rigidbodies. A joint pulled harder than its Break Force comes apart, and scripts on either end hear `OnJointBreak(Joint joint)`; `CurrentForce` shows the pull. The Physics Playground has a wrecking ball on a rope, a motor-driven turnstile and a hinged door.
- **Joint limits and Jolt:** a hinge's or slider's lower and upper limit always include where it started (zero), so a limit of 10 to 90 degrees becomes 0 to 90. Spring and Rope lengths, motors and Break Force behave as before.
- **Scripts:**
  - `Get<Rigidbody>()` gives you `Velocity`, `AngularVelocity`, `AddForce`, `AddTorque`, `AddImpulse` and `AddVelocity`. Put continuous forces in `FixedUpdate`.
  - `Physics.Raycast(origin, direction, out var hit, maxDistance, ignore: Entity)` finds the first collider along a ray. `Physics.Gravity` changes gravity for this run.
  - More queries: `Physics.RaycastAll` (everything along a ray, nearest first), `Physics.SphereCast` (a ray with thickness), `Physics.OverlapSphere` and `Physics.OverlapBox` (what's inside a shape), and `Physics.IgnoreCollision(a, b)`.
  - More pushes: `AddForceAtPosition`, `AddImpulseAtPosition` (a hit on a corner spins it), `AddExplosionForce(force, center, radius, upwards)`, `MovePosition` / `MoveRotation`, plus `IsSleeping` and `WakeUp()`.
  - Throwing things: `Physics.LaunchVelocity(from, to, arcHeight)` aims at a spot, and `Physics.Trajectory(start, velocity)` gives points along the arc for aiming lines.
  - Setting `Position` or `Rotation` on a body teleports it.
- **Events:**
  - `OnHit(Collision hit)` runs when two objects start touching. It gives you `Other`, `Point`, `Normal` and `Speed`; `OnHitEnd` runs when they part.
  - Triggers don't block anything. They call `OnTriggerEnter` and `OnTriggerExit` on both objects' scripts.
- **Bounciness** is restitution: 0.5 bounces back at half the speed it hit. Two surfaces use the larger of their bounciness values, and the average of their friction.
- **Settings:** **Edit > Project Settings…** changes gravity, steps per second, catch-up steps per frame and solver iterations. They're saved to `ProjectSettings/Physics.json`.
- **Stopping restores everything.** Physics runs on Play mode's copy of the scene, so Stop puts every object back.
- The sample's **Physics Playground** scene has a stack of crates, a bouncy ball, a ramp, a trigger zone that turns green while something is inside, and a ball you roll with WASD and jump with Space.

### Layers

Every object is on one of 32 layers (0 is **Default**), chosen in the **Layer** row under its name in the Inspector. Layers decide two things:

- **What collides with what.** **Edit > Project Settings > Physics > Collisions** lists the named layers as a triangle of tick boxes: tick a pair for the layers to collide, untick it and they pass through each other, with no pushing, no `OnHit`, and no trigger events. Every pair collides until you say otherwise, and a layer can be unticked against itself (a crowd that doesn't jostle). A **character controller** is stopped only by the layers its own layer collides with.
- **What queries see.** `Physics.Raycast`, `MouseRaycast`, `RaycastAll`, `SphereCast`, `CapsuleCast`, `OverlapSphere`, `OverlapBox` and `OverlapCapsule` take a `layerMask:` that defaults to every layer.

Layers are named in the same panel (**Layers**: Add Layer, rename, ×); the names are for people and scripts, the objects stay on the number. In a script:

```csharp
var ground = Layers.Mask("Ground", "Wall");                       // a mask from names
if (Physics.Raycast(ray, out var hit, layerMask: ground)) { ... }
Layers.Name(3); Layers.Index("Enemy"); Layers.Bit(3); Layers.Contains(mask, 3);
```

The settings are in `ProjectSettings/Physics.json`, written to merge well: `"layerNames": { "1": "Player", "3": "Enemy" }` and `"noCollision": [[1, 4], [3, 3]]` (only the pairs that differ from the default are listed, in order). An object's layer is saved in the scene as `"layer"` only when it isn't Default, so existing scenes are unchanged. Layer 0 and unnamed layers always work; an object on a layer with no name shows as "Layer 9".

## Building a game

**File > Build and Run Game** (Cmd+B) builds and starts the game at once, showing what it prints in the Console (prefixed `game:`), so a build that won't start says why. **File > Build Game** builds only and shows the folder in Finder. With a project open (not in Play mode), either makes `Builds/<Project name>/` beside the project:

- `Engine/` is a copy of the engine, `Game/` is a copy of the project (without `Assets/Editor/`, `Builds/` and hidden files), and the launchers are `<name>.app` (macOS: double-click, no Terminal window; it looks for .NET in the usual places), `Play <name>.command` (macOS, Linux) and `Play <name>.bat` (Windows). Keep them beside `Engine/` and `Game/`. The folder can be moved or zipped; it's about 35 MB plus your assets.
- The game opens in a window showing only the game, fills it, and starts at once: no menus, panels or toolbar. It starts in the scene you were editing when you built it (saved as `Game/ProjectSettings/Build.json`; delete that file to start in `Main.scene`). `Game.Quit()` closes the window.
- Scripts are compiled when the game starts, as in the editor. The machine that plays it needs the **.NET 10 runtime** (the launcher says so if it's missing); the engine is not packaged self-contained yet.
- **Speed:** a built game fills its window at the screen's full pixel count (3200 × 1800 on a 1600 × 900 window of a Retina screen), and cost follows the pixels drawn, so a heavy scene can run far slower than in the Game panel, which is smaller. Two settings in **Edit > Project Settings > Graphics > Resolution** deal with that. **Render scale** is the share of the window's pixels the game is drawn at (stretched to fit; also used by the Game view at Free Aspect). **Adapt in built games** (on by default) lets a built game draw fewer pixels, down to 40% of the window, while it can't keep 60 frames a second, and more again when there is room; the editor's Game view always uses the Render scale you set, so it shows what you chose. The Character Demo on an M1 laptop went from about 20 to about 58 frames a second this way (the main light's shadows and the surface shaders cost the most). Set `GEEWIZ_LOG_FPS=1` to print the frame rate, how much of each frame is the CPU's, the window size and every change of the adaptive scale.
- Building again replaces the previous build of the same name, but never a folder it didn't make.
- The player is the editor program run with `--player GAME_FOLDER`: it keeps its own settings (`Geewiz/Player` in your settings folder) and never saves a workspace or scenes.

## Audio

Sounds are WAV, OGG or MP3 files anywhere in `Assets/` (the Project panel shows them with a **SND** icon, a Play button and their length). They play through the computer's sound output (OpenAL), and run silent, with nothing else changing, where there isn't any. Set `GEEWIZ_NO_AUDIO=1` to turn sound off on purpose.

| Component | What it does |
|---|---|
| `AudioSource` | Plays a sound from the object. Drop a sound file on its **Clip** slot, then set the volume, pitch, **Loop**, **Play On Awake** and its mixer **Bus**. **Spatial** sounds come from where the object is: quieter with distance (full volume inside **Min Distance**, silent beyond **Max Distance**, **Natural**, **Linear** or **Custom** between: Custom is a curve you draw, from 0 at the source to the Max Distance) and panned left or right by where it is. A graph under the Rolloff choice shows how loud it is at each distance. Turn Spatial off for music and menu sounds, which play evenly in your ears. |
| `AudioListener` | Where sounds are heard from. Put it on the camera or the player. With none in the scene, the first active camera is used. |

- **In the Inspector:** the clip's **waveform** (one lane per channel; red where it hits the loudest level; shaded where it is silent at either end; a white line follows the playing position, also from a source playing in the game). **Click anywhere on it to listen from there**; hover shows the time. Under it: Play / Stop, length, sample rate, mono or stereo, one line of peak and average level in dB, and warnings: clipping, a long silence at the start (the sound seems to begin late) or end (a loop pauses), and a loop whose end doesn't meet its start (it will click). The same view shows when you select a sound file in the Project panel. **Volume** says what is actually heard when the bus or master changes it (or that a bus is muted), and **Pitch**, when it isn't 1, says what it does in words ("2× faster and 12 semitones higher: 3 s becomes 1.5 s"). A positional source says "The listener is 6 m away: heard at 50%", with a dot for the listener on the rolloff graph.
- **Selected sources** show rings in the Scene view for their Min and Max Distance, and every source and listener has a clickable speaker or ear icon. **GameObject > Audio > Audio Source** (or the Hierarchy's Create menu) adds one.
- **Positional sounds are played as mono**, because their direction comes from where they are; Spatial-off sounds keep stereo.
- **Pausing** the game pauses every sound; Stop silences them. Objects that are switched off or destroyed stop their sounds, and play again from the start if they play on awake.
- **The mixer:** **Edit > Project Settings > Audio** sets a master volume and the buses (Effects, Music, Ambient and Voice to begin with: rename, add, remove, mute). Every sound plays on a bus, and its volume is the sound's, times the bus's, times the master's. Saved in `ProjectSettings/Audio.json`.
- **Scripts:**
  - `Get<AudioSource>()` gives you `Play()`, `Stop()`, `Pause()`, `UnPause()`, `PlayOneShot("Assets/Sounds/Hit.wav", volumeScale)`, `IsPlaying` and `Time` (settable, to seek).
  - `Audio.PlayOneShot(clip, position, volume, bus, pitch)` plays a sound once without an object: from a place in the world, or with no position, evenly in your ears.
  - `Audio.PlayMusic(clip, fadeSeconds)` loops music on the Music bus and cross-fades from whatever was playing; `Audio.StopMusic(fadeSeconds)`. Music keeps playing through scene changes.
  - `Audio.Master`, `Audio.SetBusVolume("Music", 0.5f)`, `Audio.GetBusVolume(bus)` and `Audio.MuteBus(bus)` change the mix for the running game only; the project's settings stay as they were.
- The sample's **Audio Demo** scene has music, a humming beacon on your left and a pulsing one on your right. Walk with WASD, turn with Q and E, blip with Space, thump from ahead with X, and mute the music with M. Walk between the beacons to hear them pan.
- Sounds are decoded into memory when first used (and again if the file changes): fine for effects and short music. WAV can be 8, 16, 24 or 32-bit or float; anything past two channels keeps the first two.

## Animation

Rigged models move with an **`Animator`** component. A model's skeleton and animations are read from glTF/GLB files (skins, joint weights, translation/rotation/scale animations, linear, step and cubic-spline) and FBX files (skin clusters and their bind matrices, animation stacks and curves). Bones are the model's parts, and a clip finds its bones **by name**, so an animation from one file plays on another character with the same bone names (a clip from another file is written `File.glb#ClipName`). Skinning (four joints per vertex) happens on the CPU, so shadows, outlines, clicking and the Scene view's selection all follow the animation. A rigged model with no Animator shows in its bind pose.

- **Simple:** add an Animator beside a MeshRenderer showing the model, pick a **Clip**, and it loops (**Loop** off plays it once). **Speed** multiplies everything; **Play On Awake** off keeps the bind pose until a script calls `Play`.
- **A state machine:** give it a **Controller**, a `.animator` text file (**New Animator Controller** in the Project panel, or **New Controller** in the Inspector). Parameters are set by scripts; transitions between states look at them:

  ```
  animator Player
  param speed float
  param jump trigger            # a trigger is true until a transition that mentions it uses it up
  default Idle

  state Idle
    clip Idle
  state Move
    blend speed                 # a blend: the parameter picks a mix of clips, kept in step with each other
      0 Idle
      1 Walk
      4 Run
  state Jump
    clip Jump
    once                        # plays through once (loop is the default)
    event 0.5 Footstep          # a script method OnAnimationEvent(string name) hears it

  # Tried in the order written, so the more important ones come first.
  transition any -> Jump when jump fade 0.1
  transition Idle -> Move when speed > 0.1 fade 0.2
  transition Move -> Idle when speed <= 0.1
  transition Jump -> Idle exit 0.95        # leaves at 95% of its length
  ```

  Conditions use the same expressions as AI domain files (`and`, `or`, `not`, comparisons). A transition needs a `when`, an `exit` time, or both; `fade` is the blend time in seconds. A file with mistakes reports them with their lines in the Inspector.
- **From a script:** `Get<Animator>()` has `SetFloat`, `SetInteger`, `SetBool`, `SetTrigger`, `ResetTrigger` and the matching `Get`s, `Play(name)` (a state, or without a controller state of that name a clip), `CrossFade(name, seconds)`, `Stop()`, and `CurrentState`, `NormalizedTime`, `IsPlaying`, `IsTransitioning`.
- **Root motion:** with **Apply Root Motion** the object moves by the skeleton's root bone (a walk cycle that travels) and the bone stays put under it.
- **In the Inspector:** while editing, a **Preview** section poses the model at any moment of any clip (it isn't saved; **Stop Preview** puts it back), and the Scene view draws a selected object's bones. While playing, the current state with its progress, and every parameter to set by hand (a button for each trigger).
- **The sample** has an Animation Demo scene: a generated tentacle (`Assets/Models/Tentacle.glb`, four bones, three animations) driven by `Assets/Animation/Tentacle.animator` and `Assets/Scripts/Tentacle.cs` (hold Space to excite it, press C to curl it), beside one that loops a single clip.
- **Not yet:** layers and masks (an upper-body animation over a lower-body one), inverse kinematics, morph targets (blend shapes), retargeting between different bone names, GPU skinning (CPU skinning is fine for a few characters, not a crowd), and importing animation-only files as clips automatically.

## Profiler

**Window > Profiler** shows where each frame's time and memory went, for the editor and for the game running inside it (a built game measures itself the same way; `Profiler.Enabled = false` turns it off). It costs a few microseconds a frame, so it's always recording.

- **The chart** is the last 600 frames: grey is the whole frame (including waiting for the screen), the coloured bar its own work (green under 16.7 ms, yellow under 33 ms, red over), a purple tick marks a frame the garbage collector ran in (red for a full collection). Hover for a summary; click a frame to look at it; **Follow Latest** goes back to the newest. A hitch off the top is still a full-height red bar.
- **Hierarchy** shows the chosen frame as a tree: each name's **total** time, its **self** time (outside what it calls), how many **calls**, and the memory it **allocated**. **Flat** lists every name once, costliest by self time first. **Timeline** draws the frame left to right as bars, deeper ones inside the ones above, to hover over. **Filter** narrows both lists by name (parents stay so you can find where a match sits). Slow and allocating rows are tinted.
- **What is measured by itself:** the editor's frame (ImGui, each panel by name, the Scene and Game views), rendering (sun and local shadows, sky, outlines, particles, fog, depth of field, post-processing, reflection probes), and the game tick: scripts' Start, FixedUpdate, Update and LateUpdate (and **each script's methods**, as `Guard.Update`), physics (sync, joints, forces, simulate, write back, events), AI planners and navigation, animation, routines, tweens, particles, UI and audio.
- **Counters** (in the panel's Counters section): draw calls, triangles, managed memory, physics bodies, scripts running, how many samples the frame made, plus your own.
- **Pause on spike** stops recording at the first frame whose work takes longer than the number you set, and shows it: the way to catch a hitch you can't see happen. **Record** turns recording off and on; **Clear** empties the history.
- **Copy Report** copies the chosen frame as text (its time, the call tree, the counters) for a bug report. **Save** writes the frames to `Profiler/` in the project as a `.json` capture, and **Open capture...** loads one back (recording stops, so it can be looked at).
- **From a script:**

  ```csharp
  using (Profiler.Scope("Pathing")) { FindPaths(); }   // timed, with its allocations, inside whatever called it
  Profiler.Begin("Spawn"); ...; Profiler.End();        // the same, for code that doesn't nest neatly
  Profiler.Counter("Enemies", enemies.Count);          // a number to see beside each frame
  ```

  `Profiler.Frames` (the history), `Profiler.Latest`, and a frame's `Tree()`, `Flat()` and `ToReport()` are there for your own tools.
- **Not measured:** the graphics card's own time (the panel shows the CPU's side of drawing, and the gap to the whole frame is waiting for the screen), and the physics engine's worker threads (the simulation step is timed as one piece). Only the thread that runs the editor and game loop is profiled.

## Debug drawing

`Debug.Draw...` puts lines, shapes and text in the world for seeing what code is doing: where it's looking, where it decided to go, what it hit.

```csharp
Debug.DrawRay(WorldPosition, Forward * 3, Color.Red);           // where it's looking
Debug.DrawSphere(target, 0.5f, Color.Green, duration: 2);       // where it decided to go, for two seconds
Debug.DrawPath(agent.Path, Color.Orange);                        // the way it is walking
if (Physics.Raycast(origin, dir, out var hit)) Debug.DrawHit(hit);   // where a ray landed, and the surface's normal
Debug.DrawText(WorldPosition + Up * 2, $"HP {health}");          // a label above it
```

- **Shapes:** `DrawLine`, `DrawRay` (the direction's length is the ray's), `DrawArrow`, `DrawPoint` (a cross), `DrawPath` (`closed: true` joins the ends), `DrawBox` (optionally turned), `DrawBounds`, `DrawCircle` (`normal:` says which way it faces), `DrawSphere`, `DrawCapsule` (upright like a Collider's, or between two points), `DrawCone`, `DrawPlane`, `DrawHit` and `DrawText`. Colours default to white.
- **How long:** by default a drawing lasts the frame you drew it in, so drawing every frame from `Update` shows it every frame. `duration:` keeps it for that many seconds of game time (it pauses with the game and runs slow in slow motion). `Debug.Clear()` removes everything.
- **Depth:** drawings are hidden behind solid things by default; `depthTest: false` draws one over everything (a line to a target you can't see). `DrawHit` goes over everything.
- **Where it shows:** in the **Scene** and **Game** views while playing, each with a **Debug** switch in its header (on by default). It is for development: a built game doesn't draw it, and costs nothing for it.
- **Limits:** 200,000 lines and 2,000 labels at once; past that new ones are refused, with one warning. `Debug.Enabled = false` turns it all off. Labels are one line, centred on their point, and don't hide behind things.
- The sample guard draws its sight range, its path, a line to the intruder (green when it sees it, red when the wall is in the way) and what its planner is doing.

## Character controller

A `CharacterController` walks a character through the world: an upright capsule that slides along walls instead of sticking to them, steps up stairs and low ledges, walks up slopes (not ones steeper than its **Slope Limit**), stays on the ground going downhill, falls and jumps. Make one with **GameObject > 3D Object > Character** (a capsule with the controller, a capsule Collider and a kinematic Rigidbody), or add the component.

- **Settings:** Height, Radius, Center, **Slope Limit** (45°), **Step Height** (0.35 m), Skin Width (a small gap kept from surfaces) and Snap To Ground. A selected controller draws its capsule in teal, with a ring at the step height.
- **From a script:** `Get<CharacterController>().SimpleMove(velocity)` each frame in Update: sideways speed in metres per second, with gravity added for you; it returns whether it's on the ground. `Jump(speed)` jumps (only from the ground, unless `evenInTheAir: true`). `Move(offset)` moves by an exact amount with no gravity and returns where it was stopped (`ControllerFlags.Sides`, `Above`, `Below`). Afterwards: `IsGrounded`, `GroundNormal`, `GroundEntity`, `WallEntity`, `WallNormal`, `Velocity`, `VerticalSpeed`.
- **Solid things only:** it's stopped by anything with a collider (static scenery, terrain, crates). Triggers don't stop it. Its own collider is ignored. With the kinematic Rigidbody and capsule Collider that the Create menu adds, physics objects are pushed by it.
- **Also new for scripts:** `Physics.CapsuleCast(center, radius, height, direction, out hit)` (will a character fit through here, is there room to stand) and `Physics.OverlapCapsule(center, radius, height)`.
- **Limits:** it stays upright, doesn't ride moving platforms yet, and a ledge between about a capsule's radius and the step height is climbed by a small hop forward.
- The sample's **Character Demo** scene has stairs, a gentle and a steep ramp, a doorway, a ledge too tall to climb and crates to push. WASD walks relative to the camera, Shift runs, Space jumps, Q and E swing the camera (the `PlayerMove` and `FollowCamera` scripts).

## AI: planning with a task network

A `Planner` component decides what an object does by **hierarchical task network (HTN) planning**. You describe the world as a few facts and write down how goals break into smaller tasks in a plain-text domain file (`.htn`); the planner makes a plan from the facts, carries it out one action at a time, and plans again when something goes wrong or something more important comes up. Make a domain with **New AI Domain** in the Project panel (or the Planner's **New Domain** button), and add a **Planner** to an object.

```
# Assets/AI/Guard.htn
domain Guard

fact sees = false          # facts are true/false, numbers or text
fact distance = 99
fact ammo = 6

sense sees = CanSeeIntruder       # read from a method on the object's scripts, every frame
sense distance = DistanceToIntruder

goal Guard

task Guard                        # a compound task: its methods are tried in order, first that applies wins
  method Fight when sees
    Engage
  method Patrol
    GoTo("Post A")
    Wait(1)
    GoTo("Post B")

task Engage
  method Shoot when ammo > 0 and distance <= 5
    Aim
    Fire
  method Reload when ammo <= 0
    Reload
    Engage
  method CloseIn
    Approach
    Engage

action Fire                       # an action is what really gets done
  when ammo > 0                   # it needs this to be true
  effect ammo -= 1                # and changes facts, so the plan sees the world as it will be

action GoTo(place)                # tasks and actions can take arguments
  run MoveTo(place, 0.2)          # the method to run (default: one named like the action)
```

- **Facts and expressions.** Conditions and effects use numbers, `"text"`, `true`/`false`, facts and parameters by name, `+ - * / %`, `== != < <= > >=`, `and`, `or`, `not`, brackets and `min`, `max`, `abs`. Effects are `fact = value` or `+=`, `-=`, `*=`, `/=`. `#` and `//` start comments.
- **Mistakes** in a file are reported with their line (unknown fact, unknown task, wrong number of arguments, a task with no methods, and so on), listed in the Planner's Inspector, and click to open the file at that line. A file with mistakes plans nothing; fixing it takes effect straight away, even while playing.
- **Actions run script methods.** Each action runs the method of the same name (or the one named by `run`) on one of the object's scripts, with the arguments given. What the method returns decides how it works: a `Routine` (`async Routine Reload()`) can take several frames and is stopped, running its `finally`, if the plan changes; a `PlanStatus` (`PlanStatus MoveTo(string target, float stop)`) is called every frame until it says `Success` or `Failed`; a `bool` is done at once (false fails); nothing (`void`) is done at once. Parameters can be text, numbers, true/false, an `Entity` (found by name) or an enum. `Wait(seconds)` and `Log(text)` come with every domain; a script method of the same name takes their place.
- **Planning.** The search breaks the goal down by the first method whose condition holds, tracking each action's effects so later conditions see the world as it will be; if a choice leads nowhere it backs up and tries the next method. So the order methods are written in is their priority. A domain that loops without end gives up quickly and says so.
- **Changing its mind.** Every **Replan Interval** (a quarter of a second) the planner plans again from the facts as they are. If the new plan chose *earlier* methods than the plan it is carrying out (the Fight method now applies where it was patrolling), or the current action can no longer be done (its `when` is false), it switches; otherwise it carries on. When a plan finishes it plans again straight away, so it keeps going. An action that fails drops the plan and waits **Retry Delay** before trying again.
- **Facts.** `sense` lines read facts from script methods every frame. Scripts can also set them: `Get<Planner>().Set("enemyVisible", true)`, and read them with `Get<int>("ammo")`. When an action finishes its effects are applied to the facts (**Apply Effects**), so facts nothing senses still follow the plan.
- **In the Inspector** while playing: what it is doing, the current plan with the step marked (hover a step for the methods that led to it), every fact with its value, and **Replan Now**. **Trace** writes each new plan and change of mind to the console. The Planner's Inspector is a file like any other: right-click its header, then **Edit Inspector...**.
- **The sample** has an AI Demo scene: a guard patrols between two posts (`Assets/AI/Guard.htn`, with the actions in `Assets/Scripts/Guard.cs`); when the intruder pacing in front of the wall comes into view (a raycast, so the wall hides it) the guard walks round the wall to it, aims, fires bursts, reloads when it runs dry, and goes back to patrolling when the intruder is gone. Walking is a `NavAgent` over a baked navigation mesh (see Pathfinding).
- **Not yet:** actions with costs, and parallel plans.

### Pathfinding

Objects find their way round walls over a **navigation mesh** baked from the scene (DotRecast, a C# port of Recast and Detour):

- **A `NavMeshSurface`** (on any object; the first enabled one in the scene is used) says what to bake for: **Agent Radius** (the mesh stays this far from walls), **Agent Height** (places too low to stand in are left out), **Max Slope**, **Step Height**, and a **Voxel Size** (0: a third of the radius). The Inspector draws what those mean against the agent, and **Bake** makes a preview that the Scene view shows as green polygon outlines while the surface is selected. The game bakes its own when it starts.
- **What counts as ground.** Colliders on objects that don't move, and terrain. Anything with a Rigidbody (even a kinematic one), a trigger collider, or a `NavAgent` or `CharacterController` is left out, so walkers don't carve holes where they stood when the game began. Surfaces that face up and are gentle enough are walkable; the rest are walls.
- **A `NavAgent`** walks an object to a destination: **Speed**, **Turn Speed**, **Stopping Distance**, **Base Offset** (how far the object's origin is above its feet: half the height for a capsule with its origin in the middle), and **Face Movement**. `SetDestination(point)` finds the way and returns whether there is one; afterwards `State` (`Idle`, `Moving`, `Arrived`, `NoPath`), `PathStatus` (`Complete`, or `Partial` when the point is walled off and it can only get near), `Path`, `RemainingDistance`, `Velocity`; `Stop()` and `Warp(point)`. While an agent is selected in Play, its path is drawn in the Scene view. Agents move their object's transform themselves; they don't steer round each other yet.
- **From a Planner's action:** `return Get<NavAgent>().MoveTo(point, stopWithin);` every frame. It sets off, says `Running` on the way, `Success` once within `stopWithin` of the point, and `Failed` when there's no way. The sample guard's `MoveTo` is one line.
- **Queries for scripts:** `NavMesh.CalculatePath(from, to)` (corners, length and status), `NavMesh.SamplePosition(point, maxDistance, out hit)` (the nearest walkable point), `NavMesh.Raycast(from, to, out hit)` (true when a wall or an edge stops a straight walk), `NavMesh.RandomPoint(centre, radius, out point)`, and `NavMesh.Rebuild()` to bake again after moving scenery while playing (agents then find their way again).
- **Limits:** one mesh per scene and agent size, baked when the game starts (no tiles or streaming yet); no off-mesh links (jumps, ladders, doors); no avoiding other agents.

## Terrain

A `Terrain` is a square of ground made from a grid of heights, painted with up to four layers (grass, rock, sand and snow to begin with). Make one with **GameObject > 3D Object > Terrain** (gentle hills to start with), or add the component. The object's position is the middle of its footprint and the level of its lowest ground; its **Size** is the width, the highest height and the depth in metres.

- **Map:** the top of the Inspector is a picture of the ground from above: heights lit from the side and blended with the colour of each layer painted there (**Both**), the paint alone (**Paint**) or height as colour (**Height**: blue low, white high). It's drawn from the terrain's own data and redrawn only when the ground, paint or a layer's look changes.
- **Sculpting and painting:** the **Edit Terrain** row is **Off, Raise, Lower, Smooth, Flatten, Paint**: pick a brush and drag on the terrain in the Scene view (a ring shows the brush's reach, with a fainter ring inside it where the brush is at full strength; right-drag still orbits, Shift+drag pans). **Raise** and **Lower** push the ground, **Smooth** evens out bumps, **Flatten** pulls it to the height where the stroke began, and **Paint** puts a layer on it. Size, Strength and Hardness shape the brush. A whole stroke is one undo step.
- **Layers:** four cards, each with its look (image, or colour), name and a bar with the **share of the ground it covers**. Click a card to choose the layer to paint (and, while editing, to switch to the Paint brush); its name, colour, image slot (drop an image from the Project panel, or click for a searchable list) and **Tiling** (metres per repeat) are under the cards. With no image, the colour is the whole look. The paint is blended smoothly between layers.
- **Generate:** a preview of the hills **Generate Hills** will make (seed, hill scale, detail and height), redrawn as you change them, with **Random Seed** to try others; **Flatten All**, and a Heightmap slot to use an image's brightness as heights. Nothing changes until you press the button, and it's one undo step.
- **Auto Paint:** paints by shape: sand low down, snow on the peaks, rock on steep slopes, grass elsewhere. A preview shows how your terrain would look painted that way as you set **Sand and snow** (one two-handle range in metres) and **Rock slope** (degrees); **Auto Paint** applies it (one undo step), **Reset Paint** covers the terrain with the first layer. **Resolution** is **Coarse, Medium or Fine** (65, 129 or 257 grid points a side) with the metres between points shown; it resamples the ground and keeps the shape and paint.
- **Drawing:** the ground is drawn in chunks 32 cells wide; each uses half the detail, then a quarter, as it gets farther away (**Detail Distance**), chunks out of view are skipped, and skirts hanging from each chunk's edges hide cracks between detail levels. Sculpting rebuilds only the chunks it touched. It's lit and shadowed like other objects, and casts shadows (switch off with **Cast Shadows**). It uses the built-in **Terrain** shader.
- **Physics:** solid ground (**Collide**): rigid bodies rest and roll on it and raycasts hit it, on the same triangles it's drawn with. Editing it in a running game updates what physics sees.
- **Saved** in the scene, compressed (a flat terrain is a few kilobytes; heights are stored as 16-bit values).
- **Scripts:** `Get<Terrain>()` gives you `HeightAt(position)` (world height under a point), `NormalAt`, `SlopeAt` (degrees), `Contains`, `Raycast(origin, direction, maxDistance, out point, out distance)` and `LayerWeightsAt` (how much of each layer is there). `Terrain.GroundHeight(position)` finds the terrain under a point in the running game, for standing things on the ground. To change the ground while playing: `Brush(TerrainTool.Lower, point, radius, strength, hardness, seconds)` (craters, digging), `SetHeightAtGrid(x, z, metres)` then `Refresh()`, `Generate(seed)`, `Flatten(height)` and `AutoPaint()`.
- The sample's **Terrain Demo** scene has hills painted by shape, rocks placed on the ground with `HeightAt`, and balls that fall and roll down the slopes.
- Not here yet: trees and grass, rivers and water, caves and overhangs (it's a heightfield), and holes.

## Particles

A `ParticleSystem` emits lots of small pictures that move, change and fade: fire, smoke, sparks, rain, magic. Make one from **GameObject > Effects** (Fire, Smoke, Sparks, Explosion, Rain, Snow, Magic, Fountain) or the Hierarchy's Create list, or add the component and pick a **Preset** in its Inspector (undoable; every setting can then be changed).

- **The Scene view plays what you select**, so you see edits as you make them; select something else and it clears. **Play** and **Stop** in the Inspector restart it. In Play mode every system runs (Play On Awake starts them). A selected system draws where its particles are born: a ball, cone, box or disc.
- **Playback:** Duration, Loop, Play On Awake, Prewarm (starts as if already running), Playback Speed, Max Particles, Seed (the same seed gives the same effect; 0 differs each time), Destroy When Finished, and **Space**: World leaves particles behind as the object moves (smoke trailing a car, with smooth trails even at speed), Local carries them along.
- **Emission:** Rate per second, plus a Burst of particles at a chosen time in each round. **Shape:** Point, Sphere, Hemisphere, Cone (radius and angle), Box or Circle; it follows the object's position, rotation and scale.
- **At Birth:** lifetime, speed, size, rotation and spin as Min and Max (each particle picks randomly between them), and two start colours to blend between. Each Min/Max pair is one two-handle slider. **Over Lifetime:** a **Size Over Life** curve and a **Color Over Life** gradient (it multiplies the start colour; its alpha is the opacity), Fade In, Gravity (1 falls like objects, 0 floats, below 0 rises), Drag and Turbulence (swirly noise).
- **Rendering:** **Alpha** blending (smoke, dust, rain) or **Additive** (fire, sparks, glows); a round Soft, Circle or Square sprite, or an image from `Assets/` dropped on the Texture slot (an image with no transparency is shaped by its brightness) as a flipbook of Columns × Rows frames; **Billboard** (always facing the camera) or **Stretched** along the movement (sparks, rain); **Intensity** above 1 glows, and blooms with a bloom volume; **Lit** darkens them by the scene's light (smoke at night). They're depth-tested against the scene but don't hide anything behind them, and draw after meshes, far systems first.
- **Scripts:** `Get<ParticleSystem>()` gives you `Play()`, `Stop()` (what's alive fades out), `StopAndClear()`, `Emit(count)`, `IsPlaying` and `ParticleCount`. `ParticleSystem.Spawn(ParticlePreset.Explosion, position)` plays a one-off effect that removes itself when done.
- Settings are saved with the scene; particles themselves aren't. The sample's **Particles Demo** scene shows fire, smoke, sparks, an explosion, magic, a fountain and snow at dusk.
- Particles are simulated on the CPU (a few thousand run fine) and drawn in one instanced call per system.

## Shaders

**Textures:** PNG, JPEG, TGA, BMP, GIF and PSD images in `Assets/`. Lit, Unlit, Transparent and Cel have a **Texture** slot: drag an image onto it from the Project panel (× clears it), and set its **Tiling** (how many times it repeats) and **Offset**. The image is multiplied by the shader's Color; its alpha makes Transparent see-through in places. Every primitive has texture coordinates (cube faces each get the whole image; round shapes wrap it).

Every MeshRenderer has a **Shader** foldout in the Inspector. Pick a shader from its slot, or drag one onto the slot from the Project panel. The foldout then shows that shader's settings, which are saved per object and are undoable. Settings with the same name, like `Color`, carry over when you switch shaders.

| Built-in shader | Use it for |
|---|---|
| **Lit** (default) | Most things: lit by the scene's light, with adjustable smoothness and shine. |
| **PBR** | Physically based, like HDRP's Lit. **Metallic** (plastic to bare metal) and **Smoothness** (matte to mirror) give sharp or broad highlights and reflections of the sky and ground. A **Normal Map** adds fine bumps (with a strength), and **Emission** (colour, map and intensity) makes it glow: above 1 it blooms. |
| **Unlit** | A flat colour that ignores lights. |
| **Transparent** | See-through objects (glass, water, ghosts), using the colour's alpha; can be lit or unlit. |
| **Cel** | Cel shading: light in flat bands (how many, how soft their edges), a shade colour for the darkest, a crisp highlight and an optional rim light. **Draws ink outlines** (see below). |
| **Toon** | Cartoon shading: flat bands of light and a crisp highlight. **Draws ink outlines** (see below). |
| **Fresnel** | A glowing rim where the surface turns away from you (shields, holograms), with an optional pulse. The body colour's alpha makes the lit body see-through while the rim keeps its own strength (the rim colour's alpha). |
| **Rim Glow** | Only the glowing rim, added on top: made to be a layer over another shader. |
| **Additive Glow** | Adds light instead of covering what's behind it: lasers, sparks, halos. |
| **Checker** | A lit checkerboard for blocking out levels. Squares stay the same size whatever the scale. |
| **Normals** | Shows which way each surface faces, for debugging. |

### Outlines (ink lines)

**Cel** and **Toon** draw comic-book ink lines on their own: pick the shader and the object is outlined. Its shader settings are **Outline Color**, **Outline Width** (pixels; 0 turns the lines off), **Outline Crease** (degrees: surfaces meeting at a sharper angle than this get a line) and **Outline Inner** (lines inside the shape too). Your own `.shader` files can do the same with `options { outline on }` and properties named `OutlineColor`, `OutlineWidth`, `OutlineCrease` and `OutlineInner`.

For more control, an **Outline** component inks its object **and everything under it** (so a whole model with parts is one inked object, with lines where its parts overlap), and overrides the shader's own settings. Either way the lines are drawn after the scene from what the camera sees (like Borderlands):

- **Silhouettes:** where the object meets what's behind it.
- **Inner lines** (on by default): where part of the object passes in front of another part (a nose seen from the side, against the cheek), and along creases sharper than **Crease Angle** (a nose's ridge seen from the front). **Depth Sensitivity** sets how small a step in depth makes a line.
- **Colour, Width** (pixels), **Strength**, and **Thin With Distance** (lines get thinner far away).
- Objects without an Outline still hide lines behind them; see-through objects don't.

### Layers

Below the base shader, **Add Layer** puts another shader on top. Pick a shader from its list, or drop one onto it. Each layer draws over everything beneath it, with its own shader and settings, and blends according to that shader's blend mode:

- **Additive** layers add light, e.g. Rim Glow over Lit for a glowing edge.
- **Premultiplied** layers are see-through by alpha but add their colour at full strength. Return `vec4(body * alpha + glow, alpha)` to fade a body without fading its glow, as Fresnel does.
- **Transparent** layers show what's underneath through their alpha.
- **Multiply** layers tint and darken.

**Reordering:** the whole stack can be reordered, base included. Drag a shader's header onto another shader's header to move it there, or right-click a header for Move Up, Move Down and Remove. Whatever ends up first is the base, and each shader keeps its settings and on/off state when it moves. Layers have a checkbox on their header (off keeps their settings without drawing them) and an × to remove them. The base gets an × too once there's another shader to take its place. Everything is undoable. An opaque shader used as a layer covers what's under it, and the Inspector warns when that happens. Each layer draws the mesh once more.

The built-ins are listed in the Project panel under **Built in > Shaders**. **Copy to Assets to Edit** copies one into `Assets/Shaders/` so you can change it.

Your own shaders are `.shader` files anywhere in `Assets/`. They update as soon as you save:

```
shader "Stripes"
description "Lit, with stripes that scroll over time."

properties {
    color Color = #3d8be8
    color Stripe = #f2f2f2
    float Width = 0.25  range 0.05..1  tooltip "Stripe spacing, in metres"
    float Speed = 0.5   range -4..4
}

options { blend opaque  cull back }     // optional: blend opaque|transparent|additive|multiply|premultiplied, cull back|off

surface {
    float stripe = step(0.5, fract((WorldPosition.y + Time * Speed) / Width));
    return vec4(Lit(mix(Color.rgb, Stripe.rgb, stripe)), Color.a);
}
```

- **Properties** can be `float` (with an optional `range a..b`, shown as a slider), `color`, `vector`, `toggle` and `texture`. Each can have a `tooltip`.
- **Textures:** `texture Albedo = white` (or `black`, `grey`, `clear`, or a colour: what it reads as with no image set). In the surface block `Albedo` is the image read at the mesh's texture coordinates (with the Inspector's tiling and offset), and `Sample_Albedo(uv)` reads it anywhere. Up to 5 per shader.
- **The `surface` block** is GLSL that returns the pixel's colour. Properties are available by name, along with:
  - `Normal`, `WorldPosition`, `LocalPosition`, `UV` (texture coordinates)
  - `ViewDirection`, `LightDirection`, `LightColor`, `Ambient`
  - `Time`
- **Helpers:**
  - `Lit(albedo)`: standard lighting.
  - `PBR(albedo, metallic, smoothness, emission)`: physically based lighting with highlights and sky reflections; `emission` is linear light (above 1 blooms).
  - `ApplyNormalMap(sample, strength)`: bends `Normal` by a normal-map texture's colour; call it before lighting.
  - `SkyReflection(direction, roughness)`: the surroundings seen in a direction: the sky's captured cube, and the probe you're inside.
  - `Diffuse()`
  - `Specular(smoothness)`
  - `OtherSuns()`, `SunSpecular(smoothness)`
  - `Fresnel(power)`
  - `ToLinear` and `ToSrgb`
- **Colours are sRGB** going in and out.
- **Mistakes are reported:** syntax errors and GPU compile errors show in the Inspector and the Console with the file's line numbers. Until it's fixed, the object draws in magenta.
- The sample project's **Shaders** scene shows every built-in shader, a custom one, and a Lit sphere with a pulsing Rim Glow layer.

## The workspace

The default layout (Window > Layout > Reset to Default):
- **Hierarchy** (left): the scene's entities.
- **Project** (bottom, tab): a folder tree on the left, and on the right the selected folder's contents as icons, under a breadcrumb path. Icons:
  - Folders are amber.
  - C# scripts are pages: blue for game scripts, purple for editor scripts.
  - Shaders are spheres in their own colour, and scenes are green cubes.
  - Other files are pages marked with their type. Drag the line between them to resize; when docked narrow, the tree goes above the files.
  - The tree has the project folder with `Assets/` first, then **Built in** beside it, then the project's other folders.
  - **Built in** holds what every project has: Components, Scripts (Spin, Bob, Follow, Look At, Move With Keys, Lifetime) and Shaders. Select one to read about it in the Inspector.
  - Click to select and inspect. Double-click a folder to go into it, a scene to open it, a script to edit it.
  - **Right-click** a file or folder for:
    - Open, Rename (**F2**), Duplicate, **Move to Trash** (**Delete** or Cmd+Backspace) and Show in Finder.
    - On a folder, or on empty space: **New Folder**, **New Script**, **New Shader** and **New Scene** in that folder. New items start with their name ready to type.
  - **Renaming keeps things working:**
    - Renaming a shader or folder updates shader paths in scenes.
    - Renaming a game script renames it everywhere it's used (its name comes from the file), and script names are checked to be valid C# names.
    - Duplicating a script gives it a new name too, so the two don't clash.
  - **Search** finds files and folders by name anywhere under the folder you're in, or among the built-in things.
  - **Drag and drop:**
    - **Moving files:** drag files and folders onto a folder (in the icon view, the tree or the breadcrumb) to move them. Shader references in scenes follow, and so does the open scene. Scripts are found by name, so moving them changes nothing. Moves aren't undoable; drag the file back.
    - **Shaders** drop onto a MeshRenderer's shader slot or Add Layer.
    - **Components and game scripts** (built-in or your own `.cs` files) drop onto an object in the Hierarchy or onto **Add Component** in the Inspector.
- **Scene** (centre): the scene with a grid, axes and gizmos for cameras and lights. Click to select, drag to orbit, Shift+drag (or middle-drag) to pan, scroll to zoom.
- **Game** (centre): the scene through its first active Camera, with Free Aspect, ratio and fixed-resolution presets (letterboxed), and the play-mode frame counter.
- **Inspector** (right): the selected object. Objects can draw their own inspector by implementing `IInspectable`. Otherwise their public fields and properties are listed, and simple types are editable with undo.
- **Console** (bottom): the log, filterable by level and text. Select a message to read all of it and open any `file.cs:line` it mentions. The message is selectable text: drag to highlight part of it and copy with Cmd/Ctrl+C. **Copy** (and right-click a row > Copy with Details) puts the whole message on the clipboard with the time, editor, system and project, ready for a bug report; **Copy All** copies everything shown.
- **Scripts** (bottom): compile status of the project's editor scripts.
- **Debugger** (Window > Debugger): shows the editor process id and whether a managed debugger is attached. It can add a VS Code CoreCLR attach configuration without replacing the project's other launch configurations.
- **Play / Pause / Step** in the toolbar (Cmd+P, Cmd+Option+P, Cmd+Option+.). Play mode runs the game scripts and physics on a copy of the scene and tints the toolbar; the play state and frame/time are shown in the status bar and Game view. Extensions can react through `Editor.PlayMode`.

The standard panels live in their own assembly, `Geewiz.Editor.Builtins`, which references only the public API. They're built exactly the way an extension would be.

## Code editor

A built-in, VS Code-style editor (Dark+ colours, the system's VS Code font: Menlo or Consolas). It highlights C#, JSON (including `.scene`), XML/`.csproj`, Markdown, GLSL and YAML.
- **In the Inspector:** select a text file in the Project panel to edit it there.
- **In the Code window:** a tabbed, floating window (dockable). Double-click a file, use **Open in Code Window**, or click an error in the Console or Scripts panel to jump to the line.
- **Shared documents:** the same file shows the same edits in both places.
- **VS Code keys:** Cmd/Ctrl+S save, Z/Shift+Z undo/redo, Option/Ctrl+arrows by word, Cmd+arrows to line or file ends, Tab/Shift+Tab indent, Cmd/Ctrl+/ comment, auto-indent on Enter.
- **Saving a script hot reloads it.** Open files are saved on quit, and files changed by other programs reload when you have no unsaved edits.
- **Code completion** for the project's C# scripts (game scripts and editor scripts alike), from the same compiler that builds them:
  - **Suggestions** open as you type a word or a `.`: fields, methods and properties of what's before the dot (including extension methods), static members after a type name, namespaces after `using`, creatable types after `new`, an object's settable members inside `new Thing { }`, attribute names inside `[ ]`, and in plain code your locals, this script's members, every type you can see, and keywords. Each has a letter badge for its kind (`m` method, `p` property, `f` field, `x` local, `C` class, and so on), its signature, and the documentation comment beside the list.
  - **Keys:** Up/Down (or PageUp/PageDown) move, Enter or Tab accept, Escape closes, **Ctrl+Space** asks for suggestions anywhere. Typing narrows the list: `Pos` finds Position and WorldPosition, and the initials `gc` find GetComponent. A click on a row accepts it.
  - **Signature help** appears above the line inside a call's parentheses: the overloads that fit, with the parameter you're writing highlighted and what the documentation says about it. It works for methods, constructors and `name: value` arguments.
  - **Hover** over a name for what it is: its type and signature, and its documentation comment. Your own scripts' `///` comments show too.
  - Game scripts without a class work as written (the hidden wrapper doesn't show), and the file being edited is read as it is on screen, unsaved changes included; other files are read from disk. The first suggestion after opening a project takes a second while the framework loads.
  - **Documentation** comes from the XML comments the engine's assemblies are built with; the .NET framework's come from the SDK's reference pack when the SDK is installed, and are left out without it.
  - **For your own tools:** `CodeIntelligence.Provider` (an `ICodeIntelligence`) is what the editor asks; replace it to suggest for other languages or files. `CodeAssist` and `CompletionSession` are the editor's logic without any drawing.
  - **Not there yet:** error underlines as you type (errors show after saving, in the Scripts panel), rename and go-to-definition, completing method arguments or adding `using` lines, snippets, and suggestions inside `.layout` files and strings.
- **External editor:** set the `geewiz.code.openExternally` preference to `true` to send "open at line" to VS Code or your `geewiz.scripts.editorCommand` instead.

### Debugging scripts

Game scripts can be debugged inside the editor: set a **breakpoint** on a line, press Play, and the game stops there. You see where it stopped, what the script's fields and variables hold, and the call stack, and you can step through the code line by line.

1. **Set a breakpoint:** click the strip left of a line number in a script in the code editor: a red dot appears (click again to remove it). A grey ring means the line has no code (a blank line, a comment, a brace), so it never stops; a hollow red ring is a switched-off one.
2. **Press Play.** When a breakpoint's line is reached, the game freezes mid-frame, the code editor opens at the line (a yellow arrow and a yellow line), and the **Debugger** panel (Window > Debugger) shows:
   - **Variables:** `this` (open it for the script's own fields, and open those for what they hold: lists, other objects, data assets) and the local variables and parameters that have a value at that line.
   - **Call stack:** the stopped method on top, the scripts that called it below (click one to go to its line), and the engine's own frames as one grey line.
   - **Continue** (F5), **Step Over** (F10), **Step Into** (F11), **Step Out** (Shift+F11). A step stops at the next statement; stepping over a one-line loop body stops each time round it.
3. **The editor works while the game is stopped:** look at the scene, the Inspector and the Hierarchy; open other scripts; change breakpoints. Press Stop (Cmd+P) and the stopped script ends and the game stops. Changing or deleting objects the stopped code is using can make it fail when it carries on, as in any debugger.
4. **Breakpoints list** (in the panel): switch one off with its tick, set **after hits** to stop only from the Nth time the line is reached, remove one or all. They are saved with the project (`Library/breakpoints.json`) and kept when you edit and recompile.

How it works, and what that means:
- In the editor, game scripts are compiled with a small call in front of each statement (`DebugHook`). It costs a field read and an array lookup when nothing is armed, and does nothing at all in a built game (built games don't contain the calls). Compiling takes a little longer for it. Line numbers, errors and the `#line` mapping of scripts without a class are exactly as written; if the debug build can't be made, the plain build is used and the Debugger panel says the scripts aren't ready for debugging.
- It stops on **statements**, not parts of a line: `if (x) Foo();` is one stop. Only the **main thread** stops (code in a background thread or a `Task` carries on); stack depth, which stepping uses, counts .NET frames, so stepping out of an `async` method or an iterator (`yield`) can land a line later than you'd expect.
- Variables are shown at the moment of the stop and are **read-only** (no editing values, no watch expressions, no "evaluate this"), and only variables that already have a value on that line are listed. Editor scripts are not debuggable this way (use VS Code, below).
- **Not there yet:** conditional breakpoints (use **after hits**, or an `if` in the script), pausing on exceptions, logpoints, stepping into the engine's own code, and editing code while stopped (edits compile after you continue).

#### Attaching VS Code instead

For everything the built-in debugger doesn't do (watches, expressions, exception breakpoints, editor scripts, engine code), Geewiz can be debugged by a standard .NET debugger. Game and editor scripts are emitted in debug mode with portable PDBs and loaded with those symbols, so a CoreCLR debugger can debug the code that Geewiz compiles in-process.

1. In **Window > Debugger**, open **Attach VS Code instead** and choose **Create Attach Configuration**. This adds **Attach to Geewiz Editor** to `.vscode/launch.json`; existing configurations are preserved.
2. Open the project folder in VS Code with Microsoft's C# extension installed.
3. Choose **Run > Start Debugging**, select **Attach to Geewiz Editor**, then pick the Geewiz process shown in the panel.
4. Set breakpoints in the original `.cs` files. The debugger supplies continue/pause, step over/into/out, call stacks, locals, watches and exception breakpoints. **Break Now** in the panel pauses immediately after attachment.

Saving still hot-reloads scripts while attached. Breakpoints are rebound to the newly loaded assembly; `requireExactSource` is disabled for this configuration so edited scripts can bind after recompilation. The two work together: the built-in call before each statement doesn't get in VS Code's way.

## Game scripts

Every `.cs` file under `Assets/` (outside `Editor/` folders) is a game script. A script needs no class: write fields and methods, and the file name is the script's name. Save, and it's compiled and swapped into the open scene, keeping its values.

```csharp
// Assets/Scripts/Spinner.cs
float speed = 90;      // fields show in the Inspector and are saved with the scene
bool spin = true;

void Start() => Log($"{Name} is ready.");

void Update()
{
    if (Input.Pressed(Key.Space)) spin = !spin;
    if (spin) Turn(0, speed * Time.Delta, 0);
}
```

- **Add it to an object** with **Add Component** in the Inspector. Script fields, public or not, show with readable labels (`jumpHeight` is shown as "Jump Height"). `[Hide]` keeps a field out of the Inspector but saved; `[NonSerialized]` keeps it out of both.
- **Methods called for you:**
  - Every frame: `Start` (once, first), `Update`, `LateUpdate`, and `OnDestroy` at the end.
  - Every physics step: `FixedUpdate`.
  - Physics events: `OnHit(Collision hit)`, `OnHitEnd(Entity other)`, `OnTriggerEnter(Entity other)` and `OnTriggerExit(Entity other)`. See Physics below.
- **Helpers:** `Position`, `Rotation`, `Scale`, `Forward`, `Move`, `Turn`, `Get<T>()`, `Add<T>()`, `Find("name")`, `Spawn`, `Destroy`, `Log`.
- **Built-in libraries:**
  - `Time`: `Delta`, `Elapsed`, `Frame`, `Scale`.
  - `Input`: actions by name (see Input below), keys, the mouse and the gamepad.
  - `Maths`: `Lerp`, `Remap`, `SmoothDamp`, `MoveTowards`, angles, random.
  - Also `Noise` (Perlin), `Ease`, and `Color` (named colours and `Color.Hex("#e8a33d")`).
  - Fields can hold numbers, text, vectors, colours, enums and references to other objects in the scene.
- **Script names:** a class-free script is named after its file, so two with the same name are an error ("rename one").
- **Built-in scripts:** Spin, Bob, Follow, Look At, Move With Keys and Lifetime come with every project (Project panel > Built in > Scripts). A project script with the same name replaces one.
- **Classes still work.** A file that declares `class X : Script { }` compiles as written.
- **Play** runs the scripts on a copy of the scene. **Stop** puts back the scene, the selection and the undo history exactly as they were. While playing, keys without Cmd/Ctrl go to the game, and saving a script hot-reloads it without restarting it.
- **Tweens** move things smoothly over time, in one line, and chain:

  ```csharp
  Transform.MoveTo(new Vector3(0, 3, 0), 0.5f).Ease(Ease.OutBack).Delay(0.2f).OnDone(() => Log("up!"));
  Get<MeshRenderer>().ColorTo(Color.Hex("#ffd166"), 0.3f).Loop(4, LoopMode.PingPong);
  Tween.To(() => volume, v => volume = v, 0f, 2f);             // any float, vector, colour or rotation
  await Transform.ScaleTo(0, 0.3f);                             // inside a routine: wait for it
  Tween.Sequence().Then(a).With(b).Wait(0.5f).Call(() => ...).Then(c); // in order, together, gaps, calls
  ```

  - Shortcuts: `MoveTo`, `MoveBy`, `MoveToWorld`, `RotateTo`, `RotateBy`, `ScaleTo`, `PunchPosition`, `PunchScale`, `Shake`, `ColorTo`, `FadeTo`, `IntensityTo` (lights), and `CountTo` (counting numbers on a UIText).
  - Settings: `Ease(...)` (every `Ease.` curve: Quad, Cubic, Quart, Quint, Sine, Expo, Circ, Back, Bounce, Elastic, plus `Ease.Steps(n)`, `Ease.ThereAndBack(e)` and `Ease.Curve(points...)`), `Delay`, `Loop(times, Restart | PingPong | Incremental)`, `From`, `Relative`, `IgnoreTimeScale`, and `OnStart` / `OnUpdate` / `OnLoop` / `OnDone`.
  - Control: `Pause`, `Play`, `Complete`, `Kill`, `Restart`, `IsDone`, `Progress`; `Tween.Kill(entity)`, `Tween.KillAll()`, and `Tween.After(seconds, action)` for timers. Tweens on an object stop when it's destroyed.
  - The **Scripts Demo** scene's `Hopper` hops when clicked: a sequence of squash, jump, stretch, land and wobble.
- **Maths helpers** (`Maths.`): projecting and reflecting vectors, `RotateTowards`, `Slerp`, `ClosestPointOnSegment`, `Snap`; rotations (`Euler`, `ToEuler`, `AngleAxis`, `LookRotation`, `FromToRotation`); curves (`Bezier`, `CatmullRom`, `Path` through points); a springy follow (`Spring`, stable at any frame rate); and random helpers (`InsideUnitCircle`, `OnUnitSphere`, `Pick`, `PickWeighted`, `Shuffle`).
- **If a script is missing or has errors,** its components keep their saved values and come back when it compiles.
- **Game scripts only see .NET and `Geewiz.Runtime`,** never the editor.

### Timelines and cutscenes

A `Timeline` component plays a file-backed `TimelineAsset`. Tracks can animate an object's position, rotation or scale; a camera's field of view; a light's intensity; an audio source's volume; or move an object along a named `Spline`. Events play one-shot audio or call a method on an object's scripts.

- Create a `TimelineAsset` data asset, add `TimelineTrack`, `TimelineKey` and `TimelineEvent` entries in its file, then assign it to a `Timeline` component.
- The Timeline Inspector has play, pause, stop and a time scrubber. `PlayOnAwake`, `Loop` and `Speed` control runtime playback.
- Spline tracks can turn the object along the rail with `FaceForward`, making camera dollies and rail movement one track.
- Script methods called by events take no arguments. Timelines run after script `Update` and the Animator, before routines and tweens.

### Splines

A `Spline` is a smooth 3D curve (Catmull–Rom) through control points in the object's own space, open or closed. **GameObject > 3D Object > Spline** makes one with **Edit Spline** already on:

- **In the Scene view:** click a point to select it and drag it (in the plane facing you), or drag one of its three arrows along an axis (Shift snaps to 0.25 m). **Cmd/Ctrl+click** on the curve adds a point there; Cmd/Ctrl+click elsewhere adds one on the end, on the ground under the mouse. **Delete** removes the selected point (a spline keeps at least two). A drag is one undo step.
- **In the Inspector:** the points as numbers, **Closed**, **Reverse**, **Add Point**, the length, and **Draw as Tube**.

```csharp
var rail = Find("Camera Rail").Get<Spline>();
rail.Place(Entity, 0.5f, faceForward: true);
var point = rail.Evaluate(0.75f);       // world position
var direction = rail.Tangent(0.75f);   // world direction
var nearest = rail.Closest(Position);  // 0..1
var metres = rail.Length();
rail.Points[1] = new Vector3(0, 2, -4); // moving a point is enough: anything drawn from it follows
```

The same API works for roads, patrol routes and navigation hints; `Place` handles parent transforms and optional facing. `WorldPoint(i)` / `SetWorldPoint(i, p)` read and move a control point in world space, and `InsertAt(t)` adds one on the curve.

#### Spline tubes

Put a **`SplineMesh`** next to the `Spline` (and a `MeshRenderer`) and the spline is drawn as a tube: a rubber limb, cable, pipe, rope or vine (**GameObject > 3D Object > Spline Tube** makes all three). The tube is an ordinary mesh drawn by the Mesh Renderer, so **any shader**, shadows, outline and clicking work, and it follows the spline as points move (from the Scene view or a script, every frame if you like).

- **Radius** and a **Profile** curve along its length (thick shoulders, thin wrists, a bulging knuckle); the surface normals lean with the profile so shading stays smooth.
- **Sides** (3–32), **Detail** (pieces per curve between two points), **Ends**: None (a pipe), Flat or Round; a loop has no ends and meets itself exactly.
- **Twist** turns the tube about its length (degrees end to end) and **Texture Repeat** sets repeats per metre along it (0: once along the whole tube).
- **Texture coordinates** run round the tube (U, 0..1, with the seam doubled so it never smears) and along it (V), for stripes, stretch effects or scrolling in a shader. The rings are carried along the curve without twisting, so a tube doesn't pinch where it bends.

### Grids

A **`Grid`** is a grid of **square or hexagonal** cells that other objects are painted or generated into: tiles, units, plants, rooms. **GameObject > 3D Object > Grid (Square)** or **Grid (Hex)** makes one on the ground with a green and a stone block to paint with.

- **Layout:** Shape (Square or Hex), Orientation (hex: pointy-top or flat-top), Plane (XZ is the ground; XY and YZ are walls), Cell Size (the distance between neighbouring centres), Diagonals (square: eight neighbours), and the Columns × Rows block that is drawn and filled.
- **Each tile is a normal child object** with a `GridTile` (its cell, brush and turn), so it's a prefab instance you can select, change, move or delete like any other, and tiles made by hand are found too.
- **Palette:** a list of brushes. A brush places a **prefab or a 3D model** in each cell, or, with none, a plain block that fits the cell (a hexagonal block on a hex grid; there's a new **Hexagon** primitive for it) with its own colour and thickness. **Weight** says how likely it is picked at random.
- **Painting** (turn on **Paint** in the Inspector, then work in the Scene view; the cell under the mouse lights up):
  - **Paint** puts the selected brush in each cell you drag over (painting over a tile replaces it), **Erase** clears them, **Box** fills the rectangle between where you press and let go (a true rectangle on a hex grid too).
  - **R** turns the brush a step (a quarter turn on a square grid, a sixth on a hex grid), or turn on **Random rotation**; **Random brush** picks from the palette by weight. A stroke is one undo step and the grid stays selected so you can keep painting; Shift+drag pans.
- **Generate** fills an area (the grid's block, or a radius round the middle) by a pattern: **Solid**, **Random** (by weight), **Scatter** (a density; the rest stays empty), **Checker** (two brushes on a square grid, three on a hex grid so no neighbours match) and **Border**. The same seed gives the same result, and a cell gets the same answer whatever area it's generated in. **Replace what's there** off leaves existing tiles; **Clear Area** and **Clear All** remove them. One undo step each.

```csharp
var grid = Find("Board").Get<Grid>();
var cell = grid.WorldToCell(Position);                  // or grid.RayToCell(ray)
foreach (var next in grid.Neighbors(cell))
    if (grid.Get<Enemy>(next) is { } enemy) enemy.Hit();   // what's in a cell
int steps = grid.Distance(a, b);                        // hex or square, with or without diagonals
var reach = grid.Range(cell, 3);                        // everything within 3 steps
var path = grid.Line(a, b);                             // the cells between
Position = grid.CellToWorld(cell);                      // the middle of a cell
grid.Place(cell, brushIndex);                           // while playing: put a tile in a cell
grid.Clear(cell);
var made = GridGenerator.Generate(grid, grid.Rectangle(10, 10), GridPattern.Scatter, brush: 0, seed: 7, density: 0.2f); // what a pattern would place
```

On a hex grid a `GridCell` is **axial** (q, r); `FromOffset(column, row)` and `ToOffset(cell)` convert to rows and columns. Cells are centred on whole-number positions, so cell (0, 0) is at the grid's origin and the grid moves, turns and scales with its object.

### Vehicles: tyres, cars and bullets

**GameObject > Vehicle > Car** makes a rear-wheel-drive car with four tyres; **Tyre** and **Bullet** make one each.

- **A `Tyre` is one object** under a body with a `Rigidbody`: the object sits where the wheel is at rest, and the same object's `MeshRenderer` draws the wheel dropping and rising on its suspension, steering and spinning, **without the object moving** (so the Hierarchy stays `Car → Front Left, Front Right, …` with no mesh children). Set **Mesh Rotation** so the model's axle points along X (a cylinder needs `(0, 0, 90)`).
  - **Suspension:** travel, spring rate and damper, with a read-out of the weight the wheel carries, how far it sags and how bouncy it is. It raycasts down, ignores its own body, and pushes the body (and whatever it stands on, if that is a dynamic body) where it touches.
  - **Grip:** a friction coefficient (scaled by the ground collider's Friction), how much is left when sliding, and the slip at which grip peaks. The tyre shares its grip between pushing along and across, so it breaks away smoothly and doesn't jitter when it comes to rest. The wheel's spin is solved against the engine, brake and ground together, so it stays steady.
  - **On its own:** set `DriveTorque`, `BrakeTorque` and `SteerAngle` from a script for a trike, a cart or any odd vehicle. Read `IsGrounded`, `Load`, `Compression`, `SlipRatio`, `SlipAngle`, `IsSkidding`, `Rpm`, `ContactPoint` and `Ground` for sound, skid marks and smoke.
  - **In a car**, the tyre says how it takes part: **Steer Factor** (1 front, 0 rear, negative for four-wheel steering), and **Drive**, **Brake** and **Handbrake Shares**.
- **A `Car`** goes on the body object (Rigidbody and a body collider) and finds the tyres under it:
  - Steering with speed fade and Ackermann geometry; an engine with a torque curve, revs, idle and redline; an automatic gearbox (shifting by road speed) or manual `ShiftUp()` / `ShiftDown()`; reverse; engine braking; **traction control** (holds the power at each wheel to what its grip can pass on; lower it for burnouts); brakes and handbrake by share; an **anti-roll bar** per axle; air drag and downforce.
  - **Play it** with the Move action (up/down throttle, brake and reverse; left/right steer) and the Jump action as the handbrake, or turn **Player Controlled** off and set `Throttle`, `Brake`, `Steer` and `Handbrake` for an AI driver. Read `Speed`, `SpeedKmh`, `Rpm`, `Gear` and `WheelsOnGround`.
  - Per-wheel settings stay on the tyres, so a car is just the engine and the controls: a four-wheel-drive or a three-wheeler only changes the tyres' shares.
- **A `Bullet`** sweeps a ball of its **Radius** along its path every physics step, so fast bullets can't pass through thin things, and arcs with **Gravity** and **Drag**. It keeps its shooter out of the way, can **Pierce** through things (losing damage), kicks the bodies it hits, and leaves an **Impact Prefab** facing out of the surface. The thing it hits, and the bullet's own scripts, get `OnBulletHit(BulletHit hit)` (the point, normal, velocity and damage).

```csharp
var shot = Spawn("Bullet");
shot.Transform.SetWorldPosition(muzzle);
shot.Get<Bullet>().Fire(aim, inherit: car.Get<Rigidbody>().Velocity, shooter: Entity);   // inherit: the shooter's own velocity

void OnBulletHit(BulletHit hit) => health -= hit.Damage;                                 // on what gets hit

car.Get<Car>().PlayerControlled = false;                                                  // an AI driver
car.Get<Car>().Throttle = 0.8f; car.Get<Car>().Steer = -0.2f;
foreach (var tyre in car.Get<Car>().Tyres) if (tyre.IsSkidding) Smoke(tyre.ContactPoint);
```

Tyres, cars and bullets act once per physics step, after scripts' `FixedUpdate` (so controls set there take effect in the same step). `Rigidbody` also gained `CenterOfMassWorld` and `GetPointVelocity(point)`, and forces at a point now act about the body's real centre of mass. Any component can draw its object's mesh at an offset pose (what the tyre does) by implementing `IVisualPose`.

### Runtime console

Open **Window > Runtime Console** while playing to type commands and see scrollback. Commands support quoted arguments, history, `help`, `echo` and `clear`. Register one from a game script either explicitly or with an attribute:

```csharp
[ConsoleCommand("spawn", Help = "spawn <prefab> — create an object")]
static string SpawnCommand(IReadOnlyList<string> args)
{
    // static commands are rediscovered safely after hot reload
    return $"Spawning {args[0]}";
}

void Start()
{
    RuntimeConsole.Register("god", _ => invincible = !invincible, "god — toggle invincibility");
}
```

`RuntimeConsole.Execute(...)`, `Output`, `History`, `Register` and `Unregister` are public, so a project can also build its own in-game console UI around the same command backend.

### Routines

Routines are behaviour that runs over several frames (moving, fading, waiting), written as `async Routine` methods. They replace Unity's coroutines.

A **`Routine` field is a slot**: it runs at most one routine at a time. Running a new routine in a slot stops the one it was running, so an object can never get stuck trying to do two competing things at once. Separate slots run side by side.

```csharp
// Assets/Scripts/Card.cs (in the sample: the Cards scene; press 1, 2, 3 to move the card, F to flip it)
Routine move;    // one movement at a time
Routine flip;    // flipping runs alongside moving

void Update()
{
    if (Input.Pressed(Key.Number1)) move.Run(MoveTo(left));    // pressing 2 mid-move just changes where it goes
    if (Input.Pressed(Key.Number2)) move.Run(MoveTo(middle));
    if (Input.Pressed(Key.F)) flip.Run(Flip());
}

async Routine MoveTo(Vector3 target)
{
    try
    {
        while (Vector3.Distance(Position, target) > 0.01f)
        {
            Position = Vector3.Lerp(Position, target, 10 * Time.Delta);
            await Wait.Frame();
        }
    }
    finally
    {
        // Runs whether it finished or was replaced: a dependable place to tidy up.
    }
}
```

- **Waiting:** `await Wait.Frame()`, `Wait.Seconds(0.5f)`, `Wait.Until(() => ready)`, `Wait.While(...)`, or `await` another routine. A routine started from inside another stops when its parent does.
- **Slots:** `slot.Run(...)`, `slot.Stop()`, `slot.IsRunning`, `slot.Name` ("MoveTo") and `slot.Status`. `await slot.Run(...)` waits until it's done.
- **Starting without a slot:** `Run(SomeRoutine())`. A routine method does nothing until it's run or awaited, so starting a new one can never overlap the one it replaces.
- **Stopping:** a stopped routine's `finally` blocks run straight away. Routines stop when their object is destroyed and pause while it's inactive or the script is off. Errors are logged with the routine's name.
- **In the Inspector:** while playing, a slot shows what it's doing, e.g. `MoveTo · 0.4s`. Slots aren't saved with the scene.
- Routines run on the game loop after `Update`, not on other threads.

### Designing the Inspector

A script can describe how its Inspector looks in a `layout { }` block:

```csharp
// Assets/Scripts/Character.cs
string title = "Wanderer";
int strength = 10, dexterity = 12, constitution = 14, wisdom = 8, intellect = 13, charisma = 11;
float health = 80, maxHealth = 100;

layout {
    hide unlisted                       // show only what's listed (otherwise the rest follows)
    "Title" title                       // a field with its own label
    group "Abilities" {                 // a foldable section
        table2x3("STR" strength, "DEX" dexterity,
                 "CON" constitution, "WIS" wisdom,
                 "INT" intellect, "CHA" charisma)
    }
    vitals(health, maxHealth)           // a template from a .layout file
    tabs {
        tab "Look" { MeshRenderer.color  MeshRenderer.shape }   // fields of other components
        tab "Where" { Transform.position }
    }
    button "Full heal" -> Heal()        // calls a method of the script
}

void Heal() => health = maxHealth;
```

| Item | Meaning |
|---|---|
| `field`, `"Label" field` | A field of this script, optionally relabelled. |
| `Component.field` | A field of another component on the same object, including `Transform`. |
| `slider 0..10`, `tooltip "..."`, `readonly` | Go after a field. |
| `group "Title" { }` | A foldable section. |
| `row { a b c }` | Items side by side. |
| `tabs { tab "A" { } tab "B" { } }` | Tabs. |
| `tableCxR(...)` | A table of C columns and R rows, filled row by row. Each cell is `"Label" field`, a bare `field`, or `_` for an empty cell. |
| `label "text"`, `space`, `separator` | Decoration. |
| `button "Text" -> Method()` | A button that calls one of the script's methods. |
| `name(args)` | A template. |
| `hide unlisted` | Hides fields the layout doesn't mention. |

Templates go in `.layout` files anywhere in `Assets/`, and any script can use them:

```
// Assets/Layouts/Common.layout
template vitals(current, max) {
    group "Vitals" {
        "Health" current slider 0..100 tooltip "Hit points right now"
        "Max" max
    }
}
```

When an argument has its own label or modifiers, they win over the template's. Mistakes are reported with the file and line in the Console and in the Inspector. A layout with a syntax error falls back to the normal display; an unknown field shows a note in its place.

### Inspector attributes

Attributes on a script's fields change how they look in the Inspector, without a `layout { }` block. They affect only the editing: the value is saved and loaded the same.

```csharp
[Header("Movement")]
[Range(0, 10), Tooltip("Metres per second")] float speed = 5;
[Min(1)] int lives = 3;
[Space] [ReadOnly] float distanceTravelled;
[Multiline(4)] string notes = "";
[InspectorName("Hit Points")] float hp = 100;
```

| Attribute | Effect |
|---|---|
| `[Range(min, max)]` | A number becomes a slider; its value stays inside the range. |
| `[Min(x)]` | A number can't be set below `x` in the Inspector (it stays a plain field). |
| `[Tooltip("...")]` | Shown when the mouse rests on the field. |
| `[Header("...")]` | A bold heading above the field. |
| `[Space]`, `[Space(16)]` | Space above the field. |
| `[ReadOnly]` | Greyed out: you can't edit it in the Inspector (code still can). |
| `[Multiline(n)]` | A text field becomes a box `n` lines tall. |
| `[InspectorName("...")]` | The label, instead of the field's name made readable. |

They work on game scripts, data assets (below) and any component with public fields. A layout's own `slider 0..10`, `tooltip "..."` and `readonly` win over an attribute on the same field.

### Lists of your own classes

A script (or data asset) can hold **lists of its own small classes**, edited in the Inspector as an orderable list with a **+** in the corner. This is how you build something modular, like a gun made of pieces: a base class, a class for each piece, and a list of them.

```csharp
// GunActions.cs
public abstract class GunAction { public abstract void Run(Gun gun); }

public class Recoil : GunAction
{
    public float kick = 0.15f;
    public override void Run(Gun gun) => gun.Kick(kick);
    public override string ToString() => $"{kick} m";            // shown beside the name in the list
}

public class SpawnObject : GunAction
{
    public string prefab = "Crate";
    public Vector3 offset = new(0, 0, -1);
    public override void Run(Gun gun) => gun.SpawnAt(prefab, offset);
}

// Gun.cs
public List<GunAction> actions = new();
public void Fire() { foreach (var action in actions) action.Run(this); }
```

- **The list:** its header shows the count and a **+**. If the list's type can stand for several classes (an abstract class, or one with classes extending it), **+** opens a menu of every one that fits (by its name made readable, or its `[InspectorName("...")]`). If only one class fits, it adds one at once.
- **Each item** is a foldout titled with its number, its class and, if the class overrides `ToString()`, a short summary. Open it to edit its own fields (any visibility, like a script's), including nested lists and objects. A foldout stays with its item when it moves.
- **Reordering and editing the list:** drag an item onto another, or use its arrows; **×** removes it; right-click for Duplicate (a full copy, with its own copies of anything inside it), Move Up, Move Down and Remove. Every change is one undo step.
- **Also works for** arrays (`GunAction[]`), a single field of a class (`Tuning tuning;`, shown as None with + until you create one), and plain lists of numbers, text, vectors, enums, curves, scene objects and data assets (one field per item, with × and a right-click menu).
- **Saved in the scene** with each item's class (`"$type": "Recoil"`), so the list comes back as the same pieces in the same order, in scenes, prefabs, data assets and play mode. An item whose class has since been deleted or renamed is left out with a warning in the Console (the rest stay); an item's class needs a constructor with no parameters.
- A class counts as yours if it is declared in the project's scripts (or marked `[Serializable]`); scripts, components, data assets and scene objects are not held this way (use a field of that type instead). Items can point at scene objects.
- **Three ways to say what a list can hold,** whichever suits: a **base class** (`List<GunAction>`, as above), an **interface** (`List<IGunAction>`, every class that implements it is offered), or, for classes that share nothing, name them with **`[Accepts(...)]`** on a `List<object>`:

  ```csharp
  public class Recoil { public Vector2 pitch, yaw, spin; }
  public class MuzzleFlash { public string prefab = "Flash"; public float size = 1; }
  public class EjectCase { public int count = 1; }

  [Accepts(typeof(Recoil), typeof(MuzzleFlash), typeof(EjectCase))]
  public List<object> custom = new();       // + offers exactly these three, in this order

  void Fire()
  {
      foreach (var step in custom)
          switch (step)
          {
              case Recoil r: Kick(r.pitch, r.yaw, r.spin); break;
              case MuzzleFlash f: Spawn(f.prefab); break;
              case EjectCase e: /* ... */ break;
          }
  }
  ```

  The list is ordered the way the pieces take effect, each item shows its own fields (three `Vector2`s here), and it is saved with each item's class like any other. `[Accepts]` works on a single `object` field too (None, with + to choose one of the listed classes).
- The sample project's **Scripts Demo** scene has a **Blaster** with a `Gun` built this way (`Assets/Scripts/Gun.cs` and `GunActions.cs`): press Fire while playing and watch the pieces run in order. Add a class that extends `GunAction` and it joins the + menu. Next to it is a **Rifle** built the other way, with `[Accepts]` on a `List<object>` (`Assets/Scripts/Rifle.cs` and `RifleParts.cs`): its list offers Kick (three `Vector2` ranges: pitch, yaw, spin), Muzzle Flash and Eject Case, and **E** (the Interact action) fires them in the order you've set.

### Data assets

A **data asset** is data that lives in its own file instead of on an object in a scene: item definitions, enemy stats, dialogue, tuning numbers. Write a class that extends `DataAsset` (in a game script file that declares a class), make as many `.asset` files of it as you like with **New Data Asset** in the Project panel's menu, and fill them in in the Inspector.

```csharp
// Assets/Scripts/Weapon.cs
public class Weapon : DataAsset
{
    public string title = "Sword";
    [Range(0, 360)] public float damage = 90;
    [Min(0.1f)] public float cooldown = 0.5f;
}

// Assets/Scripts/Armed.cs: a script with a field of that class
Weapon weapon;                           // pick a Weapon asset for it in the Inspector
void Update() => Turn(0, weapon.damage * Time.Delta, 0);
```

- **The file** is plain JSON, `{"type": "Weapon", "fields": {"damage": 90}}`, so it reads well in git and can be edited as text (the Inspector's **Edit as Text**). Missing fields keep the class's defaults, unknown ones are ignored, and renaming a field in the class just means the old value is dropped on the next save.
- **Selecting an `.asset`** in the Project panel shows its fields in the Inspector (attributes apply), and edits are saved to the file as you make them. A change made by another program shows up in the Inspector at once.
- **A field of the class** shows a slot listing the project's `.asset` files of that class (and its subclasses); drop one on it or pick from the list. It is saved in the scene as the asset's path, so every object pointing at one file shares **one** object: change it in play and they all see it.
- **From code:** `DataAssets.Load<Weapon>("Assets/Items/Sword.asset")`, `DataAssets.All<Weapon>()` for every one in the project, `DataAssets.Create(typeof(Weapon))` for a new one in memory and `DataAssets.Save(asset, "Assets/Items/New.asset", out var error)` to write it. `asset.Name` and `asset.Path` say which file it is. Override `OnLoaded()` to work out anything derived from the values (it runs after the file is read, and again when the file changes).
- Renaming or moving the file updates the scenes, prefabs and other assets that point at it; a pointer to a file that's gone, or to an asset of another class, reads as empty.
- A data asset's fields can be numbers, text, colours, vectors, enums, curves, gradients and other data assets, all editable in the Inspector; not scene objects (an asset is outside any scene).
- **Not there yet:** editing lists in the Inspector (a list field is shown but read-only; edit the file as text), and shared base values that a data asset can override (use a field pointing at another asset).
- The sample's **Data Demo** scene has two cubes turning at the speed of the `Sword` and `Hammer` assets in `Assets/Items/`.

### Inspector templates

Built-in components and your own editor code share a small kit of reusable pieces, so an Inspector can show a setting the way it's best understood instead of as a row of numbers:

| Template | What it is | Used by |
|---|---|---|
| `gui.Segmented(label, ref index, options)` | A row of buttons with the chosen one lit; wraps onto more rows. For a handful of choices. | Light kind, Collider shape, Joint kind |
| `gui.RangeSlider(label, ref low, ref high, min, max)` | Two handles on one track, with both values shown. | Joint limits |
| `gui.Meter(label, fraction, text, tone)` | A filled bar for read-outs. | A joint's strain in Play |
| `gui.Callout(text, tone)` | A tinted box with a coloured edge: explanations and warnings that stand apart from fields. | Warnings and notes in most Inspectors |
| `NodeGraph.Draw(gui, id, height, state, nodes, links, options)` | A node graph: boxes with ports, curves between them, an endless surface to pan (middle/right drag, Space + drag) and zoom (wheel around the pointer, never scrolling the panel behind it), box and click selection, node dragging with snapping, dragging links from port to port with the valid ends lit and a reason shown for a refused one, a minimap, F to frame. It knows nothing about what the nodes mean: describe `GraphNode`s (title, icon, badge, input and output `GraphPort`s) and `GraphLink`s each frame, keep one `NodeGraphState` per graph (camera, selection, `Positions` to save), and act on the `NodeGraphResult`: `Connect`, `DroppedOnEmpty`, `DeleteLinks`/`DeleteNodes`, `Moved`, `Activated` (double-click), `Context` (right-click). `NodeGraphOptions.Validate` says which joins are allowed. Needs `gui.Canvas` with height 0 to fill the panel; `gui.OpenPopup(id)` / `gui.Popup(id)` open the menus it asks for. | Scene & Menu Flow |
| `gui.Canvas(id, height)` | A full-width box (height 0: all the room left) to draw into with the `Overlay*` methods (coordinates start at its top-left), plus `OverlayPolygon` for seamless fills. | The diagrams below |
| `InspectorDiagrams.Walkable / HingeRange` | Small live drawings of what the values mean where the Scene view can't show them: the slope and step a character can climb (to scale against its capsule), a hinge's swing. | Character Controller, Joint |
| `TransformInspector` | A small button at the end of Position, Rotation and Scale that puts it back (0, 0, 1; greyed when it already is), **Keep proportions** (change one scale number and the others follow by the same factor), **Select Parent**, and **Reset All**. Resets are undoable and work in Global view too. | Transform |
| `RigidbodyInspector` | A body is moved **By physics** or **By you** (kinematic), and only the settings that apply show; warnings for a missing collider or no mass; while playing, live speed and spin meters and whether it is asleep. | Rigidbody |
| `MaterialPreview` | A picture of what a MeshRenderer looks like, in the **Preview** section (closed until you open it, and nothing is drawn while it's closed): its shape or model, the whole shader stack and textures, drawn by the real renderer into a little scene of its own (turning slowly under a light) and redrawn every frame, so a changed setting shows at once. Shiny surfaces reflect a flat ambient colour there (the preview takes no part in reflection captures, so it can't disturb the real scene's). `SceneRenderer.RenderPreview` is the entry point for previews of your own. | MeshRenderer |
| `gui.Slot(label, name, options)` | One slot for anything held by reference: it shows what it holds (an image shows the image, with its size and any transparency; models, sounds, shaders and scenes show an icon and details), takes drops, and a click opens a **searchable list** (type to filter, Enter takes the first, None empties it). Double-click or right-click > Show in Project reveals the file. `AssetSlots` has the ready-made options: `Image`, `Model`, `Clip`, `Shader`, `Scene`, `Object`. | Model, textures (shader, particle, terrain), audio clip, shaders and Add Layer, scene links, Joint's Connected Body, script fields of type `Entity` |
| `gui.CurveField(label, curve, min, max)` | A curve editor: drag keys, double-click to add or remove one, right-click for straight lines and ready-made shapes. Edits the curve in place. | Size Over Life, custom audio rolloff, any script field of type `Curve` |
| `gui.GradientField(label, gradient)` | A gradient editor over a chequerboard: markers to drag, double-click to add a stop, right-click to delete or pick a ready-made one; the chosen stop's colour and place underneath. | Color Over Life, any script field of type `Gradient` |
| `VolumeDiagrams.LookCard / FocusPlot / FogPlot` | Previews worked out with the renderer's own sums (`PostSettings.Grade`, `FocusBlur`, `FogCover`): where the focus is sharp, how fog builds with distance, and (in a closed Preview section) a test card of greys and colours run through a Volume's effects. | Volume |
| `InspectorDiagrams.FocalLength / HorizontalFov` | What lens a field of view is like, in words. | Camera |
| `members.DrawToggleSegments(...)`, `members.Draw(..., custom:)` | A bool as two named choices; or any widget of your own for a field, keeping its undo and prefab marks. | Volume's Applies |
| `InspectorDiagrams.RolloffGraph` | How loud a sound is at each distance, with the minimum distance marked, and where the listener is on it. | Audio Source |
| `AudioWaveform`, `AudioPreview.Draw` | A sound's peaks per slice and channel (worked out once per clip), its loudness, clipping, silences and loop jump, pitch and volume in words, and the waveform drawn as a canvas you can click to listen from there. | Audio Source, sound files in the Project panel |
| `gui.CanvasButton(id, height, selected)` and `gui.OverlayTexture(texture, min, max)` | A canvas that is a whole clickable row (lights on hover, an edge when selected) for list items that draw their own content; and a way to put a CPU image (a thumbnail, a map) into a canvas. | Terrain layer cards and map |
| `ProbeDiagrams`, `ProbeCapturePreview` | A reflection probe's box seen from above and from the side with its shiny objects coloured by how much they reflect it; the six views a probe captures, drawn through `SceneRenderer.RenderPreview` from its position; video memory and refresh cost in words. | Reflection Probe |
| `gui.CanvasPointer` | Where the mouse is in the last canvas, so a drawing can be its own control: click a dot to anchor, a square to align. | UI elements |
| `UIDiagrams` | The element laid out on the reference screen exactly as the game does it, anchor changes that snap or keep place, the grid hit tests, the methods a button can call. | UI elements |
| `TerrainMap` | A top-down hill-shaded, paint-coloured map of the ground (and what Generate Hills or Auto Paint *would* make, drawn from a scratch copy). | Terrain |
| `members.Draw(..., style: FieldStyle.Segmented)` | Shows any enum field as segments, keeping undo, prefab overrides and per-field highlighting. | |
| `members.DrawRange(gui, editor, target, lowMember, highMember, label, min, max)` | Two float members on one range slider, undone as one step. | |

**Curves and gradients in your own scripts:** declare a field of type `Curve` or `Gradient` and it gets the editors in the Inspector, saved with the scene:

```csharp
Curve falloff = Curve.EaseInOut();                       // Linear(a, b), Constant(v), Bell(peak), EaseIn(a, b)
Gradient heat = Gradient.Fade(Color.Red, Color.Blue);    // Solid, FadeOut, Fire, RedToGreen

void Update() { var power = falloff.Evaluate(Time.Elapsed % 1); var colour = heat.Evaluate(power); }
```

A curve holds its end values outside 0..1, and smooth segments never overshoot their keys. The Particle System's `SizeOverLife` and `ColorOverLife` (and the Audio Source's `RolloffCurve`) are the same types; left empty, a system keeps using its straight End Size and End Colour.

Every vector field (Position, Size, Anchor...) now has a red, green or blue edge on its X, Y and Z boxes.

### Presets are files

A preset is a `.preset` file: a component's values, saved as JSON named as in a scene file.

```json
{ "component": "ParticleSystem", "values": { "rate": 40, "blend": "Additive", "intensity": 1.6 } }
```

- **Apply:** right-click a component's title > **Presets** lists the ones for that kind of component; choosing one gives the component those values (one undo step; it stays on or off as it was, and keeps its place in the list). A preset may list only some values, and then only those change. The Particle System's **Preset** dropdown shows the same list.
- **Save:** **Presets > Save as Preset** writes the component's values to `Assets/Presets/{Component}/{Component}.preset` (a number is added when the name is taken) and selects it in the Project panel. Rename it there; the file's name is the preset's. It works for any built-in component, not for scripts.
- **Anywhere in `Assets/`:** the editor reads every `.preset` file in the project. A file that isn't a preset is reported once in the Console and skipped.
- **The editor's own are files too:** the eight particle effects (Fire, Smoke, Sparks, Explosion, Rain, Snow, Magic, Fountain) are listed under **Built in > Presets**. Select one to see its values; **Copy to Assets to Edit** puts it in `Assets/Presets/ParticleSystem/Fire.preset`. A project preset with the same component and name **replaces** the editor's: the Preset dropdown, the Presets menu and **GameObject > Effects** all use yours. (`ParticleSystem.Spawn(ParticlePreset.Fire, ...)` in a script still uses the editor's.)
- **Components:** **Built in > Components** has the same idea for Inspectors: select a component and **Copy Inspector to Assets to Edit**.

### Inspectors are files

Every component's Inspector is a method with `[ComponentInspector(typeof(Light))]`, and the editor's own are registered exactly the same way, so a project can take any of them over:

- **Right-click a component's title** and choose **Edit Inspector...** (or **Create Inspector...** for a component with none). The editor's own Inspector is copied into `Assets/Editor/Inspectors/LightInspector.cs` and opened in the Code window. Save and it takes effect at once; the component now draws with your file. Delete the file to go back.
- **Switching:** while a project Inspector exists, the menu offers **Use the Built-in Inspector** (and **Use the Project's Inspector** to switch back), to compare or to get on while yours is half finished. The choice is remembered in the editor's preferences, not in the project.
- **A mistake can't leave a hole:** an Inspector that throws is reported in the Console and in the Inspector, and the editor's own draws in its place. If a folder of editor scripts doesn't compile, the last good build stays, as for all editor scripts.
- **The method:** `static void Draw(Gui gui, IEditorContext editor, Light light, MemberEditor members)` in any static class. `members.Draw(gui, editor, light, member)` draws one field with undo and prefab marks, and `members.DrawAll(gui, editor, light)` the plain list; everything in the [template kit](#inspector-templates) is available. Editor scripts see `Geewiz.Editor.Builtins` (where the kit lives) without a `using`. It applies to a component type and its subclasses unless one has its own, and a project's beats the editor's.
- **Copies know where they came from:** a copy starts with a line naming the built-in class and a fingerprint of its code. If a later editor changes that Inspector, the menu shows **Update Inspector from Built-in...**: it writes the current one and keeps yours beside it as `LightInspector.cs.old`.
- **Extensions** can register Inspectors the same way: any `[ComponentInspector]` method in a loaded assembly.

**The right-click menu on a component's title** has: **Reset** (back to how a new one starts, keeping it on or off and where it sits in the list), **Remove Component**, **Move Up** and **Move Down**, **Copy Component** and **Paste Component Values** (onto another component of the same kind; one undo step), the Inspector items above, and **Edit Script** for a script. Everything is undoable.

## Editor scripts

C# files in a project's `Assets/Editor/` folder are compiled by the editor itself with Roslyn; there's no project file and no build step. Save a file and, about a quarter of a second later, it's recompiled and reloaded. Open panels stay where they are and keep their `[Persist]` values. Scripts use the same API as extensions (below). The common usings (`System`, `System.Linq`, `System.Numerics`, `Geewiz.Core`, `Geewiz.Editor`, ...) are implicit.

```csharp
// MyProject/Assets/Editor/HelloPanel.cs
[Panel("Hello")]
public sealed class HelloPanel : EditorPanel
{
    [Persist] int _clicks;
    protected override void OnGui(Gui gui)
    {
        if (gui.Button($"Clicked {_clicks} times")) _clicks++;
    }
}
```

- **Window > Scripts** opens a project, shows compile status and errors, and creates new scripts from templates. Click an error to open the file at that line: VS Code is used if `code` is on your PATH. To use another editor, set the `geewiz.scripts.editorCommand` preference, e.g. `rider --line {line} {file}`.
- **One assembly per folder:** the files directly in `Assets/Editor/` form one assembly, and each subfolder (`Assets/Editor/Tools/`, ...) forms its own. A compile error only blocks its own folder. Folders can't reference each other yet.
- **A failed compile keeps the last good build running,** so a typo never takes your tools away.
- **Statics reset on reload.** Keep state in `[Persist]` fields or preferences. Undo history that references reloaded code is cleared.
- **Scripts only see .NET and the public editor API,** not ImGui or the editor's internals, the same as extension DLLs.
- **Cmd+R** (Scripts: Recompile All) forces a full recompile.

## Writing an extension

Create a class library that references `Geewiz.Editor.Api` with `Private="false"` (the editor supplies it at runtime). [samples/HelloExtension](samples/HelloExtension/Hello.cs) shows every feature.

```csharp
using Geewiz.Core;
using Geewiz.Editor;

[Panel("Hello", Zone = DockZone.Right)]          // appears under Window > Hello
public sealed class HelloPanel : EditorPanel
{
    [Persist] int _clicks;                         // saved with the workspace, kept across reloads

    protected override void OnGui(Gui gui)
    {
        if (gui.Button($"Clicked {_clicks} times"))
            Editor.Undo.Execute("Click", () => _clicks++, () => _clicks--);
    }
}

public static class HelloCommands
{
    [MenuItem("Tools/Say Hi", Shortcut = "Cmd+Shift+H")]   // menu + palette + shortcut
    static void SayHi(IEditorContext editor) => Log.Info("Hi");
}

public sealed class HelloExtension : IEditorExtension    // optional entry point
{
    public void OnLoad(IEditorContext editor) => editor.Events.Update += () => { /* every frame */ };
}
```

Prebuilt DLLs suit tools shared across projects; for project-specific tools, editor scripts (above) are quicker. Load a DLL from **Window > Extensions** or with `--extension`. After rebuilding, press **Reload** there, or run **Extensions: Reload All** from the palette. Open panels stay where they are and keep their `[Persist]` values.

### API at a glance (`Geewiz.Editor.Api`)

- **`[Panel]` / `EditorPanel`**: a dockable panel. It has a default zone (Center/Left/Right/Bottom/Floating), single or multiple instances, and a generated Window menu toggle. Lifecycle: `OnOpen`, `OnGui(Gui)`, `OnClose`. A panel that throws is paused with a Retry button instead of crashing the editor.
- **`[ComponentInspector(typeof(T))]`**: a static method that draws a component type's Inspector (see [Inspectors are files](#inspectors-are-files)). `editor.Inspectors` looks them up, lists the editor's own, and switches a type back to the built-in.
- **`[MenuItem]`**: a static method that becomes a command, with an optional `Shortcut`, `Order` (a gap of 10 or more inserts a separator) and `Validate` method.
- **`EditorCommand`**: the same thing built from code, e.g. palette-only commands.
- **`Gui`**: immediate-mode widgets (text, buttons, fields, sliders, vectors, colours, dropdowns, sections, trees, scroll areas). Extensions never depend on ImGui directly.
- **`UndoStack`** (`Editor.Undo`): undo and redo with merging, groups and dirty tracking. `UndoableEdit<T>` turns a whole slider drag or typing session into one undo step.
- **`ISelection`** (`Editor.Selection`): the shared selection, so one panel can drive another.
- **`IPreferences`** (`Editor.Preferences`): persistent JSON preferences. Prefix keys with your extension's name.
- **`IEditorEvents`** (`Editor.Events`): `Update` (every frame) and `Quitting`.
- **`IScenes`** (`Editor.Scenes`): the active scene, open/new/save, and undoable create/delete/duplicate/add-component.
- **`IGraphics`** (`Editor.Graphics`): render textures for viewports (`gui.Viewport` shows one and returns mouse input), with clear, 3D lines, and lit mesh drawing (`DrawMesh` with a `Lighting`). Textures are freed automatically when an extension unloads.
- **`IPlayMode`** (`Editor.PlayMode`): Play/Pause/Step/Stop, `StateChanged`, and `Tick` for each simulated frame.
- **`IProject`** (`Editor.Project`): the open project folder; open a file in the code editor; reveal in Finder.
- **`IInspectable`**: lets an object draw its own Inspector. **`MemberEdit`** records an undoable field or property change.

### Unloading rules

Each extension DLL loads into its own collectible `AssemblyLoadContext`. On unload the editor:
- removes everything the extension registered (commands, panels, event handlers, selected objects),
- clears undo history that references its code,
- checks the memory is actually released. **Window > Extensions** reports any leak.

To stay unloadable, avoid threads, timers and subscriptions to things outside the editor API, or stop them in `IEditorExtension.OnUnload`.

## Layout

| Project | Role |
|---|---|
| `Geewiz.Core` | Logging and shared utilities. No UI, no editor. |
| `Geewiz.Runtime` | What games reference: scenes, entities, transforms, components, primitive meshes, scene files. No editor code. |
| `Geewiz.Editor.Api` | Public API extensions build against. No UI-library dependency. |
| `Geewiz.Projects` | Project files: `project.json`, deterministic `.geewiz` archives, working copies with recovery, `.gwpkg` packages. No UI. |
| `Geewiz.Scripting` | Roslyn compiler for editor and game scripts (class-free scripts, layout blocks, in-memory assembly + debug symbols, diagnostics). |
| `Geewiz.Editor.Builtins` | The standard panels (Scene, Game, Hierarchy, Inspector, Project, Console) and scene commands, built against the public API only. |
| `Geewiz.Editor` | The app (`Geewiz.Editor.Host`): window, render loop, OpenGL backend, docking shell, play toolbar, extension host, script host. |
| `samples/HelloExtension` | Sample extension DLL using the whole API. |
| `samples/SampleProject` | Sample project: game scripts (Spinner, Bobber, a Character with an Inspector layout), a `.layout` template file, and editor scripts (a Notes panel, and dice commands in their own folder). |
| `tests/Geewiz.Editor.Tests` | xUnit tests, including loading and unloading the sample DLL and hot reloading scripts, each with a leak check. |

Rule: `Runtime` must never reference any `Editor.*` project.

## Credits

The UI font is [Figtree](https://fonts.google.com/specimen/Figtree) (Regular and SemiBold, from Google Fonts) by The Figtree Project Authors, used under the SIL Open Font License 1.1 ([license](src/Geewiz.Editor/Assets/Fonts/Figtree-OFL.txt)).

## Roadmap

- **M0** (done): window, render loop, ImGui docking, menu bar, status bar, layout saved on exit
- **M1** (done): panel registry, layout save/load/reset, command registry, shortcuts, command palette, undo stack
- **M2** (done): extension API (`[Panel]`, `[MenuItem]`, `[Persist]`, `Gui`, selection, preferences, events), extension DLL load/unload/reload
- **M3** (done): editor scripts: Roslyn compiles a project's `Editor/` folder (one assembly per subfolder), with a file watcher, hot reload that keeps panel state, a Scripts panel, and clickable errors
- **M4** (done): Scene View (orbit camera, grid), Game View (resolution presets), Console, Project browser, Inspector (reflection + `IInspectable`), all in an API-only assembly; graphics API with render textures; Play/Pause/Step
- **M5** (done): projects as a folder (for git) or a single deterministic `.geewiz` file (to move and share), with working copies, crash recovery, Save a Copy and conversion between the two forms; `.gwpkg` packages with an import preview; CLI tools and a git diff driver
- **M6** (done): scenes: entities, transforms, MeshRenderer/Camera/Light, six primitives, lit rendering, Hierarchy, click-to-select, entity Inspector, undoable create/duplicate/delete, JSON `.scene` files
- **M7** (done): move / rotate / scale gizmos with snapping, global/local axes, multi-object editing and undo; `Gui` viewport overlay drawing
- **M8** (done): built-in code editor: syntax highlighting, code completion, signature help and hover docs, Inspector editing, tabbed Code window, built-in "open at line" for errors
- **M9** (in progress):
  - Done: Unity-style project layout with everything you add in `Assets/`; class-free game scripts with `Maths`, `Noise`, `Ease`, `Color`, `Time` and `Input`; Play mode running scripts on a scene copy, with hot reload; the Inspector layout language with tables and templates; local and global transform tabs.
  - Done: shaders: nine built-ins, shader layers, `.shader` files with Inspector settings, drag-and-drop onto MeshRenderers; × on component headers to remove them.
  - Done: debug drawing from scripts: lines, rays, arrows, boxes, spheres, capsules, cones, circles, paths, planes, raycast hits and text, for a frame or a number of seconds, with an optional depth test, shown in the Scene and Game views with a Debug switch each.
  - Done: a profiler: per-frame timings of the editor, rendering, physics, AI, animation and every script method, with memory allocated per scope, counters, a clickable frame chart, hierarchy, flat and timeline views, pause on spike, copyable reports and saved captures.
  - Done: skeletal animation: skins and animation clips from glTF/GLB and FBX, an `Animator` with a single looping clip or a `.animator` state machine (parameters, blend trees, transitions with fades and exit times, events), root motion, an Inspector with a clip preview scrubber and live parameters, bones in the Scene view, and a sample tentacle.
  - Done: pathfinding: a `NavMeshSurface` baked from the scene's static colliders and terrain (DotRecast), `NavAgent` walking round obstacles, `NavMesh` path, sample, raycast and random-point queries, `NavAgent.MoveTo` for Planner actions, Inspectors, and the mesh and agent paths in the Scene view.
  - Done: AI planning: a `Planner` component, `.htn` domain files (facts, tasks with ordered methods, actions with conditions and effects) written as plain text, actions that run script methods, replanning when something more important comes up, an Inspector showing the plan and facts, and a sample guard.
  - Done: physics with Jolt (first built on BepuPhysics): Rigidbody, box, sphere and capsule colliders, triggers, bounciness, raycasts, hit and trigger events, a Project Settings panel.
  - Done: prefabs: making them by dragging into the Project panel, placing copies, automatic per-field overrides (bold, with revert), Apply/Revert/Unpack, live updates, `Spawn` by name.
  - Done: Project panel basics: right-click menus (new folder/script/shader/scene, rename, duplicate, Move to Trash), search, icon view with drag-to-move.
  - Done: game UI: canvases with panels, text, buttons, sliders and toggles; anchored layout scaled to the screen; clicks and drags in Play.
  - Done: per-scene environment: gradient or flat sky with a sun, sky-tinted ambient light, linear or exponential fog, presets.
  - Done: input actions (Button, Axis, Vector) bound to keys, mouse and gamepad, edited in Project Settings; Play and Stop switch between the Game and Scene views.
  - Done: routines: `async Routine` methods run in slots that hold one routine at a time; a new one replaces the old, whose `finally` runs.
  - Done: point and spot lights; shadows from the main directional light (hard or soft, with strength, resolution, distance and bias), and per-object Cast and Receive Shadows.
  - Done: area and mesh lights; soft shadows from point, spot, area and mesh lights; cascaded directional shadows with blending, set in Project Settings > Graphics; lower-detail shadows for far lights.
  - Done: Hierarchy right-click menu, drag to parent and reorder.
  - Done: the mouse like Unity's: game-pixel positions, pressed/released, `Camera.ScreenPointToRay` and friends, mouse raycasts, OnMouse events, cursor hide and lock.
  - Done: a physically based sky: a planet's atmosphere with air, haze and ozone layers, refraction, the sun set by time of day, golden-hour light and ambient, and atmosphere fog.
  - Done: volumetric clouds with shadows; per-light sky discs (size, tint, limb darkening, flare).
  - Done: one Collider with a shape dropdown; joints (fixed, hinge, ball, slider, spring, rope) with limits, motors and break force; more physics queries and pushes.
  - Done: tweens and sequences; more maths helpers.
  - Done: FBX, OBJ and glTF models on MeshRenderers.
  - Done: textures: images in shader slots with tiling and offset, UVs on every primitive, and models finding their own images.
  - Done: reflections: a captured sky cube, reflection probes with box projection, and screen-space reflections.
  - Done: HDR frames with post-processing volumes (exposure, tonemapping, bloom, colour grading, vignette, grain, ambient occlusion, FXAA), and a physically based shader with normal maps, emission and sky reflections.
  - Done: the Cel shader and Outline ink lines.
  - Done: scene kinds (world, menu, loading), Scene Links and loading screens with preloading.
  - Done: Scene view icons for cameras and lights; Hierarchy tickboxes; dragging without selecting.
  - Done: audio: WAV, OGG and MP3 clips, Audio Source and Audio Listener, positional sound, mixer buses in Project Settings, music cross-fades, one-shots.
  - Done: character controller: slides along walls, climbs stairs and slopes, falls and jumps, with capsule sweep queries for scripts.
  - Done: depth of field: a depth-based blur with a focus distance, range and blur size, as a Volume effect.
  - Done: volumetric fog: raymarched haze lit by the sun (with shadow shafts), the sky and point and spot lights, as a Volume effect.
  - Done: File > Build Game: a folder with the engine, the project and launchers that run the game full-window, starting in the scene you chose.
  - Done: terrain: a heightfield with sculpt and paint brushes (undoable strokes), four painted layers, generated hills, heightmap import, chunked levels of detail with skirts, shadows, solid physics and a script API.
  - Done: particles: a CPU-simulated particle system with presets, emitter shapes, lifetime curves, flipbooks, additive and alpha blending, instanced billboards and stretched sparks, and a live Scene view preview.
  - Done: layers: 32 per object, a collision matrix and names in Project Settings, and `layerMask` on every physics query (the controller follows the matrix too).
  - Done: scene merging by object id (a git merge driver for `.scene` and `.prefab`, `setup-git`).
  - Done: Unity pain points: keep Play-mode changes (per component, the transform or the whole object, one undo step after Stop), Used By for any project file, and Assets > Find Unused Assets.
  - Done: presets are files: `.preset` files hold a component's values; the particle effects are the editor's own, listed under Built in > Presets; a project's preset of the same name replaces them; Save as Preset on any component.
  - Done: Inspectors are files: the editor's Inspectors register like any project's, so a project's own takes over a component's (Edit Inspector... copies the built-in source into `Assets/Editor/Inspectors/`), and the right-click menu on a component's title resets, removes, reorders, copies and pastes it.
  - Done: editor niceties: copyable, selectable Console errors with full details; files dragged in from Finder are copied into the project; Shift+drag pans the Scene view; dragging a number hides and holds the pointer, then puts it back where you pressed.
