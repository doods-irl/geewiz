# Benchmarks 2026-12-14 15:45

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 17.09 | 28.83 | 23.05 | 113.16 | 11.96 | 47 | yes |

## Passes (GPU median ms)

- **Island**: Objects 8.38, Planar Reflection 2.23, Sun shadows 2.07, Post Processing 1.99, Sky 1.15, Volumetric Fog 0.71, Post Composite 0.06, Cloud reconstruction 0.01
