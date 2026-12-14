# Benchmarks 2026-12-15 05:59

Commit fa0a6e5+changes, 2560x1440, 3 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 0.02 | 0.03 | 12.40 | 20.75 | 12.36 | 9 | yes |
| Cloud Presets | 0.02 | 0.02 | 4.49 | 10.95 | 4.46 | 64 | yes |
| Fog Demo | 0.02 | 0.02 | 2.01 | 5.19 | 2.00 | 8 | yes |

## Passes (GPU median ms)

- **Cloud Presets**: Underwater check 0.00, Gather 0.00, Local shadows 0.00, Reflections 0.00, Post settings 0.00, Sun shadows 0.00, Solids 0.00, Objects 0.00
- **Fog Demo**: Particles 0.00, Lighting 0.00, Objects 0.00, Underwater check 0.00, Gather 0.00, Sun shadows 0.00, Local shadows 0.00, Reflections 0.00
- **Island**: Underwater check 0.00, Local shadows 0.00, Gather 0.00, Particles 0.00, Post settings 0.00, Reflections 0.00, Probe coefficients 0.00, Lighting 0.00
