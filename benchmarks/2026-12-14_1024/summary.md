# Benchmarks 2026-12-14 10:25

Commit fa0a6e5+changes, 2560x1440, 1 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Lighting Lab | 1.51 | 5.93 | 2.53 | 7.79 | 0.62 | 8 | yes |

## Passes (GPU median ms)

- **Lighting Lab**: Objects 0.70, Local shadows 0.38, Reflection Probe 0.26, Post Processing 0.24, Sky 0.08, Post Composite 0.05, Reflections 0.00, Post settings 0.00
