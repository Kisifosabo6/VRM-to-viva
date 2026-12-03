using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using UnityEngine;

/// <summary>
/// Free, zero-dependency PBD (Position Based Dynamics) SpringBone preview simulator
/// for VivaPhysicsBone & VivaCollider. Runs at a fixed 90 Hz substep (matching MagicaCloth2)
/// with PBD angle restoration, aerodynamic wind drag, and segment-vs-collider pushout.
/// </summary>
[DisallowMultipleComponent]
[DefaultExecutionOrder(11000)]
public class VivaSpringBonePreview : MonoBehaviour
{
    public Component sourcePhysicsBone;
    public bool autoIncludeAllCollidersIfEmpty;

    [Header("Runtime Wind / Fan")]
    public Transform fanTransform;
    public float fanStrength = 0f;
    public float fanTurbulence = 0.4f;
    public float fanRadius = 3.0f;
    public bool fanGlobal = false;

    [Header("Debug Status (Read-Only)")]
    [SerializeField] private int activeBoneNodes;
    [SerializeField] private int activeColliders;

    private class SpringNode
    {
        public Transform bone;
        public Transform child;
        public float boneLength;
        public Quaternion restLocalRotation;
        public Vector3 restLocalDirection;
        public Vector3 currTipPos;
        public Vector3 prevTipPos;
        public float stiffness;
        public float depthT;
    }

    private readonly List<SpringNode> _nodes = new List<SpringNode>();
    private readonly List<Component> _vivaColliders = new List<Component>();
    private bool _initialized;
    private float _accumulator;

    private const float FixedStep = 1f / 90f;
    private const int MaxSubSteps = 4;

    // Cached reflection members for VivaPhysicsBone & VivaCollider (zero hard dependency on Assembly-CSharp)
    private static FieldInfo _pbRootBones;
    private static FieldInfo _pbColliders;
    private static FieldInfo _pbGravity;
    private static FieldInfo _pbDamping;
    private static FieldInfo _pbStiffness;
    private static FieldInfo _pbUseStiffnessCurve;
    private static FieldInfo _pbStiffnessStart;
    private static FieldInfo _pbStiffnessEnd;
    private static FieldInfo _pbVelocityAttenuation;
    private static FieldInfo _pbUseLimit;
    private static FieldInfo _pbSpeedLimit;
    private static bool _pbCached;

    private static FieldInfo _vcShapeType;
    private static FieldInfo _vcDirection;
    private static FieldInfo _vcLength;
    private static FieldInfo _vcRadius;
    private static FieldInfo _vcCenter;
    private static bool _vcCached;

    private void Start()
    {
        RebuildChains();
    }

    public void RebuildChains()
    {
        _nodes.Clear();
        _vivaColliders.Clear();
        _initialized = false;
        _accumulator = 0f;

        if (sourcePhysicsBone == null) return;
        CachePhysicsBoneReflection(sourcePhysicsBone.GetType());

        IList roots = _pbRootBones?.GetValue(sourcePhysicsBone) as IList;
        if (roots == null) return;

        bool useCurve = _pbUseStiffnessCurve != null && (bool)_pbUseStiffnessCurve.GetValue(sourcePhysicsBone);
        float stiffVal = _pbStiffness != null ? Convert.ToSingle(_pbStiffness.GetValue(sourcePhysicsBone)) : 0.2f;
        float stiffStart = _pbStiffnessStart != null ? Convert.ToSingle(_pbStiffnessStart.GetValue(sourcePhysicsBone)) : 1f;
        float stiffEnd = _pbStiffnessEnd != null ? Convert.ToSingle(_pbStiffnessEnd.GetValue(sourcePhysicsBone)) : 0.2f;

        foreach (object rootObj in roots)
        {
            if (rootObj is Transform root && root != null)
            {
                int maxDepth = GetMaxDepth(root);
                BuildChainRecursive(root, 0, Mathf.Max(1, maxDepth), useCurve, stiffVal, stiffStart, stiffEnd);
            }
        }

        RefreshColliders();
        activeBoneNodes = _nodes.Count;
        activeColliders = _vivaColliders.Count;
        _initialized = true;
        Debug.Log($"[VivaSpringBonePreview] Built {activeBoneNodes} bone node(s) and {activeColliders} collider(s) on '{name}'.");
    }

    public void RefreshColliders()
    {
        _vivaColliders.Clear();
        if (sourcePhysicsBone == null) return;
        CachePhysicsBoneReflection(sourcePhysicsBone.GetType());

        if (_pbColliders?.GetValue(sourcePhysicsBone) is IList cols && cols.Count > 0)
        {
            foreach (object c in cols)
            {
                if (c is Component comp && comp != null)
                {
                    CacheColliderReflection(comp.GetType());
                    _vivaColliders.Add(comp);
                }
            }
        }
        else if (autoIncludeAllCollidersIfEmpty)
        {
            Transform root = transform.root;
            foreach (Component comp in root.GetComponentsInChildren<Component>(true))
            {
                if (comp != null && comp.GetType().Name == "VivaCollider")
                {
                    CacheColliderReflection(comp.GetType());
                    _vivaColliders.Add(comp);
                }
            }
        }
    }

    private int GetMaxDepth(Transform t)
    {
        int max = 0;
        for (int i = 0; i < t.childCount; i++)
        {
            max = Mathf.Max(max, 1 + GetMaxDepth(t.GetChild(i)));
        }
        return max;
    }

    private void BuildChainRecursive(Transform bone, int depth, int maxDepth, bool useCurve, float stiffVal, float stiffStart, float stiffEnd)
    {
        if (bone.childCount == 0) return;

        Transform child = bone.GetChild(0);
        float len = Vector3.Distance(bone.position, child.position);
        if (len > 0.0001f)
        {
            float t = (float)depth / maxDepth;
            float nodeStiff = useCurve ? Mathf.Lerp(stiffStart, stiffEnd, t) : stiffVal;

            _nodes.Add(new SpringNode
            {
                bone = bone,
                child = child,
                boneLength = len,
                restLocalRotation = bone.localRotation,
                restLocalDirection = bone.InverseTransformDirection((child.position - bone.position).normalized),
                currTipPos = child.position,
                prevTipPos = child.position,
                stiffness = Mathf.Clamp01(nodeStiff),
                depthT = t
            });
        }

        for (int i = 0; i < bone.childCount; i++)
        {
            BuildChainRecursive(bone.GetChild(i), depth + 1, maxDepth, useCurve, stiffVal, stiffStart, stiffEnd);
        }
    }

    private void LateUpdate()
    {
        if (!_initialized || sourcePhysicsBone == null || _nodes.Count == 0) return;

        _accumulator += Mathf.Min(Time.deltaTime, FixedStep * MaxSubSteps);
        int steps = 0;
        while (_accumulator >= FixedStep && steps < MaxSubSteps)
        {
            StepSimulation(FixedStep);
            _accumulator -= FixedStep;
            steps++;
        }

        // Apply final simulated bone orientations even if no substep ran this frame
        if (steps == 0)
        {
            ApplyBoneRotationsOnly();
        }
    }

    private void ApplyBoneRotationsOnly()
    {
        for (int i = 0; i < _nodes.Count; i++)
        {
            SpringNode node = _nodes[i];
            if (node.bone == null || node.child == null) continue;
            node.bone.localRotation = node.restLocalRotation;
            Vector3 origin = node.bone.position;
            Vector3 restDirWorld = node.bone.TransformDirection(node.restLocalDirection).normalized;
            Vector3 finalDir = (node.currTipPos - origin).normalized;
            if (finalDir.sqrMagnitude > 1e-6f)
            {
                node.bone.rotation = Quaternion.FromToRotation(restDirWorld, finalDir) * node.bone.rotation;
            }
        }
    }

    private void StepSimulation(float dt)
    {
        float gravity = _pbGravity != null ? Convert.ToSingle(_pbGravity.GetValue(sourcePhysicsBone)) : 2.0f;
        float damping = _pbDamping != null ? Convert.ToSingle(_pbDamping.GetValue(sourcePhysicsBone)) : 0.05f;
        float velAtten = _pbVelocityAttenuation != null ? Convert.ToSingle(_pbVelocityAttenuation.GetValue(sourcePhysicsBone)) : 0.6f;
        bool useLimit = _pbUseLimit != null && (bool)_pbUseLimit.GetValue(sourcePhysicsBone);
        float speedLimit = _pbSpeedLimit != null ? Convert.ToSingle(_pbSpeedLimit.GetValue(sourcePhysicsBone)) : 3.0f;

        // Per-90Hz-step damping matching MagicaCloth2 feel
        float velDamp = Mathf.Clamp01(1f - damping * 0.45f);
        Vector3 gravityAccel = Vector3.down * gravity; // MagicaCloth2 uses m/s^2 directly

        for (int i = 0; i < _nodes.Count; i++)
        {
            SpringNode node = _nodes[i];
            if (node.bone == null || node.child == null) continue;

            // Reset to rest pose so parent bone rotation propagates cleanly
            node.bone.localRotation = node.restLocalRotation;

            Vector3 origin = node.bone.position;
            Vector3 restDirWorld = node.bone.TransformDirection(node.restLocalDirection).normalized;
            Vector3 restTip = origin + restDirWorld * node.boneLength;

            // Verlet velocity (in m/step), clamped by speedLimit if enabled
            Vector3 stepVel = (node.currTipPos - node.prevTipPos) * velDamp;
            if (useLimit && speedLimit > 0f)
            {
                float maxStepDisp = speedLimit * dt;
                if (stepVel.magnitude > maxStepDisp)
                {
                    stepVel = stepVel.normalized * maxStepDisp;
                }
            }

            Vector3 worldVel = stepVel / dt;
            node.prevTipPos = node.currTipPos;

            // External acceleration: gravity + aerodynamic wind drag
            Vector3 accel = gravityAccel;
            if (fanTransform != null && fanStrength > 0.01f)
            {
                float dist = Vector3.Distance(origin, fanTransform.position);
                if (fanGlobal || dist <= fanRadius)
                {
                    float atten = fanGlobal ? 1f : Mathf.Clamp01(1f - (dist / Mathf.Max(0.01f, fanRadius)) * 0.5f);
                    float noise = Mathf.PerlinNoise(Time.time * 3.0f + i * 0.37f, origin.y * 2f);
                    float turbFactor = 1f + (noise - 0.5f) * 2f * fanTurbulence;
                    Vector3 windVel = fanTransform.forward * (fanStrength * atten * turbFactor);
                    float depthWeight = Mathf.Lerp(0.35f, 1.0f, node.depthT);
                    accel += (windVel - worldVel) * (3.5f * depthWeight);
                }
            }

            Vector3 nextTip = node.currTipPos + stepVel + accel * (dt * dt);

            // PBD Angle Restoration toward restTip (scaled for 90Hz substep)
            float restoreAlpha = Mathf.Clamp01(node.stiffness * 0.035f);
            Vector3 correctedTip = Vector3.Lerp(nextTip, restTip, restoreAlpha);
            // Attenuate velocity added by angle restoration so it doesn't over-oscillate
            node.prevTipPos = Vector3.Lerp(node.prevTipPos, node.prevTipPos + (correctedTip - nextTip), velAtten);
            nextTip = correctedTip;

            // Distance constraint
            Vector3 dir = nextTip - origin;
            if (dir.sqrMagnitude < 1e-8f) dir = restDirWorld;
            nextTip = origin + dir.normalized * node.boneLength;

            // Segment + tip collider resolution against VivaColliders (exact gizmo radius + 4mm particle margin)
            const float particleRadius = 0.004f;
            for (int c = 0; c < _vivaColliders.Count; c++)
            {
                Component vc = _vivaColliders[c];
                if (vc == null) continue;

                // Resolve midpoint first to prevent long bones from clipping through mid-bone colliders
                Vector3 mid = (origin + nextTip) * 0.5f;
                Vector3 pushedMid = PushOutOfCollider(mid, vc, particleRadius);
                if ((pushedMid - mid).sqrMagnitude > 1e-8f)
                {
                    nextTip += (pushedMid - mid);
                    nextTip = origin + (nextTip - origin).normalized * node.boneLength;
                }

                // Resolve tip
                nextTip = PushOutOfCollider(nextTip, vc, particleRadius);
                nextTip = origin + (nextTip - origin).normalized * node.boneLength;
            }

            node.currTipPos = nextTip;

            // Aim bone toward simulated tip
            Vector3 finalDir = (node.currTipPos - origin).normalized;
            if (finalDir.sqrMagnitude > 1e-6f)
            {
                node.bone.rotation = Quaternion.FromToRotation(restDirWorld, finalDir) * node.bone.rotation;
            }
        }
    }

    private static Vector3 PushOutOfCollider(Vector3 point, Component vc, float particleRadius)
    {
        if (!_vcCached) CacheColliderReflection(vc.GetType());

        Transform tr = vc.transform;
        Vector3 center = _vcCenter != null ? (Vector3)_vcCenter.GetValue(vc) : Vector3.zero;
        Vector3 worldCenter = tr.position + tr.rotation * center;

        float radius = _vcRadius != null ? Convert.ToSingle(_vcRadius.GetValue(vc)) : 0.04f;
        float minDist = radius + particleRadius;

        bool isSphere = _vcShapeType != null && _vcShapeType.GetValue(vc)?.ToString() == "Sphere";
        if (isSphere)
        {
            Vector3 delta = point - worldCenter;
            float dist = delta.magnitude;
            if (dist < minDist)
            {
                Vector3 normal = dist > 1e-5f ? delta / dist : Vector3.up;
                return worldCenter + normal * minDist;
            }
            return point;
        }

        // Capsule (matches VivaCollider.DrawWireCapsule geometry)
        float length = _vcLength != null ? Convert.ToSingle(_vcLength.GetValue(vc)) : 0.2f;
        string dirName = _vcDirection != null ? _vcDirection.GetValue(vc)?.ToString() ?? "Y" : "Y";
        Vector3 axis = dirName == "X" ? tr.right : (dirName == "Z" ? tr.forward : tr.up);

        float halfCyl = Mathf.Max(0f, length - 2f * radius) * 0.5f;
        Vector3 a = worldCenter - axis * halfCyl;
        Vector3 b = worldCenter + axis * halfCyl;

        Vector3 ab = b - a;
        float abLenSq = ab.sqrMagnitude;
        float t = abLenSq > 1e-6f ? Mathf.Clamp01(Vector3.Dot(point - a, ab) / abLenSq) : 0f;
        Vector3 closest = a + ab * t;

        Vector3 push = point - closest;
        float d = push.magnitude;
        if (d < minDist)
        {
            Vector3 n = d > 1e-5f ? push / d : Vector3.up;
            return closest + n * minDist;
        }
        return point;
    }

    private static void CachePhysicsBoneReflection(Type t)
    {
        if (_pbCached) return;
        _pbCached = true;
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        _pbRootBones = t.GetField("rootBones", flags);
        _pbColliders = t.GetField("colliders", flags);
        _pbGravity = t.GetField("gravity", flags);
        _pbDamping = t.GetField("damping", flags);
        _pbStiffness = t.GetField("stiffnessValue", flags);
        _pbUseStiffnessCurve = t.GetField("useStiffnessCurve", flags);
        _pbStiffnessStart = t.GetField("stiffnessCurveStart", flags);
        _pbStiffnessEnd = t.GetField("stiffnessCurveEnd", flags);
        _pbVelocityAttenuation = t.GetField("velocityAttenuation", flags);
        _pbUseLimit = t.GetField("useLimit", flags);
        _pbSpeedLimit = t.GetField("speedLimit", flags);
    }

    private static void CacheColliderReflection(Type t)
    {
        if (_vcCached) return;
        _vcCached = true;
        const BindingFlags flags = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
        _vcShapeType = t.GetField("shapeType", flags);
        _vcDirection = t.GetField("direction", flags);
        _vcLength = t.GetField("length", flags);
        _vcRadius = t.GetField("radius", flags);
        _vcCenter = t.GetField("center", flags);
    }

    private void OnDrawGizmosSelected()
    {
        if (_nodes == null || _nodes.Count == 0) return;

        for (int i = 0; i < _nodes.Count; i++)
        {
            SpringNode node = _nodes[i];
            if (node.bone == null) continue;
            Gizmos.color = Color.magenta;
            Gizmos.DrawLine(node.bone.position, node.currTipPos);
            Gizmos.DrawWireSphere(node.currTipPos, 0.012f);
        }
    }
}
