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

## Still open from the brief

- Diagnostics still need per-pass history rejection, cloud optical depth and isolated probe contributions.
- Terrain shadows: the regional grids work (mountains shade each other at low sun), but the terrain visibility view shows streaks
  along slopes where the grid is coarse.
- Physical calibration covers reference directional illuminance and diffuse grey cards. Sky brightness remains artist-controlled.
- Terrain materials: the bright red-orange soil in the distant clearings is the material's own colour, not lighting.
- Remaining work includes local exposure and reducing slow frames in dense vegetation.
