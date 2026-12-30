# The Universe: planets, stars and moons you can see, light and visit

A **Universe** layer, one level above the Environment settings, where many celestial bodies are drawn on the fly: real spheres with surfaces, atmospheres and clouds, several stars, moons and planets that shadow each other and light each other, all visible from the ground, from orbit, and from across a solar system. It is the "celestial bodies" item of [the nature and terrain plan](nature-and-terrain-plan.md), expanded.

What Unity's HDRP gets right: you set a planet's radius, and from far enough away you see the whole planet. What it lacks, and what this plan adds: bodies with a real surface (not flat discs), atmospheres and clouds seen from space, more than one planet and star, shadows and light between bodies, and rendering that stays correct at extreme distances.

---

## 1. Where we are (checked in the code)

| Area | Today | Consequence |
|---|---|---|
| Atmosphere | `Atmosphere` has a **configurable planet radius** (default 6360 km, up to 100,000), Rayleigh, Mie and ozone layers, transmittance and scattering, all from an observer **on or just above the ground** | The physics is there. It needs to work from any position, including space |
| Bodies in the sky | Up to 4 **flat discs** from directional lights ("Show in Sky": size, tint, limb darkening, glow) | These become the far, tiny end of the Universe renderer and are replaced by real spheres |
| Clouds | Layered clouds with cloud shadows, for a ground viewer | Needs planet-scale shells that read from orbit and hand over to the ground clouds near the surface |
| Lighting | Up to **4 directional lights** (1 main with shadows, 3 extras without) | Stars and planet-shine drive these; the count needs to grow for a universe |
| Camera | Single precision, **24-bit depth, far clip 1000 m** by default, OpenGL 4.1 (no compute shaders, no clip-control) | Planets are millions of metres wide and billions away. Needs a different positioning and depth strategy (section 3) |
| Time | Time of day, latitude and day of year, for one sun | Replaced by a universe clock, with the Environment's sun coming from the Universe when the scene is on a planet |
| Terrain | Flat tiles | A scene on a planet is a local patch of ground under a real sky and a real planet (section 7) |

---

## 2. The model

A **Universe** is an asset (`.universe`, a file like everything else) holding one or more **systems**, each a tree of **bodies**.

**Body kinds:** star, terrestrial planet, moon, gas giant, ring system, asteroid (a cheap point or rock), and "custom". Each body has:

- **Shape:** radius (real, in metres, or scaled; see section 11), axial tilt, rotation period, and optional flattening.
- **Motion:** a parent (star or planet) and a **Kepler orbit** (semi-major axis, eccentricity, inclination, node, phase), or a fixed position. Orbits are **analytic**: where anything is at any time is a formula, never a simulation. That means no per-frame cost, perfect repeatability, the ability to jump to any date, and bodies far away cost nothing until drawn.
- **Light** (stars): luminosity and temperature. Colour comes from the temperature (blackbody), brightness at any body falls with distance squared, so a closer star is automatically brighter and a red dwarf is dim and red.
- **Surface** (planets and moons): a generator and its parameters (section 5), or authored textures.
- **Atmosphere** (optional): the physical parameters of the existing `Atmosphere` (Rayleigh and Mie coefficients, scale heights, ozone, ground albedo), so a planet can have a blue sky, a butterscotch haze, or none.
- **Clouds** (optional): up to three shells with coverage, altitude, speed and colour.
- **Gameplay:** surface gravity and a sphere of influence (section 8).

A **scene** gets a **Universe Anchor**: which body it sits on, at what latitude, longitude and altitude (or "in space" at a position). The anchor decides the scene's sky, sun, moons, time of day and gravity, so the Environment settings below it become the *local* look (haze, exposure, fog) rather than the astronomy.

A **universe clock** (with a time scale) runs orbits and rotations. Local solar time on a planet follows from its rotation, so day and night, seasons and tides need no separate setup.

---

## 3. Rendering across impossible scales

The hard part. Real planets are millions of metres across and billions of metres apart; single-precision floats and a 24-bit depth buffer cannot hold that. The answer is four tricks used together:

1. **Double-precision positions, camera-relative rendering.** Positions of bodies and the camera live in double precision on the CPU. Each frame, every body is converted to a position **relative to the camera** and only that small number goes to the GPU, so nothing jitters at any distance.
2. **A separate "space pass" with its own depth range**, drawn before the normal scene. It uses a near plane of thousands of metres and a far plane of 10¹² m with **logarithmic depth** (written in the fragment shader; fine on OpenGL 4.1, since it's only a handful of bodies). The normal scene keeps its fine near/far range. The two are composited so ground objects always draw in front of space.
3. **Analytic sphere rendering instead of meshes.** Each body is drawn as a screen quad that bounds its disc plus its atmosphere, and the fragment shader **intersects the view ray with the sphere analytically**. That gives a perfect limb at any distance and resolution, no tessellation or precision problems, easy atmosphere on the limb, and easy shadows from other bodies (section 6). Surface colour comes from a cubemap looked up by the surface normal.
4. **Tiered detail by apparent size**, so most bodies cost almost nothing most of the time:

| Tier | When | Drawn as | Cost |
|---|---|---|---|
| S0 | Standing on the surface or in the atmosphere | The local terrain patch plus the analytic planet beyond it for the horizon and curvature; atmosphere ray-marched; ground-level clouds | Full |
| S1 | In orbit or approaching (planet fills the screen) | Analytic sphere with full surface cubemaps, normal detail, atmosphere shell, 2 to 3 cloud shells, shadows from other bodies | Moderate |
| S2 | Far (a disc of tens to hundreds of pixels) | Analytic sphere with lower-resolution cubemaps and a single cloud layer; no normal detail | Low |
| S3 | Very far (a few pixels) | A **cached impostor**: a small sprite of the lit planet, re-rendered only when its phase or orientation changes noticeably | Very low |
| S4 | Sub-pixel | A point with a magnitude and colour (a star-like dot) | Negligible |

Bodies not in view, or too small to matter, are skipped entirely, and their position is never "simulated" because it's a formula. This is the "optimise when the player isn't near the planet" part.

---

## 4. Lighting between bodies

All of it analytic, and none of it a simulation:

- **Stars** drive the scene's directional lights. The brightest star is the main light (with the usual shadows); further stars, and planets bright enough to matter, take the extra slots. The extra-light limit is raised from 3 to a configurable number for universe scenes (the cost is one more multiply-add per light in the surface shader).
- **Several stars** work like several suns: each is an emitter with its own colour and distance, so a binary system gives two shadows' worth of light in two colours and double sunsets.
- **Planet-shine:** a lit body reflects light. For each receiver, the reflected light from each other body is computed from its albedo, how much of it is lit as seen from the receiver (its phase), its size and distance, and the star's strength there. The brightest few become **dim extra directional lights** with the body's tint (and a little ambient), so a huge gas giant overhead lights a moon's night side blue-orange, and earthshine makes a crescent moon's dark side faintly visible.
- **Phases** fall out of the same maths: the lit fraction of each body from the viewer's position.

---

## 5. Surfaces that aren't flat

A **planet generator** makes a body's surface from a **seed and parameters**, into cubemaps that the sphere shader reads. No hand-painted maps required, but any can be replaced by authored textures.

- **Method:** fragment shaders render 3D noise functions into the six faces of cubemaps (this works on OpenGL 4.1; no compute needed): **albedo**, **height** (to derive a normal and shading detail), **roughness and specularity** (ocean glint), and **emission** (city lights on the dark side, lava). Resolution per face 1k to 4k, generated once, **baked to disk** (`.planetmap`) so it isn't regenerated each run, with lower-resolution mips for the far tiers.
- **Presets with parameters:**
  - **Terrestrial:** continents from layered noise, an ocean level, polar ice that follows latitude and temperature, biome colours from latitude, height and a moisture noise (forest, desert, tundra), mountain ranges, optional city lights.
  - **Desert, ice, ocean and lava worlds:** different palettes and rules.
  - **Barren moons:** craters (a crater distribution with rims, rays and ejecta), maria (dark plains), and slope shading.
  - **Gas giants:** latitude bands with turbulence (domain-warped noise), storms (an oval vortex like Jupiter's red spot), and slow animated flow.
  - **Rings:** a ring plane with density gaps, planet shadow across the rings and the rings' shadow across the planet.
  - **Stars:** a granulated photosphere, sunspots, limb darkening, a corona and prominences.
- **Editing:** the Inspector shows a **live rotating globe** with the generator's sliders (sea level, ice caps, roughness, band count, crater density), "re-roll seed", and a **night side** toggle. A **node graph** version (reusing the node editor) can follow, for designers who want to build their own planet recipe.
- **Consistency with the ground:** the same parameters (sea level, ice, biome rules) feed the **terrain generator** of the nature plan, so what you see from orbit matches what you walk on when you land.

---

## 6. Atmospheres and clouds seen from space

- **Atmosphere generalised to any observer position.** The current model assumes an observer near the ground; the plan extends the same physics to **any point, including orbit**, using precomputed **transmittance and scattering tables** (2D and 3D textures built once per atmosphere on the CPU, which the existing code can already compute, then sampled in the fragment shader). From space you get the blue limb, the thin bright rim, the red terminator, and the haze that dims the ground below. From the surface you get today's sky, and the two match at the handover.
- **Sunsets on any planet** fall out: a thicker or differently scattering atmosphere gives different sky and sunset colours, and starlight tinted by passing through it.
- **Clouds as shells.** Planet-scale cloud layers as cubemap shells with parallax (two or three altitudes), coverage, wind drift (an offset, almost free) and soft lighting from the star. They **cast shadows on the surface and the atmosphere**, and from the ground they hand over to the existing volumetric clouds near the viewer. Far-away cloud decks and storm systems come from the same noise as gas-giant bands.
- **Eclipses and shadows between bodies** (the Universe's own shadows): for every lit point, the shader tests the ray to each star against the spheres of other bodies (analytic, cheap, a few occluders), and uses the **overlap of the star's disc with the occluder's disc** for a correct soft shadow (umbra and penumbra). That gives, with no shadow maps:
  - a **moon's shadow** on a planet as a dark spot you can watch cross the surface from orbit;
  - a **planet's shadow** on its moon (a lunar eclipse, with the moon going red from light refracted through the planet's atmosphere);
  - the **rings' and planet's shadows** on each other;
  - on the ground, a **solar eclipse**: the star's light dims by the covered fraction, with the sky darkening, the corona showing, and shadows going crescent-shaped (a later polish).

---

## 7. Playing on and between planets

Three levels, so the vision is reachable in stages:

1. **Sky only:** scenes sit on a planet and see a correct sky: sun, moons and planets with phases, atmospheres on the horizon, eclipses, planet-shine. Different scenes can be on different planets. (Cheap and already a big step.)
2. **Landing zones:** you can fly or travel from a planet's orbit to a landing scene: your ship's position in the Universe (a body, an altitude and a speed) is the "world" while in space; descending below an altitude (or entering an atmosphere) streams in the **local terrain patch** for that latitude and longitude, with the analytic planet and sky continuing beyond it. Done right, there is **no loading screen**: the patch fades in under you as the sphere's surface resolves into ground.
3. **A fully walkable planet** (a cube-sphere terrain with quadtree level of detail, so any point on the sphere has ground): the most expensive and biggest feature. It is optional and last; the first two cover most multi-planet game designs.

**Reference frames and physics:** the Universe uses a **floating origin** (the player is near the origin in the physics world; the Universe positions are doubles), with the ship's frame co-rotating with the planet while landed so the ground doesn't slide. **Gravity** comes from the body whose sphere of influence you're in (a simple point-mass or constant surface gravity at low altitude), and orbits of ships are simple two-body paths; the planets themselves stay on their analytic orbits ("on rails"), so there is no n-body instability and big time-warps cost nothing.

**Travel:** between planets in a system you fly (with time warp if you want it), between star systems a "jump" that changes the Universe anchor.

---

## 8. Optimisations in one place

- **Analytic orbits**: no simulation, no per-frame cost for distant bodies.
- **Tiers by apparent size** (S0 to S4) with **cached impostors** that re-render only when phase or orientation shifts.
- **Analytic spheres**: no geometry, no vertices to transform, perfect at any scale.
- **Baked cubemaps** with mips, loaded only for bodies that are big enough to need them, unloaded when far.
- **Precomputed atmosphere tables**, shared by every planet with the same atmosphere, sampled not integrated.
- **Cloud drift as an offset**; shells only for the nearest few bodies.
- **Occluder lists**: only bodies that can actually shadow this one (by angle) are tested, limited to a handful.
- **Update budget**: a changing body's lighting is recomputed only when the universe clock moves it noticeably, never every frame for distant ones.

---

## 9. Editor

- A **Universe panel**: an orrery view you can orbit and zoom from the whole system down to one moon, with orbit lines, labels, a **time scrubber** (days, years, time scale), and a picker that selects any body.
- **Body Inspector** with the live globe, the generator sliders, atmosphere and cloud settings, orbit settings drawn as a diagram, and read-outs (surface gravity, day length, year length, escape velocity, apparent size from the anchor).
- **Sky preview** in the scene's Environment panel: what this scene's sky looks like at a chosen date and time, with the bodies labelled.
- **Anchor placement:** pick a body, then click on a spinning globe to choose latitude and longitude for the scene.
- All of it through `Gui`, with `FakeGui` tests, and with the orbit and shadow maths as pure functions that are unit-tested.

---

## 10. Order of work

| Step | What | Visible result | Depends on |
|---|---|---|---|
| **U1** | **Space renderer foundation**: double-precision positions, camera-relative drawing, the space pass with log depth, analytic sphere drawing with a flat colour and a lit terminator | A sphere correct from 1 km to a billion km, with a phase | none |
| **U2** | **Universe data and orbits**: `.universe` asset, Kepler orbits, the clock, the anchor, stars as lights (temperature, luminosity, inverse-square), the Environment's sun taken from the Universe | Moons and planets with true phases and positions in the sky, day and night from a planet's rotation | U1 |
| **U3** | **Planet generator and cubemaps**: terrestrial, desert/ice, barren, gas giant, star; baking; the live globe | Real-looking surfaces, not flat discs | U1 |
| **U4** | **Atmosphere from space and cloud shells**, and the handover to the ground sky and clouds | A planet with a glowing limb and clouds from orbit; sunsets on other worlds | U1, U3 |
| **U5** | **Eclipses and planet-shine**: sphere-sphere occlusion with soft penumbra, the extra-light budget, planet-shine lights | Moon shadows crossing a planet; eclipses; a gas giant lighting a moon | U2 |
| **U6** | **Tiers, impostors and caching** | Many bodies in view at a steady frame rate | U1 to U4 |
| **U7** | **Anchors, landing and gravity**: ship in space, descent, the local terrain patch fading in, gravity wells | Fly down to a planet without a loading screen | U2, plus the terrain tiles of the nature plan |
| **U8** (optional) | **Cube-sphere planetary terrain** | Walk anywhere on a planet | U7, large |

### Status

| Step | State |
|---|---|
| **U1** space renderer | **Built, in the sky pass.** Planets and moons are analytic spheres in unit distance (radius ÷ distance), so the sky pass is exact at any range without a log depth buffer: bodies are the background layer and scene meshes draw in front. Positions are double precision. |
| **U2** data, orbits, clock, anchor, stars as lights | **Built** (catalogue, ephemeris, real eclipses, anchor with a Fly-to focus, Sun drives the main light). |
| **U3** generator and cubemaps | **Built in the shader** (`UniverseShaderCode.cs`): nine kinds of surface from a seed, with relief lit from the noise's own slopes, layers finer than a pixel left out. Planets can have simulated ground instead (`PlanetSurface.cs`: plates, rain, river erosion and clouds on a cube-sphere grid, baked to longitude and latitude maps, with a repeating eroded tile for close views and shadows marched towards the sun). `UniverseGenerator` makes worlds and whole systems from a number. No cubemaps: a real map of a planet would need them. |
| **U4** atmosphere from space | **Built**: scattering worked out along the view ray (Chapman function), reddening at the terminator, clouds with shadows on the ground, auroras. Handover to the ground sky is by scene (surface scenes draw the Moon as a sphere, in real phase). |
| **U5** eclipses and shine | **Built for the sky**: sun-disc overlap shadows on spheres, ring shadows, earthshine. Not yet: planet-shine as lights on nearby objects, soft ring and cloud shadows from the Moon onto ground scenes. |
| **U6** tiers and impostors | Not needed yet: at most 16 spheres per frame, each costing nothing off the screen. The stars are the dearest part, as they cover it all; the galaxy and nebula are skipped where none of them shows. |
| **U7, U8** landing and walkable planets | Not started. |

The cheap, high-value path is **U1 to U3**: a correct, good-looking solar system in the sky. U4 and U5 are what make it special. U7 is what makes it a game.

---

## 11. Decisions (settled)

1. **Real scale.** Bodies have their real sizes and real distances. Getting from place to place is the game's business (time warp, fast travel, ships), not the engine's.
2. **Landing is an engine option, both ways supported.** A game may land **continuously** (descend from space with no loading, the local patch fading in) or **scene-based** (a fade into a landing scene). The Universe Anchor works for both; the engine does not pick for the game.
3. **How much is walkable is an option too** (landing zones, or later the whole sphere). The engine offers it; it does not impose it.
4. **Planets are on fixed analytic orbits.** No planet collision, no gravity simulation between bodies, so time can be jumped anywhere for free.
5. **The solar system's structure is the model.** The Sun is the parent of the planets; planets are parents of moons and other features (Saturn's rings are a child of Saturn and cast their shadow on it). Real orbital elements, real rotation (axial tilt, period), real sizes. Realistic, not stylised.
6. **Earth's solar system only for now.** No travel between star systems; the model keeps a "system" level so more can be added later.

### What gets built first

The astronomy comes before the renderer, because it is what lights the scene today: a `Geewiz.Runtime` **solar system model** (Sun, eight planets, Pluto, the major moons, Saturn's rings) with real data and an analytic **ephemeris** in double precision (position, orientation, phase, apparent size and brightness at any date), **eclipse geometry**, and a **universe clock**. The Environment then takes the Sun (and the Moon's phase and light) from it when switched on, in place of the simplified time-of-day sun, which stays as the default. The space renderer (U1) draws what this computes.

## 12. Risks

- **Precision and depth** (the central risk) are handled by section 3's four tricks, but each must be proven early in U1 by a test scene that flies from a sphere's surface out to a billion kilometres without any jitter, z-fighting or popping.
- **No compute shaders on OpenGL 4.1:** cubemap generation and atmosphere tables use fragment shaders and the CPU, fast enough because they are baked once; a future Metal or Vulkan backend could do them live.
- **Cost of drawing atmosphere and clouds for several bodies:** controlled by the tiers and by sharing precomputed tables.
- **Art direction at scale:** generators give breadth; hero planets will want authored textures or a few hand-tuned presets.
- **The walkable-planet stage** is a project of its own (spherical terrain with level of detail, streaming, physics on a curved world). It is deliberately last and optional.
