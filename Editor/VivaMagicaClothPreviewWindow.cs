using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEngine;
using UnityEngine.Animations;
using UnityEngine.Playables;

/// <summary>
/// Editor utility that mirrors VivaCollider and VivaPhysicsBone components onto
/// MagicaCloth2 components in real time (Edit Mode and Play Mode) so creators can
/// test cloth physics, move the character in Scene view, play animations, and
/// tune collider gizmos before exporting to .viva.
///
/// Uses reflection so the package compiles cleanly even when MagicaCloth2 is not
/// installed (e.g., when Assets/Paid/ is gitignored).
/// </summary>
public class VivaMagicaClothPreviewWindow : EditorWindow
{
    public enum PreviewBackend
    {
        Auto,
        MagicaCloth2,
        FreeSpringBone
    }

    public GameObject targetCharacter;
    public PreviewBackend backend = PreviewBackend.Auto;
    public bool liveSync = true;
    public bool autoIncludeAllCollidersIfEmpty = false;
    public bool keepPlayModeTweaks = true;

    // Free SpringBone fan settings (used when MagicaCloth2 is not active)
    private GameObject _freeFanGo;
    private float _freeFanStrength = 8f;
    private float _freeFanTurbulence = 0.4f;
    private float _freeFanRadius = 3.0f;
    private bool _freeFanGlobal = false;

    [Serializable]
    private class ColliderSnapshot
    {
        public string relPath;
        public int indexOnGo;
        public int shapeType;
        public int direction;
        public float length;
        public float radius;
        public Vector3 center;
        public int segments;
    }

    [Serializable]
    private class PhysicsBoneSnapshot
    {
        public string relPath;
        public int indexOnGo;
        public int preset;
        public float gravity;
        public float damping;
        public float distanceCompression;
        public float stiffnessValue;
        public bool useStiffnessCurve;
        public float stiffnessCurveStart;
        public float stiffnessCurveEnd;
        public float velocityAttenuation;
        public bool useLimit;
        public float speedLimit;
    }

    [Serializable]
    private class PlayModeSnapshot
    {
        public string rootName;
        public List<ColliderSnapshot> colliders = new List<ColliderSnapshot>();
        public List<PhysicsBoneSnapshot> physicsBones = new List<PhysicsBoneSnapshot>();
    }

    private const string SnapshotSessionKey = "VivaMagicaClothPreview_PlayModeSnapshot";

    // Animation tester state
    public AnimationClip testAnimationClip;
    public float animationSpeed = 1.0f;
    public bool loopAnimation = true;

    private PlayableGraph _playableGraph;
    private AnimationClipPlayable _clipPlayable;
    private bool _isPlayingAnim;

    private double _lastSyncTime;
    private int _lastStateHash;
    private const double SyncIntervalSeconds = 0.15;

    // Cached MagicaCloth2 reflection types
    private static bool _typesLookedUp;
    private static Type _magicaClothType;
    private static Type _magicaSphereColliderType;
    private static Type _magicaCapsuleColliderType;
    private static Type _colliderComponentType;
    private static Type _magicaWindZoneType;

    private Component _activeFan;

    [MenuItem("VivaSDK/MagicaCloth2 Preview")]
    public static void ShowWindow()
    {
        GetWindow<VivaMagicaClothPreviewWindow>("MagicaCloth2 Preview");
    }

    private void OnEnable()
    {
        if (Selection.activeGameObject != null)
        {
            targetCharacter = Selection.activeGameObject;
        }

        EditorApplication.update += OnEditorUpdate;
        EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
    }

    private void OnDisable()
    {
        EditorApplication.update -= OnEditorUpdate;
        EditorApplication.playModeStateChanged -= OnPlayModeStateChanged;
        StopTestAnimation();
    }

    private void OnPlayModeStateChanged(PlayModeStateChange state)
    {
        if (state == PlayModeStateChange.ExitingPlayMode)
        {
            if (keepPlayModeTweaks && targetCharacter != null)
            {
                SavePlayModeSnapshot(targetCharacter);
            }
            StopTestAnimation();
            _lastStateHash = 0;
        }
        else if (state == PlayModeStateChange.EnteredPlayMode)
        {
            if (liveSync && targetCharacter != null)
            {
                SyncPreview(targetCharacter, forceRebuild: true);
            }
        }
        else if (state == PlayModeStateChange.EnteredEditMode)
        {
            if (keepPlayModeTweaks)
            {
                EditorApplication.delayCall += RestorePlayModeSnapshotIfAny;
            }
        }
        else if (state == PlayModeStateChange.ExitingEditMode)
        {
            StopTestAnimation();
            _lastStateHash = 0;
        }
    }

    private void OnSelectionChange()
    {
        if (Selection.activeGameObject != null && targetCharacter == null)
        {
            targetCharacter = Selection.activeGameObject;
            _lastStateHash = 0;
            Repaint();
        }
    }

    private void OnGUI()
    {
        GUILayout.Label("VivaSDK Physics Real-Time Preview", EditorStyles.boldLabel);
        EditorGUILayout.Space();

        bool hasMagica = EnsureMagicaTypes();
        PreviewBackend newBackend = (PreviewBackend)EditorGUILayout.EnumPopup("Physics Backend", backend);
        if (newBackend != backend)
        {
            backend = newBackend;
            if (Application.isPlaying && liveSync && targetCharacter != null)
            {
                SyncPreview(targetCharacter, forceRebuild: true);
            }
        }
        bool useMagica = ResolveUseMagica(hasMagica);

        if (backend == PreviewBackend.MagicaCloth2 && !hasMagica)
        {
            EditorGUILayout.HelpBox(
                "MagicaCloth2 was not detected in this project.\n" +
                "Import Magica Cloth 2 into Assets/Paid/ (gitignored), or switch Backend to Auto / FreeSpringBone.",
                MessageType.Warning);
        }
        else if (!useMagica)
        {
            EditorGUILayout.HelpBox(
                "Using Free Built-in SpringBone Preview (zero paid dependencies).\n" +
                "• Enter Play Mode, switch to Scene view, and move the character, play an animation, or spawn the Scene Fan.\n" +
                "• Adjust VivaCollider / VivaPhysicsBone gizmos & values; Keep Play-Mode Tweaks saves edits on exit.",
                MessageType.Info);
        }
        else
        {
            EditorGUILayout.HelpBox(
                "Using MagicaCloth2 Preview (mirrors VivaCollider & VivaPhysicsBone onto MagicaCloth2).\n" +
                "• Enter Play Mode, switch to Scene view, and move the character, play an animation, or spawn the Scene Fan.\n" +
                "• Preview components are stripped automatically on .viva export (or click Clear Preview).",
                MessageType.Info);
        }

        EditorGUILayout.Space();

        GameObject newTarget = (GameObject)EditorGUILayout.ObjectField("Character (Scene)", targetCharacter, typeof(GameObject), true);
        if (newTarget != targetCharacter)
        {
            targetCharacter = newTarget;
            _lastStateHash = 0;
        }

        liveSync = EditorGUILayout.Toggle("Live Sync (Auto-Update)", liveSync);
        autoIncludeAllCollidersIfEmpty = EditorGUILayout.Toggle(
            new GUIContent("Fallback: All Colliders", "If a VivaPhysicsBone has an empty colliders list, link all VivaColliders on the character."),
            autoIncludeAllCollidersIfEmpty);
        keepPlayModeTweaks = EditorGUILayout.Toggle(
            new GUIContent("Keep Play-Mode Tweaks", "Automatically saves VivaCollider & VivaPhysicsBone edits made in Play Mode and applies them when exiting Play Mode."),
            keepPlayModeTweaks);

        EditorGUILayout.Space();

        bool canSync = targetCharacter != null && (useMagica ? hasMagica : true);
        GUI.enabled = canSync;
        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button(useMagica ? "Sync MagicaCloth2 Now" : "Sync Free SpringBone Now"))
        {
            SyncPreview(targetCharacter, forceRebuild: true);
        }
        if (GUILayout.Button("Clear Preview Components"))
        {
            ClearAllPreviewComponents(targetCharacter);
        }
        EditorGUILayout.EndHorizontal();

        if (GUILayout.Button("Auto-Assign All VivaColliders to PhysicsBones"))
        {
            AssignAllCollidersToPhysicsBones(targetCharacter);
            if (liveSync && canSync)
            {
                SyncPreview(targetCharacter, forceRebuild: false);
            }
        }
        GUI.enabled = true;

        EditorGUILayout.Space();
        DrawAnimationTesterGUI();

        EditorGUILayout.Space();
        DrawFanTesterGUI(hasMagica);
    }

    private void DrawFanTesterGUI(bool hasMagica)
    {
        bool useMagica = ResolveUseMagica(hasMagica);
        GUILayout.Label("Scene Fan (Directional Wind)", EditorStyles.boldLabel);

        if (!useMagica)
        {
            DrawFreeFanGUI();
            return;
        }

        if (_magicaWindZoneType == null)
        {
            EditorGUILayout.HelpBox("Requires MagicaCloth2 (MagicaWindZone).", MessageType.None);
            return;
        }

        if (_activeFan == null)
        {
            GameObject existing = GameObject.Find("VivaPreviewFan");
            if (existing != null)
            {
                _activeFan = existing.GetComponent(_magicaWindZoneType);
            }
        }

        if (_activeFan == null)
        {
            if (GUILayout.Button("Spawn Movable Fan in Scene"))
            {
                SpawnOrSelectFan();
            }
            return;
        }

        bool removeClicked = false;
        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button("Select Fan in Scene"))
        {
            Selection.activeGameObject = _activeFan.gameObject;
            SceneView.FrameLastActiveSceneView();
        }
        if (GUILayout.Button("Remove Fan"))
        {
            removeClicked = true;
        }
        EditorGUILayout.EndHorizontal();

        if (removeClicked)
        {
            DestroySafe(_activeFan.gameObject);
            _activeFan = null;
            return;
        }

        // Live controls for MagicaWindZone
        EditorGUI.BeginChangeCheck();

        object modeVal = GetFieldOrProp(_activeFan, _magicaWindZoneType, "mode");
        if (modeVal is Enum modeEnum)
        {
            Enum newMode = EditorGUILayout.EnumPopup("Fan Mode", modeEnum);
            if (!Equals(newMode, modeEnum))
            {
                Undo.RecordObject(_activeFan, "Change Fan Mode");
                SetFieldOrProp(_activeFan, _magicaWindZoneType, "mode", newMode);
            }
        }

        float main = Convert.ToSingle(GetFieldOrProp(_activeFan, _magicaWindZoneType, "main") ?? 8f);
        float newMain = EditorGUILayout.Slider("Fan Strength (m/s)", main, 0f, 30f);
        if (!Mathf.Approximately(newMain, main))
        {
            Undo.RecordObject(_activeFan, "Change Fan Strength");
            SetFieldOrProp(_activeFan, _magicaWindZoneType, "main", newMain);
        }

        float turb = Convert.ToSingle(GetFieldOrProp(_activeFan, _magicaWindZoneType, "turbulence") ?? 0.4f);
        float newTurb = EditorGUILayout.Slider("Turbulence", turb, 0f, 1f);
        if (!Mathf.Approximately(newTurb, turb))
        {
            Undo.RecordObject(_activeFan, "Change Fan Turbulence");
            SetFieldOrProp(_activeFan, _magicaWindZoneType, "turbulence", newTurb);
        }

        string modeName = modeVal?.ToString() ?? "";
        if (modeName.Contains("Sphere"))
        {
            float radius = Convert.ToSingle(GetFieldOrProp(_activeFan, _magicaWindZoneType, "radius") ?? 1.5f);
            float newRadius = EditorGUILayout.Slider("Fan Radius", radius, 0.2f, 10f);
            if (!Mathf.Approximately(newRadius, radius))
            {
                Undo.RecordObject(_activeFan, "Change Fan Radius");
                SetFieldOrProp(_activeFan, _magicaWindZoneType, "radius", newRadius);
            }
        }
        else if (modeName.Contains("Box"))
        {
            Vector3 size = (Vector3)(GetFieldOrProp(_activeFan, _magicaWindZoneType, "size") ?? new Vector3(2f, 2f, 2f));
            Vector3 newSize = EditorGUILayout.Vector3Field("Fan Box Size", size);
            if (newSize != size)
            {
                Undo.RecordObject(_activeFan, "Change Fan Box Size");
                SetFieldOrProp(_activeFan, _magicaWindZoneType, "size", newSize);
            }
        }

        if (EditorGUI.EndChangeCheck())
        {
            EditorUtility.SetDirty(_activeFan);
        }
    }

    private void SpawnOrSelectFan()
    {
        GameObject fanGo = GameObject.Find("VivaPreviewFan");
        if (fanGo == null)
        {
            fanGo = new GameObject("VivaPreviewFan");
            Undo.RegisterCreatedObjectUndo(fanGo, "Create VivaPreviewFan");

            if (targetCharacter != null)
            {
                Vector3 charPos = targetCharacter.transform.position;
                Vector3 charFwd = targetCharacter.transform.forward;
                fanGo.transform.position = charPos + Vector3.up * 1.1f + charFwd * 1.2f;
                fanGo.transform.LookAt(charPos + Vector3.up * 1.1f);
            }
            else
            {
                fanGo.transform.position = new Vector3(0f, 1.1f, 1.2f);
                fanGo.transform.rotation = Quaternion.Euler(0f, 180f, 0f);
            }
        }

        _activeFan = fanGo.GetComponent(_magicaWindZoneType);
        if (_activeFan == null)
        {
            _activeFan = Undo.AddComponent(fanGo, _magicaWindZoneType);
            FieldInfo modeField = _magicaWindZoneType.GetField("mode", BindingFlags.Public | BindingFlags.Instance);
            if (modeField != null && modeField.FieldType.IsEnum)
            {
                try
                {
                    modeField.SetValue(_activeFan, Enum.Parse(modeField.FieldType, "SphereDirection", true));
                }
                catch { }
            }
            SetFieldOrProp(_activeFan, _magicaWindZoneType, "radius", 1.5f);
            SetFieldOrProp(_activeFan, _magicaWindZoneType, "size", new Vector3(2f, 2f, 2f));
            SetFieldOrProp(_activeFan, _magicaWindZoneType, "main", 8f);
            SetFieldOrProp(_activeFan, _magicaWindZoneType, "turbulence", 0.4f);
        }

        Selection.activeGameObject = fanGo;
    }

    private void DrawAnimationTesterGUI()
    {
        GUILayout.Label("Play Mode Animation Tester", EditorStyles.boldLabel);

        testAnimationClip = (AnimationClip)EditorGUILayout.ObjectField("Animation Clip", testAnimationClip, typeof(AnimationClip), false);
        animationSpeed = EditorGUILayout.Slider("Speed", animationSpeed, 0.1f, 2.5f);
        loopAnimation = EditorGUILayout.Toggle("Loop", loopAnimation);

        if (_isPlayingAnim && _clipPlayable.IsValid())
        {
            _clipPlayable.SetSpeed(animationSpeed);
        }

        if (!Application.isPlaying)
        {
            EditorGUILayout.HelpBox("Enter Play Mode to test animations with MagicaCloth2 physics.", MessageType.None);
            return;
        }

        GUI.enabled = targetCharacter != null && testAnimationClip != null;
        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button(_isPlayingAnim ? "Restart Animation" : "Play Animation"))
        {
            PlayTestAnimation();
        }
        GUI.enabled = _isPlayingAnim;
        if (GUILayout.Button("Stop Animation"))
        {
            StopTestAnimation();
        }
        GUI.enabled = true;
        EditorGUILayout.EndHorizontal();
    }

    private void OnEditorUpdate()
    {
        if (!liveSync || !Application.isPlaying || targetCharacter == null || EditorUtility.IsPersistent(targetCharacter))
            return;

        bool hasMagica = EnsureMagicaTypes();
        if (backend == PreviewBackend.MagicaCloth2 && !hasMagica)
            return;

        if (EditorApplication.timeSinceStartup - _lastSyncTime < SyncIntervalSeconds)
            return;

        _lastSyncTime = EditorApplication.timeSinceStartup;

        int currentHash = ComputeVivaPhysicsStateHash(targetCharacter);
        if (currentHash != _lastStateHash)
        {
            _lastStateHash = currentHash;
            SyncPreview(targetCharacter, forceRebuild: false);
        }

        // Loop animation manually if not marked as looping in import settings
        if (_isPlayingAnim && _playableGraph.IsValid() && _clipPlayable.IsValid() && testAnimationClip != null && loopAnimation)
        {
            double duration = testAnimationClip.length;
            if (duration > 0.001 && _clipPlayable.GetTime() >= duration)
            {
                _clipPlayable.SetTime(0);
            }
        }
    }

    private void PlayTestAnimation()
    {
        StopTestAnimation();

        if (targetCharacter == null || testAnimationClip == null) return;

        Animator animator = targetCharacter.GetComponentInChildren<Animator>();
        if (animator == null)
        {
            animator = targetCharacter.AddComponent<Animator>();
        }

        _playableGraph = PlayableGraph.Create("VivaMagicaAnimTest");
        _playableGraph.SetTimeUpdateMode(DirectorUpdateMode.GameTime);

        _clipPlayable = AnimationClipPlayable.Create(_playableGraph, testAnimationClip);
        _clipPlayable.SetSpeed(animationSpeed);
        _clipPlayable.SetApplyFootIK(false);

        var output = AnimationPlayableOutput.Create(_playableGraph, "Animation", animator);
        output.SetSourcePlayable(_clipPlayable);

        _playableGraph.Play();
        _isPlayingAnim = true;
    }

    private void StopTestAnimation()
    {
        _isPlayingAnim = false;
        if (_playableGraph.IsValid())
        {
            _playableGraph.Destroy();
        }
    }

    #region MagicaCloth2 Sync

    public void SyncMagicaCloth(GameObject root, bool forceRebuild)
    {
        if (root == null || !EnsureMagicaTypes()) return;

        // 1. Collect all VivaColliders on the character
        var vivaColliders = FindComponentsByTypeName(root, "VivaCollider");
        var colliderMap = new Dictionary<Component, Component>();

        foreach (Component vc in vivaColliders)
        {
            if (vc == null) continue;
            Component magicaCol = SyncSingleCollider(vc);
            if (magicaCol != null)
            {
                colliderMap[vc] = magicaCol;
            }
        }

        // 2. Collect all VivaPhysicsBones and mirror each to MagicaCloth
        var physicsBones = FindComponentsByTypeName(root, "VivaPhysicsBone");
        foreach (Component pb in physicsBones)
        {
            if (pb == null) continue;
            SyncSinglePhysicsBone(pb, colliderMap, vivaColliders, forceRebuild);
        }
    }

    private Component SyncSingleCollider(Component vivaCollider)
    {
        GameObject go = vivaCollider.gameObject;
        Type vcType = vivaCollider.GetType();

        object shapeVal = GetFieldOrProp(vivaCollider, vcType, "shapeType");
        bool isSphere = shapeVal != null && shapeVal.ToString() == "Sphere";

        string dirName = GetFieldOrProp(vivaCollider, vcType, "direction")?.ToString() ?? "Y";
        float length = Convert.ToSingle(GetFieldOrProp(vivaCollider, vcType, "length") ?? 0.2f);
        float radius = Convert.ToSingle(GetFieldOrProp(vivaCollider, vcType, "radius") ?? 0.04f);
        Vector3 center = (Vector3)(GetFieldOrProp(vivaCollider, vcType, "center") ?? Vector3.zero);

        Type desiredType = isSphere ? _magicaSphereColliderType : _magicaCapsuleColliderType;
        Type oppositeType = isSphere ? _magicaCapsuleColliderType : _magicaSphereColliderType;

        Component oppositeComp = go.GetComponent(oppositeType);
        if (oppositeComp != null)
        {
            DestroySafe(oppositeComp);
        }

        Component magicaCol = go.GetComponent(desiredType);
        if (magicaCol == null)
        {
            magicaCol = AddComponentSafe(go, desiredType);
        }

        // Set center
        SetFieldOrProp(magicaCol, desiredType, "center", center);

        if (isSphere)
        {
            // MagicaSphereCollider.SetSize(float radius)
            InvokeMethod(magicaCol, desiredType, "SetSize", new[] { typeof(float) }, new object[] { radius });
        }
        else
        {
            // MagicaCapsuleCollider.direction = Direction.X/Y/Z
            PropertyInfo dirProp = desiredType.GetProperty("direction", BindingFlags.Public | BindingFlags.Instance);
            FieldInfo dirField = desiredType.GetField("direction", BindingFlags.Public | BindingFlags.Instance);
            Type dirEnumType = dirProp?.PropertyType ?? dirField?.FieldType;
            if (dirEnumType != null && dirEnumType.IsEnum)
            {
                try
                {
                    object parsedDir = Enum.Parse(dirEnumType, dirName, true);
                    if (dirProp != null && dirProp.CanWrite) dirProp.SetValue(magicaCol, parsedDir);
                    else dirField?.SetValue(magicaCol, parsedDir);
                }
                catch { /* ignore invalid enum */ }
            }

            // MagicaCapsuleCollider.SetSize(float startRadius, float endRadius, float length)
            InvokeMethod(magicaCol, desiredType, "SetSize",
                new[] { typeof(float), typeof(float), typeof(float) },
                new object[] { radius, radius, length });
        }

        // Refresh collider parameters at runtime
        InvokeMethod(magicaCol, desiredType, "UpdateParameters", Type.EmptyTypes, null);

        return magicaCol;
    }

    private void SyncSinglePhysicsBone(
        Component pb,
        Dictionary<Component, Component> colliderMap,
        List<Component> allVivaColliders,
        bool forceRebuild)
    {
        GameObject go = pb.gameObject;
        Type pbType = pb.GetType();

        Component magicaCloth = go.GetComponent(_magicaClothType);
        if (magicaCloth == null)
        {
            magicaCloth = AddComponentSafe(go, _magicaClothType);
        }

        object sdata = GetFieldOrProp(magicaCloth, _magicaClothType, "SerializeData");
        if (sdata == null) return;
        Type sdataType = sdata.GetType();

        // 1. ClothType = BoneCloth
        FieldInfo clothTypeField = sdataType.GetField("clothType", BindingFlags.Public | BindingFlags.Instance);
        if (clothTypeField != null && clothTypeField.FieldType.IsEnum)
        {
            try
            {
                object boneClothEnum = Enum.Parse(clothTypeField.FieldType, "BoneCloth", true);
                clothTypeField.SetValue(sdata, boneClothEnum);
            }
            catch { }
        }

        // 2. RootBones
        bool rootsChanged = false;
        if (GetFieldOrProp(pb, pbType, "rootBones") is IList srcRoots &&
            GetFieldOrProp(sdata, sdataType, "rootBones") is IList dstRoots)
        {
            if (dstRoots.Count != srcRoots.Count)
            {
                rootsChanged = true;
            }
            else
            {
                for (int i = 0; i < srcRoots.Count; i++)
                {
                    if (!Equals(dstRoots[i], srcRoots[i]))
                    {
                        rootsChanged = true;
                        break;
                    }
                }
            }

            if (rootsChanged)
            {
                dstRoots.Clear();
                foreach (object t in srcRoots)
                {
                    if (t != null) dstRoots.Add(t);
                }
            }
        }

        // 3. Colliders (colliderCollisionConstraint.colliderList & mode)
        object colConstraint = GetFieldOrProp(sdata, sdataType, "colliderCollisionConstraint");
        if (colConstraint != null)
        {
            Type ccType = colConstraint.GetType();
            if (GetFieldOrProp(colConstraint, ccType, "colliderList") is IList dstColliders)
            {
                dstColliders.Clear();

                IList srcColliders = GetFieldOrProp(pb, pbType, "colliders") as IList;
                bool useFallback = (srcColliders == null || srcColliders.Count == 0) && autoIncludeAllCollidersIfEmpty;
                IEnumerable source = useFallback ? (IEnumerable)allVivaColliders : srcColliders;

                if (source != null)
                {
                    foreach (object vcObj in source)
                    {
                        if (vcObj is Component vc && colliderMap.TryGetValue(vc, out Component magicaCol) && magicaCol != null)
                        {
                            if (!dstColliders.Contains(magicaCol))
                            {
                                dstColliders.Add(magicaCol);
                            }
                        }
                    }
                }

                // Ensure collision mode is enabled (Point) when colliders are present
                FieldInfo modeField = ccType.GetField("mode", BindingFlags.Public | BindingFlags.Instance);
                if (modeField != null && modeField.FieldType.IsEnum)
                {
                    string modeName = dstColliders.Count > 0 ? "Point" : "None";
                    try
                    {
                        modeField.SetValue(colConstraint, Enum.Parse(modeField.FieldType, modeName, true));
                    }
                    catch { }
                }
            }
        }

        // 4. Physics parameters
        float gravity = Convert.ToSingle(GetFieldOrProp(pb, pbType, "gravity") ?? 2f);
        float damping = Convert.ToSingle(GetFieldOrProp(pb, pbType, "damping") ?? 0.05f);
        float distanceCompression = Convert.ToSingle(GetFieldOrProp(pb, pbType, "distanceCompression") ?? 0.5f);
        float stiffnessValue = Convert.ToSingle(GetFieldOrProp(pb, pbType, "stiffnessValue") ?? 0.15f);
        bool useStiffnessCurve = Convert.ToBoolean(GetFieldOrProp(pb, pbType, "useStiffnessCurve") ?? true);
        float stiffnessStart = Convert.ToSingle(GetFieldOrProp(pb, pbType, "stiffnessCurveStart") ?? 1f);
        float stiffnessEnd = Convert.ToSingle(GetFieldOrProp(pb, pbType, "stiffnessCurveEnd") ?? 0.15f);
        float velocityAttenuation = Convert.ToSingle(GetFieldOrProp(pb, pbType, "velocityAttenuation") ?? 0.6f);
        bool useLimit = Convert.ToBoolean(GetFieldOrProp(pb, pbType, "useLimit") ?? true);
        float speedLimit = Convert.ToSingle(GetFieldOrProp(pb, pbType, "speedLimit") ?? 3f);

        SetFieldOrProp(sdata, sdataType, "gravity", gravity);
        SetCurveOrFloat(sdata, sdataType, "damping", damping);

        object tetherConstraint = GetFieldOrProp(sdata, sdataType, "tetherConstraint");
        if (tetherConstraint != null)
        {
            SetFieldOrProp(tetherConstraint, tetherConstraint.GetType(), "distanceCompression", distanceCompression);
        }

        object inertiaConstraint = GetFieldOrProp(sdata, sdataType, "inertiaConstraint");
        if (inertiaConstraint != null)
        {
            object psl = GetFieldOrProp(inertiaConstraint, inertiaConstraint.GetType(), "particleSpeedLimit");
            if (psl != null)
            {
                MethodInfo setLimit = psl.GetType().GetMethod("SetValue", new[] { typeof(bool), typeof(float) });
                setLimit?.Invoke(psl, new object[] { useLimit, speedLimit });
            }
        }

        object angleConstraint = GetFieldOrProp(sdata, sdataType, "angleRestorationConstraint");
        if (angleConstraint != null)
        {
            Type acType = angleConstraint.GetType();
            object stiffnessObj = GetFieldOrProp(angleConstraint, acType, "stiffness");
            if (stiffnessObj != null)
            {
                MethodInfo setStiffness4 = stiffnessObj.GetType().GetMethod("SetValue",
                    new[] { typeof(float), typeof(float), typeof(float), typeof(bool) });
                if (setStiffness4 != null)
                {
                    setStiffness4.Invoke(stiffnessObj, new object[] { stiffnessValue, stiffnessStart, stiffnessEnd, useStiffnessCurve });
                }
                else
                {
                    SetCurveOrFloat(angleConstraint, acType, "stiffness", stiffnessValue);
                }
            }

            SetFieldOrProp(angleConstraint, acType, "velocityAttenuation", velocityAttenuation);
        }

        // 5. Build or notify MagicaCloth2
        if (Application.isPlaying)
        {
            object isValidObj = InvokeMethodWithReturn(magicaCloth, _magicaClothType, "IsValid", Type.EmptyTypes, null);
            bool isBuilt = isValidObj is bool b && b;
            if (!isBuilt)
            {
                InvokeMethod(magicaCloth, _magicaClothType, "BuildAndRun", Type.EmptyTypes, null);
            }
            else
            {
                InvokeMethod(magicaCloth, _magicaClothType, "SetParameterChange", Type.EmptyTypes, null);
            }
        }
        else
        {
            EditorUtility.SetDirty(magicaCloth);
        }
    }

    public static void ClearMagicaComponents(GameObject root)
    {
        if (root == null || !EnsureMagicaTypes()) return;

        int removed = 0;
        var cloths = new List<Component>();
        var colliders = new List<Component>();
        foreach (Component comp in root.GetComponentsInChildren<Component>(true))
        {
            if (comp == null) continue;
            Type t = comp.GetType();
            if (t == _magicaClothType)
                cloths.Add(comp);
            else if (t == _magicaSphereColliderType || t == _magicaCapsuleColliderType)
                colliders.Add(comp);
        }

        // Destroy MagicaCloth components before colliders so OnDestroy doesn't reference missing colliders
        foreach (Component comp in cloths)
        {
            DestroySafe(comp);
            removed++;
        }
        foreach (Component comp in colliders)
        {
            DestroySafe(comp);
            removed++;
        }

        if (removed > 0)
            Debug.Log($"[VivaSDK] Cleared {removed} MagicaCloth2 preview component(s) from '{root.name}'.");
    }

    private static void AssignAllCollidersToPhysicsBones(GameObject root)
    {
        if (root == null) return;
        var colliders = FindComponentsByTypeName(root, "VivaCollider");
        var physicsBones = FindComponentsByTypeName(root, "VivaPhysicsBone");

        foreach (Component pb in physicsBones)
        {
            if (GetFieldOrProp(pb, pb.GetType(), "colliders") is IList list)
            {
                Undo.RecordObject(pb, "Assign All VivaColliders");
                list.Clear();
                foreach (Component vc in colliders)
                {
                    list.Add(vc);
                }
                EditorUtility.SetDirty(pb);
            }
        }
        Debug.Log($"[VivaSDK] Assigned {colliders.Count} VivaCollider(s) to {physicsBones.Count} VivaPhysicsBone(s).");
    }

    #endregion

    #region Helpers

    private static bool EnsureMagicaTypes()
    {
        if (_typesLookedUp && _magicaClothType != null) return true;
        _typesLookedUp = true;

        foreach (Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            _magicaClothType ??= asm.GetType("MagicaCloth2.MagicaCloth");
            _magicaSphereColliderType ??= asm.GetType("MagicaCloth2.MagicaSphereCollider");
            _magicaCapsuleColliderType ??= asm.GetType("MagicaCloth2.MagicaCapsuleCollider");
            _colliderComponentType ??= asm.GetType("MagicaCloth2.ColliderComponent");
            _magicaWindZoneType ??= asm.GetType("MagicaCloth2.MagicaWindZone");
        }

        return _magicaClothType != null &&
               _magicaSphereColliderType != null &&
               _magicaCapsuleColliderType != null;
    }

    private static List<Component> FindComponentsByTypeName(GameObject root, string typeName)
    {
        var result = new List<Component>();
        foreach (Component comp in root.GetComponentsInChildren<Component>(true))
        {
            if (comp != null && comp.GetType().Name == typeName)
            {
                result.Add(comp);
            }
        }
        return result;
    }

    private static int ComputeVivaPhysicsStateHash(GameObject root)
    {
        unchecked
        {
            int hash = 17;
            foreach (Component comp in root.GetComponentsInChildren<Component>(true))
            {
                if (comp == null) continue;
                Type t = comp.GetType();
                if (t.Name == "VivaCollider")
                {
                    hash = hash * 31 + comp.GetInstanceID();
                    hash = hash * 31 + (GetFieldOrProp(comp, t, "shapeType")?.GetHashCode() ?? 0);
                    hash = hash * 31 + (GetFieldOrProp(comp, t, "direction")?.GetHashCode() ?? 0);
                    hash = hash * 31 + (GetFieldOrProp(comp, t, "length")?.GetHashCode() ?? 0);
                    hash = hash * 31 + (GetFieldOrProp(comp, t, "radius")?.GetHashCode() ?? 0);
                    hash = hash * 31 + (GetFieldOrProp(comp, t, "center")?.GetHashCode() ?? 0);
                }
                else if (t.Name == "VivaPhysicsBone")
                {
                    hash = hash * 31 + comp.GetInstanceID();
                    hash = hash * 31 + (GetFieldOrProp(comp, t, "gravity")?.GetHashCode() ?? 0);
                    hash = hash * 31 + (GetFieldOrProp(comp, t, "damping")?.GetHashCode() ?? 0);
                    hash = hash * 31 + (GetFieldOrProp(comp, t, "distanceCompression")?.GetHashCode() ?? 0);
                    hash = hash * 31 + (GetFieldOrProp(comp, t, "stiffnessValue")?.GetHashCode() ?? 0);
                    hash = hash * 31 + (GetFieldOrProp(comp, t, "useStiffnessCurve")?.GetHashCode() ?? 0);
                    hash = hash * 31 + (GetFieldOrProp(comp, t, "stiffnessCurveStart")?.GetHashCode() ?? 0);
                    hash = hash * 31 + (GetFieldOrProp(comp, t, "stiffnessCurveEnd")?.GetHashCode() ?? 0);
                    hash = hash * 31 + (GetFieldOrProp(comp, t, "velocityAttenuation")?.GetHashCode() ?? 0);
                    hash = hash * 31 + (GetFieldOrProp(comp, t, "useLimit")?.GetHashCode() ?? 0);
                    hash = hash * 31 + (GetFieldOrProp(comp, t, "speedLimit")?.GetHashCode() ?? 0);

                    if (GetFieldOrProp(comp, t, "rootBones") is IList roots)
                    {
                        hash = hash * 31 + roots.Count;
                        foreach (object r in roots) hash = hash * 31 + (r?.GetHashCode() ?? 0);
                    }
                    if (GetFieldOrProp(comp, t, "colliders") is IList cols)
                    {
                        hash = hash * 31 + cols.Count;
                        foreach (object c in cols) hash = hash * 31 + (c?.GetHashCode() ?? 0);
                    }
                }
            }
            return hash;
        }
    }

    private static object GetFieldOrProp(object target, Type type, string name)
    {
        FieldInfo f = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (f != null) return f.GetValue(target);
        PropertyInfo p = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (p != null && p.CanRead) return p.GetValue(target);
        return null;
    }

    private static void SetFieldOrProp(object target, Type type, string name, object value)
    {
        FieldInfo f = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (f != null && f.FieldType.IsAssignableFrom(value.GetType()))
        {
            f.SetValue(target, value);
            return;
        }
        PropertyInfo p = type.GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (p != null && p.CanWrite && p.PropertyType.IsAssignableFrom(value.GetType()))
        {
            p.SetValue(target, value);
        }
    }

    private static void SetCurveOrFloat(object target, Type type, string name, float value)
    {
        object member = GetFieldOrProp(target, type, name);
        if (member == null) return;
        Type mType = member.GetType();
        MethodInfo setVal = mType.GetMethod("SetValue", new[] { typeof(float) });
        if (setVal != null)
        {
            setVal.Invoke(member, new object[] { value });
        }
    }

    private static void SetCurveOrFloat(object target, Type type, string name, float startVal, float endVal)
    {
        object member = GetFieldOrProp(target, type, name);
        if (member == null) return;
        Type mType = member.GetType();
        MethodInfo setVal2 = mType.GetMethod("SetValue", new[] { typeof(float), typeof(float) });
        if (setVal2 != null)
        {
            setVal2.Invoke(member, new object[] { startVal, endVal });
            return;
        }
        SetCurveOrFloat(target, type, name, startVal);
    }

    private static void InvokeMethod(object target, Type type, string methodName, Type[] paramTypes, object[] args)
    {
        MethodInfo m = type.GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance, null, paramTypes ?? Type.EmptyTypes, null);
        m?.Invoke(target, args);
    }

    private static object InvokeMethodWithReturn(object target, Type type, string methodName, Type[] paramTypes, object[] args)
    {
        MethodInfo m = type.GetMethod(methodName, BindingFlags.Public | BindingFlags.Instance, null, paramTypes ?? Type.EmptyTypes, null);
        return m?.Invoke(target, args);
    }

    private static Component AddComponentSafe(GameObject go, Type type)
    {
        return Application.isPlaying ? go.AddComponent(type) : Undo.AddComponent(go, type);
    }

    private static T AddComponentSafe<T>(GameObject go) where T : Component
    {
        return Application.isPlaying ? go.AddComponent<T>() : Undo.AddComponent<T>(go);
    }

    private static void DestroySafe(UnityEngine.Object obj)
    {
        if (obj == null) return;
        if (Application.isPlaying)
            DestroyImmediate(obj);
        else
            Undo.DestroyObjectImmediate(obj);
    }

    #region Play-Mode Snapshot Save & Restore

    private void SavePlayModeSnapshot(GameObject root)
    {
        var snap = new PlayModeSnapshot { rootName = root.name };

        var colCounts = new Dictionary<GameObject, int>();
        foreach (Component vc in FindComponentsByTypeName(root, "VivaCollider"))
        {
            colCounts.TryGetValue(vc.gameObject, out int idx);
            colCounts[vc.gameObject] = idx + 1;

            Type t = vc.GetType();
            snap.colliders.Add(new ColliderSnapshot
            {
                relPath = GetRelativePath(root.transform, vc.transform),
                indexOnGo = idx,
                shapeType = Convert.ToInt32(GetFieldOrProp(vc, t, "shapeType") ?? 1),
                direction = Convert.ToInt32(GetFieldOrProp(vc, t, "direction") ?? 1),
                length = Convert.ToSingle(GetFieldOrProp(vc, t, "length") ?? 0.2f),
                radius = Convert.ToSingle(GetFieldOrProp(vc, t, "radius") ?? 0.04f),
                center = (Vector3)(GetFieldOrProp(vc, t, "center") ?? Vector3.zero),
                segments = Convert.ToInt32(GetFieldOrProp(vc, t, "segments") ?? 8),
            });
        }

        var pbCounts = new Dictionary<GameObject, int>();
        foreach (Component pb in FindComponentsByTypeName(root, "VivaPhysicsBone"))
        {
            pbCounts.TryGetValue(pb.gameObject, out int idx);
            pbCounts[pb.gameObject] = idx + 1;

            Type t = pb.GetType();
            snap.physicsBones.Add(new PhysicsBoneSnapshot
            {
                relPath = GetRelativePath(root.transform, pb.transform),
                indexOnGo = idx,
                preset = Convert.ToInt32(GetFieldOrProp(pb, t, "preset") ?? 2),
                gravity = Convert.ToSingle(GetFieldOrProp(pb, t, "gravity") ?? 2f),
                damping = Convert.ToSingle(GetFieldOrProp(pb, t, "damping") ?? 0.05f),
                distanceCompression = Convert.ToSingle(GetFieldOrProp(pb, t, "distanceCompression") ?? 0.5f),
                stiffnessValue = Convert.ToSingle(GetFieldOrProp(pb, t, "stiffnessValue") ?? 0.15f),
                useStiffnessCurve = Convert.ToBoolean(GetFieldOrProp(pb, t, "useStiffnessCurve") ?? true),
                stiffnessCurveStart = Convert.ToSingle(GetFieldOrProp(pb, t, "stiffnessCurveStart") ?? 1f),
                stiffnessCurveEnd = Convert.ToSingle(GetFieldOrProp(pb, t, "stiffnessCurveEnd") ?? 0.15f),
                velocityAttenuation = Convert.ToSingle(GetFieldOrProp(pb, t, "velocityAttenuation") ?? 0.6f),
                useLimit = Convert.ToBoolean(GetFieldOrProp(pb, t, "useLimit") ?? true),
                speedLimit = Convert.ToSingle(GetFieldOrProp(pb, t, "speedLimit") ?? 3f),
            });
        }

        SessionState.SetString(SnapshotSessionKey, JsonUtility.ToJson(snap));
    }

    private void RestorePlayModeSnapshotIfAny()
    {
        string json = SessionState.GetString(SnapshotSessionKey, "");
        if (string.IsNullOrEmpty(json)) return;
        SessionState.EraseString(SnapshotSessionKey);

        PlayModeSnapshot snap = JsonUtility.FromJson<PlayModeSnapshot>(json);
        if (snap == null) return;

        GameObject root = targetCharacter != null ? targetCharacter : GameObject.Find(snap.rootName);
        if (root == null) return;

        int restored = 0;

        foreach (ColliderSnapshot cs in snap.colliders)
        {
            Transform tr = string.IsNullOrEmpty(cs.relPath) ? root.transform : root.transform.Find(cs.relPath);
            if (tr == null) continue;

            var cols = FindComponentsByTypeName(tr.gameObject, "VivaCollider", includeChildren: false);
            if (cs.indexOnGo < 0 || cs.indexOnGo >= cols.Count) continue;

            Component vc = cols[cs.indexOnGo];
            Type t = vc.GetType();
            Undo.RecordObject(vc, "Keep Play-Mode Collider Tweaks");
            SetEnumOrIntField(vc, t, "shapeType", cs.shapeType);
            SetEnumOrIntField(vc, t, "direction", cs.direction);
            SetFieldOrProp(vc, t, "length", cs.length);
            SetFieldOrProp(vc, t, "radius", cs.radius);
            SetFieldOrProp(vc, t, "center", cs.center);
            SetFieldOrProp(vc, t, "segments", cs.segments);
            EditorUtility.SetDirty(vc);
            restored++;
        }

        foreach (PhysicsBoneSnapshot ps in snap.physicsBones)
        {
            Transform tr = string.IsNullOrEmpty(ps.relPath) ? root.transform : root.transform.Find(ps.relPath);
            if (tr == null) continue;

            var pbs = FindComponentsByTypeName(tr.gameObject, "VivaPhysicsBone", includeChildren: false);
            if (ps.indexOnGo < 0 || ps.indexOnGo >= pbs.Count) continue;

            Component pb = pbs[ps.indexOnGo];
            Type t = pb.GetType();
            Undo.RecordObject(pb, "Keep Play-Mode PhysicsBone Tweaks");
            SetEnumOrIntField(pb, t, "preset", ps.preset);
            SetFieldOrProp(pb, t, "gravity", ps.gravity);
            SetFieldOrProp(pb, t, "damping", ps.damping);
            SetFieldOrProp(pb, t, "distanceCompression", ps.distanceCompression);
            SetFieldOrProp(pb, t, "stiffnessValue", ps.stiffnessValue);
            SetFieldOrProp(pb, t, "useStiffnessCurve", ps.useStiffnessCurve);
            SetFieldOrProp(pb, t, "stiffnessCurveStart", ps.stiffnessCurveStart);
            SetFieldOrProp(pb, t, "stiffnessCurveEnd", ps.stiffnessCurveEnd);
            SetFieldOrProp(pb, t, "velocityAttenuation", ps.velocityAttenuation);
            SetFieldOrProp(pb, t, "useLimit", ps.useLimit);
            SetFieldOrProp(pb, t, "speedLimit", ps.speedLimit);
            EditorUtility.SetDirty(pb);
            restored++;
        }

        if (restored > 0)
        {
            Debug.Log($"[VivaSDK] Kept Play-Mode tweaks for {restored} component(s) on '{root.name}'.");
        }
    }

    private bool ResolveUseMagica(bool hasMagica)
    {
        return backend switch
        {
            PreviewBackend.MagicaCloth2 => hasMagica,
            PreviewBackend.FreeSpringBone => false,
            _ => hasMagica
        };
    }

    private void SyncPreview(GameObject root, bool forceRebuild)
    {
        bool hasMagica = EnsureMagicaTypes();
        if (ResolveUseMagica(hasMagica))
        {
            ClearFreeSpringBoneComponents(root);
            SyncMagicaCloth(root, forceRebuild);
        }
        else
        {
            if (hasMagica) ClearMagicaComponents(root);
            SyncFreeSpringBones(root, forceRebuild);
        }
    }

    private void SyncFreeSpringBones(GameObject root, bool forceRebuild)
    {
        if (root == null) return;

        var physicsBones = FindComponentsByTypeName(root, "VivaPhysicsBone");
        foreach (Component pb in physicsBones)
        {
            if (pb == null) continue;
            VivaSpringBonePreview preview = pb.gameObject.GetComponent<VivaSpringBonePreview>();
            bool added = false;
            if (preview == null)
            {
                preview = AddComponentSafe<VivaSpringBonePreview>(pb.gameObject);
                added = true;
            }

            preview.sourcePhysicsBone = pb;
            preview.autoIncludeAllCollidersIfEmpty = autoIncludeAllCollidersIfEmpty;
            ApplyFreeFanToPreview(preview);

            if (Application.isPlaying)
            {
                if (added || forceRebuild)
                    preview.RebuildChains();
                else
                    preview.RefreshColliders();
            }
        }
    }

    private void DrawFreeFanGUI()
    {
        if (_freeFanGo == null)
        {
            _freeFanGo = GameObject.Find("VivaPreviewFan");
            if (_freeFanGo != null)
            {
                PushFreeFanSettingsToAll();
            }
        }

        if (_freeFanGo == null)
        {
            if (GUILayout.Button("Spawn Movable Fan in Scene"))
            {
                _freeFanGo = CreateFanGameObject();
                PushFreeFanSettingsToAll();
                Selection.activeGameObject = _freeFanGo;
            }
            return;
        }

        bool removeClicked = false;
        EditorGUILayout.BeginHorizontal();
        if (GUILayout.Button("Select Fan in Scene"))
        {
            Selection.activeGameObject = _freeFanGo;
            SceneView.FrameLastActiveSceneView();
        }
        if (GUILayout.Button("Remove Fan"))
        {
            removeClicked = true;
        }
        EditorGUILayout.EndHorizontal();

        if (removeClicked)
        {
            DestroySafe(_freeFanGo);
            _freeFanGo = null;
            PushFreeFanSettingsToAll();
            return;
        }

        EditorGUI.BeginChangeCheck();
        _freeFanGlobal = EditorGUILayout.Toggle("Global Wind", _freeFanGlobal);
        _freeFanStrength = EditorGUILayout.Slider("Fan Strength (m/s)", _freeFanStrength, 0f, 30f);
        _freeFanTurbulence = EditorGUILayout.Slider("Turbulence", _freeFanTurbulence, 0f, 1f);
        if (!_freeFanGlobal)
            _freeFanRadius = EditorGUILayout.Slider("Fan Radius", _freeFanRadius, 0.2f, 10f);

        if (EditorGUI.EndChangeCheck())
        {
            PushFreeFanSettingsToAll();
        }
    }

    private GameObject CreateFanGameObject()
    {
        GameObject fanGo = GameObject.Find("VivaPreviewFan");
        if (fanGo == null)
        {
            fanGo = new GameObject("VivaPreviewFan");
            Undo.RegisterCreatedObjectUndo(fanGo, "Create VivaPreviewFan");
            if (targetCharacter != null)
            {
                Vector3 charPos = targetCharacter.transform.position;
                Vector3 charFwd = targetCharacter.transform.forward;
                fanGo.transform.position = charPos + Vector3.up * 1.1f + charFwd * 1.2f;
                fanGo.transform.LookAt(charPos + Vector3.up * 1.1f);
            }
            else
            {
                fanGo.transform.position = new Vector3(0f, 1.1f, 1.2f);
                fanGo.transform.rotation = Quaternion.Euler(0f, 180f, 0f);
            }
        }
        return fanGo;
    }

    private void PushFreeFanSettingsToAll()
    {
        if (targetCharacter == null) return;
        foreach (VivaSpringBonePreview p in targetCharacter.GetComponentsInChildren<VivaSpringBonePreview>(true))
        {
            ApplyFreeFanToPreview(p);
        }
    }

    private void ApplyFreeFanToPreview(VivaSpringBonePreview preview)
    {
        if (preview == null) return;
        if (_freeFanGo == null)
            _freeFanGo = GameObject.Find("VivaPreviewFan");
        preview.fanTransform = _freeFanGo != null ? _freeFanGo.transform : null;
        preview.fanStrength = _freeFanStrength;
        preview.fanTurbulence = _freeFanTurbulence;
        preview.fanRadius = _freeFanRadius;
        preview.fanGlobal = _freeFanGlobal;
    }

    private static void ClearFreeSpringBoneComponents(GameObject root)
    {
        if (root == null) return;
        foreach (VivaSpringBonePreview p in root.GetComponentsInChildren<VivaSpringBonePreview>(true))
        {
            DestroySafe(p);
        }
    }

    private static void ClearAllPreviewComponents(GameObject root)
    {
        ClearFreeSpringBoneComponents(root);
        ClearMagicaComponents(root);
    }

    private static List<Component> FindComponentsByTypeName(GameObject root, string typeName, bool includeChildren)
    {
        var result = new List<Component>();
        Component[] comps = includeChildren ? root.GetComponentsInChildren<Component>(true) : root.GetComponents<Component>();
        foreach (Component comp in comps)
        {
            if (comp != null && comp.GetType().Name == typeName)
            {
                result.Add(comp);
            }
        }
        return result;
    }

    private static string GetRelativePath(Transform root, Transform target)
    {
        if (target == root) return "";
        var parts = new List<string>();
        Transform cur = target;
        while (cur != null && cur != root)
        {
            parts.Insert(0, cur.name);
            cur = cur.parent;
        }
        return string.Join("/", parts);
    }

    private static void SetEnumOrIntField(object target, Type type, string name, int value)
    {
        FieldInfo f = type.GetField(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);
        if (f == null) return;
        if (f.FieldType.IsEnum)
            f.SetValue(target, Enum.ToObject(f.FieldType, value));
        else if (f.FieldType == typeof(int))
            f.SetValue(target, value);
    }

    #endregion

    #endregion
}
