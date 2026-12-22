# Environment lighting: calibration and coherence

Work towards the photorealism brief for outdoor scenes (December 2026), measured on the Limestone Hillside benchmark (see
[hillside-benchmark.md](hillside-benchmark.md)). Each change was checked against captures at fixed exposure and fixed seeds:
morning (07:00), noon, broken cloud (17:15, 48% cover) and overcast (96% cover), plus the benchmark's trail, sun, woods and mist views.

## What was wrong

Found with the diagnostic views (`DebugViews`: depth, air transmission and in-scattering, direct sun, indirect diffuse, terrain
visibility, base colour) and by measuring the lighting the scene is given:

| Finding | Cause |
|---|---|
| Hazy middle distance, crisp distant mountains | Fog and foreground cloud were mixed into surfaces in display-encoded colour, not linear light; the scene's air was also very clean (visibility of hundreds of kilometres) while its surface fog used 1.85 times the sky's own air. |
| Flat lighting: sunlit and shaded faces barely differ | The sky's light was about four times what the same atmosphere gives against the sun (`SkyBrightness × π / 2` instead of the radiance's cosine-weighted integral). At noon the sun outshone the sky 4.2 to 1 on level ground; the atmosphere model says 16.6 for that air, and clear summer air about 5 to 8. |
| Overcast too dark and blue under physical sky light | Cloud cover did not change the sky's light: a deck hides the sun but glows grey from below. |
| Backlit leaves did not glow; every leaf glowed looking towards the sun | Leaf transmission depended only on the view direction, not on whether the sun was behind that leaf. |
| Forest floor far off sat in full sun and full sky | The canopy map only darkened the ground's colour (light baked into the material); beyond the shadow maps nothing shaded the ground under trees. |

## What changed

**Fog and cloud in linear light** (`Shader.cs`, every surface). Air, cloud in front and rain veils are mixed with the surface's light as
linear values and encoded once. Distant ranges now take a coherent veil of air (blue in clear weather) and sit behind the near hills.

**Physical sky light** (`EnvironmentSettings.PhysicalSkyLight`, Environment panel → Ambient Light, shown with a physical sky and sky
ambient; off by default so existing scenes look as they did). The sky's irradiance on level ground is the atmosphere's radiance
integrated over the hemisphere, in the same units as the sun's light (both relative to the sun's light overhead at the ground), so the
balance comes from the atmosphere: about 8 to 1 at noon in clean air and less in haze, lower at low sun. `AmbientIntensity` 1 is then
physical. The ground's bounce follows. Haze (`Haze`) now changes sky colour, the sun, the sky's light and aerial perspective together.

**Cloud-aware sky light** (`Atmosphere.AmbientLightUnderCloud`, with physical sky light). A share of cloud cover turns that share of
the sunlight on level ground into a grey glow from the dome (half of what the deck intercepts leaves its base: `CloudBaseShare`), and
the clear sky's light shrinks with the cover. Direct sun is still dimmed per pixel by the cloud shadows, not here. Overcast is soft and
evenly lit; broken cloud keeps a clear sun direction.

**Thin-surface transmission** (`ThinTransmission` in `Shader.cs`, used by Tree Leaves, Grass and Ground Cover). The sun's light
passes through a leaf to the eye only when it is behind that leaf, judged from the leaf's own plane (screen derivatives, facing the
eye) rather than its crown-leaning shading normal: a diffuse share (spread 0.3 for leaves, 0.25 for blades) and a forward lobe
strongest looking towards the sun. About 2 for a leaf with the sun straight behind it. Past 20–80 m the planes average to half. The
crown-leaning normals still shape reflected light, so a crown reads as one mass; inner leaves stay dark because they are in the
crown's shadow.

**Canopy light** (Terrain and TerrainLayers shaders, with a canopy map). Canopy cover is read from the map (red: ground visibility,
green: woodland cover beyond drawn crowns) and now changes the ground's light instead of its colour: the sky's light drops to what
comes through the gaps and off the leaves (40% at full cover), and beyond where the shadow maps reach, the sun drops to the gaps
(22%), standing in for the trees' own shadows.

**Tone mappers** (`Tonemapping.AgX`, `Tonemapping.PbrNeutral`; the Volume's Tonemapping override). AgX-style: about 16.5 stops of
log-encoded light through a logistic S-curve (steepness 9, middle grey 0.18 kept), each colour bent 6% towards grey first and
given back after, so saturated highlights run to white without hue skew; white maps to 0.58. Khronos PBR Neutral follows its
specification. Both are also in `PostSettings.Tonemap` for grey light. The colour pipeline was checked: exposure once, tone
mapping once, one display encoding (2.2) at the end of the grade.

**Hillside calibration** (`HillsideBenchmark.cs`): physical sky light at intensity 1, haze 1.5 (was 0.48), surface fog at the sky's
own air (`AtmosphereFogScale` 1, was 1.85). `GEEWIZ_HILLSIDE_TIME=7` renders every calibration view at that hour;
`GEEWIZ_HILLSIDE_TONEMAP=AgX` overrides the tone mapper for comparisons.

## Cost

Hillside, 1920 × 1080, RTX 3080, Release: GPU median 12.05 ms before, 12.31 ms after all of the above (the run-to-run spread is
about ±0.25 ms). Shadows take about 3 ms of it (four 4096² cascades drawing about 2 million triangles in all; the outer two draw the
same casters).

## Exposure, geometry and occlusion

**Game view diagnostics.** Select these in the existing view dropdown. The same names work with
`GEEWIZ_DEBUG_VIEW` in the player and `GEEWIZ_HILLSIDE_VIEWS` in the calibration test.

| View | What to look for |
|---|---|
| GeometryLod | Blue, green, yellow, orange and pink mark levels 0 through 4. Higher levels run from violet to white. Grey denotes unclassified draws. Vegetation and mesh instances use the selected mesh index. Terrain uses the quadtree level. Continued terrain uses the nearest equivalent level from its cell spacing, corrected for ring width and subdivision. |
| Exposure | Scene luminance after camera exposure, before the tone curve. White is within 0.15 stops of 18% grey. Blue is five stops below, green near grey and red three stops above. The yellow mark on the bottom ruler gives exposure including compensation, from −8 through 0 to +8 stops. This does not measure display clipping. |
| ScreenOcclusion | Current filtered screen visibility. White is open. Black is occluded. This view bypasses temporal AA so the raw edges can be inspected. A disabled effect gives white. |

**Histogram metering.** In a Volume, choose Exposure → Histogram. Fixed and Automatic remain available.
`VkExposure.cs` uses the existing asynchronous HDR mip readback from two frames earlier. At 1080p the
meter receives 60 × 33 samples. `PhysicalCamera.HistogramLuminance` groups log luminance into 128 quarter-stop
bins between −16 and +16. It averages the original logs in the retained percentile range, including fractional bins.
The result targets 18% grey before compensation. A bright sky filling the metering region can still bias it.
This is a reduced-resolution meter in scene units, independent of the physical lens's EV100 meter.

| Control | Range and starting value |
|---|---|
| Meter Center X / Y | 0–1 from the upper left, initially 0.5 and 0.6 |
| Meter Radius | Gaussian standard deviation as a fraction of each image dimension, 0.05–1, initially 0.32 |
| Meter percentiles | 0–100 with a minimum width of one percentile, initially 10–80 |
| Speed / Darkening Speed | Exponential response rates in inverse seconds, 0.1–10, initially 2 and 4. A higher rate adapts faster. |
| Adapts between | Limits in stops, initially −3 and +3. Compensation is added afterwards. |

**Indirect Only** in Ambient Occlusion is enabled in Hillside. Older volumes keep their previous setting.
The Vulkan pass filters visibility at half resolution, rejecting samples separated in depth. It writes the result
into the spare blue channel of the per-view contact history. A material reprojects using the previous camera and
rejects depth mismatches. The visibility fades out between 90 and 120 m. The shader uses the smaller visibility
of AO and screen bounce to avoid multiplying overlapping occlusion. It adds local bounce after attenuation.
Normal-mapped materials retain these terms and the cloud filter when rebuilding directional irradiance.

The first frame and newly revealed areas have no trusted history. Views without a screen-light history use the
original composite path. Indirect Only defaults to the hemisphere estimator. Hillside selects horizon sampling instead. Disabling the setting restores the original AO resolve. The Vulkan parity test checks
that direct-only lighting is pixel-identical with this effect enabled and that ambient lighting darkens near contact.

## Regional lighting and aerial perspective

All three features are opt-in. The Hillside benchmark enables them together at fixed exposure.

- **Environment → Ambient Light → Landscape Bounce** scales a cached estimate of sunlight reflected by slopes
  and tree crowns. Hillside uses 1 on a 0–2 scale. Enable directional terrain shadows so the field can reuse
  ground heights and direct visibility. A 192 × 192 grid samples eight directions at six distances out to 32 cells.
  Surface colour comes from the painted layers and their tints, including the continued terrain's weights.
  The cache averages at most 48 × 48 samples per texture in linear light. Crown reflectance comes from each
  tree palette's leaf colour and alpha-weighted cutout. Coverage still comes from baked crowns. The field
  follows terrain changes, paint and stand edits, and checks external materials at one-second intervals.
  It estimates one diffuse bounce. It omits seasonal shader effects, trees without crowns, wetness and
  arbitrary mesh materials. A slope-based fallback covers missing paint. Probe coverage reduces the contribution.
- **Environment → Ambient Light → Canopy Shade** (0–1) keeps the sky's light from what is under and inside painted
  trees' crowns. A 512 × 512 map holds the share of the sky that reaches level and upright surfaces on the ground through the
  crowns, followed along 32 rays, and the heights the crowns begin and end at; surfaces part of the way up get part of that shade.
  It is rebuilt in the background when trees are painted. Terrain with a canopy map of its own keeps using that,
  and baked probes replace it where they reach. It leaves out standalone Tree components.
- **Volume → Ambient Occlusion → Horizon Sampling** scans eight directions at three distances in half-resolution
  depth. Open sectors steer diffuse sky lighting toward the visible hemisphere. Enable **Indirect Only** for
  directional shading. Hillside uses intensity 0.78 and radius 1.6. Filtered visibility and direction reuse the
  screen-light history, with a packed octahedral direction in the contact texture. Offscreen blockers are missing
  and newly revealed surfaces need a frame of history.
- **Environment → Fog → Aerial Perspective Lut** requires Atmosphere fog, physical sky light and tone mapping.
  Three 128 × 65 bands store RGB transmission and Rayleigh and Mie scattering over elevation and distance
  up to 100 km. The shader applies the viewing angle and cloud response, then combines transmitted surface
  light with in-scattering in linear space. This replaces the surface fog calculation. Local fog volumes and
  clouds retain their own integration. Camera altitude is quantised to 5 m for cache reuse.

Use LandscapeBounce, BentNormals, ScreenOcclusion, AirTransmission and AirScattering to isolate contributions.
Check the trail and woods for shadow detail, the mist and shelf for depth separation, and the unshaded control
for changes unrelated to lighting.

### Earlier Hillside measurements before material sampling

RTX 3080, Vulkan Release player, 1920 × 1080, 900 frames per run. All times in milliseconds.

| Cumulative configuration | Median GPU | Median frame | Frame p99 | Hitches |
| --- | ---: | ---: | ---: | ---: |
| Baseline | 13.72 | 13.79 | 18.94 | 0 |
| Bounce | 13.85 | 13.94 | 19.99 | 0 |
| Bounce + horizons | 13.81 | 13.86 | 19.69 | 0 |
| All three | 14.83 | 15.03 | 20.45 | 0 |
| All three repeat | 14.08 | 14.19 | 20.40 | 0 |

The combined runs cost 0.40–1.24 ms more per median frame than the baseline. Both p99 times exceed the
16.67 ms budget for 60 Hz. Run-to-run variation is larger than the difference between the two middle runs,
so these timings cannot isolate the cost of horizon sampling.

## Material lighting, physical exposure and frame pacing

**Lighting a grey card.** Enter overhead illuminance in lux on a directional light. Both controls edit the same
intensity, so changing its colour changes the lux reading. A black light has zero illuminance. The diffuse
shader folds the Lambertian factor into light intensity. Reference lux equals intensity × linear colour
luminance × π × 14,700 nits per unit. An 18% grey card facing this light receives 0.18 × lux / π nits
before ambient, elevation and weather. The displayed EV100 targets 18% linear sensor response. Tone mapping
and other lights affect the final pixel. This is a reference calibration for the existing camera model.

Hillside uses a 135,000 lx overhead reference and a fixed f/11, 1/138 s, ISO 100 lens at EV100 14.03.
Volume compensation is zero. The 24 mm sensor and matched focal length preserve the 1.05 radian vertical
field of view. The sky exposure trim stays at −1.65. The benchmark deliberately holds the lens fixed across
weather and time of day.

**Sky View Lut** in the physical sky settings caches 25 × 65 samples of upper-hemisphere radiance for each
main view. Coordinates concentrate samples near the horizon and toward the sun. Solar azimuth rotates the
lookup. Altitude changes in 10 m increments, sun elevation changes in 0.00025 increments of its vertical
component, and changes to scattering parameters trigger a rebuild. The disc, clouds and night light stay
separate. Reflections without history, reference views and downward rays use the original integrator.
Fast altitude or time changes can increase CPU cost. This setting is optional.

**Vegetation cutouts.** Leaves, billboard trees and ground-cover cards test cutout alpha before shadow,
weather, probe and screen-space lighting. The alpha sample still runs before discard so its texture
derivatives are available. The shader keeps the original threshold, coverage and draw distance.

### Hillside player results

RTX 3080, Release Vulkan, 1920 × 1080, 900 frames per run. All times in ms. Each row includes earlier changes.

| Configuration | GPU median | Object p99 | Frame median | Frame p99 | Max frame | Hitches |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| Baseline | 14.22 | 15.61 | 14.29 | 20.24 | 33.13 | 1 |
| Sky table | 14.35 | 15.40 | 14.43 | 20.25 | 21.12 | 0 |
| Materials and lens | 12.72 | 13.21 | 12.83 | 17.32 | 18.36 | 0 |
| Early cutouts | 11.55 | 11.17 | 11.64 | 15.16 | 16.19 | 0 |
| Final repeat A | 12.81 | 13.09 | 12.89 | 18.17 | 22.71 | 0 |
| Final repeat B | 13.00 | 13.10 | 13.10 | 17.54 | 23.04 | 0 |

Frame times vary between runs. The sky table alone showed no clear win. The final repeats use the same
rendering settings as the early cutout run with an additional shader generator refactor and inspector edits.
The 16.67 ms frame budget remains a target for the slowest views.

## Exposed for the sun

The Hillside looked flat because three things lifted its shade, not because the sky light was wrong (turning off bounce,
screen-space light and fog moved the sun-to-shade ratio on the ground only from 2.1 to 2.6 stops).

- **Ground fog was real fog.** The volumetric fog's density of 0.0027 per metre is about 1.1 km visibility: a 45% veil at 300 m.
  Hillside now uses 0.0008 (about 4 km), which keeps a light veil down the valley; the mist view still sets its own 0.019.
- **Vegetation had no dark interiors.** Hillside's leaves now block more sky inside the crown (`CanopyShade` 0.68 for bushes,
  0.72 for trees, was 0.38 and 0.49), wrap the sun less far round (`Softness` 0.22, was 0.39) and grass is darker at the root
  (`RootDarkness` 0.5, was 0.2). The Leaves shader's crown occlusion now darkens the lower half more (0.8 to 1.0 from bottom to
  top, was 0.92 to 1.0), since the leaves above block the sky.
- **The lens was about a stop over sunny-16.** The camera is now f/11, 1/210 s, ISO 100 (EV100 14.6, was 14.0), so sunlit
  grass sits below the tone curve's shoulder and shade falls into its toe. ACES stays: AgX at the same exposure looked greyer.
- **Bloom:** intensity 0.12, threshold 1.2, scatter 0.65, a faint glow around clouds and bright highlights.

`GEEWIZ_HILLSIDE_SET="Volume.VolumetricFog.Density=0.001;Environment.Haze=1"` (with `GEEWIZ_CALIBRATION=1`) tries settings on
`Environment`, `Volume` or `Sun` without editing the scene.

Hillside player, same machine: GPU median 12.29 ms, frame p99 16.52 ms, no hitches (11.76 and 15.49 before, within run-to-run
variation plus the bloom pass).

## Leaves: waxy skin and light through

The Leaves shader now treats a leaf as a thin, waxy, translucent sheet:

- **Gloss from each leaf's own face.** The crown's rounded normal still drives diffuse light, but the highlight uses the card's
  geometric face (turned towards the viewer, tilted a little per leaf), half blended with the crown normal, fading fully to it
  between 25 and 90 m where a leaf is under a pixel.
- **Sun glint:** GGX with a 3.5% head-on reflectance (a cuticle is glass-like), spread at least as wide as roughness 0.5 because a card
  is many leaves turned many ways, and capped at 5% of the sun's light. Leaves are dark (about 5% linear albedo), so an uncapped glint
  turned whole cards white when backlit.
- **Sky sheen:** only what the skin adds at a glance (0.1 × (1 − roughness) × Schlick), since the photographed leaf textures
  already contain the head-on reflection. Limited to three times the ambient sky so the bright sky round the sun doesn't paint whole
  cards, and darkened by crown occlusion squared.
- **Light through a shaded leaf.** A leaf in another leaf's shadow still transmits what came through that one: 30% of the leaf's
  transmission colour again, times crown occlusion, so a faint, deeper green.
- `Smoothness` now means how waxy the leaves are: 0.3 matte, 0.7 glossy (laurel, avocado). Default 0.45, was 0.15 for a highlight
  that was 10% strength and added in display values; the new terms are added in linear light.

Cost: within run-to-run variation on Hillside (GPU median 12.59 ms).

## Tree shadows past 39 m and the woodland floor

**Billboards now cast shadows.** The shadow pass picks tree versions at half the camera's distances (`ShadowLodScale` 2),
so in the shadow maps a tree became its billboard from 39 m, and billboards were excluded from casting (in `Tree` and
`PaintedInstances`). Every tree between 39 m and the shadow distance (155 m on Hillside) cast nothing: woodland floor in that
range stood in full sun. The billboard's crossed cards give a tree-shaped shadow from any sun direction.
Cost on Hillside: shadow pass 2.5 to 4.0 ms, GPU median 12.6 to 14.1–14.3 ms, frame p99 18.5 ms. That is the price of shadows
that were missing; the outer two cascades drawing the same instances twice is the first place to win it back.

**Woodland floor colour.** The Hillside tinted its leaf-litter texture (1.04, 0.94, 0.80), which made it orange (red 1.8 × green,
real litter is about 1.3) and pink-peach once the air's blue was over it. Now (0.80, 0.88, 0.72): olive brown, about 8%
reflective, as the floor looks from afar with its ferns and grass. Layer colours set on the Terrain are overridden by
`HillsideScans`, which sets the tints actually used.

Rocks already sit in the ground through the weathered rock shader (soil and turf blended in at the base). Local exposure was not
added: it would lift the woods, against the look of a camera set for the sun.

## Shadow cascades

**Per-copy culling.** `RecordShadows` culled casters per batch: if any copy of a mesh touched a cascade, every copy of it was
drawn there, and a batch can hold one tree kind's copies over the whole shadow distance. Each copy now gets a bounding sphere
that is tested against each cascade, and a cascade draws only its own copies (a batch fully inside shares one upload).
Measured with temporary GPU timestamps per cascade (4096², Hillside): the outer cascades were cheap anyway; the shadow pass went
from 3.96 to about 3.87 ms.

**Where the time went:** pixel fill in the near cascades, not triangles.

| Cascade (Hillside ends 10, 31, 72, 155 m) | 4096² | 2048² | Instances | Triangles |
| --- | ---: | ---: | ---: | ---: |
| 0 | 1.17 ms | 0.33 ms | 346 | 0.21 M |
| 1 | 1.39 ms | 0.42 ms | 1,714 | 0.46 M |
| 2 | 0.84 ms | 0.28 ms | 3,649 | 0.61 M |
| 3 | 0.35 ms | 0.14 ms | 5,166 | 0.66 M |

At 4096² the nearest cascade has 5 mm texels, and cut-out leaf cards near the camera cover millions of them. With soft shadows
the filter already spreads each edge over several texels, and a 2048² capture differed from 4096² by 0.5/255 on average with
no visible change. The Hillside now uses `ShadowResolution.High` (2048²). The engine keeps VeryHigh available: matched to
screen pixels, the first metres in front of the camera can still use it with hard shadows.

Hillside player after both: shadow pass 1.18 ms (was 3.96), GPU median 10.3–10.4 ms, frame p99 15.1–15.2 ms, within the
16.67 ms budget again (was 18.5 ms).

## Picture profile, LUT and grade (Camera → Picture & Grade)

Any camera now has the controls a cinema camera and a grading tool give:

- **Picture Profile.** Standard: the volume's tone curve makes the picture, as before. LogC3, S-Log3 or ACEScct: the light is
  written flat in that camera's log curve and gamut, as the footage would be, for a LUT made for it to finish. The curves and
  gamuts come from ARRI's, Sony's and the Academy's published formulas and primaries (`LogProfiles`); tests check middle grey
  (0.391, 0.4106, 0.4135) and the Rec. 709 to AP1 matrix against the published values.
- **LUT.** A `.cube` 3D LUT (or a lookup strip image), dropped on the slot from the Project panel. `.cube` files load as the
  engine's lookup strip (`CubeLut`; tables over 64³ are resampled to 64³; 1D LUTs and non-0..1 input ranges are refused with a
  message). With a log profile the LUT turns log into the picture; with Standard it grades the finished picture.
- **Grade**, on the exposed light before the profile and LUT (as colourists grade log footage before its LUT): temperature,
  tint, contrast about middle grey, saturation, and **Shadows** and **Highlights** in stops, each with a tint colour. Shadows
  weigh fully from four stops under middle grey to none at grey; highlights from none at grey to fully three stops over.
  Tint colours shift hue only (their brightness is divided out).

A LUT's own entries (35,937 of them in a 33³ table) aren't exposed: the grade before it is where the picture is adjusted, as in
an editor. The volume's colour adjustments, white balance, lift/gamma/gain and lookup tables still apply after the camera's.

Check on Hillside: LogC3 with a LogC3-to-Rec709 LUT built with the same ACES curve matched Standard to 0.5/255 on average.

## Terrain shadow stripes and the TAA history view

**Stripes on lit slopes.** The ground's shadow grids are blended between their points in the shader, and on any convex slope the
ground between two lit points sits lower than the blend of their shadow heights, so it fell into its own shadow in stripes along
the grid (most visible in the Terrain visibility view on the distant mountains at a low sun). A grid point in sun now keeps its
shadow height just under the lowest ground around it (`TerrainShadows.LitBelow`); points in shadow keep theirs, so shadow edges
don't move. Some faint banding is left inside shadowed areas, from the sweep blending between grid columns; it doesn't show in
the finished picture.

**TAA history view** (Debug view → "TAA history"): what temporal anti-aliasing did with last frame's picture, per pixel. Green:
reused; yellow: clamped towards this frame (brighter where more of it was used); red: thrown away (uncovered, moved too far or
off screen); blue: no history yet; grey: sky. The resolve runs a second time to draw it, so the real history carries on as normal.

## Rock formations on the distant ranges

Past 100 m, where the terrain shaders draw the ranges, rock beds varied only in tone. They now vary in colour as well: each bed
leans towards buff sandstone, blue-grey limestone or a darker shale, and a slow field across the range (about a kilometre across)
makes whole hillsides lighter or darker and decides how strongly. Pale scree is laid over the gentler slopes (about 18° to 35°)
in patches. On Hillside the ranges are 4 to 5 km off, so the air mutes it to a few percent: visible as warm and dark patches
along the ridges rather than as bands.

## The sky drawn in the units of its light

With **Physical sky light** on, the sky's light on surfaces came from the atmosphere model, but the sky itself was still drawn with
the display constant `Atmosphere.SkyBrightness` (20) and the environment's exposure trim (−1.65 on Hillside): about 6.4 per unit
of sunlight, where the light it gives works out to π over the air's transmittance straight up, about 3.3 / 3.5 / 3.9 (red, green,
blue) with Hillside's haze. The sky was drawn about 0.9 stops brighter than the light it gave.

`Atmosphere.SkyScale` is now that physical factor whenever Physical sky light is on (the constant otherwise), and everything that
draws the sky uses it: the sky and its lookup table, reflections and probe captures of it, the horizon colours distant things
fade into, the aerial-perspective in-scattering, the clouds' light, and the sun's disc and glow. The environment's Exposure stays
a trim on top; Hillside's is now 0. A test checks that the ambient on level ground equals the sky's average radiance drawn on
this scale.

The model was checked against clear-sky measurements first: with Hillside's haze it gives a diffuse share of global light on
level ground of 12% at 60° sun, 20% at 30° and 49% at 10°, inside the measured clear-sky ranges (roughly 10–15%, 15–25%, 30–50%).

On Hillside: the sky about two-thirds as bright and a deeper blue, the air in front of the distant ranges dimmed with it (more
contrast in the mountains), sunlit ground unchanged.

## Two more diagnostic views

- **Cloud optical depth**: red is the cloud's optical depth on the way to the sun, blue between the camera and the surface; 3
  (95% of the light gone) reads full.
- **Probe light**: what the light probes change against the open sky's light, in stops: warm where they add (bounce, +2 full),
  blue where they take away (walls, roofs, −4 full), black where there are no probes (checked on the Indirect Lighting Demo, and black on Hillside,
  which has none).

## TAA with the camera moving

Checked with the camera benchmark path (`GEEWIZ_CAMERA_BENCHMARK=TAA`, frames 265–266 captured, Lit and the TAA history view) on
Hillside: two-thirds of the picture reused its history, and 12% threw it away. Some of that is real disocclusion along silhouettes;
most was a band through the mid-ground grass and shrubs, where each jittered frame hits a different blade at a different depth, so
the depth test rejected the history and left that frame's aliased colour alone: sparkling grass tips while moving.

A depth mismatch while moving now keeps the history but distrusts it: no slack in the neighbourhood clamp and at most 60% weight,
so a true disocclusion still settles to what is there within a few frames. Only pixels with no history at all are thrown away. The
history view shows the distrusted pixels in orange. In the grass band, pixels of strong fine contrast (the sparkle) fell from
15% / 10% to 5% / 3% of the band in the two frames, and the change from one frame to the next by about a fifth; some of it is
softening. A still camera is unaffected (it applies only above 0.65 pixels of movement a frame).

## The sun's disc, and detail on the far ranges

**Sun disc.** With Physical sky light on, the sun's disc is now as bright as the sun is: its light spread over its own patch of
sky, π over the disc's solid angle (about 46,000 times a white card it lights head on), on the sky's scale. Bloom caps what it
takes from one pixel, so it reads as a white-hot disc with a soft glow instead of a pale circle; the rest of the frame doesn't
change (mean brightness of the sun view moved by 0.1/255). Reflection captures already leave the discs out, so shiny surfaces keep
only their own sun highlight. Without Physical sky light the disc keeps its display value.

**Far ranges.** Squares of the ground past the terrain are about as wide as they are far, so at 4–5 km a 48-cell square had
cells about 85 m across, 20 pixels at 1080p: soft, rounded ridges. Squares over 2 km now get 96 cells (64 from 1 to 2 km), and
the skyline shows its peaks and notches. Hillside player: GPU median 11.08 ms with, 11.06 ms without (no measurable cost).

Calibration captures can now be taken from any of the benchmark's views: `GEEWIZ_HILLSIDE_VIEWS=broken@sun` (saved as
`broken_sun.rgba`).

## Frame time check, and light under the near canopy

**No regression.** The Hillside GPU median read 11.1 ms against 10.3–10.4 ms measured after the shadow work. Run back to back on
the same generated project: commit 72354be 10.99 ms, commit 761f334 10.95 ms, the current tree 11.13 ms, all within run-to-run
variation. The earlier figure was taken before the machine's hard power-off; the card's state since is the likely difference.

**Under the drawn trees.** The Hillside canopy map left out every tree on the 200 m terrain (it was meant for the far woodland), so
ground under the drawn trees got open-sky light, dimmed only by screen-space occlusion that can't reach a canopy ten metres up,
and its shade read blue-grey. The map now includes them, and in the terrain shaders the share of light that reaches the ground
through or off the leaves is leaf-coloured (green-gold, same brightness) instead of sky-coloured. The effect is modest on Hillside:
most of the floor seen in the woods views is ferns, litter and grass, which don't read the canopy map.

## The canopy map for every shader

The scene's canopy map (the first terrain with `TerrainLandscape.CanopyMap`) is now handed to every shader as `uCanopyMap`, with
`uCanopyRect` (where it lies) and `uCanopyOn`. `CanopyCoverHere()` reads the cover at a surface's place (as the terrain does), and
`UnderCanopy()` does to the surface's sky light what the terrain does under crowns: the sky only through the gaps, and the share the
leaves pass and bounce down leaf-coloured. Grass, Flower, Cover and Detail call it. In Cover it comes after `ShadeAfterCutout()`,
which sets the light up once a card's see-through pixels are dropped (called first, its change was overwritten).

Leaves call it only for plants under 3 m (their `Height`, which the tree sets to its definition's height): `StandCanopy.Bake` gives
crowns only to trees from 3 m up, so a bush or young tree isn't in the map and any cover there is someone else's crown. A tall
tree's own leaves are the canopy and keep only their crown shading. In the woods views 5–7% of pixels changed (understory under the
crowns a little darker); on the open trail under 1%.

On Hillside it is modest (the lower half of the floor and woods views about 0.8/255 darker, ferns and litter under crowns dimmer
and less blue): those views are exposed for the sun's patches, and sky light is a small share of what is seen there.

## A lush Hillside, against a reference frame

Measured against a frame from a natural-looking UE5 landscape (same sun height, like regions compared):

| | Reference | Hillside before | Hillside now |
| --- | --- | --- | --- |
| Cast shadow below sunlit grass (display) | 6.2 stops | 3.2–4.0 | 4.5 |
| Hue of the greens | 93° | 68–72° | 87° |
| Sky (display rgb) | .68 .74 .82 | .38 .49 .61 | .43 .55 .67 |

The lighting was physically in range (open shade under trees at midday should sit about 3.5–4 stops below sun before the tone curve);
the difference was the scene's art direction:

- **Grass colour.** The meadow was a dry, straw-coloured grassland, its blades about 2.5× brighter than fresh grass. Now: grass tips
  sRGB .36/.47/.17 and bases .17/.25/.08 (fresh grass, about 6%/11%/2% reflective in linear), dryness .08; tussock and turf cards
  tinted from the grass photo's own .32/.33/.16 to about .28/.40/.17; dry-grass colonies at dryness .35 (seed heads, not straw);
  the terrain's grass ground, seen between blades and as the meadow far off, tinted (.62, .90, .60). Pale grass stays yellow even
  in blue sky light; fresh grass turns cyan in shade, as in the reference.
- **Grade.** The Trail camera has contrast +0.15, shadows −0.4 stops and a faint cool tint on the shadows (−0.7 matched the
  reference's midday meadow but crushed the woods at 17:15 nearly to black).
- **Sky.** High cirrus at .6 (at .9 the cirrus pattern shows as regular stripes) and multiple scattering .8 (was .4): summer air
  scatters more than once, which brightens and pales the sky; shadow depth didn't change.

The reference sky is still paler: it is veiled by thin high cloud almost everywhere.

## Cirrus without stripes

The cirrus fibres sampled the tiling cloud noise stretched along one fixed direction, so its repeats across the fibres (every 2.1 km
and 700 m) showed as even parallel stripes once the sky filled. Now the fibres' direction drifts across the sky (by up to ±37°
over tens of kilometres), they bend by two unrelated warps, and a mid-scale mask gathers them into tufts and bands. Dense cirrus
(CloudHigh .9) reads as wisps instead of stripes.

## TAA in a fast pan

`GEEWIZ_CAMERA_BENCHMARK_PAN=6` widens the camera benchmark's swing six times in the same frames: about 1.5° (27 pixels at 1080p)
a frame at the captured frame. The TAA history view showed 82% reused, 16% kept but distrusted (foliage edges) and 1% thrown away
(the strip coming in at the screen's edge); leaf edges against the sky stayed crisp with no trails. Nothing needed changing.

## Still open from the brief

- Terrain shadows: faint banding inside shadowed areas on the coarse distant grids (the stripes on lit slopes are fixed).
- Physical calibration: sun (lux), grey cards, the sky and the sun's disc agree. Night light is still a display value.
- Terrain materials: the distant ranges vary by formation, and their mesh is twice as fine; texture detail at that range is still soft.
- TAA: moving foliage is steadier but a little softer.
- Local exposure was left out on purpose (it fights the look of a camera exposed for the sun).
