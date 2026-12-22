# Geewiz

See [Code libraries](docs/code-libraries.md) for the script-facing maths, quaternion, time, transform, and debugging APIs.

A C# game engine and editor: a dockable, user-extensible workspace. Currently at **M9** (see the Roadmap): scenes of entities edited in a Unity-style workspace (Scene, Game, Hierarchy, Inspector, Project, Console, Play mode), game and editor scripts in C# that hot reload as you save them, physics, animation, terrain, vegetation, water and a physically based outdoor renderer on Vulkan (see [Photographic outdoor light](#photographic-outdoor-light)). Projects are folders or single `.geewiz` files, with `.gwpkg` packages and an extension API.

## Run

Download the editor from [Releases](https://github.com/doods-irl/geewiz/releases) and follow the [installation guide](docs/install.md). Pushing a `v*` tag builds and publishes installers after tests pass. Tags containing a hyphen are prereleases. A manual CI run on a branch builds artifacts without publishing.

The editor and player use Vulkan for every view and for the interface. To run from source, install the .NET 10 SDK, a Vulkan driver, and the shader compilers `glslc` and `glslangValidator` on your PATH. See the [Vulkan backend guide](docs/vulkan-backend.md#vulkan-only-december-2026) for diagnostics and capture settings.

```bash
dotnet run --project src/Geewiz.Editor
dotnet test
```

Every pull request and push to `main` is built and tested on GitHub (`.github/workflows/ci.yml`, Ubuntu, no GPU). Tests that need the sample's licensed models or baked lighting, which aren't in the repository, are skipped there and on any fresh clone. The renderer's tests draw with Vulkan and pass without checking anything on a machine that has no Vulkan device. On a machine that must have one (your own, or a CI runner with a GPU), set `GEEWIZ_REQUIRE_VULKAN=1` so a missing device fails them instead.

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

Settings live in `~/.local/share/Geewiz/` on Linux (`~/Library/Application Support/Geewiz/` on macOS):
- `workspace.json`: open panels, their `[Persist]` state, and docking. Saved on exit.
- `Layouts/`: named layouts.
- `preferences.json`: preferences. One worth knowing: `geewiz.editor.idleFps` (default 30). Once you haven't touched the editor for a second, outside Play mode and while no scripts are building, it draws that many frames a second instead of the screen's rate, and goes back to full speed on the next key, click or pointer move. **Window > Save Power When Idle** turns it on and off (off sets it to 0). Bakes and simulations run on their own threads, so they aren't slowed.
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
| `--exec key:Ctrl+F` | A step that taps a key, holding the modifiers named before it (Ctrl, Shift, Alt, Cmd) (dev/test) |
| `--exec wait:300` | A step that pauses that many milliseconds, for work finishing on another thread such as a search (dev/test) |
| `--exec open-code:Assets/Scripts/A.cs:7:5` | A step that opens a file in the Code window at a line and column, with the keyboard in the text (dev/test) |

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

## The Island sample scene

Open **Island** (Assets/Scenes/Island.scene in the sample project) for everything the engine can grow, in one place: an island made by the terrain simulator (800 m, **Islands** style, with the beach's sand and the jungle's floor repainted warmer), an ocean with shallows, foam and a sunset glitter path, **grass with flowers** over the jungle floor, about 2,700 painted **trees** (palms on the beach, oaks, birches, pines on the heights, bushes), **ground cover** (ferns, leaf litter, mushrooms, fallen branches and clover under the trees; pebbles and driftwood on the sand), **boulders and crags** (generated rock models, saved as `.obj` files, drawn with the Detail shader's moss and grain), a **wooden dock** with a lantern, a **rowing boat** that floats, a **campfire** (flames and a warm light) on the sand, **fireflies**, a low **golden-hour sun** with soft shadows and volumetric clouds, and a global volume with ACES, bloom, ambient occlusion and **volumetric fog** for the sun's beams. **Main Camera** stands on the beach looking along the dock; **Camera Overview**, **Camera Forest** and **Camera Forest Floor** are switched off: turn one on (and the main one off) to see the island from the sea, from the tree line towards the sun, and from among the ferns. It is a big scene (about 100 ms on the CPU in a debug build on the dev Mac and 60+ fps): lower the grass and tree draw distances first if you need more.

It is built from code, and can be rebuilt: `GEEWIZ_BUILD_ISLAND=1 dotnet test tests/Geewiz.Editor.Tests --filter IslandSceneBuilder` runs `IslandSceneBuilder`, which simulates the land (change `SEED`, `ITER`, `SCALE`), places everything by rules (a beach is found by walking out from the middle, and the dock, boat and fire go there), writes the scene, `Assets/Scatter/Island Trees.scatter` and `Island Rocks.scatter` and the rock models, and takes a few environment settings for the look (`SUNYAW`, `ELEV`, `FOG`, `EXPO`, `TREES`, `CAMERA=beach|overview|forest|floor|rocks`).

## Scenes

A scene is a tree of **entities**, each with a **transform** (position, rotation in degrees, scale, relative to its parent) and **components**:

| Component | What it does |
|---|---|
| `MeshRenderer` | Draws a primitive shape (Cube, Sphere, Capsule, Cylinder, Plane, Quad) or a 3D model file (see 3D models below) with a shader (see Shaders below) |
| `MeshInstances` | Draws the object's MeshRenderer many times in one draw call (see Mesh instances below) |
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
- **Searching the Hierarchy:** type in the search box under **Create…** to list every object whose name has all the words in it, wherever it sits, with its parents beside it; `t:Light` (or any part of a component's name) finds objects with that component, and the two mix (`lamp t:light`). Click, Shift-click and the right-click menu work on the results as on the tree; Escape clears the search.
- **Renaming in the Hierarchy:** F2 (or right-click > Rename) turns the selected row into a name field; Enter or clicking away keeps the new name (one undo step), Escape doesn't.
- **Arrow keys in the Hierarchy:** with the Hierarchy focused, Up and Down move the selection a row (hold to keep going, through search results too), Right unfolds the selected object or steps into its first child, Left folds it or steps out to its parent. The selected row stays in view.
- **The Hierarchy follows the selection:** pick an object in the Scene view (or anywhere but the Hierarchy) and the Hierarchy unfolds the rows above it and scrolls it into view.
- **No freeze on a scene's first draw:** a shader the editor hasn't compiled before (a new scene's materials, or every shader after the engine's shaders change) is compiled in the background, all of them side by side, and the objects that use it appear when it's ready (the status bar says "Compiling n shaders..."). Opening the Physics Playground with nothing compiled used to stop the editor for about 6 seconds; now the frame takes about 0.4 s and the objects fill in within a second. Captures, benchmarks, scripted runs and games still wait, so every frame they draw is complete (`GEEWIZ_BACKGROUND_SHADERS=1` turns the background compiling on for them, to check it).
- **Big scenes stay quick:** the Hierarchy and Console only draw the rows on screen, so a scene of thousands of objects (or a full log) costs what a screenful does.
- **Transform tools:** **W** move (drag an arrow or a plane square), **E** rotate (drag a ring), **R** scale (drag an axis, or the centre box for all three). **X** switches between global and local axes. Hold **Cmd/Ctrl** to snap (1 unit, 15°, 0.1). Each drag is one undo step, and with several objects selected, rotation turns them around their shared centre. The handles keep a constant on-screen size and draw on top of the scene.
- **Editing:** the Inspector edits the name, active state, transform and component fields, adds components, and removes them with the × on a component's header. The checkbox on a header turns a component off without removing it: a renderer isn't drawn, a light doesn't light, a camera isn't used, and a script doesn't run (scripts can set `Enabled` too). Labels sit in a column on the left, with the fields lined up to their right. **Cmd+D** duplicates, **Cmd+Backspace** deletes, **F** frames the selection, and double-clicking in the Hierarchy frames too. Everything is undoable.
- **Find a component or script** filters the Add Component list. Type part of a name, such as `network trans`. A single match gets an Add button. The same Inspector offers missing physics components for a joint and can set up a slider or toggle for a UI setting binding.
- **Duplicating connected objects** keeps joint connections and direct script entity fields within the duplicated selection. References to unselected objects stay external.
- **Parenting:** drag an object onto another in the Hierarchy to make it a child; it keeps its place in the world. Drop between rows to reorder (a line shows where), or on empty space to move it to the top level. Dragging a selected object moves the whole selection.
- **Right-click an object** in the Hierarchy for Create Empty Child, Duplicate, Delete, Unparent and Frame. **Edit > Select All** (Cmd+A) selects everything.
- **Unsaved work survives a crash:** while the scene or a code file has unsaved changes, a copy is kept (at most every 20 seconds, only after something changed) in the project's `Library/Recovery`, never over your files. Saving or quitting normally clears it. If the editor crashes or the power goes, the next time the project opens **Recover Unsaved Work** (also **File > Recover Unsaved Work**) lists what was left: **Restore** brings a scene back as the open scene, unsaved, and a code file's text back into its document as an edit you can undo; **Discard** throws a copy away. Copies that match the file on disk aren't offered, and two editors on one project never see each other's live copies.
- **Saving:** scenes are `.scene` files: indented JSON with entities nested as in the Hierarchy, so they read, diff and merge reasonably in git. **Cmd+S** saves the scene (new scenes go in `Assets/Scenes/`) and, for a `.geewiz` project, packs the project. Switching scenes or projects, or quitting, saves first.
- **Opening:** a project opens `Assets/Scenes/Main.scene`, or else its first scene. **File > New Scene** (Cmd+N) starts another, and double-clicking a `.scene` in the Project panel opens it.
### Keeping what you changed in Play mode

Play runs on a copy of the scene and Stop throws it away, so tuning a value while the game runs normally means writing it down and typing it in again. Instead, while playing:

- **Right-click a component's title > Keep *Component* After Stop** gives the scene you are editing that component's current values. **Right-click the Transform's title > Keep Transform After Stop** does the same for position, rotation and scale, and **Keep Everything on This Object After Stop** takes the name, active state, layer, transform and every component.
- The values are in the scene when you stop (marked as changed, so it asks to save), and **one undo step** takes them back. A component you added while playing is added too.
- It only works for objects that were in the scene before Play: one made while playing, or after the game goes to another scene, has nothing to be kept in, and the Console says so.

### Finding what uses what

- **Select a file in the Project panel and open Used By** (closed until you open it, and it reads nothing while closed) to see every file that refers to it, with a count; click one to go to it. Images, models, sounds, shaders and prefabs are found by path in scenes, prefabs, shaders, layouts, presets and scripts (a script that writes just `"Boom.wav"` counts too). A scene is found by name from Scene Links and `Game.LoadScene("Name")`; a script from the scenes that add it. "Nothing in the project refers to it" is the answer you were after.
- **Assets > Find Unused Assets** lists, in the Console, every image, model, sound, shader and prefab nothing refers to. Scenes and scripts are left out (they are started by hand or by the game), and a script that builds a name at run time, or a model's texture found by name, can't be seen, so treat the list as a short list to check.

### Editing several objects at once

Open **Selection tools** in the Inspector to align world X, Y or Z to the last selected object. Search for a component or script
to add it where missing, enable, disable or remove it in one undo step. Choose a numbered slot for colliders and joints.

Select several objects (Ctrl- or Shift-click in the Hierarchy) and the Inspector edits them together: it shows the active object's components, and a
change to any field goes to every selected object that has it, as one undo step that gives each object its own value back. A field marked **≠** differs
between them (the active object's value is shown). Components only some of them have say so in their header ("· on 2 of 3"). The transform (local or
global), the name, the active box and every field an Inspector draws through the standard field editor take part; a few hand-drawn controls (buttons,
special pickers) still act on the active object alone.

### Checking the whole project

In **Window > Project Check**, choose **Preview repairs for open scene** or open a scene from its report with **Preview scene repairs**.
Review and tick individual fixes or select all. Repairs can add missing bodies, box colliders, network objects and text components,
reset invalid dynamic mass to 1 kg and clear self-referencing menu Back links. Each batch affects one scene and takes one undo step.
Save the scene and rerun the check to update the report. **Preview project repairs** scans saved scenes and base prefabs. Select files before applying.
**Relink** lists same-extension asset replacements and previews exact JSON values. Keep the original files in the project's .geewiz-repairs folder for recovery.
**Restore last batch** checks for edits before writing. Save any dirty scene first. Reloading it clears scene undo history.

The Hierarchy supports Shift+Up/Down to extend a selection and Ctrl+C/V to copy and paste a group. Drag towards the list edges to scroll.
Search in the Inspector by attached component or field name to narrow the visible components.

Use **Check Project** after saving. Filter by file, object, component or message, then use **Copy results** to share the filtered list. The check includes unused prefab snapshots. It checks menu destinations in scenes, where all the menus are available.

**Window > Project Check** looks over every scene, prefab and setting for what would break in a build, and lists it by file, worst first:

- files a scene, prefab or setting refers to that aren't in the project (models, textures, sounds, LUTs, prefabs);
- scripts that don't compile (a warning: see the Console) or no longer exist (an error);
- scene links to scenes that don't exist, and a start scene (Build settings) that has gone;
- physics that can't work: a Rigidbody with no Collider or no mass, a joint with nothing to hold or holding itself, a Mesh or Convex Hull collider
  with no geometry;
- fields marked `[Required]` that are empty.

**Select** next to a problem opens its scene with the object selected. Pressing **Play** runs the same object checks on the scene being played and
writes what it finds to the Console first, so an empty required field is named before the game trips over it.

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
Drag **Escape / Back** from a navigable menu to another menu in that scene. Select the dashed return link and press Delete to clear it.
Renaming a menu updates incoming links. Edits to closed scenes are written directly to disk.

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
- In the button Inspector, open **On Click** and choose **Show menu**. Clear that choice to load a scene or route. The menu Inspector lets you choose the **Escape / Back** destination. Project Check flags broken links and duplicate menu IDs.
- `UINavigation.Focus(button)` picks where the ring starts, and `UINavigation.Focused` says where it is.
- **See it while you build the menu:** turn on **Navigation** in the Game view's header. Each control gets an arrow for every direction to where that press
  goes, the control that is highlighted first is ringed in green, a direction that leads nowhere shows as a short red stub, and a control a gamepad can't
  reach at all (only Tab gets there) is outlined in red. `UINavigation.Map(scene, screen)` gives the same in code.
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

### Touch and gestures

Fingers on the screen, and gestures made with them, asked for each frame like buttons:

```csharp
foreach (var touch in Input.Touches)
    if (touch.Phase == TouchPhase.Began) Ripple(touch.Position);

if (Gestures.DoubleTapped(out var at)) ZoomTo(at);
else if (Gestures.Tapped(out at)) Select(at);
if (Gestures.Swiped(out var swipe) && swipe.Direction == SwipeDirection.Left) NextPage();
if (Gestures.LongPressed(out at)) ShowMenu(at);
distance /= Gestures.Pinch;              // 1 when there's no pinch
yaw += Gestures.Twist;                   // degrees
orbit += Gestures.Drag;                  // one finger, after it moves past the tap slop
pan += Gestures.TwoFingerDrag;
```

- **Touches:** `Input.Touches` (oldest first), `Input.TouchCount` and `Input.GetTouch(i)`.
  - **What each one has:** its `Id` (the same from touching down to lifting), `Position` and `StartPosition` (game pixels from the top-left, like the mouse), `Delta`, `Phase` (Began, Moved, Stationary, Ended, Canceled) and `Duration`.
  - **Lifting:** a lifted finger is reported once more, as Ended.
- **Gestures:**
  - **Taps:** `Tapped`, with `TapCount` for double or triple taps, and `DoubleTapped`.
  - **Long press:** `LongPressed`, once per hold.
  - **Swipes:** `Swiped`, with its direction, vector and speed.
  - **One finger:** `Drag` and `IsDragging`.
  - **Two fingers:** `Pinch` (spread this frame, as a ratio), `Twist` (degrees, anticlockwise positive) and `TwoFingerDrag`.
  - **Sorting them out:** a gesture that used two fingers doesn't also count as a tap or swipe. Thresholds are in `Gestures.Settings`, scaled with the screen.
- **On a desktop:** the left mouse button acts as a finger (Project Settings > Input > **Mouse acts as a finger**, on by default). In the Game view, hold **Alt** for a second finger mirrored about the middle of the game: move towards or away from the middle to pinch, and circle round it to twist. **Alt+Shift** puts the second finger beside the first, for a two-finger drag.
- **Touchscreens:** the default window library (GLFW) turns a touchscreen into a mouse, so it works as one finger. For every finger, run with the SDL window backend.
  - **How to turn it on:** pass `--window sdl` to the editor or a built game's player, or set `GEEWIZ_WINDOW=sdl`. Add the flag to a built game's launcher to ship it that way.
  - **What it reads:** fingers on touchscreens only (trackpads don't count). While real fingers are down, the mouse isn't also a finger, even though SDL turns touches into clicks for the UI too.
  - **Status:** GLFW stays the default while SDL gets more use.
- `GEEWIZ_NET=none` (or `off`) makes a copy of the game play alone even if its scene's NetworkManager would start a network game.

- **The views switch for you:** Play brings the Game view forward, and Stop goes back to the Scene view. While playing, keys without Cmd/Ctrl go to the game.

## Game UI

UI is drawn over the game in the Game view. Build it from objects:

- **Canvas:** the root, made with **GameObject > UI > Canvas**. Its UI elements go on its children.
  - With **Scale With Screen**, sizes are pixels at a reference height (1080), so the UI looks the same at any resolution. **Constant Pixel Size** keeps screen pixels instead.
  - Several canvases draw in their **Order**.
- **Elements** (GameObject > UI, or Add Component):

  | Element | What it is |
  |---|---|
  | **Layout Group** | Arranges direct children as a row, column or grid in hierarchy order. |
  | **Panel** | A rounded, coloured rectangle with an optional border. |
  | **Text** | Aligned and wrapped, with rich text tags and an optional typewriter reveal (below). Scripts set its `Text`. |
  | **Button** | Hover and pressed colours. |
  | **Slider** | Drag it; switch off **Interactable** to use it as a health or progress bar. |
  | **Toggle** | An on/off box with a label. |
- **GameObject > UI > Layout Group** creates an invisible container. Set its anchor and rectangle, then put buttons, text or nested groups underneath it. Padding and spacing follow canvas scaling. Horizontal and vertical groups use each child's authored size along the flow or divide the space equally. Alignment controls the other axis. Grids use fixed columns and row height. Inactive children and disabled elements leave no gaps. Each slot controls the child's rectangle while the group is active. Enable **Clip Children** for a fixed viewport or **Scrollable** for automatic clipping, mouse wheel and trackpad input, and a draggable scroll bar. Horizontal lists scroll sideways. Columns and grids scroll vertically. Turn off Equal Size when authored rows should overflow. The Wheel Step and runtime ScrollOffset are in canvas units. Nested scroll regions pass wheel input to the outer region at their limits. Keyboard and gamepad navigation reveal the focused control. For long lists, enable **Virtualize** to arrange only visible slots and an extra row on either side. Each child keeps its slot even if disabled. Row Height controls the fixed length along the scroll axis, including horizontal lists. This mode stretches across the other axis.
- For a large data source, put a small pool of reusable controls under the layout group and call `group.SetVirtualItems(items.Count, (row, i) => ((UIButton)row).Text = items[i].Name)`. Provide at least `ceil(viewportLength / (RowHeight + Spacing)) + 3` active rows at the largest viewport, times the grid column count. An undersized pool raises a layout error. The callback runs when a control takes a new index. Reset every data-dependent field in it, including actions. Call SetVirtualItems again to refresh changed data. Scrolling cancels clicks on recycled controls. The pool and binding are runtime behaviour, so install the binding in your startup script.
- **Rich text:** Text, Button and Toggle labels understand TextMesh Pro-style tags.

  ```
  Press <b>Jump</b> to <color=#ffd166>fly</color>. <size=150%>Big</size> <mark=#ff06>highlight</mark> <u>under</u> <s>struck</s>
  <wave>wavy</wave> <shake=2>angry</shake> <rainbow>shiny</rainbow> <pulse>throbbing</pulse>
  ```

  | Tags | What they do |
  |---|---|
  | `<b>`, `<u>`, `<s>` | Bold, underline, strikethrough. Bold is drawn twice a little apart, since the UI has one font. |
  | `<color=#rgb[a]>`, `<color=#rrggbb[aa]>`, `<color=red>` | A colour by hex or name. The element's own fade still applies. |
  | `<alpha=50%>` | Transparency. |
  | `<size=150%>`, `<size=48>`, `<size=+8>` | A relative, absolute (in canvas units) or added size. Mixed sizes share a baseline. |
  | `<mark=#ffff0066>` | A highlight behind the letters. |
  | `<wave>`, `<shake>`, `<rainbow>`, `<pulse>` | Letters that move by themselves, in the editor too. Each takes a strength, as in `<wave=2>`. |
  | `<noparse>` | Shows the tags inside it as text. |

  Each tag is closed with `</name>`. Unknown tags and a lone `<` show as written, so `a < b` is safe. Italics and inline sprites aren't supported yet.
- **Typewriter reveal:** give a Text a **Reveal** speed (letters a second) and it types itself out each time its text changes:
  - **Reveal Effect:** letters can Appear, Fade, Rise or Pop in.
  - **Pause At Punctuation:** adds a breath after commas and full stops.
  - **Tags:** `<pause=0.5>` waits and `<speed=2>` hurries a stretch.
  - **Layout:** the line is laid out in full first, so it doesn't shift as it types.
  - **Scripts:** use `IsRevealing`, `RevealProgress`, `FinishReveal()` (skip on a button press), `RestartReveal()` and `PlainText` (the text without tags). The Inspector's **Replay** button replays it.

  ```csharp
  var line = Get<UIText>();
  line.Text = "<b>Guard:</b> Halt!<pause=0.4> Who goes <shake>there</shake>?";
  // ...on the confirm button:
  if (line.IsRevealing) line.FinishReveal(); else NextLine();
  ```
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
  - **Wind** (the **Wind** section): a direction and speed that drift the clouds, plus a **Strength** and **Gustiness** that sway anything whose shader has a `vertex` block calling `Wind(...)` (the Foliage shader): a steady push with slow gusts running across the land along the wind, quicker ones, and a little flutter. Each plant (and each instanced copy) sways out of step with the next.
  - A **physical** sky, like HDRP's: sunlight scattering through the layers of a planet's atmosphere, worked out per pixel.
    - **Air** scatters blue light: the blue sky, and red sunsets as the light crosses more of it. **Haze** (dust and droplets) makes the bright glow around the sun and pale horizons. **Ozone** absorbs orange light, which keeps twilight skies blue and purple. Each has a density and how quickly it thins with height.
    - The **planet** is round (its radius and the atmosphere's thickness are settings), so the sun sets behind it: the sky and light fade through golden hour into twilight, then a faint **night sky** glow.
    - **Atmospheric refraction** lifts the sun near the horizon (about half a degree, so it's still visible just after it has set) and flattens its disc.
    - The same sums colour the **main light** (white overhead, gold then red low down) and the **ambient light**, so the whole scene changes with the sun. **Exposure** sets the sky's brightness (a trim on top when Physical Sky Light is on).
    - **Physical Sky Light** (with Ambient from the sky): the sky's light on surfaces, the sky you see, its reflections, the air in front of distant land, the clouds and the sun's disc all come from the atmosphere in one set of units, so their balance with the sun follows the time of day and the haze, and the sun's disc is as bright as the sun. Under cloud the sunlight the clouds block comes back as soft grey light from above. **Multiple Scattering** brightens and pales the sky (summer air: 0.8). See [Photographic outdoor light](#photographic-outdoor-light).
    - **High clouds:** cirrus (**Cloud High**) drawn as fibres that drift in direction and gather in tufts, and altocumulus (**Cloud Middle**).
  - Cameras show the sky, unless their **Clear** is set to Color, in which case they use their Background colour.
  - The Scene view shows it too; turn it off with **Effects** in its toolbar.
- **Sun position:** turn on **Sun From Time Of Day** and the main directional light points from where the sun is at a **Time Of Day** (hours, 12 is noon), **Latitude**, **Day Of Year** and **North Heading**. The panel says when it's golden hour. Scripts can animate `Scene.Environment.TimeOfDay` while playing; the sample's `DayCycle` script does (hold T to fast-forward).
- **Ambient light** fills shadows. It can come from the sky or be one colour, with an intensity. From the sky it depends on which way a surface faces: **Directional Ambient** (0 to 1, default 0.6) blends from the flat model (one colour up, one down) to the sky's own light from every direction, kept as nine spherical-harmonic coefficients (`SkyIrradiance`: the sky sampled over the whole sphere, the lit ground below the horizon included, convolved with the cosine lobe a surface sees). Walls take the warmth of a sunset on one side and the cool of the sky on the other, and what faces down gets the ground's bounce; by day, vertical faces get more than the flat model gave them because the sky is brighter at the horizon than overhead. Surfaces facing straight up are the same at any setting, so the amount stays the Intensity's. It is the sky's light only: no occlusion (that is ambient occlusion's job) and no light bounced off the scene (that needs baked probes or lightmaps, which are not built). The coefficients are worked out once per sky and sun (about a hundred samples of the atmosphere) and sent to every shader; `Lighting.AmbientFor(normal)` gives the same colour in code.
- **Fog:**
  - Linear (between a start and end distance), Exponential or Exponential Squared, by density.
  - **Atmosphere** fog (with the physical sky) is aerial perspective: the air dims blue first, so distant things turn hazy blue, and the haze is warmer looking towards the sun. **Atmosphere Fog Scale** makes the air thicker than real (real air only shows over kilometres). The air thins with height (haze and air scale heights, about 2.8 km together on Earth), so a camera on a mountain looks through less of it and distant land seen from above is hazed less than the same distance along the ground; `FogView.HeightFactor` is the sum the shaders do.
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
  | **Exposure** | Brighter or darker in stops, fixed, **Automatic** (adapting to the view over time like an eye, between a minimum and maximum) or **Histogram** (meters a region of the view between two luminance percentiles, with separate speeds for brightening and darkening). |
  | **Tonemapping** | How bright light is squeezed into the screen: **None** (clips), **Neutral**, **ACES** (filmic: rich contrast, highlights fade to white), **AgX** (a gentler filmic curve with a long highlight roll-off) or **PBR Neutral** (Khronos: keeps material colours true). |
  | **Bloom** | A soft glow around bright things: lights, the sun, emissive surfaces, sharp highlights. Intensity, threshold, scatter, tint. |
  | **Color Adjustments** | Post exposure, contrast, saturation and a colour filter. |
  | **Lift Gamma Gain** | The colourist's three wheels: shadows, midtones and highlights, each a colour and an amount. |
  | **Color Lookup** | A lookup strip image or a `.cube` 3D LUT, and how much of it. |
  | **White Balance** | Temperature (cool to warm) and tint (green to magenta). |
  | **Vignette** | Darker corners: intensity, smoothness, colour. |
  | **Film Grain** | Animated noise. |
  | **Ambient Occlusion** | Darkens creases, corners and where things meet (screen-space, from the solid surfaces the camera sees). **Indirect Only** leaves sunlight alone; **Horizon Sampling** finds how much sky each point sees and the bent normal it sees it along. |
  | **Screen Lighting** | Light bounced between nearby surfaces on screen, and contact shadows. |
  | **Screen Space Reflections** | Polished surfaces (PBR smoothness above 0.7) reflect what's on screen: a glossy floor shows the car standing on it. Intensity and maximum distance. See Reflections below. |
- **Anti-aliasing** is on the Camera: **FXAA** smooths jagged edges in one frame; **TAA** combines frames (jittered, reprojected with motion vectors, clamped to what is on screen now) for steadier distant detail. While the view moves, a depth change keeps the history but trusts it less, so moving grass doesn't sparkle.
- **Scenes without volumes look exactly as before** and skip the extra passes. With a tonemapper on, a physical sky hands over its light itself (so the sun and bright clouds bloom) and the tonemapper shapes sky and scene together.
- The Scene view shows volumes too (from where its camera is); its **Effects** toggle turns them off with the sky and fog. Grids, gizmos and icons are drawn after, untouched.
- The sample's **HDRP Showcase** scene has rows of plastic and metal spheres from rough to mirror-smooth, a neon bar and a hot sphere that bloom, a chrome ball, the textured car, and a global volume with ACES, bloom, ambient occlusion and a vignette.
- **Depth of field** and **volumetric fog** are below; a physical camera adds motion blur. **Not yet:** decals.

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
- **Distant** (0 to 1, default 0) is the share of the density that carries on past Max Distance as a smooth tail: the same height falloff worked out in one closed-form sum (no stepping: it costs nothing and reaches the horizon), lit by the sun and sky unshadowed. Local mist is thick (visibility tens of metres) and far haze is thin, so this is small: 0.1 hazes distant land and sea and gathers at the horizon. Where the haze goes thick it becomes the colour the scene's own fog fades to (the physical sky's horizon colour, warmer towards the sun), so there is no seam between sea, haze and sky. The tail is worked out at full size, from each pixel's own depth.
- **How it's drawn:** at half resolution, by stepping along each pixel's ray from the camera to the first surface (or Max Distance) and adding up the light scattered towards you; the result goes over the frame's light before bloom and exposure, so bright shafts bloom. **Edit > Project Settings > Graphics > Volumetric fog quality** sets the steps per ray (24, 40 or 64): more is smoother, and costs more. Terrain hides what's behind it from the fog like other solid objects.
- Local Volumes work too: a Box Volume with fog is a foggy room or a patch of marsh the camera walks into, fading in at its edge. The sample's **Fog Demo** scene has a wall of piers with a low sun behind it, and lanterns.
- **Fog reads the frame's own depth buffer:** it is copied after the scene is drawn (so every opaque surface is there as it was drawn: leaf cards cut out and swayed by the wind, the terrain, every mesh), the see-through water's flat sheets are added to the copy (water writes no depth, so without them fog would take the sea floor, tens of metres down, for the surface), and the fog reads that. If the copy cannot be made it falls back to the surfaces pass below.
- **Trees and rocks are solid to the fog** (and to ambient occlusion and depth of field): the shadow-casting instanced layers (the Tree component, painted trees and rocks, `MeshInstances` that cast shadows) are drawn into the surface pass the fog stops at, their leaf cards cut out by the same picture as their shadows. Grass, flowers and ground cover are not (too thin, too many). Looking towards a low sun, haze over ten metres of forest is naturally brighter than over the two metres of grass in front of you, so a slope's edge can show as a veil: lower the **Density** or keep the haze low (a **Base Height** near the sea, **Height Falloff** 0.02 to 0.05) if you don't want it.
- Not here yet: fog that moves (wind, drifting banks), fog volumes that light only part of the scene, and shadows from point and spot lights in the fog.

### Depth of field

Add **Depth Of Field** to a Volume to blur what's nearer or farther than the focus, like a camera lens: a portrait with a soft background, or a close-up where only one thing is sharp.

- **Focus Distance** is where things are sharpest, in metres from the camera. **Focus Range** is how much depth around it stays sharp (small is shallow and cinematic). **Blur Size** is how blurry the most out-of-focus things get, as a share of the picture's height (0.02 soft, 0.05 very blurry).
- Both nearer and farther things blur, and the sky counts as far away. A blurred foreground spreads over what's behind it, but a sharp foreground doesn't smear: each pixel gathers neighbours in a disc as wide as its own blur, skipping sharper ones in front.
- **Pull focus from a script:** the settings are on the Volume component, so `Find("Global Volume").Get<Volume>().DepthOfField.FocusDistance = Vector3.Distance(Camera.Main.Entity.Transform.WorldPosition(), target.Transform.WorldPosition());` follows a target.
- It's applied before bloom and exposure (and after volumetric fog, so distant haze blurs too). The sample's **Depth Of Field Demo** has rows of coloured balls with the focus on the middle ones.
- Not here yet: bokeh shapes, separate near and far blur settings, and motion blur.

## Photographic outdoor light

The renderer is calibrated so outdoor scenes behave like a photograph, and every part can be checked. The full write-up, with the
measurements behind each choice, is [docs/environment-lighting.md](docs/environment-lighting.md); the benchmark scene is described in
[docs/hillside-benchmark.md](docs/hillside-benchmark.md).

- **Light in linear units.** Fog, air, cloud and rain mix with surfaces as light, not display colour. A directional light can be set in
  lux; a physical camera's aperture, shutter and ISO expose it (sunny-16 is about EV 15 at ISO 100).
- **Sky and sun from one atmosphere** (Physical Sky Light): checked against clear-sky measurements (the sky's share of the light on
  level ground is about 12% at 60° sun, 20% at 30°, 49% at 10°). Clouds overhead turn the sun they block into soft grey light.
- **Aerial perspective and sky lookup tables** (Window > Environment): the air's transmission and in-scattering, and the sky dome,
  precomputed instead of integrated per pixel.
- **Shade that reads as shade:** horizon-based ambient occlusion with bent normals on indirect light only; **landscape bounce**
  (sunlit terrain and vegetation lighting what faces them, in their colour); a **canopy map** (`TerrainLandscape.CanopyMap`) handed to
  every shader, so ground plants and understory under trees take their sky light through the crowns, leaf-coloured; and tree
  billboards that cast shadows.
- **Vegetation:** leaves and grass let the sun through from behind; leaves have a waxy sheen leaf by leaf; crowns are darker inside.
- **Distant land:** rock beds vary in colour by formation, scree lies below the cliffs, far terrain is meshed finely enough to keep
  its ridgelines, and the ground's shadow stays clean on lit slopes.
- **Picture & Grade** (on any Camera): a **Picture Profile** (Standard: the tone curve; or a cinema camera's log, ARRI LogC3, Sony
  S-Log3 or ACEScct, from the makers' published curves and gamuts), a **LUT** slot taking `.cube` 3D LUTs (with log it finishes the
  picture, as for camera footage; with Standard it grades it), and a **grade** on the light before the LUT: temperature, tint,
  contrast, saturation, and **Shadows** and **Highlights** in stops, each with a tint.
- **Debug views** (the Scene and Game views' debug menu, or `GEEWIZ_DEBUG_VIEW=<Name>` for the player): besides albedo, normals,
  lighting and the rest, geometric and vertex normals, roughness, depth, direct sun, indirect diffuse and specular, terrain visibility,
  cloud transmission and optical depth, shadow cascades, air transmission and in-scattering, surface HDR and values above white,
  foliage transmission, material occlusion, wetness, material ID, texture mip level, sky visibility, geometry LOD, exposure in stops,
  screen occlusion, bent normals, landscape bounce, probe light (in stops against open sky) and **TAA history** (green reused, yellow
  clamped, orange kept but distrusted, red thrown away).
- **The Hillside benchmark:** `bash tools/hillside-benchmark.sh <folder>` builds a lush limestone valley (CC0 Poly Haven scans in
  `samples/HillsideMaterials`), captures seven views and times 900 frames in the player. `GEEWIZ_CALIBRATION=1` with
  `GEEWIZ_HILLSIDE_VIEWS=noon,broken@sun,Albedo,...` captures weathers and debug views from any of its viewpoints, and
  `GEEWIZ_HILLSIDE_SET="Camera.GradeShadows=-0.5;Environment.Haze=2"` tries a setting without editing the scene.

## The Universe (Window > Universe)

A scene can be anchored in the real Solar System, above its Environment settings. Turn **Use Universe** on, pick a body and a latitude, longitude and altitude (or a place in space) and a date, and the scene's sky comes from astronomy instead of the Time Of Day sliders.

- **Real scale and real motion.** The Sun, eight planets, Pluto, and the big moons (Moon, Phobos, Deimos, the Galileans, Titan and the other Saturn, Uranus and Neptune moons), each with its real size, mass and day. Planet positions use NASA/JPL's analytic orbits (1800 to 2050), the Moon a perturbation series, and spin comes from the IAU pole and prime meridian, so day and night, seasons and moon phases follow from the date and place. Only the Moon and the Galilean moons are date-accurate; the others have true sizes, distances and periods but not a known place along their orbit. Planets are on fixed orbits: no collisions, no simulation, and any date costs the same.
- **The sky and the light agree.** The scene's main directional light is turned to the Universe's Sun each frame (`Atmosphere.ApplySun`), so shadows and the Sun in the sky can't disagree; the scene's **North Heading** still says which way north points. With no light at all, a Universe Sun lights the scene by itself.
- **Brightness is physical.** The Sun gets dimmer with distance (Mars has 43%), eclipses darken the Sun's disc and the light (the overlap of the apparent discs: partial, annular and total), a lunar eclipse darkens the Moon, and the Moon, planets and moons are drawn from their apparent magnitude: a crescent is fainter than a full Moon and Venus is a bright point, however small it is drawn.
- **Time.** The date is the scene's Julian date; the **Time scale** (1800 is half an hour of sky per second) is used by the sample's `UniverseClockDemo`, which also pauses on Space. The **Earth Ground Universe Demo** (Christchurch, a November morning) and **Solar System Demo** show it.
- **Planets as real spheres.** A body more than a few pixels across is drawn as a lit sphere, not a disc: its **phase and terminator** come from the Sun's true direction, with a procedural surface by kind (Earth's oceans, land, ice caps and clouds with a sun glint on the sea; Mars's deserts and caps; Jupiter's and Saturn's bands; cratered moons; Venus's and Titan's cloud decks), a **glowing atmosphere** at the limb, **Saturn's rings** (C, B, Cassini division, A and Encke gap) with the planet's shadow on the rings and the rings' shadow on the planet, **eclipses** (the Moon's shadow darkens the Earth, the Earth's darkens the Moon), and **earthshine** on a moon's night side. Sizes are kept as a ratio of radius to distance, so a planet is exact from 1 km to 4 billion km.
- **Stars and the Milky Way** are drawn behind everything when a scene is in the Universe: fixed on the celestial sphere (so they turn as the Earth does), gone by day, with a galactic band, dust and a brighter core.
- **The Universe tab shows what orbits what.** A tree runs from the Sun to the planets and their moons, each row with a colour icon, how far it is from what it orbits at the scene's date, and how long a lap takes (rows fold with their arrow; **Expand all** and **Collapse** do the lot; the ring marks the body the scene is on or looking at, and ringed planets show a ring). Below it, an **Orbits** diagram looks down on the selected system (the Sun and planets, or a planet and its moons) at the scene's date, with a circle for each orbit and a dot for each body where it is now: click a dot to select it. The selected body gets a card with its path (Sun › Saturn › Titan), size, gravity, day and lap, and two buttons: **Stand on** (rocky bodies and moons: the scene sits on its surface) and **Fly to** (any body: the scene floats beside it and follows it round).
- **In the Scene view:** the sky, stars and planets are drawn there too (keep **Effects** on). In a space scene with a **Fly to** body, **Reset View** looks straight at it; the planet is at infinity, so the Scene view's zoom and orbit only turn your view, and the size on screen is set by the Universe panel's **Distance (radii)** and the Game camera's field of view. Turn off **Grid**, **Axes** and **Icons** for a clean look.
- **Space scenes.** Set **Place** to **In space** and use **Fly to** in the Universe panel: pick a body, a distance in its radii and a phase (0 sees its fully lit face, 180 its night side). The view then follows the body round its orbit as the date moves, and a camera looking straight ahead sees it with the ecliptic's north up. With no focus, `SpacePositionKm` (double precision) is a fixed place a script can move. There is no sky of air in space, so nothing hides below a horizon. The sample **Planets From Space** starts at Earth and runs the date.
- Not here yet: textured surfaces baked from generators (the looks are procedural in the shader), atmospheres seen from orbit as full scattering rather than a glow, cloud shells, ring shadows on other ringed planets, planet-shine as lights on nearby objects, and walking between planets; the plan is `docs/universe-plan.md`.

## Code libraries

Scripts also get a second wave of libraries (see `docs/code-libraries.md`): seeded **noise** (Perlin, simplex, cellular, tiling, ridged, curl), **sampling** (Poisson-disc scattering), **jobs** (background work that hands results back on the game thread), **FFT**, **mesh building** and twist-free **path frames**, **octrees**, generic **A\***, **steering and perception**, **stats with modifiers**, **input buffering and coyote time**, **camera shake**, **colour maths**, **IK**, **Verlet ropes** and **2D fields** with erosion and flow. Components use them: the Terrain inspector has an **Erode** button, cameras have `AddShake(trauma)`, and a `CharacterController` has `CoyoteTime` (a jump just after walking off an edge still works).

## Your own star system (.universe files)

Invent a star, a planet with rings, moons that eclipse: write a `.universe` file (a project asset; the sample is `Assets/Universe/Aurelia.universe`) and name it in a scene's Universe settings (**Catalogue** field in the Universe tab). Everything the real Solar System does works for it: day and night from the rotation, phases, eclipses, moons, rings that shade their planet, and the tree and orbit diagram in the Universe tab.

```json
{ "name": "Aurelia",
  "bodies": [
    { "id": "aurelia", "kind": "star", "radiusKm": 650000, "massKg": 1.5e30, "luminosity": 0.35 },
    { "id": "valtor", "kind": "rocky", "parent": "aurelia", "radiusKm": 7200, "rotationHours": 26,
      "pole": { "ra": 0, "dec": 65 },
      "orbit": { "type": "kepler", "semiMajorAu": 0.62, "meanLongitude": 30 },
      "look": { "style": "earth", "colorA": [0.02, 0.1, 0.2], "colorB": [0.22, 0.14, 0.3], "atmosphere": { "color": [0.55, 0.5, 0.95], "height": 0.022 } },
      "rings": [ { "innerRadii": 1.8, "outerRadii": 2.45, "opacity": 0.88, "color": [0.8, 0.82, 0.88] } ] },
    { "id": "orsa", "kind": "moon", "parent": "valtor", "radiusKm": 1900, "massKg": 2.5e22,
      "orbit": { "type": "moon", "semiMajorKm": 140000 } }
  ] }
```

- **Bodies:** `kind` is `star`, `rocky`, `gasGiant`, `iceGiant`, `moon` or `dwarf`. Exactly one body (the star) has no `parent`. `radiusKm` is required; `massKg`, `rotationHours`, `tiltDegrees`, `bondAlbedo`, `temperatureK` and `luminosity` (the star's brightness compared to our Sun: a dim star gives dim light) are optional. `pole` (`ra`, `dec`, `w0`) says which way a body spins and where its prime meridian points at the J2000 epoch; its rings sit in its equator. `tidallyLocked` makes a moon always face its parent.
- **Orbits:** `kepler` (a planet round its star, in the ecliptic: `semiMajorAu`, `eccentricity`, `inclination`, `node`, `periapsis`, `meanLongitude`), `moon` (round its parent's equator: `semiMajorKm`, ...) or `fixed` (`offsetKm`). Leave out `periodDays` and it follows from Kepler's third law when the parent has a `massKg`.
- **Rings:** a list of bands in **planet radii** (`innerRadii`, `outerRadii`), each with an `opacity` (how much light it stops) and a `color`. Gaps are the space between bands, and up to eight bands are drawn. The rings are drawn as a flat disc round the planet's equator and shade the planet and anything standing on it: a ground scene on a ringed planet sees the rings arch over the sky, and sunlight dims as the Sun slides behind a band.
- **Looks:** `style` is `rock`, `earth`, `gas`, `ice`, `star`, `desert` or `cloud`, with `colorA`, `colorB`, `scale`, `contrast`, `cap` (where polar ice starts), `clouds` and an `atmosphere` (`color`, `height`).
- **Mistakes** (a missing parent, two stars, overlapping rings, a moon inside its planet) are reported in the Console with the body's name; the Solar System is shown meanwhile, and saving the file fixes it at once. Comments and trailing commas are allowed.
- **Samples:** **Alien Ringworld From Space** (the planet, its rings, their shadow on it and the planet's on them), **Alien Ring Shadow** (standing on Valtor as the Sun sets behind the rings, and sunlight comes and goes), and **Alien Eclipse** (a total eclipse by Orsa, which looks bigger than the star).
- **Not yet:** ring shadows on moons seen from space, and eclipses by rings of other planets' moons.

### The Universe Editor (Window > Universe Editor)

Double-click a `.universe` file in the Project panel (or press **Edit universe file** in the Universe tab, or **New universe file** to start one) to edit it visually. You never have to write the JSON by hand, but it stays a readable text file.

- **System:** the same orbit tree and top-down orbit diagram as the Universe tab, for the file you are editing. Click a body in either to select it. **Add planet** / **Add moon** puts a new one round the selected body (a planet gets the next orbit out, a moon the next orbit outward from the others), **Duplicate** copies a body and its moons, and **Delete** removes a body with everything that orbits it. The **Day** slider moves the diagram to any date after the starting epoch.
- **Live picture:** the selected body drawn by the real sky renderer, with its rings, atmosphere, phase and any shadows, from a **Phase** and **Distance** you choose. Every edit shows in it at once.
- **Forms:** *What it is* (name, id, kind, what it orbits; renaming the id keeps everything that orbits it), *Size and mass* (radius, mass in scientific notation with the Earth-masses and gravity read out, day length, reflectivity, or a star's temperature and brightness), *How it moves* (type, distance, how squashed, tilt, start position, lap time, with the lap worked out from the mass when you leave it at 0), *How it spins* (pole direction and lean, prime meridian, tidal locking), *How it looks* (surface style, two colours, feature size, ice caps, clouds, atmosphere), and *Rings*.
- **Rings:** a strip drawn out from the planet, in planet radii, with a block for every band as thick as its opacity. Click a block to edit that band's edges, opacity and colour; **Add band** and **Remove band** change the list. The opacity is what casts the shadows.
- **Mistakes are named as you type** (a moon inside its planet, rings that overlap, a planet made a star), the last good universe stays on screen, and **Save** waits until it is fixed. **Save** writes the file and any scene using it updates at once; **Revert** goes back to the saved file; **Use in this scene** points the open scene at the file. Everything is undoable (a drag or a typing session is one step).
- Saving rewrites the file in the editor's own tidy layout and leaves out default values, so **comments in a hand-written file are not kept** (the editor says so when you open one with comments).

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
  - **Up to 256 point, spot, area and mesh lights** light the scene at once (the nearest to the camera, when there are more), and each pixel only pays
    for the ones that reach it, so a street of lamps or a room full of candles costs about what its few nearest lights do. Create them from
    **GameObject > Light** or the Hierarchy's Create… list.
  - **How (clustered lights):** each frame the lights go to the graphics card in one storage buffer with a grid of light lists around the camera
    (8 m cells out to 64 m, then 32 m and 128 m cells out to about a kilometre), and a surface looks up its own cell's list. The grid is in the world,
    not on the screen, so reflection probes and the water's mirror use the same one, and each cell lists every light that can reach any part of it,
    so where the grid sits never changes the picture. The Light Count debug view (Game view) shows how many lights each surface adds up.
    `LightClusters.Build` makes the buffer; `LightClusters.LightsAt` says which lights a point would look at.
  - Try it: the sample project's **Many Lights** scene has 144 coloured point lights over one floor (at 1280×720 on an RTX 3080 its whole frame
    takes about 0.3 ms on the graphics card).
  - The volumetric fog takes the 8 lights nearest the camera.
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
  - Each cascade draws only the instances inside it (a batch of one tree kind can spread over the whole shadow distance). With soft shadows, **High** (2048) usually looks the same as **Very High** at a quarter of the cost: measure before raising it.
- **The ground's own shadow** reaches past the cascades: the terrain is swept from the sun into three height grids (fine, regional, far), so mountains shade valleys kilometres away at a low sun.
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
  - **Compare prefab** shows changed fields side by side. Filter by object or field and copy the visible comparison.
    Apply and revert only affect visible checked rows. Tick some and **Apply Selected** saves just those
    into the prefab (the others stay this copy's own), or **Revert Selected** puts just those back. Where the copy is placed is listed but never applied.
    Applying changes to a variant keeps its base link. Scripts can use `Prefabs.Changes(instance)`, `Prefabs.ApplyOnly(instance, keys)` and `Prefabs.RevertSelected(scene, instance, keys)`. Reverting returns the rebuilt instance.
- **Overrides are automatic.** Any field a copy changes is overridden: it's drawn bold, and right-click reverts just that field. Everything else keeps following the prefab, including changes made while a scene was closed (each copy's overrides are saved with the scene).
- **A copy's own additions stay.** Components or child objects a copy adds, which the prefab doesn't have, are kept.
- **References inside a prefab work.** A script field pointing at another object in the same prefab points at that copy's own object.
- **Nested prefabs:** a prefab instance can be a child of another prefab. Its own link is preserved, so it can be applied, reverted and refreshed independently.
- **Prefab variants:** make a variant from an instance with `Prefabs.CreateVariant(instance, path)`. The variant file stores its base prefab plus only its overrides; base changes flow through unless the variant overrides that field.
- **Not yet:** editing a prefab on its own (edit a copy and Apply). Apply, Revert and Unpack aren't undoable.
- The sample's Physics Playground has five `Crate` copies and a "Heavy Crate" that overrides its name, size, colour and mass.

## Light probes

A **Light Probe Grid** (GameObject > Light > Light Probe Grid) makes the ambient light depend on the scenery, not just on the sky. It is a box with places through it (**Size**, **Spacing**), and **Bake** works out, at each place, the light that reaches it from every direction, as the nine spherical-harmonic coefficients the sky ambient already uses (see Environment, Directional Ambient). Surfaces inside the box then take their ambient light, per pixel, from the places round them: dimmer and greener under a canopy, open sky in a gap, cooler by a shaded wall. Trees, grass, terrain, rocks and meshes in the box all take part, and the probes blend into the sky's ambient over the last 1.5 spacings at the box's edge (outside it, nothing changes).

- **What the bake sees (CPU, no GPU, no camera, seconds to minutes, runs on a background job with Cancel):** rays go out from each place in **Rays** directions (96 by default) over the sphere. Each finds what the light from that direction comes through and off: the **terrain** (marched against its heights, coloured by its paint), **tree crowns** (soft ellipsoids that thin the light by how far the ray goes through them, `exp(-density x distance)`, and glow with the leaf colour lit by the sky), **boxes** round shadow-casting meshes and painted rocks, and the **water's level**. A ray that meets none brings the sky's light from that direction; one that meets a surface brings its colour times the sky's ambient on it. Places inside the ground take the lowest place above them in their column.
- **The probes follow the sun.** What is stored for a place is not light but a **ratio**: how much of the open sky's ambient it gets for each way a surface can face (a smooth function over the sphere, kept as nine coefficients; 1 in the open, below 1 under a canopy, tinted green by leaves). The shader multiplies it by the sky's own ambient *as it is now*, so a grid baked at sunset is lit by noon's sky at noon and by dusk's at dusk, and the scenery's shading (the canopy blocking the same share of whatever the sky is) stays right. A place in the open has a ratio of 1, so the probes continue the sky's lighting exactly rather than changing its brightness.
- **Sun Bounce** (0 to 1, default 0) is how much of the sun's own light, bounced off sunlit ground and sunlit leaves, goes into the probes. At 0 the bake is purely the sky's light, which is what scales with the sun. Above 0 the warmth of sunlit bounce is baked in for the sun as it was and does not move (and the bake casts a sun ray at every surface it meets, so it is slower).
- **The file:** the baked ratios are kept in a `.probes` file (**Data**, such as `Assets/Lighting/Forest.probes`; 27 floats a place), not in the scene. Bake again when the **scenery** changes (or a sky setting that changes how much the scenery shades, like the planet's haze). The Inspector says when the box or spacing is not what was baked. Bake is one undo step.
- **Strength** (0 to 1) is how much the probes replace the sky's ambient inside the box. Only the first enabled grid with baked light in a scene is used.
- **How it is drawn:** the grid is a 3D texture (x by y by 9 coefficients of depth, with one repeated slice between coefficients so the hardware's blending never mixes two), uploaded when the data changes, and the shaders read nine texels a pixel with the hardware doing the blending in all three directions. `ProbeData.Sample(world, ...)` and `LightProbeGrid.AmbientAt(world, normal, lighting)` give the same colour in code.
- **Cost:** a 100 x 30 x 100 m box at 4 m is about 6,800 places (0.7 MB) and bakes in a few seconds; the sample's Island (66 x 12 x 66 places at 12 m, over 800 m) takes about 80 seconds and 5 MB.
- **Not here yet:** light that moves (probes follow the sun), light bounced between surfaces more than once, dynamic objects lighting the probes, per-object (rather than per-pixel) sampling for the cheapest shaders, a probe preview in the Scene view, and the lightmap baker for the `LightmapAsset` format below.

## Decals and baked lighting

- A `Decal` is a projected box with a texture, colour, opacity, size, angle fade and draw order. Use it for bullet marks, signs, leaks and surface detail without changing the receiving mesh.
- `LightmapAsset` stores baked-lighting textures and each renderer's UV scale/offset. A scene-level `BakedLighting` component selects the set and whether realtime lighting remains mixed on top.
- Lightmaps and decals are ordinary file/component data, so they survive scene copies, prefabs, builds and source control. Realtime sky, lights and shadows remain the default when no baked set is assigned.

## Dialogue

Conversations are plain-text `.dialogue` files under `Assets`, written like a screenplay in [Yarn Spinner](https://yarnspinner.dev)'s style (the format behind Night in the Woods). Create one with **Create > New Dialogue** in the Project panel. The sample's **Dialogue Demo** scene plays `Assets/Dialogue/Welcome.dialogue`.

```
title: Start
---
// Comments start with two slashes.
Gregg: They got pancakes now! #mood:happy
<<hop Angus 1.5>>
<<wait 1>>
Angus: <shake>fine.</shake>
<<set $metGregg to true>>
<<set $gold += 5>>
Mae: I've got {$gold} coins.
-> Ask about pancakes
    Gregg: So many pancakes.
-> Buy one <<if $gold >= 10>>
    Gregg: Sold!
-> Leave
    <<jump Goodbye>>
<<if visited("Goodbye")>>
    Mae: Again?
<<else>>
    Mae: Right then.
<<endif>>
===
title: Goodbye
---
Gregg: Bye!
===
```

- **Nodes:** each node has headers (`title:` is required, `tags:` is optional), a `---` line, its body, and a closing `===`.
- **Lines:** `Speaker: text`, or plain text for narration.
  - **Rich text:** a line can use the rich text tags and typewriter tags above (`<wave>`, `<pause=0.5>`, `<speed=2>`).
  - **Expressions:** `{expressions}` are filled in when the line is shown.
  - **Tags:** `#tags` at the end of a line reach the game, through `line.Tag("mood")` and `line.HasTag("angry")`. NITW-style hooks such as emotes, voice cues and bubble placement go there.
  - **Conditions:** a line ending in `<<if condition>>` is skipped unless the condition holds.
- **Choices:** consecutive `-> option` lines, each with what follows it indented underneath. `<<if ...>>` after an option makes it unavailable while the condition fails.
- **Flow:**
  - `<<jump Node>>` goes to another node; the name can also come from `{$variable}`;
  - `<<stop>>` ends the conversation;
  - `<<if>>`, `<<elseif>>`, `<<else>>` and `<<endif>>` branch;
  - `<<wait 1.5>>` pauses.
- **Variables:** `$name` holds a number, true/false or text.
  - **Setting them:** `<<set $x to 5>>` (also `=`, `+=`, `-=`, `*=`, `/=`). `<<declare $x = 5>>` sets a variable only if it has no value yet. A variable with no value reads as 0.
  - **Operators:** `+ - * / %`, `== != < <= > >=` (also `is eq neq lt lte gt gte`), `and or not` and brackets.
  - **Built-in functions:** `visited(node)`, `visited_count(node)`, `random()`, `random_range(a, b)`, `dice(n)`, `round`, `floor`, `ceil`, `min`, `max` and `abs`.
  - **Scope:** variables are shared by all conversations in a game, kept through scene changes, and fresh each Play. Get at them with `Dialogue.Variables`, and save them with `ToJson()`/`FromJson()`.
- **Commands:** any other `<<word ...>>` is a command for the game. A script method marked `[DialogueCommand("hop")]` answers `<<hop Angus 1.5>>`, wherever it is in the scene.
  - **Arguments:** the words become parameters: text, numbers, true/false, enums, or an object found by name. Quotes keep words together, `params string[]` takes the rest, and optional parameters can be left out.
  - **Waiting:** if the method returns a `Routine`, the conversation waits for it to finish.
  - **Registering in code:** commands can also be added with `Dialogue.AddCommand("name", args => ...)`, functions for conditions with `Dialogue.AddFunction`.
- **The `DialogueBox` script** (built in) plays a file through UI.
  - **Setup:** give it the file, a UI Text for the lines, optionally a Text for the speaker's name, a Layout Group of buttons for the choices, and a panel to show while talking.
  - **Playing:** it types lines out (Letters a second), and the Jump action or a click moves on, finishing the typing first.
  - **Choices:** shown on the buttons, with unavailable ones hidden or greyed out.
  - **From scripts:** call `Begin("Node")`, `End()` and `IsTalking`, or use its `Conversation` for events: `LineStarted` (attach a speech bubble to whoever's speaking), `OptionsShown`, `NodeStarted`, `UnhandledCommand` and `Ended`.
- **Your own UI:** `new Conversation(Dialogue.Load(path), scene)` gives `Line`, `Options`, `Continue()`, `Choose(i)` and `Tick(seconds)`.
- **Mistakes:** they are reported with the file and line when the file is read. Examples are a jump to a node that isn't there, a bad expression, or an unclosed `<<if>>`. Files reload when they change.

## Achievements, stats and leaderboards

Platform services through one API, whatever the game is sold on. Define achievements and leaderboards in **Project Settings > Platform** (saved in `ProjectSettings/Platform.json`), using the same ids as the store's own pages:

```csharp
Achievements.Unlock("FIRST_STEPS");
Achievements.SetProgress("COLLECTOR", shells);          // unlocks at its goal (100)
Achievements.Unlocked += a => Log($"Unlocked {a.Definition.Name}");
PlayerStats.Add("Distance", walked);
Platform.SetPresence("Exploring the woods");

async Routine ShowBoard()
{
    await Wait.For(Leaderboards.Submit("Fastest Lap", seconds));
    var top = Leaderboards.Top("Fastest Lap", 10);
    await Wait.For(top);
    foreach (var row in top.Result) Log($"{row.Rank}. {row.Player}: {row.Score}");
}
```

- **Achievements:**
  - **Fields:** an id, name, description, **Hidden** (its name stays secret until it's unlocked, shown by `ShownName`) and an optional **Goal** for ones earned bit by bit.
  - **Calls:** `Unlock` (true the first time), `IsUnlocked`, `SetProgress` (only goes forward), `Progress`, `All`, `Get`, the `Unlocked` event, and `Reset` for testing.
- **Leaderboards:**
  - **Settings:** each board is either **Higher Is Better** (points) or lower is better (times), and can **Keep Best** (a worse score doesn't replace a player's entry).
  - **Calls:** `Submit`, `Top(count)` and `AroundPlayer(range)` return tasks, since a store takes a moment to answer. `Wait.For(task)` waits for one in a routine.
- **Backends:**
  - **Local (the default):** keeps progress, stats and scores on this computer, in `Saves.Root/Platform/<GameId>.json`. It works in the editor and in builds sold outside a store, and shows a small **Achievement unlocked** note in the top-right corner. The Platform tab lists this computer's progress, with a button to lock everything again.
  - **Steam:** choose **Steam** as the backend and enter the game's **Steam App Id** (480, Valve's "Spacewar", works for trying it out).
    - **The library:** from the Steamworks SDK's `redistributable_bin`, put `steam_api64.dll` (Windows), `libsteam_api.so` (Linux) and/or `libsteam_api.dylib` (macOS) in a `Steam/` folder in the project (or `Steam/win64`, `Steam/linux64`, `Steam/osx`). Builds take it along.
    - **Running it:** the Steam client must be running with an account that owns the game. Achievements, stats and leaderboards must exist with the same ids in the app's Steamworks settings, and Steam leaderboard scores are whole numbers (keep times in milliseconds).
    - **Presence:** it sets the `status` key.
    - **How it's built:** Geewiz calls Steam's flat C API directly, with no extra .NET package, so the same build works on Windows, Linux and macOS. Steamworks SDK 1.53 or newer is needed.
    - **If it can't start:** for example the library is missing, Steam isn't running, or the app id is unset. The Console says why, and progress is kept locally instead.
  - **Other stores:** a backend implements `IPlatformBackend` and plugs in with `Platform.Register(...)`.

## Multiplayer

Networked games in the style of Mirror and Netcode for GameObjects: the **server** runs the game, and **clients** send it their input and show what it decides. A **host** is a server that is also a player. The sample's **Multiplayer Demo** scene hosts by default. Run a second copy of the game with `GEEWIZ_NET=client` to join it (and `GEEWIZ_NET_ADDRESS` from another machine).

```csharp
// NetBell.cs: any player can ring it; the server counts, everyone sees the count and hears who rang.
[Synced(nameof(Show))] int rings;          // the server's value, on every client (Show runs when it changes)

public void Ring() => CallServer(nameof(RingOnServer));

[ServerRpc(RequireOwner = false)]          // a client asks; the server runs it
void RingOnServer()
{
    rings++;
    CallClients(nameof(Rang), Network.Sender ?? 0);
}

[ClientRpc] void Rang(int who) => Log($"Player {who} rang the bell.");
```

- **Starting:**
  - **NetworkManager:** a scene's `NetworkManager` component starts as **Host**, **Server** or **Client** when the game plays, or **Manual**, with scripts calling `Network.StartHost()`, `StartServer()`, `StartClient("192.168.1.20")` and `Stop()`.
  - **Its settings:** the address and port (7777), the **Player Prefab** each player gets (owned by them, in a row from the manager's position), the maximum number of players, and the send rate.
  - **Environment variables:** `GEEWIZ_NET=host|server|client`, `GEEWIZ_NET_ADDRESS` and `GEEWIZ_NET_PORT` override the manager, so the same build can run as either side.
- **NetworkObject:** gives an object one network id on every machine.
  - **Scene objects:** the server's copy is the real one, and clients keep theirs hidden until the server spawns it.
  - **Runtime objects:** `Network.Spawn("Crate", at, owner)` makes a prefab's copy on every machine. Destroying it on the server removes it everywhere.
  - **Ownership:** `Network.SetOwner(entity, player)` hands it over. A leaving player's objects go with them.
- **NetworkTransform:** keeps position and rotation (and optionally scale) in step.
  - **Who sends:** the server, or with **Client Authority** the owning player (for their own character, with no wait for the server).
  - **Smoothing:** others show it a couple of updates in the past, moving smoothly between updates.
  - **Physics:** a Rigidbody on a machine that only follows is made kinematic.
- **`[Synced]` fields:**
  - **Direction:** only the server's changes count. Clients get them at the send rate, and the whole value when they join.
  - **Hooks:** `[Synced(nameof(Hook))]` calls a method on clients after a change, with or without the old value.
  - **Types:** bool, whole numbers, float, double, string, the vectors (and Vector2Int/Vector3Int), Quaternion, Color, enums, Guid, and a networked Entity.
- **RPCs:**
  - **`[ServerRpc]` + `CallServer(nameof(Method), args)`:** a client asks the server to run a method. Only the object's owner may unless `RequireOwner = false`. `Network.Sender` says who asked.
  - **`[ClientRpc]` + `CallClients(...)` or `CallOwner(...)`:** the server runs a method on every client (the host included) or on the owner only.
- **In scripts:**
  - **Roles:** `IsServer`, `IsClient` and `IsOwner`.
  - **Network state:** `Network.IsHost`, `LocalConnection` (your player number) and `Connections`.
  - **Events:** `Network.ClientConnected`, `ClientDisconnected`, `Connected` and `Disconnected`.
  - **Played alone:** every script is the host's, so IsServer, IsClient and IsOwner are true and the Call methods run straight away. The same scripts work in single player.
- **Transport:** TCP carries reliable messages (spawns, fields, RPCs) and UDP on the same port carries movement, falling back to TCP if UDP is blocked. `Network.Transport` can be replaced, and tests use the in-process `MemoryTransport`.
- **Not yet:**
  - syncing scene changes (keep a networked game in one scene);
  - lists in synced fields;
  - client-side prediction and lag compensation;
  - NAT traversal or relay services (Steam, Epic): players behind home routers need the host's port forwarded, or a VPN such as Tailscale.

## Localization

Localization tables are JSON files containing a default language and dictionaries by language code. `Localization.SetLanguage("mi")` switches immediately, with regional fallback (`fr-NZ` → `fr`), default-language fallback, missing-key fallback and named placeholders.

```csharp
Localization.Get("hud.score", ("score", 42));
Localization.SetLanguage("de");
```

Add `LocalizedText` beside a `UIText` and set its key to update that label automatically. `LanguageChanged`, `AvailableLanguages`, `Load`, `Use` and `Get` support custom menus and non-UI text.

## Physics

**Mesh colliders** use the renderer's rest mesh or a selected model and optional part. Scripts can supply `Collider.MeshShape(mesh)` or `Collider.ConvexHull(mesh, vertexLimit)`. Custom meshes are runtime-only. Use exact triangles for static or kinematic scenery. A dynamic body uses a solid convex hull even when Mesh is selected. Concave spaces close on a hull. The vertex limit ranges from 4 to 256. Low limits can cut corners. Flat and degenerate hulls are excluded, so use a box with thickness for a moving sheet. The Inspector warns when the shape has no usable geometry. The Scene view previews up to 10,000 triangles and navigation baking uses the local surface.

Physics runs in Play mode with [Jolt Physics](https://github.com/jrouwe/JoltPhysics) (through the JoltPhysicsSharp bindings, which bring their own native library for each platform):

| Component | What it does |
|---|---|
| `Rigidbody` | Moves under physics. Settings: mass, gravity on/off, drag, angular drag, freeze rotation, and kinematic (moved only by its transform, but still pushes other bodies). |
| `Collider` | The object's physical shape: pick a **Box**, **Sphere**, **Capsule**, **Cylinder**, **Mesh** or **Convex Hull** (capsules and cylinders stand along X, Y or Z). Each has a centre offset, friction, bounciness, and an Is Trigger switch. Changing the shape refits it to the mesh. Scenes from before the shapes were merged (BoxCollider, SphereCollider, CapsuleCollider) load as Colliders. |
| `Joint` | Joins the object to another (or to a point in the world). Kinds: **Fixed** (glued), **Hinge** (a door or wheel: angle limits and a motor), **Ball** (a shoulder, a chain link), **Slider** (a drawer: limits and a motor), **Spring** (rest length, bounciness, damping) and **Rope** (slack up to its length). Each has an anchor, a **Break Force**, and whether the joined objects collide. |

- **What moves:**
  - Objects with colliders but no Rigidbody are static scenery.
  - With a Rigidbody they move. Several colliders on one object combine into one shape. If any enabled collider is a trigger, the whole body acts as a sensor. Use a separate object for a trigger that must coexist with solid collisions.
  - Repeated colliders and joints are matched in list order within their type when merging scenes, applying prefab overrides or keeping Play edits. Keep the order stable when editing the same assembly on separate branches.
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

- The editor builds for its current OS and CPU architecture. Keep `Engine/`, `Runtime/`, `Game/` and the Play launcher together. Run `Play <name>.command` on Linux or macOS and `Play <name>.bat` on Windows. Preserve executable permissions when transferring the folder.
- Install `glslc` and `glslangValidator` on the build machine. The builder copies the compilers, the .NET host and the active runtime. Players still need a Vulkan driver and compatible native system libraries. Check native shader compiler dependencies and redistributable notices on each shipping platform. Linux x64 was tested locally.
- The game opens in a window showing only the game, fills it, and starts at once: no menus, panels or toolbar. It starts in the scene you were editing when you built it (saved as `Game/ProjectSettings/Build.json`; delete that file to start in `Main.scene`). `Game.Quit()` closes the window.
- Scripts compile at launch using the bundled runtime. Editor scripts, editor extensions and project caches stay out of the package. A replacement build is staged before the previous game is moved aside.
- **Speed:** a built game fills its window at the screen's full pixel count (3200 × 1800 on a 1600 × 900 window of a Retina screen), and cost follows the pixels drawn, so a heavy scene can run far slower than in the Game panel, which is smaller. Two settings in **Edit > Project Settings > Graphics > Resolution** deal with that. **Render scale** is the share of the window's pixels the game is drawn at (stretched to fit; also used by the Game view at Free Aspect). **Adapt in built games** (on by default) lets a built game draw fewer pixels, down to 40% of the window, while it can't keep 60 frames a second, and more again when there is room; the editor's Game view always uses the Render scale you set, so it shows what you chose. The Character Demo on an M1 laptop went from about 20 to about 58 frames a second this way (the main light's shadows and the surface shaders cost the most). Set `GEEWIZ_LOG_FPS=1` to print the frame rate, how much of each frame is the CPU's, the window size and every change of the adaptive scale.
- **Shaders come compiled:** the build puts the compiled shaders the game needs in `Engine/Shaders` (about 94 for the sample, 6 MB), so a player's first run draws at once instead of stopping for seconds to compile them. To find them, it:
  - compiles every shader the project can use as an object's surface (the built-ins and its own `.shader` and `.shadergraph` files), so materials a script makes are covered too;
  - draws each scene once offscreen from its camera, with its particles running and the camera moving, and keeps the engine shaders that draw compiled (sky, fog, post-processing, outlines, particles);
  - adds the engine's movement shaders (motion and skinning);
  - adds every shader you used while working on the project, kept in `Library/ShaderUse.txt` (Play mode included).
  Anything still missing is compiled on the player's machine when first needed, as before. Run as a fresh player, every one of the sample's 52 scenes started without compiling a shader. Only scenes that changed since the last build are drawn again (by a fingerprint of each, kept in `Library/ShaderBuild.json`); a change to the engine, the project's settings or its prefabs draws them all. So the step takes about 13 s for the sample's first build (longer if your machine hasn't compiled its shaders yet) and 0.1 s for a rebuild where no scene changed. Copying the game itself is quick (about 0.2 s for the sample's 513 MB on an NVMe drive).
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

### Animation distance and crowds

On an Animator set **Pose Lod Distance** in metres. Zero is full rate. At the chosen distance, sample the pose at up to 30 Hz. Twice as far away, sample at up to 15 Hz. Playback, events and transitions still advance every tick. The main camera determines distance. No camera, root motion, active fades, IK and ragdolls keep full-rate poses. Bone queries see the last sampled pose. Keep gameplay-critical sockets at full rate.

For background actors with one shared material and an in-place loop, add an AnimatedCrowd in a startup script. Each phase gets one deformed mesh and instanced transforms for the colour and shadow passes. The actor nearest the main camera in each phase controls that phase's update rate. Group actors by area to keep distant groups cheap.

```cs
var model = Models.Load("Assets/People.glb")!;
var crowd = new AnimatedCrowd {
    PoseLodDistance = 18, GeometryLodDistance = 20, ReducedShadows = true
};
owner.Add(crowd);
crowd.Material.Textures["Texture"] = "Assets/People.png";
crowd.Configure(model, model.Clips.First(c => c.Name == "Idle"), worldMatrices, phases: 8);
```

Supply world-space matrices in stable order. Index modulo phase count selects the pose. Call `SetTransforms` for moving actors and `Configure` again to replace the model or change the group size. Rebuild runtime membership on scene load. Members have no separate animation events, collisions or root motion. The [Hillside crowd test](docs/hillside-benchmark.md#animated-crowds) exercises this path.

### Skinned detail and movement

**Geometry Lod Distance** is independent of animation rate. On an AnimatedCrowd, zero keeps full resolution. A positive value selects a target of 50% of triangles at that distance and 24% at twice the distance. **Reduced Shadows** starts the sun shadow pass at half detail and brings the farther switch closer. Local lights also use the reduced close shadow mesh. These settings are opt-in. The crowd uses spatial cells and Vulkan compacts eligible opaque Lit and PBR batches of at least 32 members with a compute pass before indirect drawing. Shadow maps retain off-camera casters. Camera culling tests the frustum, so it cannot reject an actor hidden behind a wall.

For an individual Animator, enable Levels Of Detail on its MeshRenderer. Set distance and detail per level. Animated models generate their levels from the bind pose, ignoring replacement model paths. Shadows use the next coarser generated level when available. Main and shadow meshes share joint matrices, morph weights and conservative bounds. Level preparation runs in the background and falls back to full geometry until ready. To prepare crowd levels during loading, await `SkinnedModel.For(model).PrepareLevel(.5f)` and `PrepareLevel(.24f)`. Use `Mesh()` for the full posed geometry when picking.

With temporal anti-aliasing, Vulkan saves each submitted pose's vertex positions for reprojection. Instanced motion combines this deformation with the change in world transform. History is discarded across missing frames or mesh switches. CPU skinning supports transform motion only. Changing an actor's index in SetTransforms changes its motion identity. Avoid placing two actors at exactly the same matrix.

### Reproducing the crowd benchmark

Run from the checkout on a Vulkan device with compute support. The output folders receive raw 1920 × 1080 RGBA comparisons and a results.json file. These commands use Bash.

```sh
GEEWIZ_CROWD=/tmp/geewiz-cpu-first dotnet test tests/Geewiz.Editor.Tests -c Release --filter FullyQualifiedName~CrowdBenchmark
GEEWIZ_CROWD=/tmp/geewiz-gpu-first GEEWIZ_CROWD_REVERSE=1 dotnet test tests/Geewiz.Editor.Tests -c Release --no-build --filter FullyQualifiedName~CrowdBenchmark
```

The benchmark renders 16, 64 and 256 built-in humanoids, each with its own walk phase and two synthetic blend shapes. It compares the CPU mesh upload path with one Vulkan compute dispatch per actor. Three matched frames check foreground RGB differences. The second path in each run stores the mean absolute channel errors. Readback stays outside the timed loop. Each path warms up for at least 60 frames and 500 ms, then measures 240 frames. Frame timings cover pose sampling, deformation, upload and rendering submission with frames in flight. The mean also includes the final GPU wait. Use the results to compare animation workloads. They exclude gameplay, advanced lighting and display presentation.

### Animated models

Rigged models move with an **`Animator`** component. A model's skeleton and animations are read from glTF/GLB files (skins, joint weights, translation/rotation/scale animations, linear, step and cubic-spline) and FBX files (skin clusters and their bind matrices, animation stacks and curves). Bones are the model's parts, and a clip finds its bones **by name**, so an animation from one file plays on another character with the same bone names (a clip from another file is written `File.glb#ClipName`). Vulkan skins up to four weighted joints per vertex in a compute pass. The vertex stream is shared by shadows, outlines and the main view. New poses upload their joint matrices and reuse the bind mesh. Picking and scripts can request exact CPU positions on demand. Bounds conservatively enclose the joint influences. Position and normal morph deltas are accumulated before the joints move each vertex. The bind stream stores only nonzero deltas and each instance uploads its current weights alongside its joint matrices. Unnormalised weights, oversized meshes and devices without compute retain CPU skinning. Set `GEEWIZ_DISABLE_GPU_SKINNING=1` to compare the CPU path. A rigged model with no Animator shows in its bind pose.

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
- **Not yet:** layers and masks (an upper-body animation over a lower-body one), morph targets (blend shapes), retargeting between different bone names, and importing animation-only files as clips automatically.

### Inverse kinematics (the IKRig component)

An **`IKRig`** beside an Animator corrects the animated pose after the clip has played, so a character stands on what is under it, looks at things and reaches for them, the way characters in the GTA games do. It finds the humanoid bones by name (Unity, Mixamo, Blender and Biped naming all work; the Inspector shows which bones it found), and it needs no extra setup on the model.

- **Feet:** each foot is probed against the terrain and, in Play mode, physics colliders. The foot is lifted or lowered onto the ground and tilted to its slope (**Max Foot Tilt**), the knee bends to match, and the **pelvis drops** to the lower foot so the standing leg never hangs in the air. A foot swinging over a step is always lifted clear of it; a lowered foot only reaches down while it is planted. **Step Up**/**Step Down** limit how far a foot may move.
- **Look:** give **Look Target** an object (or call `LookAt(point)` / `StopLooking()` from a script) and the spine, neck and head turn toward it, sharing the turn along the chain, limited by **Look Range** and smoothed by **Look Speed**.
- **Hands:** **Left/Right Hand Target** reach a hand to an object (a two-bone solve with the elbow kept where the animation had it); each hand has its own weight, so a script can grab and let go. **Match Hand Rotation** also turns the hand to the target.
- **Procedural humanoid:** *GameObject > 3D Object > Humanoid (with IK)* makes a built-in 19-bone character (`builtin:Humanoid`) with a Walk clip, already carrying an IKRig, so IK can be tried without importing a model. The sample's **IK Demo** scene has three walkers (stairs, a ramp, rocks) driven by the `PaceAlong` script, a bystander watching a ball and reaching for a post.
- **From code:** `IKRig` has `Weight`, `LookAt`, `StopLooking`, readouts `PelvisShift`, `LeftFootOffset`, `RightFootOffset`, and the solvers (`SolveTwoBone`, `SolveChain` (FABRIK), `AimChain`) are plain extension methods on `ModelPose`. The Scene view draws a selected rig's ground contacts and targets with its skeleton.
- **Not yet:** full-body IK for arbitrary rigs, and ground probing that avoids dynamic bodies.

### Active ragdoll (the Ragdoll component)

A **`Ragdoll`** beside an Animator (and, usually, an IKRig) gives the character a physical body, in the style of Euphoria: capsules, boxes and a ball for the head, joined with swing-twist joints and hinges at the knees and elbows (17 parts for a humanoid, found by bone names like the IKRig). The animation, with the IK's foot placement, says how the character wants to be; **muscles** (torques at the joints, up to a strength) pull the body there. It works while the game plays.

- **While standing** the body is weightless and held at the animation's pelvis (**Hold**), so any animation, a walk included, is followed; a shove shifts it a little and the muscles pull it back, and things it bumps into are pushed by its parts.
- **Stumbling:** a push that moves the pelvis too far (**Stumble Distance**) or a hit of half the **Fall Speed** makes it lose its hold: weight comes back, a foot steps out to where the body would come down (**Step To Balance**), and it either steadies or goes over.
- **Falling:** the muscles go slack, the arms reach for the ground (**Brace**) and the head is kept up. **Lying** still it then waits (**Get Up Delay**) and, with **Get Up** on, the body is brought up to the animation's pose over **Get Up Seconds** (there is no get-up animation to follow; with Get Up off, play your own and call `Stand()`).
- **Muscles:** **Strength** (0 is limp: it collapses), **Stiffness** (how quickly a joint is pulled, in cycles per second), **Damping**, and a strength each for legs, back, arms and head.
- **From a script:** `Get<Ragdoll>().Hit(point, impulse)` shoves (a hit worth Fall Speed or more knocks it over at once), `Collapse()`, `Stand()`, `Grab(leftHand, point)` (returns a handle; dispose it to let go), `HandPosition(leftHand)`, and the read-outs `State`, `Lean`, `Displacement`, `FeetOnGround`. A script method `OnRagdollState(RagdollState state)` hears every change. Rays, bullets and sweeps hit the parts as the character's object, and the body ignores the object's own colliders.
- **In the Inspector** the state with lean and push, an Effort meter, and Knock Down / Stand Up buttons while playing; the Scene view draws the parts (red when it is down), where the weight is and where it would come down, and the step target.
- **The sample** has a Ragdoll Demo scene: three walkers and two bystanders on a floor beside a stack of crates, and a `Shover` script that hits a random one every few seconds (click a character to hit it yourself, K to knock it down). *GameObject > 3D Object > Humanoid (Ragdoll)* makes one.
- **Not yet:** a real recovery from big shoves by stepping (a hard push goes to the ground), balance while walking on loose footing, get-up and fall animations, characters holding and carrying each other, and ragdolls for rigs that are not humanoid.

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
- **Stress tests:** `GEEWIZ_PERF=1 dotnet test ... --filter PerfBenchmarks` (Release) times big scenes: 40,000 entities, deep hierarchies, a 24 km road network with 13,000 props, hundreds of floating bodies. What it found and fixed, and what is left, is in `docs/performance.md`. In your own components, use `scene.Active<T>()` rather than `scene.All()` plus `Get<T>()` for per-frame scans: it skips inactive subtrees and allocates next to nothing.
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

- **A `NavMeshSurface`** (on any object; the first enabled one in the scene is used) says what to bake for: **Agent Radius** (the mesh stays this far from walls), **Agent Height** (places too low to stand in are left out), **Max Slope**, **Step Height**, and a **Voxel Size** (0: a third of the radius). The Inspector draws what those mean against the agent, and **Bake** makes a preview that the Scene view shows as green polygon outlines while the surface is selected. The game bakes its own when it starts. **Area Size** (width, height, depth of a box centred on the surface, in metres) bakes just that part of the world, drawn as a faint green box in the Scene view: colliders outside it are left out, and a **Terrain gives only the ground inside it, at its full resolution** (every cell however big the map, reading just those tiles). With no Area Size the whole scene is baked, except that a terrain over 513 points a side is baked 512 m round the surface (a 4 km map can't be voxelised whole; the Console says so). **A big area is baked in tiles**: square tiles (128 voxels wide, or set **Tile Size** in metres) on a grid fixed to the world, baked side by side on every core and joined into one mesh, so the area is rounded out to whole tiles; the Inspector says how many polygons in how many tiles. **Follow** (with an area) keeps the tiles round every `NavAgent` (the first eight) baked in the background, a little ahead of where each is going, and drops the tiles left far behind, so walkable ground goes with agents over a map of any size: agents keep walking on what is there while new tiles are made, so send them to places inside the area. A 512 m box with a 1 m agent bakes in about 3 seconds on the dev Mac in a debug build (144 tiles; a smaller agent makes more, smaller tiles). Scripts: `NavMesh.Rebuild(centre)` bakes round a point right away, `NavMesh.IsFollowing` says tiles are being baked in the background.
- **What counts as ground.** Colliders on objects that don't move, and terrain. Anything with a Rigidbody (even a kinematic one), a trigger collider, or a `NavAgent` or `CharacterController` is left out, so walkers don't carve holes where they stood when the game began. Surfaces that face up and are gentle enough are walkable; the rest are walls.
- **A `NavAgent`** walks an object to a destination: **Speed**, **Turn Speed**, **Stopping Distance**, **Base Offset** (how far the object's origin is above its feet: half the height for a capsule with its origin in the middle), and **Face Movement**. `SetDestination(point)` finds the way and returns whether there is one; afterwards `State` (`Idle`, `Moving`, `Arrived`, `NoPath`), `PathStatus` (`Complete`, or `Partial` when the point is walled off and it can only get near), `Path`, `RemainingDistance`, `Velocity`; `Stop()` and `Warp(point)`. While an agent is selected in Play, its path is drawn in the Scene view. Agents move their object's transform themselves; they don't steer round each other yet.
- **From a Planner's action:** `return Get<NavAgent>().MoveTo(point, stopWithin);` every frame. It sets off, says `Running` on the way, `Success` once within `stopWithin` of the point, and `Failed` when there's no way. The sample guard's `MoveTo` is one line.
- **Queries for scripts:** `NavMesh.CalculatePath(from, to)` (corners, length and status), `NavMesh.SamplePosition(point, maxDistance, out hit)` (the nearest walkable point), `NavMesh.Raycast(from, to, out hit)` (true when a wall or an edge stops a straight walk), `NavMesh.RandomPoint(centre, radius, out point)`, and `NavMesh.Rebuild()` to bake again after moving scenery while playing (agents then find their way again).
- **Limits:** one mesh per scene and agent size, baked when the game starts (no tiles or streaming yet); no off-mesh links (jumps, ladders, doors); no avoiding other agents.

## Terrain

A `Terrain` is a square of ground made from a grid of heights, painted with up to 16 layers (grass, rock, sand and snow to begin with). Make one with **GameObject > 3D Object > Terrain** (gentle hills to start with), or add the component. The object's position is the middle of its footprint and the level of its lowest ground; its **Size** is the width, the highest height and the depth in metres.

- **Map:** the top of the Inspector is a picture of the ground from above: heights lit from the side and blended with the colour of each layer painted there (**Both**), the paint alone (**Paint**) or height as colour (**Height**: blue low, white high). It's drawn from the terrain's own data and redrawn only when the ground, paint or a layer's look changes.
- **Sculpting and painting:** the **Edit Terrain** row is **Off, Raise, Lower, Smooth, Flatten, Paint**: pick a brush and drag on the terrain in the Scene view (a ring shows the brush's reach, with a fainter ring inside it where the brush is at full strength; right-drag still orbits, Shift+drag pans). **Raise** and **Lower** push the ground, **Smooth** evens out bumps, **Flatten** pulls it to the height where the stroke began, and **Paint** puts a layer on it. Size, Strength and Hardness shape the brush. A whole stroke is one undo step.
- **Layers:** four cards, each with its look (image, or colour), name and a bar with the **share of the ground it covers**. Click a card to choose the layer to paint (and, while editing, to switch to the Paint brush); its name, colour, image slot (drop an image from the Project panel, or click for a searchable list) and **Tiling** (metres per repeat) are under the cards. With no image, the colour is the whole look. The paint is blended smoothly between layers.
- **Simulate (land made by erosion):** instead of drawing a heightmap, the **Simulate** section grows land by simulating how it forms. Pick a **Style** (**Hills**, **Mountains**, **Canyon desert** with hard-capped rock bands that stand out as cliffs, **Islands** in a sea, or any style file in the project), set **Seed**, **Detail** (129, 257 or 513 points), **Size** and **Height** in metres, **Erosion rounds**, **River cutting**, **Rain**, **Wind direction** (ranges are wet on the windward side and dry behind them) and **Sea level**, then press **Simulate**. It runs on a background job (progress and **Cancel**; the editor stays usable), then shows the result lit like the terrain map, with a **Show** menu for the maps it was worked out from: rivers and lakes, wetness, sediment, slope, soil depth, rainfall and temperature. **Apply** puts it on the terrain as one undo step (ground, size and layers come back on undo). **Styles are files.** A style is a `.terrainstyle` file (JSON: the erosion settings and the paint, as layers and rules); the four above are the editor's own (see them in the Project panel's Built in > Terrain Styles, with **Copy to Assets to Edit**), and a style file anywhere under `Assets/` appears in the Style list, one named like a built-in replacing it. **Save Style** writes the current settings and rules to `Assets/Terrain Styles/<name>.terrainstyle` (the seed isn't part of a style). **Advanced** has every other erosion setting (starting shape, bumps, uplift, drainage power, hill creep, steepest slope, channel head, river size, base elevation, temperature, rock bands). **Materials** is the paint editor: **Layers** (name, colour, metres per repeat; add and remove) and **Rules**. A rule paints a layer **where** all its conditions hold: each condition picks one of the simulation's maps (height, slope, curvature, flow, rivers, water, wetness, sediment, soil depth, temperature, rainfall, rock strata), a **Range** of it that counts in full and a **Fade** past either end; rules for the same layer add up and the layers' strengths at a point become its paint. The picture above shows the paint follow the rules as you change them; **Strength** says how much a rule counts against the others, and rules can be moved, duplicated (right-click) and removed. **Final detail** (1025, 2049 or 4097 points) makes the terrain finer than the simulation: the simulation runs coarse and decides the land and where rivers go, then **Apply** enlarges it smoothly and adds fine detail tile by tile on a background job (small crags and bumps, more on steep ground and none in river beds or on water; **Fine detail** sets how rough, **River bed (m)** how deep the biggest rivers are cut along the simulated river paths), and works the paint out at the finished resolution (steepness read from the fine ground, so a crag on a hillside gets rock). A 4,097-point map built from a 513 simulation took about 25 seconds on the dev Mac, and never holds the whole map in one array. **Rework a region** picks a square of the terrain (the map shows it) and runs the erosion again on just that square, with the land around it as the fixed edge, then fades the change out over a margin of a quarter of its width; the rest is untouched, detail already there is kept, and the paint follows the new land (one undo step; scripts: `TerrainRegion.Prepare/Run/Apply`; big maps use `TerrainDetailer.Build(result, materials, new TerrainDetailSettings { Resolution = 4097 })` then `terrain.ApplyDetailed(built)`). With **Paint from the land** on, the paint follows the maps: rock where it's steep, grass where soil is deep, sand along rivers and shores, mud on wet flat ground, snow where it's cold, and each style has its own layers and rules. The same seed gives the same land. Scripts can run it too: `TerrainSimulator.Run(TerrainSimulationSettings.For(TerrainStyle.Mountains, seed))` gives a `TerrainSimulationResult` (the height field plus every mask as a `Field2D`), `TerrainPresets.Materials(style)` gives the rules, and `terrain.ApplySimulation(result, materials)` applies them. The method (priority-flood flow routing, implicit stream-power erosion with rock hardness, hillslope creep, thermal talus, orographic rain, a flow-routed sediment mask) and what comes next for very large maps are in `docs/terrain-overhaul-plan.md`.
- **Generate:** a preview of the hills **Generate Hills** will make (seed, hill scale, detail and height), redrawn as you change them, with **Random Seed** to try others; **Flatten All**, and a Heightmap slot to use an image's brightness as heights. Nothing changes until you press the button, and it's one undo step.
- **Auto Paint:** paints by shape: sand low down, snow on the peaks, rock on steep slopes, grass elsewhere. A preview shows how your terrain would look painted that way as you set **Sand and snow** (one two-handle range in metres) and **Rock slope** (degrees); **Auto Paint** applies it (one undo step), **Reset Paint** covers the terrain with the first layer. **Resolution** is **Coarse, Medium or Fine** (65, 129 or 257 grid points a side) with the metres between points shown; it resamples the ground and keeps the shape and paint.
- **Drawing:** the ground is a quadtree of square pieces, each one mesh of 32 × 32 cells: near the camera a piece is one 32-cell chunk at full detail, and each ring outwards (twice as far) is made of pieces four times the area with half the detail, so a 3.5 km map is a couple of hundred draws, not a thousand. **Detail Distance** is how many chunk widths stay at full detail (0 draws every chunk at full detail). Pieces out of view or past **Draw Distance** are skipped, tiles around the camera are loaded ahead on a background job (and far ones let go under memory pressure), and skirts hanging from each piece's edges hide cracks between levels. Sculpting rebuilds only the pieces it touched, at every level. It's lit and shadowed like other objects, and casts shadows (switch off with **Cast Shadows**). It uses the built-in **Terrain** shader, or **TerrainLayers** when there are more than four layers.
- **Physics:** solid ground (**Collide**): rigid bodies rest and roll on it and raycasts, sphere and capsule casts and overlaps hit it, at full resolution (a heightfield accurate to about 2 cm of the drawn ground). The ground isn't one big shape: each 32-cell chunk becomes a heightfield only while something is near it (a moving body and a margin that grows with its speed, or a query's ray, sweep or overlap), and is let go of after about two seconds unused, so a 4 km map costs what the ground around the action costs. Editing it in a running game rebuilds only the chunks you touched. Moving, scaling or rotating the terrain object rebuilds its tiles. Query results are the same as before; the one difference is that a ray only finds ground its own path reaches (it makes the tiles along its way, up to a limit per query).
- **Saved** in the scene, compressed (a flat terrain is a few kilobytes; heights are stored as 16-bit values), as long as it is small: up to 513 points a side and four layers. **Bigger terrains are saved as a folder of tiles** (for example `Assets/Terrain/Terrain-1a2b3c4d.terrain/`) and the scene file holds only that path (**Data Path**, chosen the first time you save). The ground is kept in 128 × 128-point tiles: tiles that were never written don't exist (a flat 2,049-point map takes no memory), tiles on disk load when something first reads them and can be dropped again under memory pressure, and saving writes only the tiles you changed, each as a new revision so Undo can still reach the old ones (`terrain.Data.DeleteOldRevisions()` clears the old files). Up to 16 layers are stored four to a group, the way a shader reads them (the **Layers** section's **Add Layer** adds one; past four the terrain is drawn with the **TerrainLayers** shader, which packs the layers' images into one picture and blends the four strongest layers at each pixel, and always saves as tiles). Undo and Play mode copy the ground without duplicating it: a copy shares every tile until one side changes it, so edits you haven't saved still come into Play mode. The folder shows up in the Project panel as ordinary files but its tiles get no asset sidecars. Scripts reach the tiles through `terrain.Data` (`GetHeight`, `ReadHeights`, `GetWeights`, `Prefetch(x0, z0, x1, z1)` to load an area in the background, `Trim()`), and call `terrain.Refresh()` after writing there. **Terrains over 1,025 points a side** are held and edited fully, but are drawn only out to 1,500 m (**Draw Distance** sets it); **Simulate** offers 1,025 points (about 20 seconds, saved as 140 or so tile files).
- **Scripts:** `Get<Terrain>()` gives you `HeightAt(position)` (world height under a point), `NormalAt`, `SlopeAt` (degrees), `Contains`, `Raycast(origin, direction, maxDistance, out point, out distance)` and `LayerWeightsAt` (how much of each layer is there). `Terrain.GroundHeight(position)` finds the terrain under a point in the running game, for standing things on the ground. To change the ground while playing: `Brush(TerrainTool.Lower, point, radius, strength, hardness, seconds)` (craters, digging), `SetHeightAtGrid(x, z, metres)` then `Refresh()`, `Generate(seed)`, `Flatten(height)` and `AutoPaint()`.
- The sample's **Terrain Demo** scene has hills painted by shape, rocks placed on the ground with `HeightAt`, and balls that fall and roll down the slopes.
- Not here yet: caves and overhangs (it's a heightfield), and holes.

## Eroding land over time

Select a terrain and open **Erode Over Time** in the Inspector (or the Terrain tab's Generate mode). Pick a number of years and press the button: rain gathers into stream networks that cut valleys, carry soil down to flood plains and deltas, wander in meanders and cut off loops, and a **River** object is laid in each channel under *Eroded Rivers*. It runs in the background with progress and Cancel, applies as one undo step, and gives the same land for the same ground, settings and seed. A scene's `Water` ocean is taken as sea level. About 8 s for 20,000 years on a 513 grid and 30 s on 1025 (a 12-thread desktop).

**River prominence** controls how early channels begin and how wide they grow. At 1 the catchment slider sets the threshold. At 2 the required area is a quarter as large and the channels are about 41% wider before width limits. Zero keeps rainfall erosion and omits the final channels. **Most rivers** still caps the network. Undo before comparing different settings on the same land.

**Coastal drift** diverts part of the sediment reaching the sea to one side of the outlet. Positive goes right looking downstream, negative goes left, and zero keeps the submerged delta alone. Start around 0.55 on a shallow shelf. Bars need sediment, deposition and time to build up. With **Repaint the ground** on, a layer named **Sand** receives extra weight on gentle deposits close to sea level. [River generation and coastal sediment](docs/river-hydrology.md) describes the settings, bake and limitations.

Try it: open the sample project's `Erosion Demo` scene, select **Land** and run it. The code is `Terrain/LandscapeEvolution*.cs` (`LandscapeEvolution.Run` works on plain height arrays).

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

## Mesh instances

For rocks, trees, grass and debris: a **`MeshInstances`** component beside a `MeshRenderer` draws that renderer once for every copy, in **one instanced draw call per shader pass**, and only the copies in view. The copies are data, not objects (one entity however many there are), so 50,000 of them cost one scene object. The object's own mesh isn't drawn; the shape, model, shader, layers and shadow switches are the MeshRenderer's, edited as usual.

- **Scatter:** **Count** copies over a **Area** (width and depth, centred on the object) from a **Seed** (the same seed and settings always give the same field, and changing the count only adds or drops copies at the end), each a random **Min Scale** to **Max Scale**, turned a **Random Yaw** way round, leaning up to **Tilt** degrees. **On Terrain** stands them on the terrain under them (the ground's height there; **Align To Slope** tips them to it; **Max Slope** leaves steeper ground empty), **Ground Offset** lifts or sinks them. The scatter isn't saved, only the settings are; **Scatter Again** redoes it after editing the terrain.
- **Levels of detail:** **Levels** lists coarser meshes: from each **Distance** (metres from the camera) a copy uses a simplified mesh with **Detail** (0.25: a quarter) of the triangles, made by vertex clustering (`MeshSimplifier.Reduce(mesh, detail)`, also for scripts), or a lower-detail **Model** you drop in (an authored one). New components have two levels (40 m at 30% and 120 m at 10%). A mesh too small to get coarser (a cube) has no levels and stays one draw; otherwise each level in view is one draw of its own. Each copy picks its level from its own distance (whole cells at once where they all agree), shadows use the same levels, and the Inspector shows each level's triangles and how many copies it drew. Levels switch without a fade, so a copy at the boundary can pop.
- **Culling:** copies are sorted into 32 m cells; each frame a cell is skipped whole when it is outside the camera's frustum or past **Draw Distance**. The same goes for the shadow pass: the sun's shadow includes the copies within its Shadow Distance of the camera, and a point or spot light's those within its range. Every other mesh is now frustum-culled in the main pass too (`Frustum`, from a view-projection matrix, is available to scripts); the Profiler counts "Objects culled".
- **From a script:** `Get<MeshInstances>()` has `Add(position, scale, yawDegrees)` and `Add(matrix)` for copies of your own (kept until `ClearAdded()`), `Rebuild()`, and `InstanceCount` / `DrawnLast`. Turn **Scatter** off to have only the copies you add.
- **Limits:** copies take no part in ink outlines, ambient occlusion or screen-space reflections; lighting assumes a uniform scale per copy; see-through shaders are drawn after the opaque things but not sorted among the copies; clicking in the Scene view doesn't pick a copy (select the object in the Hierarchy; its box is the scatter area).
- **Measured** (debug build, dev Mac): 6,000 capsules of 1,024 triangles with the Foliage shader and two levels drew 686,000 triangles a frame instead of 5.7 million (138 fps with shadows). 50,000 cubes standing on the Terrain Demo's hills, with shadows, drew at 151 fps against 175 with the terrain alone. In a script `IRenderContext.DrawMeshInstanced(mesh, worlds, shader, values, view)` does the same for your own drawing code.

## Nature painter

For rocks, shrubs, flowers and debris you place by hand: **GameObject > 3D Object > Nature Painter** makes an object with a **`PaintedInstances`** component, a starter palette (a pebble, a boulder and a shrub) and the Paint tool on. Select it and drag in the Scene view to paint things from the palette onto the ground; right-drag still orbits and Shift pans. Like Mesh Instances, what you paint is **data, not objects**: each thing is a point, a turn and a size in a `.scatter` file (36 bytes a thing, so a hundred thousand rocks are a few megabytes), drawn in one instanced call per brush, only what is in view, with levels of detail and shadows.

- **Tool:** **Paint**, **Erase** or **Off**. **Size** is the brush's width in metres and **Density** how many places each square metre tries each time it paints; the ring on the ground shows the brush (green to paint, red to erase), and it follows a terrain's height. A stroke is one undo step, and the file is written when it ends (and again on undo and redo). The first stroke makes `Assets/Scatter/<object name>.scatter` (a second layer with the same name gets "Rocks 2"). **Whole palette** paints with every brush in turn by its Weight and what suits the ground; off, it paints the brush you clicked in the list. Erase can take every kind or only the chosen brush's.
- **The palette:** each **brush** is a kind of thing: a primitive **Shape** or a **Model** (and part), its own shader and settings (the **Shader** section under the list), **Weight** (how often it's picked), **Min/Max Scale**, **Random Yaw**, **Tilt** (random lean), **Align To Slope**, **Sink** (how far it sits in the ground, scaled by its size: rocks in the dirt), **Spacing** (the least distance between middles, so things don't pile up: it is checked against everything already painted, using each thing's own spacing), the **slope** and **height** it may stand on (so shrubs avoid steep ground and pebbles stay out of snow), shadows, and **Levels** of detail like Mesh Instances. Removing or moving a brush in the list moves the painted things with it (removing one removes its things; that part isn't undone with the list).
- **Where it paints:** on a terrain's surface (height and slope come from it), on any other mesh you click (flat at that height), else on the flat plane at the object's height. Things stay where they were painted if you move the object.
- **Fill an area:** a section that fills a rectangle (**Area**, centred on the object) with **Count** things by **Brush** (or the whole palette) from a **Seed**, using the same rules and spacing as the brush: the same seed always fills the same way. **Clear All** takes everything away; both are undoable.
- **From a script:** `Get<PaintedInstances>()` has `Paint(centre, radius, attempts, brush, random, ground)`, `Erase(centre, radius, brush)`, `Fill(area, count, seed, brush)`, `Items` (the `ScatterData`: add, remove, find things near a point) and `Save()`.
- **Not here yet:** painting things you can walk into (they have no collision), clumps, a scale or replace brush, exclusion zones, rules by terrain paint layer or distance from roads, and the procedural rock generator.

## Trees

Trees are **grown, not modelled**: a `Tree` is a recipe (a trunk, generations of branches, leaves) that `TreeGenerator` turns into meshes from a seed, with no art needed. **GameObject > 3D Object > Tree** puts one where the Scene view looks (an oak: pick another in its Inspector); the tree changes as you drag its sliders.

- **Presets:** Oak, Pine, Birch, Palm, Dead Tree and Bush. The **Tree** dropdown copies a preset or a project `.tree` file into this tree (so editing it doesn't change the file); **Reload** takes the file's values again.
- **The recipe** (all in the Inspector, each with a tooltip): the **Trunk** (height, thickness, taper, wander, lean, root flare); **Branches** (how many generations, the **Crown** outline: conical, round, columnar, umbrella or irregular; how many, where, how long, what angle, how thick, how much they sag or reach for the light, and the same for the twigs); **Leaves** (**Cluster**: cards, each a picture of a whole twig of leaves, for dense leafy crowns; **Spray**: cards of needles for pines; **Kite**: single leaves, now curved and drooping up close; **Tuft**: crossed leaves for needles; **Frond**: long arching strips for palms; their size and the number of leaves or cards on each twig); **Detail** (the two distances where it gets simpler, draw distance, shadows); and the **Bark** and **Leaf material** (any shader and its settings: the built-in **Bark** shader draws the trunk and branches and the **Leaves** shader the leaves, both swaying in the wind).
- **Seeds:** the same seed always grows the same tree; **New Seed** grows another of the kind. Every branch draws its random numbers from a stream of its own, so a simpler level of detail keeps exactly the trunk and main branches of the full tree and drops only the finest twigs.
- **Billboards:** from **Billboard Distance** (220 m by default; 0 never) a tree is replaced by three crossed cards (6 triangles) carrying a picture of the tree itself: the grown tree, its bark and its cut-out leaf cards, is drawn on the CPU from three sides into one picture the first time it is needed (6 to 32 ms for a preset; a tree regrows at most ten times a second while you edit it), so a distant tree keeps its real outline, leaves and colour instead of thinning to a few sticks. They use the built-in **Billboard** shader (lit softly from above and by the sun, swaying a little) and cast shadows (the shadow pass switches to them at half the distance, so without them trees past about 40 m would cast none). Works for painted trees too (a picture for each variant). Trees without leaves (a dead tree) get a billboard of bark. The hand-over is a **cross-fade**: across **Billboard Fade** metres (40 by default), centred on the billboard distance (never reaching back past the last mesh level), the meshes fade out and the cards fade in pixel by pixel, in screen-door dither (`Dither()` in the shaders: the meshes throw away the share of their pixels that the cards keep, so there are never holes or doubled pixels, and the cost is only an extra draw of the cards for a stretch). It is done by the Bark, Leaves and Billboard shaders from the `Fade From` and `Fade To` the tree gives them, so a recipe with another shader for its bark or leaves swaps at the end of the band instead. 0 makes them swap at once.
- **Levels of detail:** three meshes per tree (an oak is about 3,800 triangles near, 600 from 45 m, 340 from 130 m; a pine 6,200, 980, 640; a bush 2,000, 400, 280), picked by distance. Leaf normals lean towards the outside of the crown so foliage lights as a soft mass.
- **Leaves that look like leaves:** the presets draw leaves with the built-in **Leaves** shader and **cards** (a flat quad each, 2 triangles) cut out of a picture the engine draws itself (a twig of broad leaves; a spray of needles): the shader throws away the see-through part, and so does the sun's shadow, so crowns are dense for few triangles and the ground under a tree is dappled with leaf-shaped light (point lights' shadows don't cut them out yet). The shader gives **each leaf its own tone** (and each tree its own), a few yellower ones, **Autumn** (0 to 1: the share of leaves that have turned to **Autumn Color**, leaf by leaf, differently on each tree), a **Canopy Shade** that darkens the inside of the crown and lightens the outside and top, **Softness** (light wraps round a leaf, so the crown reads as one soft mass instead of dark undersides), **Translucency** (the sun glows through the leaves when it is behind them, judged against each leaf's own face; a leaf in another's shadow still glows faintly green), **Smoothness** (how waxy: a glint of sun and a sheen of sky at a glance from each leaf's own facing, 0.3 matte to 0.7 glossy), the branches' **Sway** in the wind's gusts and **Flutter** (each leaf shaking, harder in a gust). The tree tells the shader where its crown is. Trees saved before this keep the leaves they were saved with (Kite leaves and the Foliage shader still work): pick the preset again in the Tree dropdown to get the new ones.
- **Bark:** the presets' trunks and branches use the built-in **Bark** shader, all worked out in the shader (no pictures): long **furrows** that run up the trunk and wander, with finer cracks branching off them (**Furrow** is how deep, **Ridges** about how many run round the trunk; the pattern repeats exactly round it, so there is no seam), lit as **relief** (**Bump**) and darker in the cracks; **Moss** on the shaded and up-facing sides and low down, in patches (**Moss Color**); **Marks**, the short dark horizontal marks of a birch; **Rings**, the bands of a palm; **Variation** between places and between trees; and **Shade**, a damper, darker foot. Far away the relief fades to plain colour. Trees saved before this keep their old bark (the Foliage shader): pick the preset again for the new one.
- **Files:** **Save Tree** writes `Assets/Trees/<Name>.tree` (plain JSON, anything left out takes its default). Project trees show in the Tree dropdowns, and a change to a file shows in everything that uses it.
- **Forests:** a brush in a nature painter's palette can be a **tree** (the **Tree** dropdown in the chosen brush's section): each painted tree is one of **Variants** (1 to 12) different trees grown from it, picked by where it stands, drawn through the same instanced path as painted rocks (a few calls for hundreds of trees, only what is in view, shadows included). **Paint a Forest** in a Tree's Inspector, or **GameObject > 3D Object > Forest Painter** (pine, oak, birch and bush brushes), starts one. In the dev Mac's editor, 700 painted trees and six individual ones with shadows ran at 134 fps (debug build).
- **From a script:** `Get<Tree>().Use("Pine")`, `Seed`, `Definition`; `Trees.Find("Oak")` / `Trees.Grow(definition, seed)` give a `GeneratedTree` (meshes and materials) for your own drawing.
- **Not here yet:** distant billboards (trees past the last level are drawn as they are, or not at all with a Draw Distance), collision (add a capsule Collider to a hero tree's trunk), bark from your own pictures, per-vertex wind weights (the sway is by height, and the Flutter of leaves is by place), your own leaf pictures (the Cutout texture of the Leaves shader takes any image with an alpha, but the Tree makes its own), importing tree models as the same kind of thing, and shadows that sway.

## Ground cover

**GameObject > 3D Object > Ground Cover** grows **ferns** and **fallen leaves** on the ground, mostly under trees. A `GroundCover` has a list of **layers** (the **Ferns** and **Fallen Leaves** buttons add one set up for that kind; the list reorders and removes them), each with its own **Density**, **Size**, **Distance**, **Patch Scale** and **Patch Strength** (as for grass and flowers), and **Under Trees**: how much it keeps to the ground under the crowns of trees (0 everywhere alike, 1 only under them). The trees are found for you: the scene's **Tree** objects and the trees of a **nature painter** (moving, adding or erasing them grows the cover again), each with a crown about 40% of its height out from the trunk, thinning out over the next few metres. The cover follows the same rules as grass (**Where it grows**: terrain, paint layer, slope, height), is made as the camera comes near in 16 m chunks, and each piece carries the colour and slope of the terrain under it, so it is lit like the ground; leaves lie on slopes. Six kinds: **Ferns**, **Fallen Leaves**, **Clover** (flat patches of three-lobed leaves, mostly in the open), **Mushrooms** (little groups of three: stem, cap and gills, 9 sides up close), **Pebbles** (four rough stones, half buried) and **Branches** (fallen branches, bent, with twigs). The first three are cut out of pictures; the last three are solid and use the built-in **Detail** shader: a **Color** (a cap, a stone, a branch) and for mushrooms a **Stem** toggle with its own **Color 2**, **Variation**, **Roughness** (bumps in the light, from noise), **Moss** (on the top, in patches), **Dark** (the half-buried foot), **Ground Blend** and **Ground Light**, **Far Blend**. Pebbles, branches, leaves and clover lie turned to the slope; ferns and mushrooms stand up. Ferns are fronds cut out of a picture the engine draws (a rib with leaflets) in three levels of detail (28, 10 and 6 triangles); fallen leaves are flat cards cut out of a picture of leaves in browns, ochres and oranges, with a few twigs. Both use the built-in **Cover** shader (the layer's **Material**): a **Color** that multiplies the picture, **Variation** (each piece a little different), **Dark** (a fern's foot is dark), **Softness**, **Translucency** (the sun glows through a fern from behind), **Ground Light**, **Far Blend** (far pieces turn into the ground's colour), **Sway** (0 for leaves, which lie still) and fading and sinking with distance. They lean away from Grass Benders like grass does. Nothing is saved but the settings. In a Release build, growing both layers of a chunk took about 1.2 ms (it is 5 ms a frame at most) and 600 painted oaks' worth of cover cost about 11,600 triangles in view. It casts no shadows. From a script: `Get<GroundCover>()` has `Warm(centre)`, `Rebuild()`, `Loaded`, `DrawnLast`, `TrianglesLast`.

## Grass

Grass is far too many blades to place or store, so a **`Grass`** component **grows it as the camera comes near**: **GameObject > 3D Object > Grass** puts it where the Scene view looks (over the scene's terrain, centred on it and as big as it, if there is one). Only the settings are saved.

- **How it grows:** the ground is cut into 16 m chunks; each chunk within **Distance** of the camera grows its **clumps** (a jittered grid at **Density** clumps per square metre, each a few blades turned and sized at random from the **Seed**: the same settings always grow the same grass) a few at a time, within a 5 ms budget a frame, so walking into new ground never stalls. Chunks far behind are forgotten.
- **Where:** **Area** (width and depth, centred on the object), and on a terrain (**On Terrain**) its height, **Min and Max Slope**, **Min and Max Height**, and a **Paint Layer** (grow only where that layer of the terrain's paint is: paint grass onto the ground and it grows there, thinning at the edges of the paint). **Patch Scale** and **Patch Strength** make lush and bare patches by noise.
- **Blades:** **Blades** per clump (8 by default, **Density** 8 clumps a square metre: about 60 blades a square metre up close), **Height** (and how much it varies), **Width**, **Clump Radius**. Each blade is a strip that curves over and ends in a point, with its normals fanned across it so it catches light in ribs; every blade has its own number, so each is a little lighter, darker or yellower than its neighbours and sways a little differently. The material is the built-in **Grass** shader: **Base Color** at the foot, **Tip Color**, a **Dry Color** and **Dryness** for drier patches (by where it grows), **Variation** (how much blades differ), **Root Darkness** (the light barely reaches between the blades), **Translucency** (the sun glows through blades when it is behind them: look towards a low sun), **Sway**, and **Smoothness**. Its Height and fade distances are filled in from the component.
- **Following the ground:** on a terrain, each clump carries the colour of the terrain's paint under it and which way the ground faces (tucked into the unused corner of its matrix, so it costs nothing to draw). **Ground Blend** lets the foot of a blade take the ground's colour, so grass and ground belong together and the seam between them disappears; **Ground Light** turns blades' normals towards the ground's, so a meadow shades with the hills (lit on the slope facing the sun, dark in a hill's shadow) instead of every blade on its own. Without a terrain both do nothing.
- **Wind and distance:** the scene's wind (Window > Environment > Wind) is one field over the whole world: gusts are broad patches of faster air, with ripples inside them, carried along the wind, so a gust rolls across a meadow as a wave (and leaning blades turn the light, so you see it as bands of brightness). Blades bend, never stretch or lie flat, more towards the tip, each a little stiffer or looser than the next, with a little flutter. Trees and anything else using the Foliage shader share the same gusts (`WindGust(xz)` is there for your own shaders).
- **Far away:** grass does not simply end. From about 45% of **Distance** it turns into the colour and light of the ground under it (**Far Blend** in the material: blades lose their own variation, roots stop being dark, normals go to the ground's), so by the time blades thin out and sink into the ground you can't see where the grass stops. On a terrain only (it needs the ground's colour).
- **Flowers:** set **Flowers > Density** (flowers a square metre; 0 is none, and a grass made from the menu starts at 1.5) and flowers grow among the grass in **patches**, each patch mostly one colour of the **Colors** list (four by default: white, yellow, pink, violet) with a few of the others in it. **Patch Scale** is how big a patch is in metres and **Patch Strength** how much patches matter (0 spreads flowers evenly, 1 only in the middle of patches); they follow the grass's rules (terrain, slope, height, paint layer). A flower is a bent stem, six petals and a middle (24, 11 and 6 triangles by distance), made on the same chunked pipeline as the grass, so a field of them is one more instanced draw; **Height**, **Size** (the head's radius) and **Distance** (shorter than the grass's, 45 m, where they sink into the grass) are set here. The built-in **Flower** shader (the **Flower Material**) gives each flower its own colour from the component, sways in the same wind, leans away from Grass Benders, and glows when the sun is behind the petals. Scenes saved before flowers existed have none.
- **Bending round things:** put a **Grass Bender** (Radius, Strength, Offset) on a character, a vehicle or anything that moves through grass: grass leans away from it, flatter the nearer, and springs back as it goes. It is done on the GPU for the eight benders nearest the camera, so nothing is stored. Your own shaders can add `Trample(position, footY, height, bend)` to a vertex's `Position` the same way. They **shrink into the ground** between 72% of **Distance** and Distance, and clumps thin out towards the edge (down to a third), so grass fades instead of ending.
- **Levels of detail:** a clump has three meshes (30, 12 and 4 triangles for five blades): the full one under **Near Distance**, a thinner one to **Mid Distance**, then two crossed blades. Each frame the chunks in view are gathered into one buffer per level, so a whole meadow is **three draw calls**, however many clumps. Grass casts no shadows (it receives them).
- **Measured** (debug build, dev Mac): a 160 × 140 m meadow at 6 clumps a square metre, 80 m draw distance, with 700 painted trees, six more, a sun with shadows and wind, ran at 108 fps.
- **From a script:** `Get<Grass>()` has `Rebuild()` (grow again after sculpting the terrain), `Warm(centre)` (grow the chunks round a point now), `ClumpsLoaded`, `ChunksLoaded`, `DrawnLast` and `TrianglesLast`; `GrassMesh.Clumps(...)` makes the clump meshes.
- **Not here yet:** trampling that stays (a path worn through the grass), flowers and other detail meshes on the same pipeline, grass painted by hand (brush the terrain's paint layer instead), a distance-faded impostor for very far grass, and several grass types in one component (use several Grass objects).

## Water

A **`Water`** component is a body of water: **GameObject > 3D Object > Lake** (a rectangle; over the scene's terrain it is centred on it, as big as it, and a little below the middle height so there are shores) or **Ocean** (follows the camera out to **Radius**, so it has no edge). The object's height is the still level. It is not a material on a plane: it brings its waves, depth colour, foam and reflections, and scripts can ask it where the surface is.

- **Waves (Model: Spectral):** a real sea, not a few waves added up. The energy of the wind is spread over thousands of waves of every length and direction (a Phillips spectrum that peaks at **Wave Length**, pointing along the wind, with the waves that run against it weak), and each wave travels at the speed deep water gives its length, so long swells outrun short ripples and the surface keeps changing instead of sliding along. They are summed with an inverse FFT (Tessendorf, the technique Sea of Thieves uses) in two tiles: a big one (16 biggest-waves wide) for the long waves and one eight times finer for the chop, split between them with a cross-fade so no length is counted twice. **Wave Height** is the height of the tallest waves (the spectrum is scaled to it: the standard deviation is that over 2.6); **Choppiness** pushes every point sideways towards the crests (1 is 1.6 times the wave's own height), which sharpens the crests and flattens the troughs; **Wave Speed** 1 is the real speed. **Seed** picks which sea: the same seed gives the same waves on every machine, so a multiplayer world can agree on where they are. With **Use Wind** on (the default) the waves run the way the scene's wind blows and grow with its strength; off, set **Direction** yourself. **Quality** (Low, Medium, High) is the surface grid (64, 128 or 192 cells a side; Low also uses 64-point tiles). The ocean's grid is packed like perspective: its cells grow in proportion to the distance, so even an ocean of 100 km has fine waves at your feet, and beyond the cells the short waves are read from blurred copies of the tiles instead of aliasing. Per pixel the shader reads the surface's slopes from the tiles (so the chop shows in the light even where the grid cannot hold it) and the foam.
- **Waves (Model: Gerstner):** the old model: five waves of different lengths and directions added together, a regular swell, cheap, with no foam from the waves themselves and the whole surface the same everywhere (the shader and the code run the same maths).
- **Foam from the waves:** where the sideways push bunches the surface up so much that it would fold (the push's Jacobian falls towards 0) a wave is about to break: that makes foam, which lingers about two seconds and spreads a little (so a breaking crest leaves a trail), stronger in the big tile, faint in the small one (it repeats every few metres).
- **Look:** the colour goes from **Shallow Color** to **Deep Color** by how deep the water is over the ground (**Clarity**, in metres, is how far you can see), it fades clear over the last **Shore Fade** metres so no hard edge shows, and **Foam** (**Foam Amount**, **Foam Shore Width**) washes up and down the shore and flecks the crests. The sky is reflected more at low angles (Fresnel; **Reflection**), the sun glitters (**Glitter**, **Smoothness**), and the scene's fog applies. The water is see-through (blended) and casts no shadows.
- **Depth:** the shader has no depth buffer to read, so the component makes a **depth picture** of the terrains under it (192 x 192 over **Depth Area**; the red channel is 0 to 4 m in fine steps for the shallows, the green 0 to **Max Depth**), and remakes it, within a tenth of a second, when a terrain under it or the area changes (or press **Rebuild Depth**). Beyond the area, or where there is no ground, the water is as deep as it goes.
- **Floating:** add a **`Buoyant`** to an object with a Rigidbody (GameObject > 3D Object > Floating Box makes a box to try it with). At its **Points** (empty: the four bottom corners of its box) the water pushes up in proportion to how far under the surface the point is, **Lift** times the body's weight (2.2 holds it up with its bottom a quarter of a **Draft** down), damps bobbing (**Damping**, with extra resistance for a fast plunge) and drags on sideways movement and turning (**Drag**). It rides the real waves, tilting with them. It works from the physics step, so there is nothing to call.
- **Under water:** when the camera goes below the surface of a lake, ocean or river, the world changes. The sky is gone and the background is the colour of the water far away. Everything fades into that colour **colour by colour** (red goes first, so distant things turn blue-green, then to the water itself), by the water's **Clarity** and colours; the water is darker the deeper you are and at night, and every surface is dimmed by the water above it (so the bed is dimmer than what is near the surface). The sun's **Caustics** (wandering lines of focused light, set per water, 0 for none) dance on whatever lies below the surface, and are shadowed where the sun is. Looking up, the surface is seen from below: a bright circle of sky straight above (the sky seen through the water is squeezed into a cone of 97 degrees: Snell's window, its edge rippling with the waves) and, past its edge, a mirror of the water itself (total internal reflection). Lit and PBR shaders (and so the terrain, foliage and grass) get the dimming and caustics automatically; Unlit ones, particles and sky do not. The camera is under water when it is below the surface right over it (a lake's own rectangle, a river's ribbon, an ocean everywhere). From a script: `Underwater.At(scene, position)` (the water, its `Level`, the `Depth` below it and its `Look`) and `Underwater.Is(scene, position)`, for a swimming character or a diving camera.
- **From a script:** `Water.At(scene, position)` finds the water over a point; on a Water, `HeightAt(position)` and `NormalAt(position)` give the surface there (waves included), `DepthAt(position)` the depth over the ground, `Contains(position)`, `Level`, and `Rebuild()`. `Water.Clock` is the time the waves are at (real time; set `Water.ClockOverride` to freeze or drive it, as the tests do). On a Buoyant, `Submerged` is how much of it is under (0 to 1). `water.Sea` is the spectral `Ocean` (shared by every water with the same settings and seed; `Ocean.Update(time)` moves it in 1/60 s steps, `SurfaceAt(x, z)` gives the height and normal where the surface really is over a point, `PushAt`, `FoamAt`), and `Ocean.For(settings, seed, resolution)` makes one without a Water.
- **Not here yet:** refraction of what is under the water from above (it shows through by blending) and of what is above it from below (only the sky shows through the window), light shafts and a waterline where the camera crosses the surface, muffled sound under water, bubbles and particles, the sun disc in the window, spray from breaking waves and foam trails behind things, wake and ripples from objects (a displacement picture round the camera), a third cascade for long storm swells, the FFT on the GPU (it is on the CPU: about 4 ms a frame for two 128-point tiles), shore waves that die off by distance from the beach, and cutting the surface to a terrain basin's outline (the lake is a rectangle; its edge is hidden by the fade).

## Lakes held by a box

A **`WaterBody`** is a lake, pond or pool that lives in a **box** and finds its own shore in the terrain: **GameObject > 3D Object > Lake in Terrain** puts one where the Scene view looks, two metres above the ground there, and fits the box to the basin if the ground round it holds the water in. It is a `Water` (it has all of its waves, colour, foam, floating, under-water view and script calls) with these changes:

- **The box** (**Box**, width × height × depth in metres, centred on the object): the water's surface is the box's **top**, the water reaches no further than its sides and gets no deeper than its bottom. A second lake at another height is just another box at that height: a reservoir on a ledge above a lake in the valley, a pond in a crater. The box stays square to the world (turning the object doesn't turn it). **Fill** (0 to 1) says how full the box is: 1 puts the surface at the top, and changing it raises or lowers the lake without moving anything (a flood, a tide, a draining dam).
- **It follows the ground.** With **Spread: Basin** (the default) the water spreads from the point under the object across the ground that is below the surface and stops where the ground rises, so its edge is the real shoreline of the basin, it is deepest where the ground is lowest, and **a hollow that isn't joined to the lake stays dry** however big the box is. **Everywhere** gives every low place in the box water instead. With no terrain under it a body is a pool as deep as its box.
- **Terrain section of its Inspector:** **Fit Box to Basin** sizes and centres the box to the basin the water fills at its level (and refuses a sea that never ends); **Dig Lake Bed** cuts a smooth bowl of a **Depth** you choose into flat ground under the box, with **Bank width** easing it into the land (it only ever lowers ground). Both are one undo step. When you sculpt the terrain, or raise or lower the object, the lake and its shore follow within a tenth of a second.
- **In the Scene view**, a selected lake draws its box, its surface and a white line where the water meets the ground.
- **Under the hood:** a depth picture of the lake's box (as fine as 0.25 m a pixel, up to 384²) holds the depth in its first two channels and **where the water is** in the third, so the shader leaves the dry ground clear and gives the real shore its clear shallows and foam. The same picture is what `Contains`, `DepthAt`, `Area` and `DeepestPoint` read, so a `Buoyant` body, the camera going under and your scripts all agree with what is drawn. `Water.At(scene, position)` and `Underwater.At(scene, position)` pick the highest surface where lakes overlap.
- **From a script:** `body.Fill = 0.4f`, `body.Level`, `body.Area` (square metres of water), `body.DeepestPoint`, `body.FitToBasin(margin, reach)`, `body.DigBasin(terrain, depth, bankWidth)`, `body.Shore` (segments of the waterline) and `body.Rebuild()`.
- **Not here yet:** lakes that connect and spill into each other, a lake whose level follows the rain, a river feeding one (draw the river into it by hand), and a box that turns.

## City skyline

A **`Skyline`** makes a city of towers for you: **GameObject > 3D Object > City Skyline** fills a 600 × 600 m area with blocks of buildings. It is one component and one shader (**Building**), a couple of thousand triangles for a whole downtown, so it is for skylines seen from a distance or from a street.

- **Where and how tall:** **Area**, **Block Size** and **Street Width** lay out the blocks (one building to each); **Min Height** and **Max Height** set how tall they get, and **Core Bias** puts the tall towers in the middle and lets the city fall away to its edge (0 scatters heights evenly); **Density** leaves blocks empty as parks; **Detail** gives the tall ones a podium, a setback tower and a crown with a mast. The same **Seed** always makes the same city.
- **On the land:** buildings stand on the terrain under them (they reach **Foundation** metres below their lowest corner so none floats), **leave out blocks on ground steeper than Max Slope**, and **keep out of water**: a harbour, a lake or the sea in the way stays clear (switch with **Avoid Water**). Change the terrain or the water and the city adjusts.
- **Look:** each building gets a **Concrete** tint of its own (**Variety** says how much: 0 all alike, 1 cream, sand, pale blue, blush), **Glass Share** of them are glass towers in **Glass** colour, windows are laid out in floors and bays, and the glass reflects the sky. **When the sky goes dark the windows light up** (**Night Lights** -1 follows the sky; 0 never, 1 always): whole floors lit like offices with some dark windows in them and the odd lit flat, **Lit Windows** of them, **Glow** bright (above 1 they bloom). Far away the grid averages out so it doesn't shimmer.
- **From a script:** `city.Buildings`, `city.Triangles`, `city.Tallest` and `city.Rebuild()`.
- **Not here yet:** street-level detail (shopfronts, balconies, street lamps, cars), buildings that follow a road, and per-building models; this is for the silhouette and the lights.

## Grown trees, a physical camera, and water you can see through

**Grown trees.** A `.tree` recipe has a `Method`: `Recipe` (branches laid out by numbers) or `Growth`. Under `Growth` the tree is grown from a seedling year by year (`TreeGrowth`, after Palubicki's self-organising tree models): every bud asks how much light it gets (what is above it shades it), the plant shares its growth out in proportion, the main shoot gets more or less of it by `Apical`, shaded branches are shed, thickness follows the pipe model. The skeleton is a list of nodes (`TreeSkeleton`); the mesh is built round it, and the thin branches are left out of the simpler levels of detail. The Oak, Pine, Birch and Bush presets are grown; `Palm` and `Dead Tree` are still recipes. Settings: `GrowthCycles`, `Vigour`, `Apical`, `Reach`, `Competition`, `Phototropism`, `Shedding`, `Foliage`. Sway is per branch: each vertex carries four numbers (`Mesh.Dynamics`, read in a shader's `vertex` block as `Dynamics`) saying how far its branch flexes, its own beat and the branch it grew from's, and `BranchSway(Dynamics, WorldPosition)` turns them into movement in the wind, so branches swing at their own pace with the leaves going along. Leaves tremble on their stalks rather than rippling. Scene: `Assets/Scenes/Grown Trees.scene` (a recipe oak beside grown ones).

**Physical camera.** (See also **Picture & Grade** in [Photographic outdoor light](#photographic-outdoor-light).) `Camera.PhysicalLens` turns the camera into a real one: `FocalLength` and `SensorHeight` give the field of view, `Aperture`, `Shutter` and `Iso` expose the frame (EV = log2(N²/t) − log2(ISO/100); about EV 15 for full sun), or `AutoExposure` meters the frame (log average, weighted to the middle, adapting over time) between `MinEv` and `MaxEv`, with `ExposureCompensation` in stops. `DepthOfField` blurs by the thin lens equation from the aperture and `FocusDistance`; a high ISO adds grain; tonemapping defaults to ACES. Engine light units are calibrated so a white wall in full sun is about 1.9 (`PhysicalCamera.NitsPerUnit`). The scene's Volume exposure is replaced by the camera's.

**Water you can see through.** The water shader shows the sea floor in its real colour (the terrain's paint) with red absorbed first as it deepens (`Water.Seabed`), so sand goes cream to turquoise to blue, weed shows as dark patches, and murk hides it. `Water.Murk`/`MurkColor` make all of it murky; a `WaterZone` (Round or box, `Murk`, `Color`, `Edge`) makes a patch murky or tinted: a river mouth, an algae channel. The three pictures the shader reads (depth, ground colour, zones) are packed into one texture (`DepthMap`; the Water shader is at the 16-sampler limit).

**Shadows from grass.** `Grass.CastShadows` (on by default) and `GroundCover.CastShadows` make clumps, ferns, mushrooms, pebbles and fallen branches shade the ground and each other, but only within `ShadowDistance` of the camera (22 m for grass, 16 m for cover; flowers and flat litter do not cast), since every blade is drawn again into the shadow map. Casting layers with a shadow distance are not counted as the solids that ambient occlusion and fog draw. The showcase beach now uses a lower sun, a stronger key light and less ambient fill, which is most of what makes a scene read less flat.

**Canyon rock.** `TerrainSimulationSettings.Terracing`/`RockDetail` shape the land by its rock bands (hard layers stand as cliffs, soft ones step back) and add cracks; the Terrain shaders add thin beds, lips and streaks on steep faces.

## Workspace tabs

The bar under the menu is a row of tabs in the order a world is set up, with Play / Pause / Step at its right end. Each tab is a layout made for its job:

- **Scenes**: the Scene & Menu Flow fills the window, with the Inspector on the right for what is selected in it.
- **Universe**: three columns (from 1100 px wide): what exists (the tree of bodies and the orbit diagram), a large view of the selected body, and its settings.
- **Environment**: sky, light, weather and wind on the left, a live scene view filling the rest.
- **Terrain** and **Water**: these appear only while the open scene has one. **Terrain** is a design view with a top-down map (see *Designing the land*). **Water** has a list on the left saying which one you are working on (selecting it and framing it in the view), the scene view in the middle and the Inspector on the right. Adding another content tab is one entry in `WorkspaceTabs` and, for a list like Water's, a small `ContentPickerPanel`.
- **Scene**: the classic docked layout (hierarchy, scene view, inspector), where objects are organised into the playable scene. The editor opens on it.

Cmd+Alt+1 to 4 (the tabs that are always there; or Window > Workspace) switches, and Play returns to the Scene tab, where the game is drawn. A panel that belongs to a tab (Scene & Menu Flow, Universe Editor, Environment) lives only there: asking for it from the Window menu, or opening a `.universe` file, goes to its tab. A tab can also borrow a panel the classic layout has (scene view, inspector). Layouts are `WorkspaceRegion`s (left, fill, right) in `WorkspaceTabs` (`src/Geewiz.Editor/Layout`). **Per scene**: the three dots after the tabs (or a right-click on a tab) choose which tabs the open scene shows: turn off what a menu scene has no use for, or keep a content tab before the content exists; Reset to automatic undoes the choices. The choices are saved in the scene file (`editorTabs`, only what differs from automatic), are undoable, and the game takes no notice of them. The Scene tab always shows. A panel whose tab is hidden opens in the docked layout if asked for.

**A scene on a planet**: in the Universe tab, pick a body with a surface, set the latitude and longitude under *A scene here*, and press *New Scene on …*. It saves the universe, writes a scene in `Assets/Scenes` anchored there (`PlanetScene.Create`) and opens it: the planet's surface gravity (`universe.planetGravity`), its days passing while the game plays (`universe.runClock`, at 60× so an Earth day takes 24 minutes), a physical sky with or without air to match (black over an airless moon), the sun up at mid-morning, and a flat ground and camera to start from. Both flags are off for scenes made before, which behave as they did. Stars and giant planets have no surface. The sky takes the colour of the body's air (the universe file's *Air colour*), through the physical sky's new **Air Color** setting (how strongly each colour of light is scattered; the default is Earth's). With `universe.planetSky` on it follows the planet as you edit it. These three (gravity, air, passing days) are switches under *From the planet* in the Universe panel.

Next: Rendering and Asset tabs.

## Component families and tiers

A component can say which job it does: `[ComponentFamily("Light", ComponentTier.Simple)]`. The tiers are how much of a thing you set up, not how good it looks: **Simple** (the few settings most things need), **Standard** (everything an ordinary project wants), **Advanced** (the full set, including costly and specialist features) and **Custom** (made by you or an extension). Lights are the first family: `SimpleLight` (kind, colour, intensity, range, shadows on/off) and `Light` (Standard, all settings). Everything the renderer needs goes through a small interface (`ILightSource`, whose members past the first five have usual defaults), so any component of the family, including your own, lights the scene: write a component that implements `ILightSource`, mark it `[ComponentFamily("Light", ComponentTier.Custom)]`, and it is listed, drawn as a gizmo, lit with and shadowed like the built-in ones. `ComponentFamilies` lists families and members (rescanned when assemblies load) and `ComponentFamilies.Convert(entity, component, targetType)` swaps a component for another tier in the same place, carrying over every setting with the same name and type and reporting the rest. The Inspector shows a "Change tier..." menu on any component that has other tiers (undoable). Next: Water and Volume as families, a project-level choice of which tiers the Add menu offers, and an export step that keeps only the tiers and features the scenes use.

## Standing on the land

Painted trees and rocks (`PaintedInstances`), single `Tree` objects, grass and ground cover stay on the terrain when it changes. Painted things and trees that are over a terrain are moved to its surface (painted things keep their brush's `Sink`), including ones already floating or buried when a scene is opened; grass and ground cover are grown again where the land moved or was repainted, drawing as before until then. Turn it off for things on top of other objects: `FollowGround` on a scatter brush, `Stick To Ground` on a tree. Things with no terrain under them are never moved.

## Water reflections, grass variation and level of detail

**Water reflections.** Water mirrors the sky and, in scenes drawn with post-processing (a Volume or a physical camera), what is around it on screen: shores, trees, cliffs and buildings, weak looking down and strong at a glancing angle. `Reflection` scales it (0 none). With `PlanarReflections` (on by default) the scene is drawn a second time, mirrored about the surface (at half resolution, without grass), so things off screen or hidden reflect too and nothing fades at the picture's edges; one water per view gets it, the nearest below the camera, and it costs about another scene draw. Other waters, or with it off, reflect only what is on screen (`ReflectionDistance` says how far), and only in scenes drawn with post-processing.

**Grass.** `LengthVariation` and `LengthPatchScale` grow patches of long and short grass, `Tufts` adds a few tall clumps, and the blades of a clump differ in length, width and bend, with dry and lush patches of colour.

**Level of detail.** Grass: `Distance`, `NearDistance`, `MidDistance`, `FarDensity` (share kept at the far edge) and `FarWidth`. Trees and painted trees: `DetailScale`. Water: `DetailScale`, `RippleDistance`. Over all of them, Project Settings > Graphics > Level of detail has vegetation distance and density, tree detail and water detail.

## Showcase scenes

Three scenes show what the engine does next to photographs, each made by `ShowcaseSceneBuilder` (`GEEWIZ_BUILD_SHOWCASE=harbor|beach|canyon dotnet test --filter ShowcaseSceneBuilder`, with knobs such as `ELEV`, `EXPO`, `CAM`): **Showcase Harbor** (a city on the waterfront at dusk with its windows lit), **Showcase Beach** (the same city by day behind a beach) and **Showcase Canyon** (red sandstone cliffs, with a lake in the bottom held by a `WaterBody` that follows the basin). The terrain shaders now add fine tone and relief up close and the bands of layered rock on cliff faces, and the simulator's rock **strata** have a thickness of their own each, so cliffs aren't evenly striped.

## Rivers

A **`River`** is a ribbon of flowing water that follows the **Spline** on the same object, from its first point (the source) to its last (the mouth). **GameObject > 3D Object > River** makes one with a winding path of its own to edit: over the scene's terrain it crosses it from one side to the other and is laid on the ground (never running uphill); otherwise it starts where the Scene view looks. Drag the path's points in the Scene view like any spline (**Add Point**, **Reverse** and the rest work as usual); the water follows within a tenth of a second.

- **Shape and flow:** **Width** (and a **Width Profile** curve from source to mouth: a spring that widens into a river), **Depth** (the channel is a smooth bowl, deepest in the middle and clear at the banks, so no terrain is needed to know the depth) and **Speed**, in metres a second, fastest in the middle and 40% of that at the banks. **Detail** is the metres between rows of the surface along the river (a very long river gets coarser rows, never more than 20,000). The surface is cut into pieces of 64 rows, each culled by the camera on its own.
- **Look:** ripples and foam streaks run downstream at the water's speed (**Ripple**, **Ripple Length**), the colour goes from **Shallow Color** to **Deep Color** by the channel's depth (**Clarity**), **Foam** gathers at the banks (**Foam Bank Width**) and **Rapids Amount** whitens the water where the path falls steeply (worked out from its fall: nothing under 1%, full at 9%). The sky reflects at low angles, the sun glitters, and fog applies. It is see-through and casts no shadows. The built-in **River** shader draws it, and the component fills in its settings.
- **Fit to the land (Inspector, Fit to the land):** **Settle on Terrain** moves each point of the path onto the ground under it (plus **Height above ground**) and never lets it run uphill; **Carve Channel** cuts the bed into the terrain: the ground under the water drops to the channel (Depth in the middle, level with the surface at the banks), and out to **Bank width** beyond the edge it is blended up or down onto a bank that rises **Bank slope** metres for each metre out, so there are no cliffs and no water hanging in the air. Each is one undo step (several terrains are carved together). From a script: `river.SettleOnTerrain(offset, downhill)` and `river.Carve(terrain, bankWidth, bankSlope)`.
- **Floating:** a body with **Buoyant** on a river floats and is carried: the drag works against the water's own movement, so it drifts downstream to the water's speed (GameObject > 3D Object > Floating Box, dropped in). The pieces behind it are shared with lakes: `WaterSurface.At(scene, position)` finds any water (lake, ocean or river; the highest surface where they overlap) as an `IWaterSurface` with `Contains`, `HeightAt` and `FlowAt` (a velocity: zero in still water).
- **From a script:** on a River, `Contains(position)`, `HeightAt(position)`, `FlowAt(position)` (velocity), `DepthAt(position)`, `Length`, `Drop`, `RowCount`, `Rebuild()`; `River.At(scene, position)` finds the river over a point.
- **Not here yet:** tributaries and joining rivers, a river that finds its own way downhill from the terrain's simulated rivers (the path is yours to draw), waterfalls and weirs where the level steps, the water flowing round rocks and banks (foam and eddies from what stands in it), wakes from bodies, light shafts, and the banks painted with mud and sand by the carve.

## Designing the land

The **Terrain** tab (it appears when the scene has a terrain) is a design view: tools on the left, a **top-down map** in the middle and the 3D view on the right. The map shows the land as it is (paint, hill shading, contours, water, rivers, roads, cameras, and the carried-on land, dimmer). Scroll zooms, right- or middle-drag pans, **F** or *Terrain* frames the terrain, *All the Land* shows everything. The tools are in sub-tabs:

- **Generate**: the terrain simulator and fractal hills.
- **Shape**: brushes (drag), landforms placed with a click (**Mountain, Mesa, Crater**) and drawn along a line (**Ridge, Valley**), each with reach, height, ruggedness and a seed.
- **Paint**: brush, layers and auto paint.
- **Water**: draw a **river** from source to mouth (laid downhill on the ground, its channel cut) or add a **lake** (fitted to a hollow, or a basin dug on open ground).
- **Roads**: draw a road (laid on the ground, land cut and filled to it).
- **Beyond**: how the land carries on to the horizon.

Draw by clicking points, then **Finish** (or double-click); Escape cancels. Drag a river's or road's points on the map; Delete removes the one under the pointer. Everything is undoable. The terrain's other settings (size, resolution, detail) stay in the Scene tab's Inspector.

### Rivers, roads, plants and placing things

- **Water > Spring** simulates a river: it finds its way down, branches where enough ground drains in (a delta where it meets the sea on flat ground), wears the land (droplet erosion), and takes its width and depth from the water passing each gully. **Fill Lakes** puts lakes where water would collect.
- **Roads > Find route** routes a road between two clicks within a steepest grade, with hairpins, going round water and solid objects. Placed roads bed into the ground, bridge water and gorges, and with **Join to roads it meets** on (the default) become junctions where they touch (see **Connecting roads** and **Bridges** under **Roads**).
- **Build** lays out settlements from a **kit**: *New kit from folder* sorts a folder of models into walls, buildings, props and vehicles with their textures (a `.kit` JSON file, switch pieces on and off in the tab). Draw a **Wall** (end to end, closable, with a gate; one kind of piece unless Mixed), a **Street** (road plus buildings facing it, clutter along the verges) or an **Area** (a compound or camp, in rows or where they fit, optionally walled). Pads are levelled level with the street, colliders added, painted plants cleared, and one undo takes it all back. With a road selected, *Strew wrecks* leaves vehicles along it. *Fronts face* turns buildings whose packs face another way.
- **Plants** grows a forest by spreading (tree brushes, and model brushes with **Grows** on) and grass in colonies.
- **Edit > Drop to Ground** (Cmd+G) rests the selection on the terrain wherever its pivot is; **Edit > Level Ground Under** also flattens a pad to its footprint.
- Scene view: **WASD** flies (Q down, E up, Shift faster) with the pointer over it, right-drag looks around; **1 2 3** pick tools there. **View** holds the toggles and an Exposure slider (the view meters for itself, not as the game camera).

## Land to the horizon

**Terrain > Continue Beyond Edges** carries the land on past a terrain's footprint, made from the terrain itself. At the edge it has the terrain's own heights and carries its slope on; further out it is patches of the terrain's inner ground, each turned and flipped its own way and blended into its neighbours, so nothing mirrors or repeats in rows. Its paint is blended the same way. **Beyond Distance** (20 km by default) says how far it goes and **Beyond Variation** how much it rises and bends of its own accord. All of it is always drawn: views push their far plane out to hold it. It is cheap by design: rings of tiles, each three times wider than the one inside, split finer only near the camera and never far from the terrain. It is scenery: nothing stands, collides or grows on it, and it can't be sculpted.

**Terrain shadows at any distance.** Shadow maps stop at the light's shadow distance. The ground's own shadow is swept from its heights instead and has no range, on the land and on everything standing or floating over it (so the sun's glint no longer shows on water the land shades). It follows the sun and the terrain; Cast Shadows off on a terrain leaves it out. The picture water reflects the sky from also leaves out the sun's disc, which otherwise showed through hills.

## Roads

A **`Road`** is a ribbon that follows the **Spline** on the same object: a carriageway, a shoulder on each side and a fringe that tucks under the ground to hide its edge. **GameObject > 3D Object > Road** makes one with a winding path of its own to edit: over the scene's terrain it crosses it from one side to the other, laid on the ground; otherwise it starts where the Scene view looks. Drag the path's points in the Scene view like any spline.

- **Shape:** **Width** (between the edge lines), **Shoulder**, **Lanes**, and a **Crown** (the middle is a few centimetres higher than the edges, so water runs off). **Banking** leans the road into bends (the tighter the bend the more it tips, up to **Max Bank** degrees, the inside lower; 0 for none). **Detail** is the metres between rows along the road (a very long road gets coarser rows, never more than 20,000), and the road is built in pieces of 64 rows that the camera culls one by one.
- **Height:** **Ground** drapes the road on the terrain (every vertex follows the ground under it, **Lift** above it, so a bumpy hill gives a bumpy road: good for tracks). **Spline** follows the path's own heights, level across: for an engineered road, with the terrain graded to it (below). The mesh is rebuilt, within a tenth of a second, when the path, the settings or the terrain under it change.
- **Surface:** **Asphalt**, **Dirt** (packed earth with two wheel ruts and grass creeping in from the sides), **Cobble** (rows of stones, every other row shifted, dark gaps) or **Concrete** (slabs with joints), drawn by the built-in **Road** shader (no textures needed), with **Tint**, **Wear** (patchy, faded and dirty) and **Smoothness**. **Markings** (asphalt and concrete): solid edge lines, lane lines (dashed) for the **Lanes** you set, and a **Centre Line** (dashed, solid, double or none) when the lanes are an even number, all worn away in patches. The road is lit and shadowed like anything else but casts no shadow itself.
- **Fit to the land (Inspector, Fit to the land):**
  - **Settle on Terrain** moves each point of the path onto the ground under it.
  - **Smooth Path** averages bumps out of the heights and keeps every stretch within **Max Grade** (rise over run: 0.1 is 10%); the ends stay where they are (if they are too far apart in height for the grade, the stretches between can't all meet it).
  - **Grade Terrain** cuts and fills the terrain to the road: under the carriageway and shoulders the ground is made level with the surface; beyond, a cutting or an embankment slopes away at **Bank Slope** (metres of height per metre out) until it meets the natural ground, at most **Grade Margin** metres out. It paints the **Paint Layer** you chose under the road, and sets the road to follow the spline's heights. All of it is one undo step (the ground and the height mode come back together), and the terrain's physics follow, so vehicles drive on the graded ground: there is no separate road collider (only bridges have their own).
  - From a script: `road.SettleOnTerrain(offset)`, `road.SmoothPath(passes)`, `road.Grade(terrain)`.
- **From a script:** `road.Locate(position)` gives a `RoadPosition` (how far along, how far to the right (negative on the left), the width, the point on the centre line, its direction and gradient; null past the ends) with `OnCarriageway`; `road.Contains(position, includeShoulder)`, `road.PointAt(distance)` (a point and direction on the centre line, for placing things and driving AI along it), `Length`, `MaxGradient`, and `Road.At(scene, position)`.
- **Junctions and a network:** see **Road junctions** below.
- **Props:** see **Road props** below.
- **Not here yet:** tunnels, bridge styles (arches, trusses, suspension), tyre grip by surface, kerbs and pavements, per-point width and surface changes along the road, markings for crossings and arrows, and wet roads.

### Bridges

A road that follows its **Spline** heights is carried on a bridge wherever it crosses water, or stands more than **Bridge Above** metres (6) off the ground. A bridge has a deck, parapets, abutments and piers about every **Pier Spacing** metres. **Grade Terrain** leaves the ground under it alone, so rivers aren't dammed and gorges aren't filled. The deck and parapets are solid, so vehicles and characters can cross. Roads drawn or routed in the Terrain tab climb to clear the water (no steeper than **Max Grade**) and span narrow gorges instead of dipping through them. Lamp posts carry on across a bridge; other road props and strewn wrecks don't. The Inspector's **Bridges** section holds the settings and lists the spans; turn **Bridges** off to bank the road up instead. From a script: `road.BridgeSpans`, `road.OnBridge(distance)`, `road.LiftOverWater(clearance)`.

The route finder still goes round a gorge it couldn't cut or fill across, and goes round water where it can: it doesn't yet choose to bridge for a shorter way.

### Connecting roads

Roads that touch are made to meet properly: an end that stops on or near another road becomes a **T** (the through road is cut and a junction added), roads that cross become a crossroads, a stretch of one road laid along another is removed, two short links between the same junctions become one, and ends that nearly meet are joined. Approaches are straight and close to square, and the land is bedded to the result. It runs on each road drawn or routed (**Join to roads it meets**), from a road's Inspector (**Connect to Other Roads**), or over the whole scene (Terrain tab, **Roads > Select > Connect All Roads**), always as one undo step. It reshapes paths near each meeting, so look over a hand-tuned map afterwards. From a script: `RoadConnections.Plan(paths)` works out the shapes without changing anything.

### Road junctions

A **`RoadJunction`** is where three or more roads end at the same place. **GameObject > 3D Object > Road Junction** puts one where the Scene view looks; end the roads near it (within **Reach**, 8 m by default, of its object) and it builds itself, or press **Snap Roads** in its Inspector to pull the ends onto it (one undo step). The roads need not end exactly at its middle, but should run straight for a few metres into it. Two roads meeting end to end need no junction.

- **What it makes:** the roads that end here are its **arms**, sorted round it. Where two neighbouring arms' edges cross, the corner is rounded by a kerb of **Radius** metres (an arc tangent to both edges), and the surface that fills the middle is built to that outline: asphalt (or whatever the arms are, patterns following the world so cobbles and slabs carry on), no lane lines, the arms' shoulders carried round the kerbs, and the ground followed closely (the outline is cut every 1.5 m with rings of vertices inside). Opposite arms (a through road) or arms more than 175 degrees apart get a straight edge instead of a corner.
- **The roads give way to it:** each arm road stops where the junction's mouth is (past the corner kerbs: 9.5 m for a right angle, 7 m wide roads and a 6 m radius) and paints a **stop line** across the lane that enters the junction (**Stop Lines** on the road turns that off). The road itself, for scripts (`Locate`, `PointAt`, `Length`), is still all there up to its end. If you take the junction away (or disable it) the roads run to their ends again.
- **A T or a cross from a through road:** **Split Road** (in a road's Inspector, **Split** section) cuts a road in two at a distance along it (one undo step: the new road, named like the first with a 2, has the same settings and takes the rest). Cut the through road where the side road meets it, end the side road at the same place, and add a junction. From a script: `road.Split(distance)`, which returns the new road.
- **Fit to the land:** the junction's own **Grade Terrain** (grade the roads first) levels the ground under it at the arms' mean height and slopes banks away at **Bank Slope** up to **Grade Margin**, and paints the **Paint Layer**; one undo step.
- **From a script:** `junction.Arms` (road, which end, where it is, which way the road runs, the width), `junction.Outline`, `junction.Contains(position)`, `RoadJunction.At(scene, position)`, `junction.SurfaceY`, `junction.SnapRoads()`, `junction.Grade(terrain)`.
- **Roundabouts:** set a junction's **Style** to **Roundabout** (or **GameObject > 3D Object > Roundabout**, which also widens **Reach** to 14 m): it takes **two or more** roads (a junction needs three) and builds a **ring** round a central **island** instead of a rounded patch. **Island Radius** (to the kerb: the ring starts there), **Ring Width**, **Flare Radius** (how each road meets the ring: the road's edge and the ring's outer circle are joined by a curve, like a junction's kerb, kept short where roads are close together) and **Kerb Height**. The roads stop where their flares end (past the circle's outer edge; 21.8 m for 7 m roads at an island of 9 m and a ring of 7 m) and paint their stop lines there, and the shoulders are carried round the ring and the flares. The island is a raised kerb (an upright face and a flat top, in the shoulder's colour) with grass-coloured ground inside, at the ground's height plus the kerb. The roads need not end exactly at the middle (they are trimmed to where the ring begins), but should run straight in towards it. Its **Contains** includes the island, so props and other roads keep clear of all of it. From a script: `junction.RingPoint(angle, laneOffset)` (a point on the ring: the angle 0 towards +X and rising towards +Z, the offset outward), `junction.RingRadius`, `junction.Centre`, `junction.IsRoundabout`.
- **Going through:** `junction.Connection(fromRoad, fromAtStart, toRoad, toAtStart, step, laneOffset)` gives the waypoints a vehicle follows from the mouth of the road it arrives on to the mouth of the one it leaves by: on a junction a curve that cuts the corner (straight when the roads are in line); on a roundabout in along the road to the ring, **counter-clockwise round the ring** (seen from above, keeping to the right: the first exit on the right is a quarter turn, straight across is half way round, and a U-turn goes all the way round) and out along the other road. `laneOffset` shifts it to the right of the way of travel (outward on the ring). Routes across the network (`graph.Route`) use these, so a route through a roundabout goes round it, never across the island.
- **The network:** `RoadNetwork.Of(scene)` is the roads as a graph (`RoadGraph`): road ends within 4 m of each other, or at the same junction, are one node (`RoadNode`: its position, its junction, the roads that leave it) and each road an edge (`RoadEdge`: its two nodes and length). `graph.Route(from, to, step, laneOffset)` finds the shortest way along the roads between two points (each put on the road nearest it) and returns a `RoadRoute`: waypoints along the centre lines every `step` metres, shifted `laneOffset` metres to the right of the way of travel (so a driver keeps to their side), the length, and the roads used; null when the two are not on connected roads or are nowhere near one. Also `graph.NodeOf(road, atStart)`, `graph.Nearest(position)`. It is built fresh from the scene each time, so it is always right about the roads as they are.
- **Not here yet:** junctions of only two roads at an angle (they simply meet), slip lanes and turning lanes, roundabouts with more than one lane or a ring that is not round, mini and signalised roundabouts, zebra crossings on the flares, trees or props on the island (add objects to it, or a Road Props layer on a short road), crossings and traffic lights, a junction that tilts or rises to meet its arms' different heights (it is flat at their mean height, or draped on the ground), different widths and surfaces among the arms (it takes the first), traffic and navigation on top of the graph, and a map view of it.

### Road props

A **`RoadProps`** component on a road's object stands lamp posts, guard rails, signs, bollards or anything of your own along it, in **layers**. Press **Add Props** in the road's Inspector (or add the component), then add layers with the preset buttons (**Lamp Posts**, **Guard Rails**, **Signs**, **Bollards**, **Custom**) or edit the **Layers** list.

- **Where a layer stands:** **Side** (Right, Left, Both or Middle, as seen going along the road from its first point to its last), **Offset** (metres beyond the outer edge of the shoulder; ignored in the Middle), **Spacing** (metres between one prop and the next on a side, the first half a spacing in), **Stagger** (with both sides the left side's props stand half way between the right side's), and **Start Margin** and **End Margin** (kept clear of the road's ends). Props are always kept clear of junctions (the road's trimmed ends plus 1.5 m), off any other road or junction under them (**Avoid Roads**), and off ground steeper than **Max Slope**.
- **Variety:** **Chance** (the share of places that get a prop), **Seed**, **Jitter** (metres along the road), **Yaw Jitter** (degrees), **Min Scale** and **Max Scale**, **Facing** (With Road, or Random for trees and bushes), **Align To Ground** (tip to the slope) and **Sink**. Every random number is drawn for every place, so changing one setting doesn't reshuffle the rest, and the same seed always gives the same props.
- **The built-in shapes** are made in code and stand on the ground with the road running along their -Z and things that reach towards the road reaching along -X: a **lamp post** (pole, arm of **Length** metres, head), a length of **guard rail** (**Length** metres of beam on two posts, on the road's side of them: set **Spacing** to the same so there are no gaps), a **sign** (a square or **Round** plate on a pole, facing the traffic of the lane next to it) and a **bollard**. **Custom** draws a **Shape** or a **Model** (with a **Model Part** if you want one piece): model it standing on the ground, with the road along -Z and reaching towards the road along -X. Each layer has its own material (a Lit shader: pick the colour and smoothness under the list) and its own **Cast Shadows**, **Receive Shadows** and **Draw Distance**.
- **Drawn cheaply:** each layer is one instanced draw call (by cells in view, like painted rocks and trees), with shadows for the lamps and signs. Places are worked out from the road, the terrain and the settings, within a tenth of a second of any of them changing (the road moving, a junction, a sculpted hill, a changed spacing), and nothing about them is saved but the settings.
- **From a script:** `props.Placements(layer)` gives each prop's world matrix (size, turn and tilt included), `props.Count(layer)`, `props.Total`, `props.Rebuild()`, and `RoadPropLayer.Preset(kind)` makes a layer; `RoadPropMeshes.LampPost/GuardRail/Sign/Bollard` make the built-in meshes.
- **Lamp light:** a layer with **Gives Light** on (the **Lamp Posts** preset has it) lights the scene from each prop: a spot light pointing straight down from under a lamp's head (**Light Color**, **Light Intensity**, **Light Range**, **Light Angle**: the cone's width in degrees, 0 for a point light all round). **Light At Night** (on by default) keeps the lamps off by day and brings them on at dusk: they follow how dark the scene is, from its ambient light and how high its main light is (the sun, or the moon at night), so a time-of-day change works them on its own; turn it off for lamps that always shine. Every lamp within **Light Distance** (80 m) of the camera gives light, after any real Light components in the scene (up to 256 lights in all, through the clustered lights). Each lamp fades out towards its distance, so none pops on or off as the camera moves. The built-in **Lamp** shader (the preset's material) lights the pole like Lit and makes the lamp's glass (the downward-facing faces high up) glow warm when it is dark (**Glow Color**, **Glow Strength** for bloom, **Always On**). The lights make no shadows. Any layer can give light (a bollard's, a sign's): the light is `LightPoint()` in the prop's own space (under a lamp's head, else straight up from its middle). From a script: `IVirtualLights.Collect(camera, maxDistance, list)` lists a component's lights, `Lighting.From(scene, rawSky, camera)` includes them, and `Lighting.Darkness(ambient, sun, direction)` says how dark a scene is from 0 to 1. Your own component can give many lights the same way by implementing `IVirtualLights`.
- **Not here yet:** shadows from the lamps, lamps that flicker or fail, light cones you can see in fog, signs with pictures on them, props that follow a changing height along a banked road (they stand on the ground), several different models picked at random in one layer, a prop that is skipped where it would stand in the way of a driveway, and props on rivers or splines that are not roads.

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
| **Water** | The surface of a Water component: spectral waves read from the sea's textures in the vertex block (or five Gerstner waves), colour by depth from the depth picture, shore fade and foam, sky reflection and sun glitter. Its settings come from the component; it is blended and has no shadows. |
| **Road** | The surface of a Road component: asphalt, dirt, cobbles or concrete with edge lines, lane lines, a centre line, shoulders and wear, all procedural. The Road sets its settings; its mesh carries the distance across it (metres from the middle) and along it. |
| **Lamp** | A street lamp: the Lit look, with the lamp glass glowing warm when it is dark. The Lamp Posts of Road Props use it. |
| **River** | The surface of a River component: ripples and foam streaks that run downstream, colour by the depth of the channel, bank foam and whitewater, sky reflection and glitter. The River sets its settings; its mesh carries the flow direction and where each point is across and along. |
| **Foliage** | Leaves, grass and bushes that sway in the scene's wind (see below): the tips move most and the foot stays put, lit from both sides. **Sway**, **Height**, **Pivot** (where the foot is in the mesh) and **Shade** (darker at the foot). Made for Mesh Instances. |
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
- **The `vertex` block** (optional) is GLSL that moves vertices before they're drawn: wind, bending, waves. It runs per vertex and can use the properties (not textures) by name, plus `Position` (the vertex in the world, relative to the frame's render origin: change it to move the vertex), `Normal` (change it to turn the lighting), `WorldPosition` and `LocalPosition` (the vertex before moving), `UV`, `Time`, `Scale` (the object's size), `Phase` (0 to 1, different for each object and each instanced copy, so a field doesn't sway in step) and `Wind(worldPosition, bend)`: how far the scene's wind pushes a point, as a world-space offset, with `bend` from 0 (stays put) to 1 (moves most; it grows with the square). The built-in Foliage is just `float bend = clamp((LocalPosition.y - Pivot) / Height, 0.0, 1.0); Position += Wind(WorldPosition, bend) * Sway * Scale;`. Properties named like these variables are refused in a shader with a vertex block. Shadows aren't moved (they are drawn from the mesh as it stands), and the moved vertices don't change what ink outlines see.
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
    - Open, Rename (**F2**), Duplicate, **Move to Trash** (**Delete** or Cmd+Backspace), Show in Finder, and **Copy Path** (the `Assets/...` path scripts and scene files use).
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
- **Console** (bottom): the log, filterable by level and text. Select a message to read all of it and open any `file.cs:line` it mentions. The message is selectable text: drag to highlight part of it and copy with Cmd/Ctrl+C. **Copy** (and right-click a row > Copy with Details) puts the whole message on the clipboard with the time, editor, system and project, ready for a bug report; **Copy All** copies everything shown. **Collapse** shows a message repeated word for word once, at its latest, with `×n` for how many times it came.
- **Scripts** (bottom): compile status of the project's editor scripts.
- **Debugger** (Window > Debugger): shows the editor process id and whether a managed debugger is attached. It can add a VS Code CoreCLR attach configuration without replacing the project's other launch configurations.
- **Play / Pause / Step** in the toolbar (Cmd+P, Cmd+Option+P, Cmd+Option+.). Play mode runs the game scripts and physics on a copy of the scene and tints the toolbar; the play state and frame/time are shown in the status bar and Game view. Extensions can react through `Editor.PlayMode`.

The standard panels live in their own assembly, `Geewiz.Editor.Builtins`, which references only the public API. They're built exactly the way an extension would be.

## Code editor

**Edit > Preferences** sets the idle frame rate, code font size, external editor command, scene save prompt and optional C# formatting on save.
Roslyn formats valid C# in memory. Scripts with embedded layout blocks or syntax errors keep their original text. Formatting is off by default and can be undone.
When opening or creating a scene, the default prompt lets you save, discard or cancel. With prompts off, switching saves automatically. Watch the status bar for the saved filename.

- **Multiple cursors** use Alt+click, Ctrl+Alt+Up/Down or Ctrl+D to select the next match. Type, paste or delete across the selection. Escape returns to one cursor.
- **Folding** uses the + and − marks beside line numbers or Ctrl+Shift+[ and Ctrl+Shift+]. Jumping to a hidden line opens its containing blocks.
- **Snippets** expand with Tab after typing `start`, `update` or `for` alone on a C# line.

A built-in, VS Code-style editor (Dark+ colours, the system's VS Code font: Menlo or Consolas). It highlights C#, JSON (including `.scene`), XML/`.csproj`, Markdown, GLSL and YAML.
- **In the Inspector:** select a text file in the Project panel to edit it there.
- **Scripts** lets you filter compiler diagnostics by file, code or text, show errors only, jump to the first matching error or copy the results. A missing script in the Inspector provides a shortcut to this panel.
- **In the Code window:** a tabbed, floating window (dockable). Double-click a file, use **Open in Code Window**, or click an error in the Console or Scripts panel to jump to the line.
- **Shared documents:** the same file shows the same edits in both places.
- **VS Code keys:** Cmd/Ctrl+S save, Z/Shift+Z undo/redo, Option/Ctrl+arrows by word, Cmd+arrows to line or file ends, Tab/Shift+Tab indent, Cmd/Ctrl+/ comment, auto-indent on Enter.
- **Command palette** (Cmd/Ctrl+Shift+P): with nothing typed it lists the scenes and files you opened recently in this project, newest first; while typing, recent ones that match come first. `:42` (or `:42:7`) goes to that line of the script open in the Code window.
- **Every key in one place:** **Help > Keyboard Shortcuts** lists each command that has a key (as registered now, extensions included) and the code editor's own keys, searchable by name or key.
- **Find and replace:** Cmd/Ctrl+F opens a find strip above the text, seeded with the word at the cursor or the selection. It counts the matches ("3 of 12") and shades every one; Enter and Shift+Enter (or F3 and Shift+F3) go to the next and previous, wrapping round. Toggles for **Aa** (match case), **W** (whole word) and **.\*** (regular expression; a broken pattern turns the field red). Ctrl+H (Cmd+Option+F on a Mac) adds the replace row: **Replace** replaces the selected match and moves on, **Replace all** does every one as a single undo step, and with regular expressions `$1` and so on put back what a group matched. Ctrl+F3 searches for the word at the cursor without opening the strip. Escape closes the strip and puts the keyboard back in the text.
- **Go to line:** Cmd/Ctrl+G, then a line number, or `line:column`.
- **Tabs from the keyboard:** Ctrl+Tab and Ctrl+Shift+Tab switch the Code window's tabs, Cmd/Ctrl+W closes the current one (asking first if it has unsaved changes), Cmd/Ctrl+Shift+T opens the last closed one again; a middle click on a tab closes it too.
- **Errors as you type:** the status bar counts the file's errors and shows the message of the one under the cursor; F8 and Shift+F8 select the next and previous, going round the end of the file.
- **Go to symbol:** Cmd/Ctrl+Shift+O lists what the file declares (classes, methods, properties, fields, and a class-free script's fields and functions), nested as written; type to narrow it (initials work: `gc` finds GetComponent), then Enter or a click selects the name there. It reads the file with the compiler's parser, so it works on code that doesn't compile yet.
- **Text size:** Cmd/Ctrl+= and Cmd/Ctrl+- (or Ctrl+wheel over the code) make the code bigger and smaller, Cmd/Ctrl+0 goes back to 14. The font is loaded at each size (10 to 24), so it stays sharp; the size is kept between sessions (`geewiz.code.fontSize`).
- **Whole lines:** with nothing selected, Cmd/Ctrl+C and Cmd/Ctrl+X copy and cut the whole line, and pasting it puts it above the current line (as in VS Code). Cmd/Ctrl+L selects the line (again: the next one too), Cmd/Ctrl+] and Cmd/Ctrl+[ indent and outdent it wherever the cursor is.
- **Line commands:** Ctrl+Shift+D (or Shift+Alt+Down) duplicates the line or the selected lines, Shift+Alt+Up duplicates them upwards, Alt+Up/Down moves them past their neighbour, Ctrl+Shift+K deletes them, Ctrl+Enter / Ctrl+Shift+Enter start a new line below / above without splitting this one.
- **Brackets and quotes:** typing `(`, `[`, `{`, `"` or `'` adds the closing one when nothing but space or a closer follows (not for a quote straight after a letter, or inside a string), typing the closer steps over it, Backspace between an empty pair removes both, and with a selection on one line the pair wraps it. The bracket that pairs with the one at the cursor is outlined (strings and `//` comments ignored), and Ctrl+Shift+\\ jumps to it.
- **Same word:** selecting a word shades every other place it appears (whole word, same case).
- **Find in Files** (Edit > Find in Files, Cmd/Ctrl+Shift+F): searches every script, layout, scene, shader and text file of the project as you type, with the same **Aa**, **W** and **.\*** toggles, and a "files to include" box (`*.cs`, `Assets/Scripts/**`; `*` stays within a folder, `**` crosses folders). Results are grouped by file, one row per line (`×2` when a line has two); click a row to open the file at the match, selected. Files open with unsaved edits are searched as they are on screen. Build, cache and version-control folders (`Library`, `bin`, `obj`, `.git` and the like) and `.meta` files are skipped, and so are files over 4 MB. **Replace** shows a replace field; **Replace all** changes the matching files' documents without saving them (each file is one undo step in the Code window), then **Save all** writes them.
- **Opening a file at a line** (from the Console, a breakpoint or the Project panel) puts the keyboard in the text, ready to type.
- **Scripts that haven't changed aren't compiled again:** each successful build is kept in the project's `Library/ScriptCache` under a key made from everything that goes into it (every file's path and contents, the debug option, the implicit usings, the compiler's version and the engine assemblies it sees). Opening a project whose scripts are as they were loads each group in a few dozen milliseconds instead of compiling it (the Console says "Loaded ... from the script cache"); the sample's scripts are ready 1.5 s sooner. Failed builds aren't kept, and built games always compile.
- **Saving a script hot reloads it.** Open files are saved on quit, and files changed by other programs reload when you have no unsaved edits. If one changes while you *do* have unsaved edits (git, another editor, a tool), an amber strip says so instead of letting a save quietly overwrite it: **Use the file on disk** swaps your edits for the new file (Undo brings them back), **Keep my edits** carries on with yours.
- **Code completion** for the project's C# scripts (game scripts and editor scripts alike), from the same compiler that builds them:
  - **Suggestions** open as you type a word or a `.`: fields, methods and properties of what's before the dot (including extension methods), static members after a type name, namespaces after `using`, creatable types after `new`, an object's settable members inside `new Thing { }`, attribute names inside `[ ]`, and in plain code your locals, this script's members, every type you can see, and keywords. Each has a letter badge for its kind (`m` method, `p` property, `f` field, `x` local, `C` class, and so on), its signature, and the documentation comment beside the list.
  - **Keys:** Up/Down (or PageUp/PageDown) move, Enter or Tab accept, Escape closes, **Ctrl+Space** asks for suggestions anywhere. Typing narrows the list: `Pos` finds Position and WorldPosition, and the initials `gc` find GetComponent. A click on a row accepts it.
  - **Signature help** appears above the line inside a call's parentheses: the overloads that fit, with the parameter you're writing highlighted and what the documentation says about it. It works for methods, constructors and `name: value` arguments.
  - **Hover** over a name for what it is: its type and signature, and its documentation comment. Your own scripts' `///` comments show too.
  - Game scripts without a class work as written (the hidden wrapper doesn't show), and the file being edited is read as it is on screen, unsaved changes included; other files are read from disk. The first suggestion after opening a project takes a second while the framework loads.
  - **Documentation** comes from the XML comments the engine's assemblies are built with; the .NET framework's come from the SDK's reference pack when the SDK is installed, and are left out without it.
  - **For your own tools:** `CodeIntelligence.Provider` (an `ICodeIntelligence`) is what the editor asks; replace it to suggest for other languages or files. `CodeAssist` and `CompletionSession` are the editor's logic without any drawing.
  - Press **F12** on a symbol to open its definition in project scripts. Use **Back** to return. Engine and library symbols without project source cannot be opened.
  - Press **Ctrl+Space** inside a method call for named argument suggestions. Recompile after editing other scripts to refresh their symbols.
  - **F2** previews a symbol rename in the current script compilation. Review the files, apply to editable tabs and save each file. String callbacks and serialized references need separate review.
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

**When it doesn't compile**, the Console gives the compiler's message and, for the usual mistakes, what was probably meant: a misspelt name or member
gets "Did you mean speed?" (from what is in scope there, or the members of the type before the dot), a `1.5` where a float goes says to write `1.5f`,
and a missing `;`, an instance member used without an object, an unassigned variable or a missing `return` each get a line of plain help.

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
- **Built-in scripts:** Spin, Bob, Follow, Look At, Move With Keys, Lifetime and Dialogue Box come with every project (Project panel > Built in > Scripts). A project script with the same name replaces one.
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
- **Vector shortcuts and whole-number vectors.** .NET's vectors gain game-style members: `Vector3.Up`/`Forward`, `v.Normalized`, `v.WithY(0)`, `v.Flat`, `v.XZ`, `v.DistanceTo(t)` and `rotation.Forward`. They are C# extension members, so the values stay plain `Vector3` and `Quaternion`. `Vector2Int` and `Vector3Int` are for grids and voxels: they save in scenes, edit in the Inspector, and come with cell-finding (`Floor`), neighbour lists and `Range` loops. See [docs/code-libraries.md](docs/code-libraries.md).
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

**Conditions, actions and checks** (as Odin Inspector and NaughtyAttributes have them):

```csharp
enum Fire { Single, Burst }
Fire mode;
[ShowIf(nameof(mode), Fire.Burst)] int shotsPerBurst = 3;
bool hasShield;
[ShowIf(nameof(hasShield))] float shieldStrength = 50;
[EnableIf(nameof(CanRespawn))] float respawnDelay = 2;   // a property or method works too
[Required("Drag the player here.")] Entity player;
[OnChanged(nameof(Rebuild))] int segments = 8;
[InfoBox("Seconds between waves.")] float interval = 5;
[Foldout("Advanced")] float drag = 0.1f;
[Foldout("Advanced")] float spin;

bool CanRespawn => lives > 0;
void Rebuild() { /* runs after segments is edited */ }
[Button] void SpawnWave() { /* a button under the fields */ }
[Button("Fill With Test Data")] void Fill() { ... }
```

| Attribute | Effect |
|---|---|
| `[ShowIf(nameof(x))]`, `[HideIf(...)]` | Shown only while (or hidden while) `x` is true, not null, not empty and not zero. With a value, `[ShowIf(nameof(mode), Fire.Burst)]`, it must equal it. `x` can be a field, property or parameterless method, public or not. |
| `[EnableIf(...)]`, `[DisableIf(...)]` | The same tests, but greying the field out instead of hiding it. |
| `[OnChanged(nameof(Method))]` | Calls the method after the field is edited in the Inspector. The method takes no parameters, or one for the new value. Changes by code or undo don't call it. |
| `[Required]`, `[Required("...")]` | A warning under the field while it's empty: no object, no text, or an empty list. |
| `[InfoBox("...")]`, `[InfoBox("...", InfoBoxKind.Warning, nameof(x))]` | A note above the field: info, warning or error, optionally only while `x` holds. |
| `[Foldout("Group")]`, `[Foldout("Group", closed: true)]` | Gathers the fields with that group name into a collapsible group, where the first of them is. |
| `[Button]`, `[Button("Label")]` | On a parameterless method: a button under the fields that runs it, in the editor too. It's handy for setting up a scene, but what it changes isn't undoable. `[ShowIf]` and `[EnableIf]` work on buttons too. |

A misspelt member name in a condition shows the field and logs one warning. A button whose method throws logs the error rather than breaking the Inspector. Scripts with a `layout { }` block get the per-field attributes on the fields they list, and their buttons at the bottom.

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
| `Geewiz.Editor` | The app (`Geewiz.Editor.Host`): window, render loop, Vulkan presentation and interface, docking shell, play toolbar, extension host, script host. |
| `Geewiz.Vulkan` | The Vulkan renderer: device, window swapchain, interface drawing, scene renderer and its effects. |
| `samples/HelloExtension` | Sample extension DLL using the whole API. |
| `samples/SampleProject` | Sample project: game scripts (Spinner, Bobber, a Character with an Inspector layout), a `.layout` template file, and editor scripts (a Notes panel, and dice commands in their own folder). |
| `tests/Geewiz.Editor.Tests` | xUnit tests, including loading and unloading the sample DLL and hot reloading scripts, each with a leak check. |

Rule: `Runtime` must never reference any `Editor.*` project.

## Credits

The Hillside benchmark's terrain, rock, bark and foliage scans are from [Poly Haven](https://polyhaven.com), released under CC0 (authors listed in [samples/HillsideMaterials/Sources.md](samples/HillsideMaterials/Sources.md)).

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
  - Done: lamp light: road lamps give real light (spot or point, by night or always), the nearest few to the camera picked and faded so none pops, through a new `IVirtualLights` source for any component with many lights; a Lamp shader makes the glass glow when it is dark.
  - Done: roundabouts: `RoadJunction` with Style Roundabout (two or more roads, a ring round a kerbed island with flared entries, stop lines, shoulders round the ring), `RingPoint`, and `Connection` paths (curves through junctions, counter-clockwise round a roundabout) used by `RoadGraph.Route`.
  - Done: road props: a `RoadProps` component with layers of lamp posts, guard rails, signs, bollards or custom meshes along a road (side, offset, spacing, stagger, margins, chance, jitter, scale, slope and junction rules), drawn instanced with shadows.
  - Done: road junctions and the road network: `RoadJunction` finds the road ends that meet (3 or more), rounds the corners with kerbs and builds the surface between them, trims the arm roads and paints stop lines; `Road.Split` cuts a road in two (for Ts and crosses); `RoadNetwork.Of(scene).Route(...)` finds a way along the roads as waypoints.
  - Done: roads: a `Road` component along a Spline (carriageway, shoulders, crown, banking, draped on the terrain or at the spline's heights), asphalt/dirt/cobble/concrete with lane markings and wear in a Road shader, Settle on Terrain, Smooth Path (grade limit) and Grade Terrain (cut and fill with sloped banks, paint layer; one undo step), and `Locate`/`PointAt` for scripts.
  - Done: the underwater view: under any lake, ocean or river the sky goes and the world fades into the water colour by colour, dims with depth, gets the sun's caustics, and the surface is seen from below (Snell's window and total internal reflection); `Underwater.At` for scripts.
  - Done: rivers: a `River` component that follows a Spline with flow, a channel-shaped depth, bank foam and rapids, a River shader, Settle on Terrain and Carve Channel (undoable), and `Buoyant` bodies that drift downstream (`IWaterSurface` / `WaterSurface.At` shared with lakes).
  - Done: water: a `Water` component (lake or camera-following ocean) with five Gerstner waves that run the scene's wind, colour by depth from a depth picture of the terrain, shore fade and foam, sky reflection and glitter, a Water shader, and a `Buoyant` component that floats Rigidbodies on the real waves.
  - Done: grass: a `Grass` component that grows clumps chunk by chunk as the camera comes near (rules: terrain paint layer, slope, height, patches), three levels of detail in three draw calls, a Grass shader that sways and fades with distance.
  - Done: trees: a `Tree` component grown from a recipe (presets Oak, Pine, Birch, Palm, Dead Tree, Bush, or a `.tree` file) with three levels of detail, painter brushes that paint forests, and Foliage shader flutter and soft normals.
  - Done: the nature painter: `PaintedInstances` with a palette of brushes (weight, scale, tilt, align, sink, spacing, slope and height rules), a Paint and Erase brush in the Scene view with undo, fill-an-area, and a `.scatter` file for the data.
  - Done: levels of detail and wind: copies swap to simplified meshes by distance; shaders can have a `vertex` block, the scene has a Wind (strength, gusts, direction, speed), and the Foliage shader sways in it.
  - Done: mesh instances: `MeshInstances` draws a MeshRenderer thousands of times in one call per pass, scattered from a seed (optionally on a terrain), culled by cell against the view and the shadow reach; main-pass frustum culling for every mesh.
  - Done: particles: a CPU-simulated particle system with presets, emitter shapes, lifetime curves, flipbooks, additive and alpha blending, instanced billboards and stretched sparks, and a live Scene view preview.
  - Done: layers: 32 per object, a collision matrix and names in Project Settings, and `layerMask` on every physics query (the controller follows the matrix too).
  - Done: scene merging by object id (a git merge driver for `.scene` and `.prefab`, `setup-git`).
  - Done: Unity pain points: keep Play-mode changes (per component, the transform or the whole object, one undo step after Stop), Used By for any project file, and Assets > Find Unused Assets.
  - Done: presets are files: `.preset` files hold a component's values; the particle effects are the editor's own, listed under Built in > Presets; a project's preset of the same name replaces them; Save as Preset on any component.
  - Done: Inspectors are files: the editor's Inspectors register like any project's, so a project's own takes over a component's (Edit Inspector... copies the built-in source into `Assets/Editor/Inspectors/`), and the right-click menu on a component's title resets, removes, reorders, copies and pastes it.
  - Done: editor niceties: copyable, selectable Console errors with full details; files dragged in from Finder are copied into the project; Shift+drag pans the Scene view; dragging a number hides and holds the pointer, then puts it back where you pressed.
