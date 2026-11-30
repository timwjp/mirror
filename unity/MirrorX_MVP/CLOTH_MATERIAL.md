# Polo cloth material A/B

This change targets the Built-in Render Pipeline in Unity 2022.3. It does not
change body tracking, fit, yaw limits, sleeve animation, or depth calibration.

## Usage

Select `polo_rigged` and find `Polo Skeleton Driver 3D > Appearance`:

- `Force White Material`: keep enabled for the white Polo.
- `Use Pbr Material`: enabled = B (new Standard BRDF); disabled = A (original shader).
  Changing this in Play mode updates the material without changing the pose.
- `Garment Smoothness`: start at 0.28; lower values give broader highlights.
- `Cloth Normal Map`: optional tangent-space map, import as **Normal map**.
- `Cloth Roughness Map`: optional grayscale roughness in the red channel;
  disable **sRGB** in its import settings. White is rough, black is smooth.
  With a map assigned it replaces the scalar smoothness (`1 - roughness`).
- `Weave Strength`: small procedural normal detail, default 0.035. Set to zero
  to disable. Derivative filtering fades the pattern at distance to reduce moire.
- `Weave Repeat`: repeats per mesh UV, NOT physically calibrated threads/metre.
  Check actual model UV scale and visible seams before increasing detail.

No third-party textures were downloaded. Procedural weave is a baseline, not a
scanned fabric. No Blender asset edits or baking were performed. Runtime materials
do not overwrite imported materials and are restored/released when disabled.

The new shader is in Resources so runtime Shader.Find survives player stripping.
The legacy shader remains unchanged for editor A/B comparison.

## Lighting and limitations

The new material uses Unity Standard lighting, scene ambient/probes, and zero
emission. `Garment Emission` is legacy-only and intentionally ignored by PBR.
No exposure, lights, project color space, or reflection probes are overwritten.
If it is dark, inspect scene lighting; do not compensate with emissive white.
This material is not a dedicated woven-fibre BRDF or cloth physics simulation.
It preserves transparent compositing and the existing approximate sensor/arm
mask. It does not add a new shadow caster or solve transparent sorting, metric
per-pixel depth, RGB-depth synchronization, or original-clothes removal.

## Reproducible acceptance

Batch entry point `MirrorXClothMaterialVerification.Run` renders the actual FBX
with synthetic tracking and writes A/B PNGs plus verification.txt under
`Logs/ClothMaterialVerification`. It checks shader compilation, UV/tangents,
unchanged fit, missing-person hiding, synthetic depth and foreground masks,
and restoration of original materials. It uses an unsaved isolated test scene.

For human acceptance, compare A and B in the live preview with the same
resolution, lighting, occlusion settings and standing position. Inspect collar,
cuffs, seams, hand crossings and distant texture shimmer. Measure GPU frame
time with Unity Profiler on the target machine; <=2 ms added GPU time at
1280x720 is a target, not an achieved benchmark. Keep A available if B fails.
