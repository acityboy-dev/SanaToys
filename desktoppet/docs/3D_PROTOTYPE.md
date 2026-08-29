# 3D Prototype Status

> Status: **REJECTED FOR PRODUCTION**. The generated asset is retained only as
> an experiment and proportion blockout. It must not become the desktop pet's
> shipping character model.

This experiment preserves the current 2D desktop pet and builds a separate,
reproducible 3D blockout from the supplied turnaround.

## Proven path

1. Hunyuan3D 2.1 shape generation runs on the local RX 9070 through ROCm when
   `mc_algo=mc` is used and MIOpen's writable cache paths are configured.
2. Blender 4.5 LTS imports, decimates, rigs, weights, animates, and exports the
   generated mesh without third-party add-ons.
3. The exported GLB contains a 26-bone armature and a silent 48-frame breathing
   loop. Vertex influences are clamped to four for common realtime runtimes.

## Quality gate

- The upright turnaround gives a substantially better silhouette than the
  original leaning illustration.
- The generated geometry is useful as a proportion, clothing, and hairstyle
  blockout.
- Planar front/side/back projection is only a rigging preview. It looks coherent
  from the front, but seams and mismatched details are visible at projection
  boundaries. It is not a production UV texture.
- The generated face has no production-ready mouth interior, eyelids, eye
  spheres, or facial blendshapes.
- The hair is fused into broad geometry instead of authored strands/cards, and
  the silhouette does not hold up under close inspection.
- The side and back views expose planar-projection seams and inconsistent
  garment/skin details. Re-tuning UV thresholds cannot solve that structural
  problem.

The prototype therefore fails the face, hair, topology, texture-continuity, and
close-up quality gates even though its armature and animation are technically
valid.

## Production recommendation

Use a clean VRM/VRoid-style humanoid as the production base for face topology,
expressions, body rig, and spring-bone hair. Match the supplied turnaround with
VRoid sliders and custom textures, then use the Hunyuan mesh beside it as a
proportion and garment reference. Do not attempt to directly replace the VRoid
body with this generated GLB; it would retain the topology and facial-rig
problems that the VRoid base is intended to solve.

The alternative is a conventional Blender retopology, UV, texture-paint, and
facial-shape-key pass. That offers more fidelity but is substantially more manual.

## Reproduction

Run `tools/Prepare3DPrototype.py` with Blender in background mode. Then run
`tools/ValidateRiggedGlb.py` against the exported GLB in a clean Blender process.
Generated models, previews, and reports live under `artifacts/3d/turnaround` and
are intentionally excluded from source control.
