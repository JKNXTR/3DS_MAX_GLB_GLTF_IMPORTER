# JK glTF 2.0 Importer for 3ds Max (2022+)

A full-featured **glTF 2.0 (`.glb` / `.gltf`)** importer plugin for **Autodesk 3ds Max 2022 and newer**, designed with an FBX/Blender-style import dialog and automatic installation.

## Features

- **Native Menu Integration**: Automatically adds **File → Import → glTF 2.0 (GLB/GLTF)...** and registers `JK_glTF_Importer` via Autodesk `ApplicationPlugins`.
- **Blender-Style Import Dialog**: Clean dark-themed WPF UI with file metadata summary, presets (*Blender-Like*, *Static Mesh Only*, *Rigged Character & Animation*), and persistent user settings.
- **Geometry & Coordinate Conversion**:
  - Y-up (glTF) to Z-up (3ds Max) conversion and automatic unit scaling (meters to 3ds Max System Units) or manual scale factor.
  - Explicit normals, Auto-Smooth, multiple UV channels (`TEXCOORD_0..N`), vertex colors (`COLOR_0`), vertex welding, shared mesh instancing, and `EXT_mesh_gpu_instancing`.
  - Sparse accessors and `KHR_mesh_quantization` support (plus `KHR_draco_mesh_compression` detection warning).
- **Materials & Embedded Textures**:
  - Supports **Autodesk Physical Material**, **3ds Max `glTFMaterial` (2023+)**, **Chaos Corona (`CoronaPhysicalMtl` / `CoronaMtl`)**, and **Standard** materials.
  - Automatically extracts embedded GLB/data-URI textures (including WebP-to-PNG conversion via WIC), splits `metallicRoughnessTexture` into separate Roughness (G) and Metalness (B) maps, and applies `KHR_texture_transform`, normal maps, emission, clearcoat, transmission, IOR, double-sided, and alpha cutout/blend.
- **Rigging, Morph Targets & Animation**:
  - Imports skinning hierarchies (Bones / Dummy helpers) with `Skin` modifier vertex weights.
  - Imports blend shapes via `Morpher` modifier.
  - Imports TRS and morph-weight animations (`LINEAR`, `STEP`, `CUBICSPLINE`) with clip selection, custom FPS, and timeline range adjustment.
- **Cameras, Lights & Custom Properties**:
  - Perspective/Orthographic cameras, `KHR_lights_punctual` (Directional, Point, Spot), and glTF `extras` as Node User Properties.

## Installation

1. Close 3ds Max.
2. Run `Install_JK_glTF_Importer.bat` (auto-detects installed 3ds Max 2022+ versions and installs to `ApplicationPlugins`).
3. Launch 3ds Max and open **File → Import → glTF 2.0 (GLB/GLTF)...**.
