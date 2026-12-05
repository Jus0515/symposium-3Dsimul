using System.Collections.Generic;
using UnityEngine;

public enum RunStatus { Settling, Running, Completed, Failed }

/// <summary>Which gearbox a robot uses (the independent variable).</summary>
public class GearSetup
{
    public string label;      // e.g. "A  1:20"
    public float gearRatio;   // fixed reduction n (1:n)
    public bool adaptive;     // extension: shifts between speedGear and torqueGear
    public float speedGear, torqueGear;
    public Color color;
}

/// <summary>
/// The robot. Three body types share the same chassis, motors and gear rule:
///
///   Whegs  – wheel-legs. The motor turns each wheg like a wheel, but every spoke lands like a foot.
///            3 spokes = Whegs II (Allen et al. 2003). Left/right legs half a step apart, diagonal legs
///            together (Mini-Whegs gait). One motor per wheg.
///   Wheels – round wheels, one motor per wheel. The simplest case: no bumps from stepping.
///   Legs   – four legs, each with a hip motor and a knee motor (8 motors). A trot gait (diagonal legs
///            together) moves the joints; the motors follow it as well as their speed and torque allow.
///            The step rhythm is set from the gear: faster joints (low n) → faster steps.
///
/// Physics is planar (side view): a joint to the world stops sideways sliding and sideways roll, so no
/// steering is needed. Pitching (wheelies, flipping backwards) is fully simulated.
///
/// The robot does not use Unity's FixedUpdate. The experiment runner calls Step(dt) and then
/// Physics.Simulate(dt), so a trial gives the same result whether you watch it slowly or run it fast.
/// </summary>
public class Mech : MonoBehaviour
{
    const float SettleTime = 1.0f;   // s, legs held still while the robot settles on the ground
    const float SoftStart = 0.5f;    // s, motor voltage ramps up from 0 to full
    const float SpokeRadius = 0.02f; // m, thickness of a spoke / leg segment (capsule radius)
    const float FootRadius = 0.025f; // m

    // ---------------- setup ----------------
    [System.NonSerialized] public GearSetup setup;
    RobotDesign design;
    MotorSpec motor;
    FailureRules rules;
    Course course;
    float timeLimit;
    public float legStartDeg;
    bool IsLegs => design.locomotion == Locomotion.Legs;

    Rigidbody chassis;
    readonly List<Rigidbody> bodies = new List<Rigidbody>();

    // rotary drive (whegs, wheels)
    readonly List<Rigidbody> axles = new List<Rigidbody>();
    readonly List<HingeJoint> axleJoints = new List<HingeJoint>();

    // legged drive
    class Leg
    {
        public Rigidbody thigh, shin;
        public float phaseOffset; // rad
        public float hipTarget, kneeTarget;
    }
    readonly List<Leg> legs = new List<Leg>();
    float gaitPhase; // rad, advances while walking

    // bodies that a motor turns (for the n² rotor inertia): body, motors on it, base inertia
    readonly List<(Rigidbody rb, int motors, Vector3 baseInertia)> driven = new List<(Rigidbody, int, Vector3)>();

    // ---------------- state ----------------
    public RunStatus status = RunStatus.Settling;
    public string outcome = "Getting ready";
    public float currentGear;
    public int gearShifts;
    public bool Done => status == RunStatus.Completed || status == RunStatus.Failed;
    public Transform ChassisTransform => chassis.transform;

    // ---------------- measurements (dependent variables) ----------------
    public float elapsed;      // s since the motors started
    public float distance;     // m of forward (horizontal) progress
    public float energy;       // J taken from the battery
    public float maxTilt;      // deg, largest body tilt relative to the ground under it
    public float legRotation;  // rad, average wheel/wheg rotation (rotary types)
    double tiltSq; int tiltSamples;
    float startX;

    // ---------------- live values for the screen ----------------
    public float liveSpeed, liveLoad, liveLegTorque, liveMotorRpm, liveTilt;
    public float liveBodyPitch; // |body pitch| from level, smoothed (what an IMU would report)

    float settleTimer, tipTimer, shiftTimer, shiftCooldown, clutch, histTimer;
    readonly Queue<Vector3> history = new Queue<Vector3>(); // (time, x, step progress)

    public float AvgSpeed => elapsed > 0.01f ? distance / elapsed : 0f;
    /// Steps: wheg spokes landed, wheel turns, or leg steps (two per gait cycle)
    public float Steps =>
        IsLegs ? gaitPhase / Mathf.PI :
        design.locomotion == Locomotion.Wheels ? legRotation / (2f * Mathf.PI) :
        legRotation / design.StepAngle;
    public float Cadence => elapsed > 0.01f ? Steps / elapsed : 0f;              // steps per second
    public float StrideLength => Steps > 0.05f ? distance / Steps : 0f;          // m per step
    public float CostOfTransport => distance > 0.05f ? energy / (design.TotalMass * Physics.gravity.magnitude * distance) : 0f;
    public float TiltRms => tiltSamples > 0 ? (float)System.Math.Sqrt(tiltSq / tiltSamples) : 0f;

    // ================================================================== build
    public static Mech Spawn(Transform parent, RobotDesign d, MotorSpec motor, FailureRules rules, Course course,
                             GearSetup setup, float legStartDeg, float timeLimit, PhysicsMaterial pm)
    {
        var go = new GameObject($"Mech {setup.label}");
        go.transform.SetParent(parent, false);
        var m = go.AddComponent<Mech>();
        m.design = d; m.motor = motor; m.rules = rules; m.course = course;
        m.setup = setup; m.legStartDeg = legStartDeg; m.timeLimit = timeLimit;
        m.currentGear = setup.adaptive ? setup.speedGear : setup.gearRatio;
        m.Build(pm);
        return m;
    }

    void Build(PhysicsMaterial pm)
    {
        var d = design;
        float bodyY = IsLegs ? LegStandHeight() : RotaryHubHeight();
        bodyY += course.HeightAt(0f) + 0.003f;

        var darkMat = Look.Mat(new Color(0.16f, 0.17f, 0.19f));
        var metalMat = Look.Mat(new Color(0.62f, 0.64f, 0.67f), 0.7f);
        var bodyMat = Look.Mat(setup.color, 0.5f);

        // Chassis (same for every robot type)
        var c = GameObject.CreatePrimitive(PrimitiveType.Cube);
        c.name = "Chassis";
        c.transform.SetParent(transform, false);
        c.transform.position = new Vector3(0f, bodyY, 0f);
        c.transform.localScale = d.chassisSize;
        c.GetComponent<Renderer>().sharedMaterial = darkMat;
        c.GetComponent<Collider>().sharedMaterial = pm;
        chassis = AddBody(c, d.chassisMass + d.payload);
        AddPlanarJoint(chassis);
        Visual(c.transform, PrimitiveType.Cube, new Vector3(d.chassisSize.x * 0.9f, 0.05f, d.chassisSize.z * 0.9f),
               new Vector3(0f, d.chassisSize.y * 0.5f + 0.025f, 0f), bodyMat);            // coloured lid = gear colour
        Visual(c.transform, PrimitiveType.Cube, new Vector3(0.06f, 0.08f, d.chassisSize.z * 0.6f),
               new Vector3(d.chassisSize.x * 0.5f, 0.02f, 0f), metalMat);                // front marker

        if (IsLegs) BuildLegs(bodyY, pm, metalMat, bodyMat, darkMat);
        else BuildRotary(bodyY, pm, metalMat, bodyMat, darkMat);

        // Parts of the same robot never collide with each other
        var cols = GetComponentsInChildren<Collider>();
        for (int i = 0; i < cols.Length; i++)
            for (int j = i + 1; j < cols.Length; j++)
                Physics.IgnoreCollision(cols[i], cols[j]);

        SetGearInertia();
    }

    // ---------------- whegs and wheels ----------------
    float SideOffset(int a, float side)
    {
        if (design.locomotion != Locomotion.Whegs || !design.diagonalPairs) return 0f;
        return (a == 0) == (side > 0f) ? 0f : 180f / design.spokes; // half a step
    }

    float RotaryHubHeight()
    {
        if (design.locomotion == Locomotion.Wheels) return design.legRadius;
        float stepDeg = 360f / design.spokes, depth = 0f;
        for (int a = 0; a < 2; a++)
            foreach (float side in new[] { 1f, -1f })
                for (int k = 0; k < design.spokes; k++)
                    depth = Mathf.Max(depth, -Mathf.Sin((legStartDeg + SideOffset(a, side) + k * stepDeg - 90f) * Mathf.Deg2Rad) * design.legRadius);
        return depth;
    }

    void BuildRotary(float hubY, PhysicsMaterial pm, Material metalMat, Material bodyMat, Material darkMat)
    {
        var d = design;
        bool wheels = d.locomotion == Locomotion.Wheels;
        float stepDeg = 360f / d.spokes;
        float[] axleX = { d.wheelbase * 0.5f, -d.wheelbase * 0.5f };
        for (int a = 0; a < 2; a++)
        {
            var ax = new GameObject(a == 0 ? "Front axle" : "Rear axle");
            ax.transform.SetParent(transform, false);
            ax.transform.position = new Vector3(axleX[a], hubY, 0f);
            ax.transform.rotation = Quaternion.Euler(0f, 0f, legStartDeg);

            foreach (float side in new[] { 1f, -1f })
            {
                float z = side * d.trackWidth * 0.5f;
                if (wheels)
                {
                    // Sphere collider rolls perfectly; the visible part is a thin tyre
                    var w = new GameObject("Wheel");
                    w.transform.SetParent(ax.transform, false);
                    w.transform.localPosition = new Vector3(0f, 0f, z);
                    var sc = w.AddComponent<SphereCollider>();
                    sc.radius = d.legRadius;
                    sc.sharedMaterial = pm;
                    Visual(ax.transform, PrimitiveType.Cylinder, new Vector3(d.legRadius * 2f, 0.03f, d.legRadius * 2f),
                           new Vector3(0f, 0f, z), darkMat, Quaternion.Euler(90f, 0f, 0f));
                    Visual(ax.transform, PrimitiveType.Cube, new Vector3(d.legRadius * 1.6f, 0.03f, 0.065f),
                           new Vector3(0f, 0f, z), metalMat); // spoke bar so you can see the wheel turn
                }
                else
                {
                    for (int k = 0; k < d.spokes; k++)
                    {
                        float ang = (k * stepDeg - 90f + SideOffset(a, side)) * Mathf.Deg2Rad;
                        var dir = new Vector3(Mathf.Cos(ang), Mathf.Sin(ang), 0f);
                        var s = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                        s.name = "Spoke";
                        s.transform.SetParent(ax.transform, false);
                        s.transform.localPosition = dir * ((d.legRadius - SpokeRadius) * 0.5f) + new Vector3(0f, 0f, z);
                        s.transform.localRotation = Quaternion.FromToRotation(Vector3.up, dir);
                        s.transform.localScale = new Vector3(SpokeRadius * 2f, (d.legRadius + SpokeRadius) * 0.5f, SpokeRadius * 2f);
                        s.GetComponent<Renderer>().sharedMaterial = metalMat;
                        s.GetComponent<Collider>().sharedMaterial = pm;
                    }
                }
                Visual(ax.transform, PrimitiveType.Cylinder, new Vector3(0.09f, 0.015f, 0.09f), new Vector3(0f, 0f, z + side * 0.02f), bodyMat,
                       Quaternion.Euler(90f, 0f, 0f));
            }
            Visual(ax.transform, PrimitiveType.Cylinder, new Vector3(0.025f, d.trackWidth * 0.5f, 0.025f), Vector3.zero, darkMat,
                   Quaternion.Euler(90f, 0f, 0f));

            var rb = AddBody(ax, d.axleMass);
            rb.maxAngularVelocity = 150f;
            var j = ax.AddComponent<HingeJoint>();
            j.connectedBody = chassis;
            j.anchor = Vector3.zero;
            j.axis = Vector3.forward;
            j.enableCollision = false;
            j.spring = new JointSpring { spring = 5000f, damper = 50f, targetPosition = 0f };
            j.useSpring = true; // hold the starting angle while settling
            axles.Add(rb);
            axleJoints.Add(j);
            driven.Add((rb, RobotDesign.MotorsPerAxle, rb.inertiaTensor));
        }
    }

    // ---------------- legs ----------------
    // Foot path (relative to the hip, in the body frame):
    //   stance (phase 0..π): the foot moves back along the ground (pressing down a little), pushing the body forward
    //   swing  (phase π..2π): the foot lifts and swings forward to land again
    Vector2 FootPath(float phase)
    {
        var d = design;
        float p = Mathf.Repeat(phase, 2f * Mathf.PI);
        if (p < Mathf.PI)
            return new Vector2(d.strideLength * 0.5f * (1f - 2f * p / Mathf.PI), -d.standHeight - d.stancePress * Mathf.Sin(p));
        float s = (p - Mathf.PI) / Mathf.PI;
        return new Vector2(-d.strideLength * 0.5f * Mathf.Cos(Mathf.PI * s), -d.standHeight + d.footLift * Mathf.Sin(Mathf.PI * s));
    }

    /// Inverse kinematics: joint angles that put the foot at 'foot' (relative to the hip).
    /// Angles in rad: hip = thigh angle from straight down (+ = forward), knee = shin relative to thigh (negative = knee bent forward).
    void LegIK(Vector2 foot, out float hip, out float knee)
    {
        float l1 = design.thighLength, l2 = design.shinLength;
        float dist = Mathf.Clamp(foot.magnitude, Mathf.Abs(l1 - l2) + 1e-3f, l1 + l2 - 1e-3f);
        float c = Mathf.Clamp((dist * dist - l1 * l1 - l2 * l2) / (2f * l1 * l2), -1f, 1f);
        knee = -Mathf.Acos(c);
        hip = Mathf.Atan2(foot.x, -foot.y) - Mathf.Atan2(l2 * Mathf.Sin(knee), l1 + l2 * Mathf.Cos(knee));
    }
    float HipAngle(float phase) { LegIK(FootPath(phase), out float h, out _); return h; }
    float KneeAngle(float phase) { LegIK(FootPath(phase), out _, out float k); return k; }

    Vector2 FootOffset(float hip, float knee) // foot position relative to the hip
    {
        var d = design;
        Vector2 kneePos = new Vector2(Mathf.Sin(hip), -Mathf.Cos(hip)) * d.thighLength;
        return kneePos + new Vector2(Mathf.Sin(hip + knee), -Mathf.Cos(hip + knee)) * d.shinLength;
    }

    // diagonal legs move together (trot): front-left + rear-right, then front-right + rear-left
    static float LegPhaseOffset(int frontRear, float side) => (frontRear == 0) == (side > 0f) ? 0f : Mathf.PI;

    float LegStandHeight()
    {
        float h = 0f, p0 = legStartDeg * Mathf.Deg2Rad;
        for (int a = 0; a < 2; a++)
            foreach (float side in new[] { 1f, -1f })
            {
                float ph = p0 + LegPhaseOffset(a, side);
                h = Mathf.Max(h, -FootOffset(HipAngle(ph), KneeAngle(ph)).y);
            }
        return h + FootRadius;
    }

    void BuildLegs(float hipY, PhysicsMaterial pm, Material metalMat, Material bodyMat, Material darkMat)
    {
        var d = design;
        float p0 = legStartDeg * Mathf.Deg2Rad;
        gaitPhase = p0;
        float[] hipX = { d.wheelbase * 0.5f, -d.wheelbase * 0.5f };
        for (int a = 0; a < 2; a++)
            foreach (float side in new[] { 1f, -1f })
            {
                float off = LegPhaseOffset(a, side);
                float hip = HipAngle(p0 + off), knee = KneeAngle(p0 + off);
                float z = side * d.trackWidth * 0.5f;
                Vector3 hipPos = new Vector3(hipX[a], hipY, z);

                var thigh = Segment("Thigh", hipPos, hip, d.thighLength, metalMat, pm, false);
                Vector3 kneePos = hipPos + new Vector3(Mathf.Sin(hip), -Mathf.Cos(hip), 0f) * d.thighLength;
                var shin = Segment("Shin", kneePos, hip + knee, d.shinLength, metalMat, pm, true);
                Visual(thigh.transform, PrimitiveType.Sphere, Vector3.one * 0.07f, Vector3.zero, bodyMat); // hip motor
                Visual(shin.transform, PrimitiveType.Sphere, Vector3.one * 0.055f, Vector3.zero, bodyMat); // knee motor

                Hinge(thigh, chassis);
                Hinge(shin, thigh);
                legs.Add(new Leg { thigh = thigh, shin = shin, phaseOffset = off, hipTarget = hip, kneeTarget = knee });
                driven.Add((thigh, 1, thigh.inertiaTensor));
                driven.Add((shin, 1, shin.inertiaTensor));
            }
    }

    Rigidbody Segment(string name, Vector3 pivot, float absAngle, float length, Material m, PhysicsMaterial pm, bool foot)
    {
        var go = new GameObject(name);
        go.transform.SetParent(transform, false);
        go.transform.position = pivot;
        go.transform.rotation = Quaternion.Euler(0f, 0f, absAngle * Mathf.Rad2Deg);
        var cap = GameObject.CreatePrimitive(PrimitiveType.Capsule);
        cap.transform.SetParent(go.transform, false);
        cap.transform.localPosition = new Vector3(0f, -length * 0.5f, 0f);
        cap.transform.localScale = new Vector3(SpokeRadius * 2f, (length + SpokeRadius * 2f) * 0.5f, SpokeRadius * 2f);
        cap.GetComponent<Renderer>().sharedMaterial = m;
        cap.GetComponent<Collider>().sharedMaterial = pm;
        if (foot)
        {
            var f = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            f.name = "Foot";
            f.transform.SetParent(go.transform, false);
            f.transform.localPosition = new Vector3(0f, -length, 0f);
            f.transform.localScale = Vector3.one * FootRadius * 2f;
            f.GetComponent<Renderer>().sharedMaterial = Look.Mat(new Color(0.16f, 0.17f, 0.19f));
            f.GetComponent<Collider>().sharedMaterial = FootMaterial();
        }
        var rb = AddBody(go, design.legSegmentMass);
        rb.maxAngularVelocity = 150f;
        return rb;
    }

    PhysicsMaterial footMat;
    PhysicsMaterial FootMaterial()
    {
        if (footMat == null)
            footMat = new PhysicsMaterial("Rubber foot")
            {
                staticFriction = design.footFriction, dynamicFriction = design.footFriction, bounciness = 0f,
                frictionCombine = PhysicsMaterialCombine.Maximum, bounceCombine = PhysicsMaterialCombine.Minimum,
            };
        return footMat;
    }

    static void Hinge(Rigidbody child, Rigidbody parent)
    {
        var j = child.gameObject.AddComponent<HingeJoint>();
        j.connectedBody = parent;
        j.anchor = Vector3.zero;
        j.axis = Vector3.forward;
        j.enableCollision = false;
    }

    // ---------------- shared helpers ----------------
    /// The motor rotor spins n times faster than the joint, so through the gearbox the joint feels its inertia
    /// multiplied by n². (Real effect of the gear ratio; it also keeps the simulation stable at high n.)
    void SetGearInertia()
    {
        float perMotor = design.motorRotorInertia * currentGear * currentGear;
        foreach (var (rb, motors, baseI) in driven)
        {
            Vector3 I = baseI;
            int axis = 0; float best = -1f;
            for (int i = 0; i < 3; i++)
            {
                Vector3 e = Vector3.zero; e[i] = 1f;
                float dot = Mathf.Abs(Vector3.Dot(rb.inertiaTensorRotation * e, Vector3.forward));
                if (dot > best) { best = dot; axis = i; }
            }
            I[axis] += perMotor * motors;
            rb.inertiaTensor = I;
        }
    }

    Rigidbody AddBody(GameObject go, float mass)
    {
        var rb = go.AddComponent<Rigidbody>();
        rb.mass = mass;
        rb.solverIterations = 20;
        rb.solverVelocityIterations = 8;
        rb.interpolation = RigidbodyInterpolation.None;
        rb.collisionDetectionMode = CollisionDetectionMode.Discrete;
        bodies.Add(rb);
        return rb;
    }

    /// Keeps the body in the side-view plane: no sideways sliding, no yaw, no sideways roll.
    /// Done with a joint to the world (Rigidbody freeze constraints combined with hinge joints make PhysX unstable).
    /// The legs follow because their hinges only allow rotation about the sideways axis.
    static void AddPlanarJoint(Rigidbody rb)
    {
        var j = rb.gameObject.AddComponent<ConfigurableJoint>();
        j.connectedBody = null;            // the world
        j.axis = Vector3.forward;          // joint X = world Z (sideways)
        j.secondaryAxis = Vector3.up;      // joint Y = world Y
        j.xMotion = ConfigurableJointMotion.Locked;   // no sideways sliding
        j.yMotion = ConfigurableJointMotion.Free;
        j.zMotion = ConfigurableJointMotion.Free;
        j.angularXMotion = ConfigurableJointMotion.Free;   // pitch is free
        j.angularYMotion = ConfigurableJointMotion.Locked;
        j.angularZMotion = ConfigurableJointMotion.Locked;
    }

    static void Visual(Transform parent, PrimitiveType type, Vector3 worldSize, Vector3 localPos, Material m, Quaternion? rot = null)
    {
        var go = GameObject.CreatePrimitive(type);
        Object.DestroyImmediate(go.GetComponent<Collider>()); // visual only
        go.transform.SetParent(parent, false);
        Vector3 ps = parent.lossyScale;
        go.transform.localRotation = rot ?? Quaternion.identity;
        go.transform.localPosition = new Vector3(localPos.x / ps.x, localPos.y / ps.y, localPos.z / ps.z);
        go.transform.localScale = new Vector3(worldSize.x / ps.x, worldSize.y / ps.y, worldSize.z / ps.z);
        go.GetComponent<Renderer>().sharedMaterial = m;
    }

    // ================================================================== simulate
    /// Called once per physics step by the experiment runner, right before Physics.Simulate(dt).
    public void Step(float dt)
    {
        if (Done) return;
        Transform ct = chassis.transform;

        if (status == RunStatus.Settling)
        {
            settleTimer += dt;
            if (IsLegs) DriveLegs(dt, false); // hold the standing pose
            if (settleTimer >= SettleTime)
            {
                foreach (var j in axleJoints) j.useSpring = false;
                status = RunStatus.Running;
                outcome = "Running";
                startX = ct.position.x;
            }
            return;
        }

        elapsed += dt;
        if (clutch > 0f) clutch -= dt;
        if (IsLegs) DriveLegs(dt, true);
        else DriveRotary(dt);

        float k = Mathf.Clamp01(dt / 0.3f);
        liveSpeed = Mathf.Lerp(liveSpeed, chassis.linearVelocity.x, k);
        float pitch = Mathf.Atan2(ct.right.y, ct.right.x) * Mathf.Rad2Deg;
        liveBodyPitch = Mathf.Lerp(liveBodyPitch, Mathf.Abs(pitch), Mathf.Clamp01(dt / 0.5f));

        if (setup.adaptive && clutch <= 0f) AdaptiveShift(dt);

        // ---- measurements
        Vector3 pos = ct.position;
        distance = Mathf.Clamp(pos.x - startX, 0f, course.FinishX - startX);
        float ground = course.GroundAngleAt(pos.x, design.wheelbase);
        liveTilt = Mathf.DeltaAngle(ground, pitch);
        float absTilt = Mathf.Abs(liveTilt);
        maxTilt = Mathf.Max(maxTilt, absTilt);
        tiltSq += absTilt * absTilt; tiltSamples++;

        float progress = IsLegs ? gaitPhase : legRotation; // how much the legs/wheels have moved
        histTimer += dt;
        if (histTimer >= 0.25f)
        {
            histTimer = 0f;
            history.Enqueue(new Vector3(elapsed, pos.x, progress));
            while (history.Count > 1 && history.Peek().x < elapsed - rules.stuckWindow) history.Dequeue();
        }

        // ---- end of trial
        if (pos.x >= course.FinishX) { Finish(RunStatus.Completed, "Completed"); return; }

        tipTimer = absTilt > rules.tipAngle ? tipTimer + dt : 0f;
        if (tipTimer >= rules.tipHoldTime || absTilt > 90f) { Finish(RunStatus.Failed, "Tipped over"); return; }

        if (elapsed > rules.stuckWindow && history.Count > 0)
        {
            Vector3 old = history.Peek();
            if (elapsed - old.x >= rules.stuckWindow - 0.3f && pos.x - old.y < rules.stuckDistance)
            {
                bool moving = IsLegs ? progress - old.z > Mathf.PI : (progress - old.z) * design.legRadius > 0.3f;
                Finish(RunStatus.Failed, moving ? "Stuck (legs slipping)" : "Stalled (motor too weak)");
                return;
            }
        }
        if (elapsed >= timeLimit) Finish(RunStatus.Failed, "Out of time");
    }

    void DriveRotary(float dt)
    {
        float throttle = Mathf.Clamp01(elapsed / SoftStart);
        float sumRel = 0f, sumLoad = 0f, sumTorque = 0f, sumMotor = 0f;
        foreach (var ax in axles)
        {
            // positive = wheels/legs turning so the robot moves forward (+X)
            float wRel = -(ax.angularVelocity.z - chassis.angularVelocity.z);
            sumRel += wRel;
            if (clutch > 0f) continue; // gear change in progress: no drive
            var s = GearedMotor.Evaluate(motor, currentGear, wRel, throttle);
            float torque = s.outputTorque * RobotDesign.MotorsPerAxle;
            ax.AddTorque(new Vector3(0f, 0f, -torque));    // drive the wheels/legs
            chassis.AddTorque(new Vector3(0f, 0f, torque)); // equal and opposite torque on the body
            energy += s.electricalPower * RobotDesign.MotorsPerAxle * dt;
            sumLoad += Mathf.Abs(s.current) / motor.StallCurrent;
            sumTorque += s.outputTorque;
            sumMotor += s.motorSpeed;
        }
        int n = axles.Count;
        legRotation += sumRel / n * dt;
        if (clutch <= 0f)
        {
            liveLoad = Mathf.Lerp(liveLoad, sumLoad / n, Mathf.Clamp01(dt / 0.3f));
            liveLegTorque = sumTorque / n;
            liveMotorRpm = sumMotor / n * 60f / (2f * Mathf.PI);
        }
    }

    /// Legs: the gait sets target joint angles; each joint motor pushes toward its target (PD control)
    /// but can never give more torque than the geared DC motor allows at its current speed.
    /// The step rhythm comes from the gear: the hip may use about half of its no-load speed.
    /// If the joints fall behind (too weak), the rhythm slows down instead of running away.
    void DriveLegs(float dt, bool walking)
    {
        float n = currentGear;
        float jointFree = motor.FreeSpeed / n;                                   // rad/s
        float stallOut = motor.gearEfficiency * n * motor.StallTorque;           // N·m
        // fastest foot speed in a swing ≈ π·stride·f; let the joints use about 60% of their no-load speed
        float gaitHz = Mathf.Min(design.maxGaitHz, 0.6f * jointFree * design.standHeight / (Mathf.PI * design.strideLength));

        float maxErr = 0f, sumLoad = 0f, sumTorque = 0f, sumMotor = 0f;
        int count = 0;
        foreach (var leg in legs)
        {
            float ph = gaitPhase + leg.phaseOffset;
            leg.hipTarget = HipAngle(ph);
            leg.kneeTarget = KneeAngle(ph);
            maxErr = Mathf.Max(maxErr, JointMotor(chassis, leg.thigh, leg.hipTarget, n, stallOut, design.thighLength, dt, ref sumLoad, ref sumTorque, ref sumMotor));
            maxErr = Mathf.Max(maxErr, JointMotor(leg.thigh, leg.shin, leg.kneeTarget, n, stallOut, design.shinLength, dt, ref sumLoad, ref sumTorque, ref sumMotor));
            count += 2;
        }
        if (walking && clutch <= 0f)
        {
            float keepUp = Mathf.Clamp01(1f - (maxErr - 0.2f) / 0.3f); // slows down when joints lag > 0.2 rad
            gaitPhase += 2f * Mathf.PI * gaitHz * keepUp * Mathf.Clamp01(elapsed / SoftStart) * dt;
        }
        liveLoad = Mathf.Lerp(liveLoad, sumLoad / count, Mathf.Clamp01(dt / 0.3f));
        liveLegTorque = sumTorque / count;
        liveMotorRpm = sumMotor / count * 60f / (2f * Mathf.PI);
    }

    /// One geared joint motor. target = wanted joint angle (child relative to parent, rad, + = forward).
    /// Returns the tracking error (rad).
    float JointMotor(Rigidbody parent, Rigidbody child, float target, float n, float stallOut, float length, float dt,
                     ref float sumLoad, ref float sumTorque, ref float sumMotor)
    {
        float angle = Mathf.DeltaAngle(parent.rotation.eulerAngles.z, child.rotation.eulerAngles.z) * Mathf.Deg2Rad;
        float w = child.angularVelocity.z - parent.angularVelocity.z;         // rad/s, joint speed
        float err = target - angle;
        if (clutch > 0f) return Mathf.Abs(err);

        // Servo tuned to its motor: full torque at a small error, damping from joint inertia
        float inertia = design.legSegmentMass * length * length / 3f + design.motorRotorInertia * n * n;
        float kp = stallOut / (design.servoFullTorqueDeg * Mathf.Deg2Rad);
        float kd = 1.4f * Mathf.Sqrt(kp * inertia);
        float wanted = kp * err - kd * w;

        // What the geared DC motor can actually give at this speed (voltage limited to ±V)
        float kt = motor.torqueConstant, r = motor.resistance, eta = motor.gearEfficiency;
        float motorSpeed = n * w;
        float v = Mathf.Clamp(wanted * r / (eta * n * kt) + kt * motorSpeed, -motor.voltage, motor.voltage);
        float current = Mathf.Clamp((v - kt * motorSpeed) / r, -motor.StallCurrent, motor.StallCurrent);
        float torque = eta * n * kt * current;
        child.AddTorque(new Vector3(0f, 0f, torque));
        parent.AddTorque(new Vector3(0f, 0f, -torque));
        if (status == RunStatus.Running) energy += Mathf.Max(0f, v * current) * dt;
        sumLoad += Mathf.Abs(current) / motor.StallCurrent;
        sumTorque += Mathf.Abs(torque);
        sumMotor += Mathf.Abs(motorSpeed);
        return Mathf.Abs(err);
    }

    /// Extension from the hypothesis: a simple rule using sensors a real robot has
    /// (IMU body tilt + motor current).
    ///   speed gear → torque gear: body tilted more than 8° OR motors almost stalled, above 90% load (for 0.3 s)
    ///   torque gear → speed gear: body within 4° of level AND motors below 50% load (for 1 s)
    void AdaptiveShift(float dt)
    {
        shiftCooldown -= dt;
        bool inSpeed = Mathf.Approximately(currentGear, setup.speedGear);
        if (inSpeed)
        {
            shiftTimer = (liveBodyPitch > 8f || liveLoad > 0.9f) ? shiftTimer + dt : 0f;
            if (shiftTimer > 0.3f && shiftCooldown <= 0f) Shift(setup.torqueGear);
        }
        else
        {
            shiftTimer = (liveBodyPitch < 4f && liveLoad < 0.5f) ? shiftTimer + dt : 0f;
            if (shiftTimer > 1.0f && shiftCooldown <= 0f) Shift(setup.speedGear);
        }
    }

    void Shift(float gear)
    {
        currentGear = gear;
        SetGearInertia();
        gearShifts++;
        clutch = IsLegs ? 0f : 0.1f; // legs keep holding the body while shifting
        shiftCooldown = 1.5f;
        shiftTimer = 0f;
    }

    void Finish(RunStatus s, string why)
    {
        status = s;
        outcome = why;
        foreach (var b in bodies) b.isKinematic = true; // freeze where it ended
    }
}
