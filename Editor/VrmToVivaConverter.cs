using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

/// <summary>
/// Standalone UPM Editor utility under the VivaSDK menu to unpack a VRM character in the scene,
/// split its Body mesh by material into separate clothing GameObjects, convert UniGLTF/MToon
/// materials to lilToon, strip non-whitelisted VRM/third-party MonoBehaviours, and attach VivaDescriptor.
/// </summary>
public class VrmToVivaConverter : EditorWindow
{
    public GameObject targetCharacter;
    public bool splitBodyByMaterial = true;
    public bool convertMToonToLilToon = true;
    public bool addVivaDescriptorIfMissing = true;
    public bool removeEmptySecondaryObject = true;

    [MenuItem("VivaSDK/Prepare VRM for Viva")]
    public static void ShowWindow()
    {
        GetWindow<VrmToVivaConverter>("Prepare VRM for Viva");
    }

    private void OnEnable()
    {
        if (Selection.activeGameObject != null)
        {
            targetCharacter = Selection.activeGameObject;
        }
    }

    private void OnSelectionChange()
    {
        if (Selection.activeGameObject != null && targetCharacter == null)
        {
            targetCharacter = Selection.activeGameObject;
            Repaint();
        }
    }

    private void OnGUI()
    {
        GUILayout.Label("Prepare VRM Character for .viva Export", EditorStyles.boldLabel);
        EditorGUILayout.Space();

        EditorGUILayout.HelpBox(
            "1. Unpacks the VRM prefab instance.\n" +
            "2. Splits 'Body' by material into separate SkinnedMeshRenderers (Body, Tops, Bottoms, Shoes, etc.) while keeping 'Face' untouched for NEB.\n" +
            "3. Converts UniGLTF/MToon materials to lilToon.\n" +
            "4. Strips non-whitelisted VRM* / UniGLTF components.\n" +
            "5. Adds VivaDescriptor with HeadBone auto-assigned.",
            MessageType.Info
        );

        EditorGUILayout.Space();

        targetCharacter = (GameObject)EditorGUILayout.ObjectField("Character (Scene)", targetCharacter, typeof(GameObject), true);
        splitBodyByMaterial = EditorGUILayout.Toggle("Split Body by Material (Clothes)", splitBodyByMaterial);
        convertMToonToLilToon = EditorGUILayout.Toggle("Convert MToon → lilToon (Erin parity)", convertMToonToLilToon);
        addVivaDescriptorIfMissing = EditorGUILayout.Toggle("Add VivaDescriptor if missing", addVivaDescriptorIfMissing);
        removeEmptySecondaryObject = EditorGUILayout.Toggle("Remove empty 'secondary' child", removeEmptySecondaryObject);

        EditorGUILayout.Space();

        GUI.enabled = targetCharacter != null;
        if (GUILayout.Button("Prepare VRM for Viva"))
        {
            PrepareCharacter(targetCharacter);
        }
        if (GUILayout.Button("Convert MToon → lilToon Only"))
        {
            int converted = ConvertMToonMaterialsToLilToon(targetCharacter);
            Debug.Log($"[VivaSDK] Converted {converted} MToon/UniGLTF material(s) to lilToon on '{targetCharacter.name}'.");
        }
        GUI.enabled = true;

        EditorGUILayout.Space();
        if (GUILayout.Button("Open MagicaCloth2 Preview"))
        {
            VivaMagicaClothPreviewWindow.ShowWindow();
        }
    }

    private void PrepareCharacter(GameObject root)
    {
        if (root == null) return;

        if (EditorUtility.IsPersistent(root))
        {
            Debug.LogError("[VivaSDK] Please select or drag a character instance from the Scene Hierarchy, not a Project asset.");
            return;
        }

        Type descriptorType = Type.GetType("VivaDescriptor, Assembly-CSharp");
        Type sanitizerType = Type.GetType("VivaScriptSanitizer, Assembly-CSharp");
        MethodInfo isScriptAllowedMethod = sanitizerType?.GetMethod("IsScriptAllowed", BindingFlags.Public | BindingFlags.Static);
        MethodInfo validateAllMethod = sanitizerType?.GetMethod("ValidateAllScripts", BindingFlags.Public | BindingFlags.Static);

        Undo.IncrementCurrentGroup();
        Undo.SetCurrentGroupName("Prepare VRM for Viva");
        int undoGroup = Undo.GetCurrentGroup();

        // 1. Unpack prefab instance completely so components and hierarchy can be modified
        if (PrefabUtility.IsPartOfPrefabInstance(root))
        {
            PrefabUtility.UnpackPrefabInstance(root, PrefabUnpackMode.Completely, InteractionMode.UserAction);
            Debug.Log($"[VivaSDK] Unpacked prefab instance '{root.name}'.");
        }

        // 2. Split Body by material into separate SkinnedMeshRenderer objects (keeps Face untouched)
        int splitCount = 0;
        if (splitBodyByMaterial)
        {
            splitCount = SplitBodyMeshByMaterial(root);
        }

        // 2b. Convert VRM/MToon and UniGLTF materials to lilToon
        int convertedMats = 0;
        if (convertMToonToLilToon)
        {
            convertedMats = ConvertMToonMaterialsToLilToon(root);
        }

        // 3. Remove all non-whitelisted MonoBehaviours (e.g. VRM*, UniGLTF*, etc.)
        int removedCount = 0;
        var toRemove = new List<Component>();
        foreach (Component comp in root.GetComponentsInChildren<Component>(true))
        {
            if (comp == null) continue;

            Type type = comp.GetType();
            string asmName = type.Assembly.GetName().Name;
            if (asmName == "UnityEngine" || asmName == "UnityEditor")
                continue;

            if (!typeof(MonoBehaviour).IsAssignableFrom(type))
                continue;

            bool allowed = isScriptAllowedMethod != null
                ? (bool)isScriptAllowedMethod.Invoke(null, new object[] { type })
                : type.Name == "VivaDescriptor" || type.Name == "VivaPhysicsBone" || type.Name == "VivaCollider";

            if (!allowed)
            {
                toRemove.Add(comp);
            }
        }

        foreach (Component comp in toRemove)
        {
            if (comp != null)
            {
                Undo.DestroyObjectImmediate(comp);
                removedCount++;
            }
        }

        // 4. Optionally clean up empty 'secondary' child left behind by VRM spring bones
        if (removeEmptySecondaryObject)
        {
            Transform secondary = root.transform.Find("secondary");
            if (secondary != null && secondary.childCount == 0 && secondary.GetComponents<Component>().Length <= 1)
            {
                Undo.DestroyObjectImmediate(secondary.gameObject);
            }
        }

        // 5. Add VivaDescriptor if missing and auto-wire HeadBone from Humanoid Animator
        if (addVivaDescriptorIfMissing && descriptorType != null && root.GetComponent(descriptorType) == null)
        {
            Component descriptor = Undo.AddComponent(root, descriptorType);
            FieldInfo nameField = descriptorType.GetField("Name", BindingFlags.Public | BindingFlags.Instance);
            if (nameField != null) nameField.SetValue(descriptor, root.name);

            Animator animator = root.GetComponent<Animator>();
            if (animator != null && animator.isHuman)
            {
                FieldInfo headField = descriptorType.GetField("HeadBone", BindingFlags.Public | BindingFlags.Instance);
                if (headField != null) headField.SetValue(descriptor, animator.GetBoneTransform(HumanBodyBones.Head));
            }
        }

        Undo.CollapseUndoOperations(undoGroup);

        // 6. Verify with VivaScriptSanitizer if present
        bool valid = validateAllMethod == null || (bool)validateAllMethod.Invoke(null, new object[] { root });
        if (valid)
        {
            Debug.Log($"[VivaSDK] '{root.name}' is ready for .viva export! Split Body into {splitCount} part(s); converted {convertedMats} material(s) to lilToon; removed {removedCount} non-whitelisted component(s).");
        }
        else
        {
            Debug.LogWarning($"[VivaSDK] Removed {removedCount} component(s), but some non-whitelisted scripts still remain. Check Console.");
        }
    }

    private static int SplitBodyMeshByMaterial(GameObject root)
    {
        Transform bodyTransform = root.transform.Find("Body");
        if (bodyTransform == null) return 0;

        SkinnedMeshRenderer bodySmr = bodyTransform.GetComponent<SkinnedMeshRenderer>();
        if (bodySmr == null || bodySmr.sharedMesh == null) return 0;

        Mesh srcMesh = bodySmr.sharedMesh;
        if (srcMesh.subMeshCount <= 1) return 0;

        string srcPath = AssetDatabase.GetAssetPath(srcMesh);
        string outDir = !string.IsNullOrEmpty(srcPath)
            ? (Path.GetDirectoryName(srcPath)?.Replace("\\", "/") ?? "Assets")
            : "Assets";

        Vector3[] srcVerts = srcMesh.vertices;
        Vector3[] srcNorms = srcMesh.normals;
        Vector4[] srcTangs = srcMesh.tangents;
        Vector2[] srcUV = srcMesh.uv;
        Vector2[] srcUV2 = srcMesh.uv2;
        Color32[] srcColors = srcMesh.colors32;
        BoneWeight[] srcWeights = srcMesh.boneWeights;
        Matrix4x4[] srcBindposes = srcMesh.bindposes;

        bool hasNorms = srcNorms != null && srcNorms.Length == srcVerts.Length;
        bool hasTangs = srcTangs != null && srcTangs.Length == srcVerts.Length;
        bool hasUV = srcUV != null && srcUV.Length == srcVerts.Length;
        bool hasUV2 = srcUV2 != null && srcUV2.Length == srcVerts.Length;
        bool hasColors = srcColors != null && srcColors.Length == srcVerts.Length;
        bool hasWeights = srcWeights != null && srcWeights.Length == srcVerts.Length;

        Material[] srcMats = bodySmr.sharedMaterials;
        var usedNames = new HashSet<string>();
        string timestamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");

        int skinSubmeshIndex = -1;
        for (int s = 0; s < srcMesh.subMeshCount; s++)
        {
            Material mat = s < srcMats.Length ? srcMats[s] : null;
            if (mat != null && mat.name.ToUpperInvariant().Contains("_SKIN"))
            {
                skinSubmeshIndex = s;
                break;
            }
        }
        if (skinSubmeshIndex == -1) skinSubmeshIndex = 0;

        int createdParts = 0;
        for (int s = 0; s < srcMesh.subMeshCount; s++)
        {
            int[] tris = srcMesh.GetTriangles(s);
            if (tris == null || tris.Length == 0) continue;

            Material mat = s < srcMats.Length ? srcMats[s] : null;
            string baseName = CleanNameFromMaterial(mat != null ? mat.name : "", s);
            string partName = baseName;
            int suffix = 2;
            while (usedNames.Contains(partName))
            {
                partName = $"{baseName}_{suffix}";
                suffix++;
            }
            usedNames.Add(partName);

            var oldToNew = new Dictionary<int, int>();
            var newVerts = new List<Vector3>();
            var newNorms = hasNorms ? new List<Vector3>() : null;
            var newTangs = hasTangs ? new List<Vector4>() : null;
            var newUV = hasUV ? new List<Vector2>() : null;
            var newUV2 = hasUV2 ? new List<Vector2>() : null;
            var newColors = hasColors ? new List<Color32>() : null;
            var newWeights = hasWeights ? new List<BoneWeight>() : null;
            int[] newTris = new int[tris.Length];

            for (int t = 0; t < tris.Length; t++)
            {
                int oldIdx = tris[t];
                if (!oldToNew.TryGetValue(oldIdx, out int newIdx))
                {
                    newIdx = newVerts.Count;
                    oldToNew[oldIdx] = newIdx;

                    newVerts.Add(srcVerts[oldIdx]);
                    if (hasNorms) newNorms.Add(srcNorms[oldIdx]);
                    if (hasTangs) newTangs.Add(srcTangs[oldIdx]);
                    if (hasUV) newUV.Add(srcUV[oldIdx]);
                    if (hasUV2) newUV2.Add(srcUV2[oldIdx]);
                    if (hasColors) newColors.Add(srcColors[oldIdx]);
                    if (hasWeights) newWeights.Add(srcWeights[oldIdx]);
                }
                newTris[t] = newIdx;
            }

            Mesh partMesh = new Mesh
            {
                name = partName,
                indexFormat = srcMesh.indexFormat
            };
            partMesh.SetVertices(newVerts);
            if (hasNorms) partMesh.SetNormals(newNorms);
            if (hasTangs) partMesh.SetTangents(newTangs);
            if (hasUV) partMesh.SetUVs(0, newUV);
            if (hasUV2) partMesh.SetUVs(1, newUV2);
            if (hasColors) partMesh.SetColors(newColors);
            if (hasWeights) partMesh.boneWeights = newWeights.ToArray();
            partMesh.bindposes = srcBindposes;
            partMesh.SetTriangles(newTris, 0);
            partMesh.RecalculateBounds();

            string meshAssetPath = AssetDatabase.GenerateUniqueAssetPath($"{outDir}/{partName}_{timestamp}.asset");
            AssetDatabase.CreateAsset(partMesh, meshAssetPath);

            if (s == skinSubmeshIndex)
            {
                Undo.RecordObject(bodySmr, "Update Body Skin Submesh");
                bodySmr.sharedMesh = partMesh;
                bodySmr.sharedMaterials = mat != null ? new[] { mat } : Array.Empty<Material>();
            }
            else
            {
                GameObject partGo = new GameObject(partName);
                Undo.RegisterCreatedObjectUndo(partGo, "Create Split Clothing Part");
                partGo.transform.SetParent(root.transform, false);
                partGo.transform.localPosition = bodyTransform.localPosition;
                partGo.transform.localRotation = bodyTransform.localRotation;
                partGo.transform.localScale = bodyTransform.localScale;

                SkinnedMeshRenderer partSmr = partGo.AddComponent<SkinnedMeshRenderer>();
                partSmr.sharedMesh = partMesh;
                partSmr.sharedMaterials = mat != null ? new[] { mat } : Array.Empty<Material>();
                partSmr.bones = bodySmr.bones;
                partSmr.rootBone = bodySmr.rootBone;
                partSmr.updateWhenOffscreen = bodySmr.updateWhenOffscreen;
                partSmr.shadowCastingMode = bodySmr.shadowCastingMode;
                partSmr.receiveShadows = bodySmr.receiveShadows;
            }

            createdParts++;
        }

        AssetDatabase.SaveAssets();
        return createdParts;
    }

    private static string CleanNameFromMaterial(string matName, int fallbackIndex)
    {
        if (string.IsNullOrEmpty(matName)) return $"BodyPart_{fallbackIndex}";
        string cleaned = Regex.Replace(matName, @"\s*\(Instance\)\s*$", "").Trim();
        if (cleaned.ToUpperInvariant().Contains("_SKIN")) return "Body";

        Match m = Regex.Match(cleaned, @"_\d+_([A-Za-z0-9]+)_\d+_");
        if (m.Success) return m.Groups[1].Value;

        cleaned = Regex.Replace(cleaned, @"^[A-Za-z]\d+_\d+_\d+_", "");
        return string.IsNullOrEmpty(cleaned) ? $"BodyPart_{fallbackIndex}" : cleaned;
    }

    private static int ConvertMToonMaterialsToLilToon(GameObject root)
    {
        Shader lilOpaque = Shader.Find("lilToon");
        if (lilOpaque == null)
        {
            Debug.LogWarning("[VivaSDK] lilToon shader not found; skipping MToon conversion.");
            return 0;
        }
        Shader lilCutout = Shader.Find("Hidden/lilToonCutout") ?? lilOpaque;
        Shader lilTrans = Shader.Find("Hidden/lilToonTransparent") ?? lilOpaque;

        var processed = new HashSet<Material>();
        int count = 0;

        foreach (Renderer r in root.GetComponentsInChildren<Renderer>(true))
        {
            foreach (Material mat in r.sharedMaterials)
            {
                if (mat == null || processed.Contains(mat)) continue;
                processed.Add(mat);

                if (mat.shader == null) continue;
                string shaderName = mat.shader.name;
                if (!shaderName.Contains("MToon") && !shaderName.Contains("UniGLTF") && !shaderName.Contains("VRM")) continue;

                Texture mainTex = mat.HasProperty("_MainTex") ? mat.GetTexture("_MainTex") : null;
                Color color = mat.HasProperty("_Color") ? mat.GetColor("_Color") : Color.white;
                float cutoff = mat.HasProperty("_Cutoff") ? mat.GetFloat("_Cutoff") : 0.5f;
                int cullMode = mat.HasProperty("_CullMode") ? Mathf.RoundToInt(mat.GetFloat("_CullMode"))
                             : (mat.HasProperty("_Cull") ? Mathf.RoundToInt(mat.GetFloat("_Cull")) : 2);

                int blendMode = 0;
                if (mat.HasProperty("_BlendMode"))
                {
                    blendMode = Mathf.RoundToInt(mat.GetFloat("_BlendMode"));
                }
                else
                {
                    string renderType = mat.GetTag("RenderType", false, "");
                    if (renderType == "Transparent" || mat.renderQueue >= 2900) blendMode = 2;
                    else if (renderType == "TransparentCutout" || mat.renderQueue >= 2400) blendMode = 1;
                }

                Undo.RecordObject(mat, "Convert MToon to lilToon");
                mat.shaderKeywords = Array.Empty<string>();

                if (blendMode == 1)
                {
                    mat.shader = lilCutout;
                    mat.renderQueue = 2450;
                    mat.SetOverrideTag("RenderType", "TransparentCutout");
                    if (mat.HasProperty("_SrcBlend")) mat.SetInt("_SrcBlend", 1);
                    if (mat.HasProperty("_DstBlend")) mat.SetInt("_DstBlend", 0);
                    if (mat.HasProperty("_ZWrite")) mat.SetInt("_ZWrite", 1);
                }
                else if (blendMode >= 2)
                {
                    mat.shader = lilTrans;
                    mat.renderQueue = 3000;
                    mat.SetOverrideTag("RenderType", "Transparent");
                    if (mat.HasProperty("_SrcBlend")) mat.SetInt("_SrcBlend", 1);
                    if (mat.HasProperty("_DstBlend")) mat.SetInt("_DstBlend", 10);
                    if (mat.HasProperty("_SrcBlendAlpha")) mat.SetInt("_SrcBlendAlpha", 1);
                    if (mat.HasProperty("_DstBlendAlpha")) mat.SetInt("_DstBlendAlpha", 10);
                    if (mat.HasProperty("_ZWrite")) mat.SetInt("_ZWrite", 0);
                }
                else
                {
                    mat.shader = lilOpaque;
                    mat.renderQueue = 2000;
                    mat.SetOverrideTag("RenderType", "Opaque");
                    if (mat.HasProperty("_SrcBlend")) mat.SetInt("_SrcBlend", 1);
                    if (mat.HasProperty("_DstBlend")) mat.SetInt("_DstBlend", 0);
                    if (mat.HasProperty("_ZWrite")) mat.SetInt("_ZWrite", 1);
                }

                if (mainTex != null && mat.HasProperty("_MainTex")) mat.SetTexture("_MainTex", mainTex);
                if (mat.HasProperty("_Color")) mat.SetColor("_Color", color);
                if (mat.HasProperty("_Cutoff")) mat.SetFloat("_Cutoff", cutoff);
                if (mat.HasProperty("_AlphaCutoff")) mat.SetFloat("_AlphaCutoff", cutoff);
                if (mat.HasProperty("_Cull")) mat.SetFloat("_Cull", cullMode);
                if (mat.HasProperty("_TransparentMode")) mat.SetFloat("_TransparentMode", blendMode >= 2 ? 2f : (blendMode == 1 ? 1f : 0f));

                EditorUtility.SetDirty(mat);
                count++;
            }
        }

        if (count > 0) AssetDatabase.SaveAssets();
        return count;
    }
}
