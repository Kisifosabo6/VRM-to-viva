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
5. *(Optional)* Test your `VivaPhysicsBone` and `VivaCollider` setup in real time using **VivaSDK → MagicaCloth2 Preview** (see [Physics Preview Mode](#physics-preview-mode-vivaphysicsbone--vivacollider) below).
6. Export via **VivaSDK → Character Exporter**.

## Physics Preview Mode (`VivaPhysicsBone` & `VivaCollider`)

`VivaPhysicsBone` and `VivaCollider` only draw gizmos in Edit Mode. **VivaSDK → MagicaCloth2 Preview** lets you test them live in Play Mode before exporting to `.viva`:

1. **Choose a Physics Backend:**
   - **Auto** *(default)* — Uses **MagicaCloth2** if it is imported in your project (e.g., in `Assets/Paid/`), or falls back to the **Free Built-in SpringBone** (`VivaSpringBonePreview`) with zero paid dependencies.
   - **MagicaCloth2** — Mirrors `VivaCollider` and `VivaPhysicsBone` onto `MagicaCloth` (`BoneCloth`) and `MagicaSphereCollider` / `MagicaCapsuleCollider`.
   - **FreeSpringBone** — Uses the built-in 90 Hz PBD SpringBone simulator.
2. **Enter Play Mode & Test in Scene View:**
   - Open **VivaSDK → MagicaCloth2 Preview**, assign your **Character (Scene)**, and press **Play**.
   - With **Live Sync (Auto-Update)** enabled, preview components are attached automatically when Play Mode starts and updated whenever you tweak `VivaCollider` or `VivaPhysicsBone` values. You can also click **Sync Now** manually or **Clear Preview Components** to remove them.
   - Switch back to the **Scene** tab and drag or rotate the character with the Move/Rotate tool to watch hair, skirts, tails, and ears react and collide against your `VivaCollider`s.
   - Use **Auto-Assign All VivaColliders to PhysicsBones** (or toggle **Fallback: All Colliders**) if your `VivaPhysicsBone.colliders` lists aren't populated yet.
3. **Add & Move a Scene Fan (Directional Wind):**
   - Click **Spawn Movable Fan in Scene** to create a `VivaPreviewFan` object aimed at your character.
   - Move and rotate `VivaPreviewFan` in the **Scene** view to blow hair and clothing from any angle, and adjust **Fan Strength (m/s)**, **Turbulence**, and **Fan Radius / Mode** in the preview window.
   - Click **Select Fan in Scene** to refocus it or **Remove Fan** when finished.
4. **Test Animations:**
   - In Play Mode, drop any `AnimationClip` into the **Play Mode Animation Tester**, adjust **Speed** / **Loop**, and click **Play Animation** to check for clipping during motion.
5. **Keep Your Play-Mode Tweaks:**
   - Keep **Keep Play-Mode Tweaks** checked while adjusting `VivaCollider` gizmos (`radius`, `length`, `center`, `direction`) and `VivaPhysicsBone` settings in Play Mode—your edits are automatically saved and re-applied when you exit Play Mode, while Edit Mode stays clean for **VivaSDK → Character Exporter** (`Ctrl+Z` undo supported).

## Alternative Workflow (With Blender Edits)

If you want to do custom mesh, outfit, or accessory modifications in **Blender** after adding NEB blendshapes:

1. Import the **VRM 0.0** into Unity and apply **NEB 2.0** to `Face` first (while the vertex count still matches VRoid's `4,709` vertices).
2. Take the model into **Blender** for your custom edits (e.g., via Unity's FBX Exporter or VRM export).
3. Export back from Blender as **`.fbx`** with **Apply Modifiers unchecked** (so the `Face` shape keys are preserved).
4. Re-import the `.fbx` into Unity with **Rig: Humanoid**, **Import Blend Shapes: ON**, and **Mesh Compression: Off** (using `lilToon` materials).
5. Add `VivaDescriptor`, `VivaPhysicsBone`, and `VivaCollider` (or run **VivaSDK → Prepare VRM for Viva** if any `UniGLTF`/`MToon` materials or VRM scripts remain), then export via **VivaSDK → Character Exporter**.
