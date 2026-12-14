# Benchmarks 2026-12-14 16:27

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 14.28 | 20.61 | 19.40 | 30.24 | 10.67 | 9 | yes |

## Passes (GPU median ms)

- **Island**: Objects 6.01, Post Processing 2.19, Planar Reflection 1.89, Sun shadows 1.86, Sky 1.06, Volumetric Fog 0.69, Light Shafts 0.34, Temporal AA 0.20
