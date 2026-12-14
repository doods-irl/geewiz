# Benchmarks 2026-12-14 12:20

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 14.27 | 21.84 | 18.91 | 33.02 | 9.52 | 9 | yes |

## Passes (GPU median ms)

- **Island**: Objects 6.31, Planar Reflection 2.05, Sun shadows 1.88, Post Processing 1.85, Sky 0.83, Volumetric Fog 0.70, Post Composite 0.06, Cloud reconstruction 0.01
