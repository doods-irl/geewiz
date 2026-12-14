# Benchmarks 2026-12-15 01:38

Commit fa0a6e5+changes, 2560x1440, 3 scene(s). GPU times are the whole scene's rendering on the graphics card; frame times include waiting for it.

| Scene | GPU median | GPU p95 | Frame median | Frame p99 | CPU median | Hitches | Clean |
|---|---|---|---|---|---|---|---|
| Island | 0.02 | 0.03 | 12.43 | 23.95 | 12.33 | 9 | yes |
| Fog Demo | 0.02 | 0.02 | 2.10 | 5.15 | 2.08 | 8 | yes |
| Cloud Presets | 0.02 | 0.02 | 5.11 | 17.88 | 5.08 | 79 | yes |

## Passes (GPU median ms)

- **Cloud Presets**: Solids 0.00, Objects 0.00, Sky 0.00, Reflections 0.00, Sun shadows 0.00, Lighting 0.00, Local shadows 0.00, Gather 0.00
- **Fog Demo**: Sky 0.00, Underwater check 0.00, Local shadows 0.00, Solids 0.00, Objects 0.00, Particles 0.00, Gather 0.00, Reflections 0.00
- **Island**: Particles 0.00, Post settings 0.00, Reflections 0.00, Sky 0.00, Objects 0.00, Solids 0.00, Probe sun bounce 0.00, Sun shadows 0.00
