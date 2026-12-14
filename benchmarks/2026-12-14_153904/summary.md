# Benchmarks 2026-12-14 15:39

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 19.61 | 52.04 | 26.98 | 63.77 | 12.07 | 166 | NO |

## Passes (GPU median ms)

- **Island**: Objects 9.25, Planar Reflection 3.03, Post Processing 2.49, Sun shadows 2.25, Sky 1.39, Volumetric Fog 0.71, Cloud reconstruction 0.29, Post Composite 0.06
