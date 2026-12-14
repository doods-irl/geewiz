# Benchmarks 2026-12-14 16:16

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| ZTemp NoProbes | 13.17 | 18.99 | 17.68 | 33.23 | 10.94 | 9 | yes |

## Passes (GPU median ms)

- **ZTemp NoProbes**: Objects 5.27, Post Processing 2.20, Sun shadows 1.87, Planar Reflection 1.72, Sky 1.08, Volumetric Fog 0.70, Light Shafts 0.34, Temporal AA 0.20
