# Mesh Light Studio

Open `Assets/Scenes/Mesh Light Studio.scene` in SampleProject and look through Studio Camera. Exposure is fixed. The three bays use a warm panel, a neutral globe and a cool cylindrical tube. Each has the same matte porcelain and polished metal spheres. The colours and surface intensities differ on purpose. Set the same colour and intensity in each bay to compare the effect of emitter area.

## What to check

- **Panel** — Rotate the quad about X. The matte ball should fade smoothly at the edge of the light without a second bright band underneath. The polished ball should show a wide highlight.
- **Globe** — Resize the sphere at fixed intensity. A larger surface should brighten the surrounding wall and broaden the reflection.
- **Tube** — Stretch the cylinder along its local Y axis. Look for one continuous light on the wall and a long highlight. Change the shape to Capsule to compare rounded ends.
- **Materials** — In the Light inspector, turn off **Glowing Mesh** to see the renderer’s material while keeping the light active. This setting changes the visible surface only.
- **Indirect light** — Disable the **Baked lamp bounce** object when isolating direct lighting. After moving lights or geometry, enable it and use **Bake Again** on its Light Probe Grid to refresh the saved bounce. The supplied grid uses 0.5 m spacing, 256 rays per probe and two bounces.

## Renderer limits

Static models and spline meshes use up to four regions weighted by triangle area. Translation and rotation reuse the cached samples. Changing mesh version or scale rebuilds them. Very thin or disconnected details may still merge. Animated models use their bounding box. A light still uses a single local shadow map when shadows are enabled, so it cannot capture visibility from every point on the surface. The existing GI baker uses its own approximation for lamp bounce.

The original Lighting Lab scene includes an imported model for a separate check of the area approximation.
