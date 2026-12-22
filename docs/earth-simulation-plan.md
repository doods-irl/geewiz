# Plan: an end-to-end Earth simulation for terrain

Status: proposal, 2026-12-21. Nothing here is built yet unless it says **exists**.

## Goal

Bake a terrain by simulating how it formed, from tectonic uplift through tens of thousands to millions of years of climate, water, wind, ice, sediment and life, down to where individual trees stand today. Each process uses a published model and is checked against measured landscape statistics. Like the current erosion, all of this runs at development time in the editor. The game only renders the result.

## The particle question

Particles are the right tool for some processes and the wrong one for others. A raindrop or sand-grain simulation needs time steps of seconds to resolve the flow. Running that over a million years is about 10¹³ steps, out of reach on any hardware. The geomorphology literature models long timescales with depth- and time-averaged continuum equations on a grid. Stream-power incision, hillslope diffusion and transport-limited deposition are examples, solved implicitly so a step can cover centuries ([Braun & Willett 2013](#refs); [Tucker & Hancock 2010](#refs)).

The plan is therefore multi-scale:

| Scale | Time step | Representation | Used for |
| --- | --- | --- | --- |
| Geological | 100–10,000 years | Grid fields with implicit solvers | Uplift, incision, deposition, hillslopes, glaciers, soil production |
| Historical | 1–10 years | Grid plus vector channels | Meander migration, cutoffs, avulsion, delta lobes, dune migration, forest succession |
| Event | Seconds to hours | **Particles** and shallow water | Floods, droplet gullies, landslides, wind-blown sand, sediment tracers |
| Detail | Not simulated over time | Particles and procedural detail at render resolution | Sub-grid rills, scree, debris, final material masks |

Particles are also used where they carry information the grid cannot:
- Lagrangian **sediment tracers** record provenance and grain size from source rock to deposit.
- **Seeds and plants** are already individual agents (exists: `ForestSimulation`).

## Architecture

### One Earth state

Replace the two separate pipelines (`TerrainSimulator` and `LandscapeEvolution`) with one state that every process reads and writes. Each grid cell holds:

| Layer | Fields |
| --- | --- |
| Bedrock | A lithology column: layers with erodibility, hardness, colour and fracture spacing. Faults and folds deform it ([Cordonnier et al. 2018](#refs)). |
| Regolith | Thickness by grain class (clay, silt, sand, gravel, boulders), organic content and age |
| Surface water | Discharge, lake level, flood frequency, channel width and depth |
| Groundwater | Water-table head and soil moisture |
| Ice and snow | Thickness, velocity and accumulation |
| Climate | Mean precipitation and temperature, seasonality, wind rose, potential evapotranspiration |
| Life | Biomass and cover by plant functional type, root cohesion, canopy, fire history |
| History | Exposure age, last flood and last disturbance, for weathering and material variety |

Vector objects sit alongside the grid: river centrelines with per-point width, depth and migration rate, lake shorelines, coastline and dune crests.

### Processes

Each process implements the same small interface. It names the fields it reads and writes, its natural time step, and a step function. A scheduler advances them with operator splitting: slow processes take long steps, and fast ones sub-cycle inside them. This is how coupled landscape models such as Landlab and FastScape are organised.

### Timeline

The bake is a timeline that the artist can scrub, not a single button. It saves checkpoints, for example every 10% of the time, so changing late-stage settings does not rerun tectonics. Each checkpoint is a compressed field stack: about 60 MB at 1025² with 30 fields stored as half floats.

### Determinism and performance

- The same inputs and seed always give the same terrain. Parallel loops must use fixed reduction orders.
- The CPU path is authoritative. GPU compute is an optional accelerator, given this machine's unstable GPU and that bakes must reproduce on any developer machine.
- Budget: a full 1 Myr bake of a 1025² map in under 5 minutes on a 12-thread desktop, and an interactive preview at 257².

## Processes and their models

### 1. Tectonics and uplift

- **Model:** an uplift-rate field from plate boundaries, sketched by the artist or simulated, as in [Cordonnier et al. 2016](#refs). Convergent boundaries make ranges, extension makes rift basins, and transform faults offset drainage. For planet-scale maps, [Cortial et al. 2019](#refs) gives plate motion with subduction and continental collision.
- **Folding and faulting** deform the lithology column, so strike, dip and fault throw are emergent rather than painted.
- **Exists:** an uplift field and strike, dip and fault throw on `TerrainProvince`.
- **Output:** uplift over time and a deformed lithology volume.

### 2. Climate and weather

- **Precipitation:** the linear theory of orographic precipitation ([Smith & Barstad 2004](#refs)). It gives rain shadows, windward maxima and how both depend on wind direction and moisture, in one FFT per wind state. It replaces the current loss-crossing-hills approximation.
- **Temperature:** a lapse rate of about 6.5 °C per km, latitude and continentality.
- **Evapotranspiration:** Priestley–Taylor, or Hargreaves where only temperature is known.
- **Change over time:** a paleoclimate curve (glacial and interglacial cycles, or an artist curve) scales rain, temperature and sea level over the bake.
- **Wind:** a wind rose from prevailing winds, deflected and sped up by terrain with a mass-consistent diagnostic model. It feeds aeolian transport, tree shape and snow drift.
- **Weather events:** storm frequency and magnitude statistics drive flood and landslide events, not a weather simulation.

### 3. Weathering, soil and hillslopes

- **Soil production** decays exponentially with soil depth ([Heimsath et al. 1997](#refs)), with rates set by lithology and climate.
- **Hillslope transport** is nonlinear diffusion that speeds up near a critical slope ([Roering et al. 1999](#refs)). Landslides are threshold events when slope or saturation passes a limit, and run out as particles.
- **Soil texture** follows parent rock, climate and age, and sets permeability and fertility.
- **Exists:** linear creep and talus collapse.

### 4. Rivers and fluvial erosion

- **Incision and deposition** use stream power with an explicit sediment balance: the ξ–q model ([Davy & Lague 2009](#refs)), solved implicitly in O(n) ([Yuan et al. 2019](#refs)). Erodibility comes from the lithology column, so hard beds form knickpoints, gorges and waterfalls ([Lague 2014](#refs)).
- **Grain sorting:** each class has its own settling and transport threshold, so a river fines downstream and gravel stops at slope breaks. Tracer particles record where each deposit came from.
- **Channel geometry** follows hydraulic geometry ([Leopold & Maddock 1953](#refs)): width ∝ Q^0.5 and depth ∝ Q^0.4. Width also depends on slope, bank strength and vegetation, so a river narrows through gorges, widens on soft floodplains and varies along its length. This replaces today's equal-width ribbons.
- **Planform** depends on slope and discharge: meandering, braided or anastomosing ([Parker 1976](#refs)).
  - Meanders migrate by bend curvature ([Ikeda, Parker & Sawai 1981](#refs); [Howard & Knutson 1984](#refs)), with cutoffs that leave oxbows.
  - Braided reaches use a cellular model ([Murray & Paola 1994](#refs)).
  - Fans and deltas switch lobes by avulsion.
- **Floods** are shallow-water events on the GPU or CPU (virtual pipes) that spread overbank fines, scour bars and set floodplain wetness.
- **Exists:** stream power, a simplified deposition, meanders and cutoffs, coastal drift and grain classes.

### 5. Groundwater, wetlands and springs

- **Model:** a 2D Dupuit unconfined aquifer over bedrock, solved implicitly to a steady state for each climate period. It replaces both the current 32-step relaxation and the TOPMODEL index ([Beven & Kirkby 1979](#refs)), which stays as the fast preview.
- **Soil moisture:** a daily-statistics bucket model ([Rodriguez-Iturbe & Porporato 2004](#refs)) for plant water stress.
- **Output:** springs where the water table meets the surface, bogs and fens on poorly drained flats, and perennial or ephemeral stream classification.
- **Exists:** shallow groundwater, seeps and springs (from this round of work).

### 6. Wind and aeolian processes

- **Dunes:** a cellular slab model ([Werner 1995](#refs)), extended with the vegetation and humidity effects in [Desertscape, Paris et al. 2019](#refs). It produces barchans, transverse ridges, linear and star dunes depending on the wind rose and sand supply.
- **Loess and coastal dunes:** loess drapes downwind of outwash and dry riverbeds, and coastal foredunes form behind beaches.
- **Snow:** wind redistributes snow onto lee slopes, which matters for glaciers and treeline.

### 7. Glaciers (optional stage)

- **Model:** shallow-ice flow with erosion ∝ sliding velocity, from [Cordonnier et al. 2023](#refs).
- **Landforms:** U-shaped valleys, cirques, hanging valleys and fjords.
- **Deposits:** moraines and till as the ice retreats, then outwash gravel feeding the rivers.

### 8. Coasts

- **Model:** longshore transport from wave power and breaker angle (the CERC formula; [Komar 1998](#refs)), wave-cut platforms and cliff retreat by lithology, and barrier islands, spits and lagoons.
- **Exists:** a simplified coastal drift and river-mouth opening.

### 9. Ecology and vegetation

- **Biomes** come from climate ([Holdridge 1947](#refs) life zones or Whittaker biomes), choosing the plant functional types present.
- **Succession** uses a gap model at stand scale ([Botkin, Janak & Wallis 1972](#refs), JABOWA): growth limited by light, water, temperature and nutrients, with recruitment and mortality. Over large areas it is aggregated to cover fractions. For final placement it is downscaled to individuals ([Makowski et al. 2019](#refs)). The existing `ForestSimulation` becomes the individual-based last stage.
- **Two-way coupling with the land:**
  - Roots add soil cohesion and reduce hillslope erosion and bank retreat.
  - Canopy intercepts rain.
  - Erosion and floods clear vegetation.

  These follow [Istanbulluoglu & Bras 2005](#refs) and [Cordonnier et al. 2017](#refs). They are what make lush valley floors, riparian galleries, bare scree and treelines emerge instead of being painted.
- **Disturbance:** fire frequency from dryness and fuel, windthrow from wind and soil depth, and floods. These create patchy stand ages.
- **Exists:** individual-based forest growth with moisture and shade preference, bank root protection, riparian moisture and soil-dependent fertility.

### 10. Output for the engine

- **Heights:** downscale to render resolution with the detail pass (exists: `TerrainDetail`). Add droplet-particle rills and scree cones there.
- **Materials:** masks come straight from state, with no rules needed for the physical ones. Bedrock lithology, grain class, moisture, organic soil, snow and exposure age become terrain paint. Artist rules remain on top.
- **Instances:** rocks come from boulder-class deposits and fractured bedrock, and plants come from the ecology stage.
- **Water objects:** rivers with per-point width, depth and flow from the simulation, plus lakes, wetlands and springs.

## Validation

A terrain looks natural when its statistics match real landscapes. Every bake reports these, and CI checks them on reference scenes:

| Measure | Expected for real landscapes |
| --- | --- |
| Slope–area (Flint's law), concavity θ | 0.35–0.6 |
| Hack's law, length ∝ area^h | h ≈ 0.5–0.6 |
| Horton bifurcation ratio | 3–5 |
| Hypsometric integral | Varies with stage. Report it and compare against the target setting |
| Hydraulic geometry, width ∝ Q^b | b ≈ 0.5 |
| Meander sinuosity, and wavelength ≈ 10–14 widths | 1.5–3 for meandering reaches |
| Drainage density versus climate and vegetation | Decreases with vegetation cover (Istanbulluoglu & Bras) |
| Treeline, biome boundaries | Match the climate fields |

The bake should also be compared against real elevation models for similar settings, for example Copernicus 30 m tiles. These would need downloading and selecting, so they are listed as an open question.

## Phases

Each phase ends with captures, a bake-time measurement and the validation report. Each phase is shippable on its own.

| Phase | Work | Done when |
| --- | --- | --- |
| 0. Foundations | One Earth state, process interface, scheduler, checkpoints, timeline scrubber, validation report. Port today's stream power, deposition and groundwater onto it unchanged. | Existing demos bake the same or better, and the metrics report runs in CI. |
| 1. Rivers that look right | Hydraulic geometry widths and depths, planform by slope and discharge, meander migration, braiding, flood events. **Started 2026-12-21:** hydraulic geometry, pools and riffles, depth profiles, the braiding threshold and river metrics are done (see [river-hydrology.md](river-hydrology.md)). Multi-thread braided water, floods and avulsion remain. | Rivers widen and narrow naturally, and sinuosity and width scaling fall in range. |
| 2. Sediment and soils | ξ–q deposition with five grain classes, tracers, soil production, nonlinear hillslopes, landslides. | Fining downstream, gravel fans and silt floodplains emerge without painting. |
| 3. Climate | Orographic precipitation, temperature, evapotranspiration, wind field, paleoclimate curve, Dupuit groundwater. | Rain shadows and wet valleys move with the wind setting. |
| 4. Ecology coupling | Biomes, gap-model succession, root cohesion, disturbance, downscaling to `ForestSimulation`. | Treelines, riparian forest and drainage density respond to climate. |
| 5. Tectonics and lithology | Plate-boundary uplift authoring, a deformable lithology column, faults and folds. | Ranges, basins and offset rivers come from sketched boundaries. |
| 6. Wind, ice and coast | Dunes, loess, glaciers, longshore transport and cliffs. | Each landform appears in a reference scene of its own. |
| 7. Detail and output | Particle rills and scree in the detail pass, physical material masks, editor UX polish. | Close-up captures hold up at walking height. |

Rivers come first because they are the most visible current weakness, and the hydraulic-geometry part can start before the Phase 0 refactor.

## Risks

- **Bake time.** Coupling many processes multiplies cost. Mitigations are implicit solvers, sub-cycling only where needed, coarse previews and checkpoints.
- **Controllability.** Physically driven results can surprise artists. Keep sketchable inputs (uplift, wind, climate curve, seeds) and editable outputs (river splines and paint rules). Allow pinning parts of the terrain.
- **Calibration.** Published parameters assume real units. Keep metres and years throughout and calibrate on reference scenes rather than tuning by eye.
- **Scale mismatch.** Processes that matter at 32 km (tectonics, climate) and at 2 km (meanders, gullies) need nested grids. The regional province plus local tile structure already in the engine is the natural place.

## Open questions

1. Which map sizes matter most: the 2 km local tile, the 32 km province, or a whole planet?
2. What bake time is acceptable for a full run, and for a preview?
3. Should the simulation favour realism, or keep art-direction overrides at every stage?
4. Is downloading real elevation data for validation acceptable, and for which kinds of landscape?
5. May bakes use the GPU (much faster) if they stay reproducible on the CPU path?

## <a name="refs"></a>References

- Beven, K. J. & Kirkby, M. J. (1979). A physically based, variable contributing area model of basin hydrology. *Hydrological Sciences Bulletin* 24(1).
- Botkin, D. B., Janak, J. F. & Wallis, J. R. (1972). Some ecological consequences of a computer model of forest growth. *Journal of Ecology* 60(3).
- Braun, J. & Willett, S. D. (2013). A very efficient O(n), implicit and parallel method to solve the stream power equation governing fluvial incision and landscape evolution. *Geomorphology* 180–181.
- Cordonnier, G., Braun, J., Cani, M.-P., Benes, B., Galin, É., Peytavie, A. & Guérin, É. (2016). Large scale terrain generation from tectonic uplift and fluvial erosion. *Computer Graphics Forum* 35(2).
- Cordonnier, G., Galin, É., Gain, J., Benes, B., Guérin, É., Peytavie, A. & Cani, M.-P. (2017). Authoring landscapes by combining ecosystem and terrain erosion simulation. *ACM Transactions on Graphics* 36(4).
- Cordonnier, G., Cani, M.-P., Benes, B., Braun, J. & Galin, É. (2018). Sculpting mountains: interactive terrain modeling based on subsurface geology. *IEEE TVCG* 24(5).
- Cordonnier, G., Jouvet, G., Peytavie, A., Braun, J., Cani, M.-P., Benes, B., Galin, É., Guérin, É. & Gain, J. (2023). Forming terrains by glacial erosion. *ACM Transactions on Graphics* 42(4).
- Cortial, Y., Peytavie, A., Galin, É. & Guérin, É. (2019). Procedural tectonic planets. *Computer Graphics Forum* 38(2).
- Davy, P. & Lague, D. (2009). Fluvial erosion/transport equation of landscape evolution models revisited. *Journal of Geophysical Research* 114, F03007.
- Heimsath, A. M., Dietrich, W. E., Nishiizumi, K. & Finkel, R. C. (1997). The soil production function and landscape equilibrium. *Nature* 388.
- Holdridge, L. R. (1947). Determination of world plant formations from simple climatic data. *Science* 105.
- Howard, A. D. & Knutson, T. R. (1984). Sufficient conditions for river meandering: a simulation approach. *Water Resources Research* 20(11).
- Ikeda, S., Parker, G. & Sawai, K. (1981). Bend theory of river meanders. *Journal of Fluid Mechanics* 112.
- Istanbulluoglu, E. & Bras, R. L. (2005). Vegetation-modulated landscape evolution. *Journal of Geophysical Research* 110, F02012.
- Komar, P. D. (1998). *Beach Processes and Sedimentation*, 2nd ed. Prentice Hall.
- Lague, D. (2014). The stream power river incision model: evidence, theory and beyond. *Earth Surface Processes and Landforms* 39(1).
- Leopold, L. B. & Maddock, T. (1953). The hydraulic geometry of stream channels and some physiographic implications. *USGS Professional Paper* 252.
- Makowski, M., Hädrich, T., Scheffczyk, J., Michels, D. L., Pirk, S. & Pałubicki, W. (2019). Synthetic silviculture: multi-scale modeling of plant ecosystems. *ACM Transactions on Graphics* 38(4).
- Murray, A. B. & Paola, C. (1994). A cellular model of braided rivers. *Nature* 371.
- Paris, A., Peytavie, A., Guérin, É., Argudo, O. & Galin, É. (2019). Desertscape simulation. *Computer Graphics Forum* 38(7).
- Parker, G. (1976). On the cause and characteristic scales of meandering and braiding in rivers. *Journal of Fluid Mechanics* 76(3).
- Rodriguez-Iturbe, I. & Porporato, A. (2004). *Ecohydrology of Water-Controlled Ecosystems*. Cambridge University Press.
- Roering, J. J., Kirchner, J. W. & Dietrich, W. E. (1999). Evidence for nonlinear, diffusive sediment transport on hillslopes and implications for landscape morphology. *Water Resources Research* 35(3).
- Smith, R. B. & Barstad, I. (2004). A linear theory of orographic precipitation. *Journal of the Atmospheric Sciences* 61(12).
- Tucker, G. E. & Hancock, G. R. (2010). Modelling landscape evolution. *Earth Surface Processes and Landforms* 35(1).
- Werner, B. T. (1995). Eolian dunes: computer simulations and attractor interpretation. *Geology* 23(12).
- Yuan, X. P., Braun, J., Guerit, L., Rouby, D. & Cordonnier, G. (2019). A new efficient method to solve the stream power law model taking into account sediment deposition. *Journal of Geophysical Research: Earth Surface* 124(6).
