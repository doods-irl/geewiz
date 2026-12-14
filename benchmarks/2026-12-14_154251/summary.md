# Benchmarks 2026-12-14 15:42

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 28.56 | 50.17 | 38.24 | 61.20 | 12.80 | 1 | NO |

## Passes (GPU median ms)

- **Island**: Objects 14.17, Planar Reflection 3.16, Post Processing 2.95, Sun shadows 2.23, Sky 1.23, Volumetric Fog 0.71, Cloud reconstruction 0.29, Post Composite 0.06
