# Benchmarks 2026-12-15 01:10

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 13.98 | 21.32 | 13.03 | 45.34 | 12.93 | 24 | yes |

## Passes (GPU median ms)

- **Island**: Objects 6.65, Post Processing 2.41, Planar Reflection 1.51, Sun shadows 1.25, Sky 1.06, Volumetric Fog 0.90, Light Shafts 0.36, Temporal AA 0.20
