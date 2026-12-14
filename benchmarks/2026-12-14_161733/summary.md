# Benchmarks 2026-12-14 16:17

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| ZTemp NoLamps | 13.03 | 17.92 | 17.31 | 34.12 | 10.40 | 8 | yes |

## Passes (GPU median ms)

- **ZTemp NoLamps**: Objects 4.91, Post Processing 2.08, Sun shadows 1.95, Planar Reflection 1.67, Sky 1.06, Volumetric Fog 0.54, Light Shafts 0.34, Temporal AA 0.20
