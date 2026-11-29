# VivaSDK VRM Prep

An Editor add-on for **OpenViva.VivaSDK** that prepares VRoid **VRM 0.0** characters for `.viva` export:

- Unpacks the VRM prefab instance in the Scene
- Splits `Body` by material into separate `SkinnedMeshRenderer` objects (`Body`, `Tops`, `Bottoms`, `Shoes`, etc.) while keeping `Face` untouched
- Converts `UniGLTF` / `VRM/MToon` materials to `lilToon`
- Strips non-whitelisted `VRM*` / `UniGLTF` scripts
- Attaches `VivaDescriptor` with `HeadBone` auto-assigned

## Installation

1. Open **Window → Package Manager** in your `OpenViva.VivaSDK` Unity project.
2. Click **`+` → Add package from git URL...** and install **UniVRM (VRM 0.0)**:
   - `https://github.com/vrm-c/UniVRM.git?path=/Packages/UniGLTF#v0.131.4`
   - `https://github.com/vrm-c/UniVRM.git?path=/Packages/VRM#v0.131.4`
3. Add this package via **Add package from git URL...** using this repository's `.git` URL:
   - `https://github.com/Kisifosabo6/VRM-to-viva.git`
4. *(Optional, for 52 ARKit facial blendshapes)* Download **NEB Lite** from [ReForge Mode on Ko-fi](https://ko-fi.com/s/ad2b08fa67) and import **`VRM0 - NEB Lite v2.0.0f .unitypackage`** (rather than the `1.2.2`, `2.0a-beta`, or `AddOn_BlendShapeClipMaker` packages) into your project.

## Usage

1. Export from **VRoid Studio** as **VRM 0.0** with:
   - **Reduce Polygons → Delete Transparent Meshes:** Unchecked
   - **Reduce Polygons → Face:** `0`
   - **Reduce Materials → Materials:** `Default`
2. Drop the `.vrm` into `Assets/` and drag the prefab into your Scene.
3. *(Optional)* Open **ReForge Mode → NEB 2.0**, check **Use Reference Model**, select your character's `Face`, and click **Copy Blendshapes**.
4. Open **VivaSDK → Prepare VRM for Viva**, assign your character, and click **Prepare VRM for Viva**.
5. Export via **VivaSDK → Character Exporter**.
