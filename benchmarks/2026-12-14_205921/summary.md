# Benchmarks 2026-12-14 20:59

Commit fa0a6e5+changes, 2560x1440, 2 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 13.96 | 21.55 | 13.14 | 49.64 | 13.10 | 25 | yes |
| ZTemp IslandSSL | 15.55 | 23.88 | 14.46 | 51.08 | 14.36 | 28 | yes |

## Passes (GPU median ms)

- **Island**: Objects 6.69, Post Processing 2.42, Planar Reflection 1.52, Sun shadows 1.25, Sky 1.11, Volumetric Fog 0.89, Light Shafts 0.35, Temporal AA 0.20
- **ZTemp IslandSSL**: Objects 7.08, Post Processing 3.46, Planar Reflection 1.55, Sun shadows 1.26, Sky 1.09, Screen Lighting 0.93, Volumetric Fog 0.90, Light Shafts 0.36
