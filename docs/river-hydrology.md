# River generation and coastal sediment

## Artist workflow

Open Erosion Demo, select Land, open **Erode Over Time** and keep **Make river objects** and **Repaint the ground** checked. Use a Water plane at sea level with a footprint covering the coast. For a lake, use a WaterBody that floods the basin. Change **River prominence** and **Coastal drift** before running the bake. Undo before a comparison because the next run starts from the current terrain.

| Control | Effect |
| --- | --- |
| River prominence | 0 skips the final channel and oxbow pass. Try 0.7 for sparse streams or 1.4 for broad, branching channels. |
| River catchment | The rain-weighted drainage threshold in hectares at prominence 1. The effective threshold divides this area by prominence squared, with a lower bound of 0.25 on the divisor's base. |
| Most rivers | Limits main channels and tributaries. Cut-off loops are counted separately. |
| Groundwater recharge | Rain infiltration multiplier from 0 to 3. Default 1. At zero the shallow layer can still receive seepage from rivers and ponds. |
| Deposition | Affects the load retained as the river slows. Zero exports the load and disables drift. |
| Bank root protection | Maximum fractional reduction in sideways bank erosion. The default is 0.55. Set it to 0 to compare bare ground using the same starting heights. |
| Coastal drift | Signed transport along the local coast, from -1 to 1. Positive goes right when looking downstream. Reverse it to compare the two banks. |

## Simulation

The [SimpleHydrology droplet model](https://github.com/weigert/SimpleHydrology/blob/master/source/water.h) tracks moving water, sediment and discharge. Its [world update](https://github.com/weigert/SimpleHydrology/blob/master/source/world.h) blends flow observations over time. Geewiz applies that history idea to its own drainage grid. No external code or particle simulator is required.

1. Rain gathers on a depression-filled surface with spill paths. Each erosion step updates a running flow estimate by a quarter of the difference from the current drainage. Headwater selection and width use 75% current flow plus 25% history capped at current flow. Water and sediment budgets use current flow alone.
2. Trace upstream from terrain outlets, following the strongest established donor. Tributaries join larger streams. Meandering, carving and spline creation run during development. The resulting channels remain editable.
3. At an open-sea outlet, part of the mobile sediment is redirected along the shoreline estimated from nearby marine cells. The depositional path curves back toward shore and lowers toward its tip. Each raise consumes sediment from the incoming load. Unused sediment continues through the existing delta and export calculation. The reported coastal volume is cumulative deposition before subsequent erosion, burial and channel carving.
4. The final pass follows connected marine shallows out to deeper water and lowers the channel bed where bank shaping would block it. The search is bounded to 4,096 cells per outlet. The terrain paint pass uses the sea elevation and gives exposed, gently sloping deposits extra sand if a Sand layer exists.
5. River mesh generation tests overlaps with existing enabled water surfaces. It levels the joining rows, fades the ribbon, omits fully covered quads and restores it where it emerges from a lake. The shader uses downstream distance and cross-channel position for moving normals, slower bank ripples, depth-dependent light, foam and reflections. Mirror captures omit adjacent water sheets to avoid reflecting their undersides.

## Measured on the Erosion Demo

Measured 2026-12-21 on a 12-thread desktop with an RTX 3080. The run was 20,000 years on the 513 grid, with **Make river objects**, **Repaint the ground** and a 13-year Grow Forest.

| | |
| --- | --- |
| Erosion bake, including sediment classes, groundwater, seeps and springs | 7.8 s, plus 0.5 s to apply |
| Result | 12 rivers; 11.2 million m³ eroded and 0.6 million m³ deposited, including 36,000 m³ of coastal drift |
| Seeping land | 4% of land cells at 0.38 or more |
| Spring heads | 173 |
| Loose stones | 295 |
| Plants grown | 28,333 |
| Player frame time, 1600 × 900, 900 frames | GPU median 0.55 ms (p95 2.09); frame median 1.73 ms (p99 6.43); 0 hitches |

Most of this demo's deposits are coastal sand and floodplain silt. Only about 3% of covered cells are mainly gravel, and most gravel bars lie under the river ribbons. Steeper source land or more uplift gives more gravel.

## Channel width and depth

Each river's width and depth now come from hydraulic geometry, not drainage area alone. The bake converts the rain-weighted drainage area into a bankfull discharge with a regional curve, Q = (A / 1 km²)^0.8 m³/s. It then sets each reach:

| Effect | Model | Result |
| --- | --- | --- |
| Discharge | Leopold & Maddock (1953), w ∝ Q^0.5 | 14 m at 1 m³/s at prominence 1, scaled by √prominence |
| Slope | Finnegan et al. (2005), w ∝ S^-3/16 | Steep reaches are narrower, gentle ones wider. The factor is clamped to 0.6–1.5 |
| Bank roots | Hey & Thorne (1986), 4.33 √Q for grassy banks down to 2.34 √Q under dense trees | Up to 46% narrower where bank root cover is high |
| Braiding | Leopold & Wolman (1957) threshold, S = 0.012 Q^-0.44 | Alluvial reaches up to 1.8 times steeper than the threshold braid: up to 80% wider and shallow (width/depth 40) |
| Depth | Width/depth about 12 for alluvial channels, 7 in steep bedrock | 0.3–4 m |

Reach values are smoothed over seven cells, and nothing forces width to grow downstream, so a river can narrow through a steep reach. Along the finished path:
- Pools and riffles alternate every 5–7 widths, after Keller & Melhorn (1978). Pools are about 8% narrower and up to 25% deeper than the reach; riffles are wider and shallower.
- On meandering reaches the pools move to the bend apexes, with riffles at the crossings.
- Seeded noise adds ±7% of width, or up to ±19% when braided.
- A spring widens from a quarter of its width over the first 20 m, or six widths.

The water can be as narrow as 1 m. The carved channel stays at least 1.4 grid cells wide, so where the water is narrower its bed shows beside it like a bar. Meander dynamics also use the carved width.

River objects carry up to 256 width keys and a matching **Depth profile**. The profile is a new curve under Depth in the River inspector, also usable on hand-made rivers. Braided rivers get more foam and rapids.

The erosion report checks the network against real rivers:
- the hydraulic-geometry exponent *b* in w ∝ Q^b, about 0.5 for real rivers
- length-weighted sinuosity
- width variation about each river's running mean
- the share of channel length that braids.

`ErosionResult.RiverStats` holds the same numbers. On the Erosion Demo at 20,000 years: b = 0.54, sinuosity 1.11, width variation ±9%, no braiding. The demo's 6.5% average slope keeps rivers fairly straight; meandering rivers reach 1.5 and more on gentle plains. Widths run from about 2 m at a spring to 10 m at the largest mouth, realistic for catchments of a few square kilometres. Raise **River prominence** for bolder rivers.

The bake does not yet draw several water threads in a braided reach, run flood events, or switch delta lobes by avulsion. Those are the rest of Phase 1 in [the Earth simulation plan](earth-simulation-plan.md).

## Limits and next experiments

The coast model is an artist-controlled approximation of transport along a shallow shelf. It omits tides and wave refraction. Grain classes are estimated at deposition. A steep coast may retain very little sand. The erosion grid uses one sea level, inferred from the first enabled non-lake Water. Lakes participate in surface blending where they overlap a channel. They are not forced waypoints in the drainage search. Use a finer grid if a narrow outlet falls between samples.

## Growing vegetation beside water

Run **Erode Over Time** before **Terrain → Plants → Grow Forest**. Regrow existing generated stands and meadow colonies after changing the rivers. Hand-painted plants retain their original positions. A brush’s moisture preference determines which species benefit. Try a moisture preference around 0.8 for a bank tree and 0.35 for a dry slope conifer.

The [SimpleHydrology plant update](https://github.com/weigert/SimpleHydrology/blob/master/source/vegetation.h) and [water update](https://github.com/weigert/SimpleHydrology/blob/master/source/water.h) inspired a two-way relationship. Geewiz estimates root cover on low banks beside persistent drainage during erosion. Cover recovers on a 35-year timescale, favours deposits and fades out over 1–5 m of bank relief. Flooding and active channels strip it away. It limits lateral undercutting before the eroded volume enters the sediment budget. This is potential cover, independent of individual scene trees.

After carving, the bake samples final river widths and oxbows and fills enclosed depressions deeper than 30 cm. Those basins are assumed to retain freshwater. Sea cells connected to the edge are excluded. The bank influence travels up to 36 m across level ground, with 10 m of that budget spent per metre of climb. One metre of alluvium extends flat reach to about 58 m. These are artist-oriented approximations. An impermeable barrier, rainfall seasonality and salinity mixing would require additional data.

The scene stores one bank-access byte, four soil bytes and one seepage byte per sample up to 1025², plus the loose stone placements. Terrain.FreshwaterAtLocal returns -1 for open water, 0 for unaffected ground and up to 1 for moist banks. Forest growth, meadow colonies, grass and ground cover consume the bake. The simulation runs only during development. The mask is a snapshot. Moving a spline or placing an independent WaterBody later does not update it. Existing forest placement checks still exclude authored water. Re-baking starts from the current heights, so restore the original land before comparing settings.

## Reading sediment and groundwater

After **Erode Over Time**, select **Baked map** in the same inspector. The groundwater view uses blue for open water, teal for shallow groundwater, bright cyan where groundwater seeps out and white dots at spring heads. The sediment view mixes grey gravel, golden sand and brown silt. Switch to an individual class to see its coverage. The masks describe the last erosion run. Old scenes need a new bake for these views.

During erosion the grid tracks the thickness of gravel and sand, with the balance as silt. Grade, upstream load, discharge and distance across the floodplain determine how new deposits are classified. Competence is a stream-power estimate, slope × √(discharge / river threshold), mapped from 0.001 to 0.03 onto 0–1. The bed takes 25–90% gravel by competence, and overbank rings take less with distance. Where a steep tributary meets a flat reach, the deposit is sorted by the steeper of the local slope and the grade the load arrived with. That memory passes on as 55% local slope plus 45% upstream grade, so it fades within a few cells. A stream entering a lake or the sea drops gravel at its mouth by the same competence, fading over about three cells, as in a Gilbert delta. Lakes collect mainly fines and coastal drift mostly sand. Cuts remove a proportional mix. The final meander pass treats added floodplain fill as mostly silt. This is a sorting approximation within the existing sediment budget. It does not solve separate transport equations for each grain class.

The shallow groundwater pass runs after carving. A 3 m layer takes in spatially varying rainfall and exchanges water between neighbours according to head difference, cell spacing and permeability. Gravel drains faster than sand, and silt retains moisture. Rivers and filled basins supply water, while marine cells only drain it. Excess leaves the layer as runoff. The 32 relaxation steps estimate near-surface availability for art direction. They do not correspond to calendar years or predict a surveyed water table. Recharge changes the soil and dressing without recutting the terrain.

## Springs and wetlands

The relaxation steps move water only a few cells, so on their own they cannot gather a whole hillside's water at its foot. The bake therefore adds a [TOPMODEL](https://en.wikipedia.org/wiki/TOPMODEL) topographic index (Beven and Kirkby, 1979), ln(a / T tan β), from the erosion's final drainage area *a*, the local slope and the soil's permeability *T*. Each unit above the land average lifts the water table 0.45 m. Where it then rises above the 3 m column, the **Seepage** mask (0–1) records water reaching the surface. Wet valley floors, the foot of long slopes and fine, poorly drained deposits seep first. Gravel drains and seeps less. Rain alone cannot make a flat seep: there has to be ground draining into it.

A spring head is the uphill end of a seep line, on ground that still slopes, more than about 15 m from a river or lake bank. At most one is kept within 28 m, the highest. `RiparianMap.Springs` holds up to 4,096 of them as terrain-local x, z and strength.

* Paint: the automatic Seepage rule puts the first of **Mud**, **Wetland** or **Silt** on seeps from 0.5 up to 30° of slope, weight 1.8, so spring lines on a hillside darken too.
* Vegetation: seepage counts as root-zone moisture, so moisture-loving species such as birch, willow and reed take over seeps and wetlands. Grass, ground cover and province habitat lose up to 35% density on open seeps, letting the mud show.
* Scripts: `terrain.SeepAtLocal(x, z)` returns 0–1. The map is saved with the scene. Springs are markers only: no water object is placed at them.

* Enable **Repaint the ground** to use the five masks. The automatic rules match existing named layers such as Gravel, Rock, Sand, Silt and Mud. A custom rule using a mask replaces its automatic rule. Repainting during erosion reads these masks. A new terrain simulation starts without them.
* Loose stones use the existing instanced rock renderer. Gravel increases their likelihood and size, saturation reduces their likelihood, and open water excludes them. These are visual details. They do not create colliders or modify the flow.
* Forest and meadow growth use plant moisture preferences. Silt favours growth, sand and gravel reduce it, and waterlogging suppresses terrestrial cover. Regional terrain applies the same changes to baked habitat.
* Scripts can call `terrain.SoilAtLocal(x,z)` for a Vector4 of gravel, sand, silt and groundwater, each in 0–1. The grain channels together reach full cover at 35 cm of accumulated material. Missing maps return zero.

Further ideas from SimpleHydrology include flow momentum biasing the next downhill choice, and fine droplet erosion limited to selected gullies. Preserve the spill path when testing momentum on flats and track sediment exported off the grid separately from material retained.
