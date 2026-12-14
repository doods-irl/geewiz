# Benchmarks 2026-12-14 15:38

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 18.39 | 50.67 | 24.82 | 61.70 | 12.28 | 251 | NO |

## Passes (GPU median ms)

- **Island**: Objects 9.03, Planar Reflection 3.16, Post Processing 2.35, Sun shadows 2.21, Sky 1.26, Volumetric Fog 0.71, Cloud reconstruction 0.26, Post Composite 0.06
