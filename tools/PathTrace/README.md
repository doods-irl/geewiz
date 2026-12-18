# Rust lighting experiment

A standalone reference for Geewiz's Mesh Light Studio. The C# exporter loads the scene through Geewiz.Runtime and writes world-space triangles. The Rust executable traces them on the CPU. Neither tool changes the scene or hooks the game loop.

Run from the repository root with .NET 10 and a recent stable Rust compiler. No Cargo dependencies. Choose a fresh output directory on each run.

```sh
out=$(mktemp -d)
dotnet run -c Release --project tools/PathTrace -- "samples/SampleProject/Assets/Scenes/Mesh Light Studio.scene" "$out/scene.bin"
rustc --edition 2021 -O -C target-cpu=native tools/PathTrace/trace.rs -o "$out/trace"
"$out/trace" "$out/scene.bin" "$out/studio" 640 128
rustc --edition 2021 -O --test tools/PathTrace/trace.rs -o "$out/test"
"$out/test"
echo "$out"
```

The last arguments are width and samples per pixel. Try 320 and 8 for a fast check. Output is 16:9 PPM. ImageMagick can convert the files to PNG.

- **direct** includes visible emitters and paths from the camera through one surface to a light, including glossy reflections.
- **full** includes additional surface interactions up to six scattering events. Compare the plinth fronts and the lower halves of the metal spheres.
- **-preview** variants use a two-pass spatial filter guided by position, normal, material and radiance. Fine highlights and silhouettes can soften. Use the raw pair for measurements.

Both images use the same jittered primary rays, seed per pixel, fixed exposure and tone curve. The tracer uses a median-split triangle BVH, power-weighted triangle selection, uniform area samples, diffuse and GGX reflection sampling, multiple importance sampling and Russian roulette. Printed raw mean luminance is in relative linear units before tone mapping. Timing covers input, BVH and sampling, excluding preview filtering, output and the C# export.

## Limits

The first active camera and built-in MeshRenderer shapes are used. Mesh lights emit from both sides. The exporter treats numeric RGB values as linear and uses constant metallic and smoothness values. Imported models are rejected. Textures, shader graphs, other light types, sky, post effects, animation and camera clipping are omitted. This is an approximation for comparing transport, with no claim of exact Vulkan material or photometric parity.

The private GPT1 snapshot contains little-endian float32 values. After the four magic bytes come position, forward, right, up and vertical FOV in degrees. Each triangle contains three position/normal pairs, RGB reflectance, RGB emission, metallic and smoothness. Use trusted local snapshots only.

## Hillside hybrid preview

Run the benchmark to generate a Hillside project, or use an existing benchmark directory. Use a scratch copy of its Assets folder. The capture writes fixed filenames inside the scratch directory. From the repository root, with the trace executable built above, run

```sh
export GEEWIZ_TRACE_ROOT="$(mktemp -d)"
cp -r "$HILLSIDE_PROJECT/Assets" "$GEEWIZ_TRACE_ROOT/"
dotnet test tests/Geewiz.Editor.Tests -c Release --no-restore --filter FullyQualifiedName~HillsideTraceCapture
"$out/trace" --hillside "$GEEWIZ_TRACE_ROOT" 128
```

The opt-in test captures the saved trail camera at 3200 × 1800 and seven supporting views. Mode 42 packs range in RG and solar visibility in B. Rust projects the samples into a camera-relative grid with 10.5 cm cells, traces cosine-weighted diffuse paths through occupied cells and filters the irradiance before applying surface colour. A local gradient approximates sky radiance. Direct light uses the scene sun and Vulkan visibility. Vulkan also supplies leaf transmission. The hybrid fades to the original frame over 29–42 m. Thin leaves can merge in one cell, hidden surfaces can be missing, and the diffuse model omits glossy indirect reflections.

The hybrid and without-bounce PPMs isolate the contribution of surface bounces at fixed exposure. Both include traced skylight. The bounce PPM shows that contribution alone with 15× linear gain. The original Vulkan buffer is 0-0.rgba. The Vulkan and hybrid tone mapping differ. Downsample all outputs to 1600 × 900 for antialiasing.
