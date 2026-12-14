# Benchmarks 2026-12-15 00:56

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 14.37 | 22.07 | 13.37 | 49.55 | 13.25 | 24 | yes |

## Passes (GPU median ms)

- **Island**: Objects 6.83, Post Processing 2.44, Planar Reflection 1.53, Sun shadows 1.27, Sky 1.14, Volumetric Fog 0.90, Light Shafts 0.36, Temporal AA 0.20
