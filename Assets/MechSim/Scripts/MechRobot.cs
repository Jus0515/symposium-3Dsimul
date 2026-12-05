using System.Collections.Generic;
using UnityEngine;

public enum RunStatus { Settling, Running, Completed, Failed }

public class MechConfig
{
    public string label;
    public string shortName;
    public float gearRatio;   // fixed reduction ratio n (1:n)
    public bool adaptive;     // extension: shifts between speedGear and torqueGear by load
    public float speedGear;
    public float torqueGear;
    public Color color;
}

/// <summary>
/// A 4-"wheg" (wheel-leg) mech. Each leg is a 3-spoke rotating leg driven by its own
/// geared DC motor, so it walks with discrete steps (stride/cadence) like a legged robot.
/// The robot structure is identical for every trial (controlled variable).
/// </summary>
public class MechRobot : MonoBehaviour
{
    // ---------- Controlled robot structure ----------
    public const float BaseChassisMass = 10f;
    public const float WhegMass = 1f;
    public const float WhegRadius = 0.25f;
    public const int SpokesPerWheg = 3;
    public const float EmptyMass = BaseChassisMass + 4f * WhegMass;
    public float payload;
    public float TotalMass => EmptyMass + payload;
    static readonly Vector3 ChassisSize = new Vector3(1.0f, 0.12f, 0.5f);
    const float AxleX = 0.4f;
    const float AxleZ = 0.38f;
    const float ChassisAboveHub = 0.04f;
    const float SettleTime = 0.75f;
    const float SoftStart = 1.0f;
    const float StallWindow = 5f;
    // Ground distance per radian of leg rotation with no slip: 3 spokes -> step 2*r*sin(60deg) per 120deg
    public static readonly float NoSlipStride = 2f * WhegRadius * Mathf.Sin(Mathf.PI / SpokesPerWheg);
    static readonly float NoSlipPerRad = NoSlipStride / (2f * Mathf.PI / SpokesPerWheg);

    class Wheg { public Rigidbody rb; public bool left; }

    // ---------- Setup ----------
    public MechConfig config;
    public TerrainType terrain;
    public int trial;
    public float laneZ, finishX, evalTime, laneHalfWidth;
    float rampStartX = float.MaxValue, rampEndX = float.MinValue, slopeAngle;
    MotorSpec motor;

    // ---------- State ----------
    public RunStatus status = RunStatus.Settling;
    public string outcome = "Settling";
    public float currentGear;
    public int gearShifts;
    public Transform ChassisTransform => chassisRb != null ? chassisRb.transform : transform;

    // ---------- Dependent variables (measured) ----------
    public float elapsed, distance, energy, maxTilt, wheelRotation;
    float wobbleSq; int wobbleSamples;
    float startX, settleTimer, tipTimer, shiftClutch, shiftCooldown, load, historyTimer;
    float groundSpeed, legSpeed; // smoothed, for slip detection
    public float Slip => legSpeed > 1f ? Mathf.Clamp01(1f - groundSpeed / (legSpeed * NoSlipPerRad)) : 0f;
    readonly Queue<Vector3> history = new Queue<Vector3>(); // (time, x, wheelRotation)

    Rigidbody chassisRb;
    readonly List<Wheg> whegs = new List<Wheg>();
    readonly List<Rigidbody> bodies = new List<Rigidbody>();

    public bool Done => status == RunStatus.Completed || status == RunStatus.Failed;
    public float Steps => wheelRotation / (2f * Mathf.PI / SpokesPerWheg);
    public float AvgSpeed => elapsed > 0.01f ? distance / elapsed : 0f;
    public float Cadence => elapsed > 0.01f ? Steps / elapsed : 0f;                  // steps per second
    public float StrideLength => Steps > 0.05f ? distance / Steps : 0f;              // metres per step
    public float EnergyPerMeter => distance > 0.05f ? energy / distance : 0f;        // J/m
    public float CostOfTransport => distance > 0.05f ? energy / (TotalMass * Physics.gravity.magnitude * distance) : 0f;
    public float WobbleRms => wobbleSamples > 0 ? Mathf.Sqrt(wobbleSq / wobbleSamples) : 0f;
    public float Load => load;

    public static MechRobot Spawn(Transform parent, MechConfig cfg, TerrainType terrain, int trial,
        float laneZ, float laneHalfWidth, float finishX, float evalTime, MotorSpec motor,
        PhysicsMaterial pm, float phaseDeg, LaneInfo lane, float slopeAngle, float payload)
    {
        var root = new GameObject($"Mech {cfg.label} | {terrain} | Trial {trial + 1}");
        root.transform.SetParent(parent, false);
        var r = root.AddComponent<MechRobot>();
        r.payload = payload;
        r.config = cfg;
        r.terrain = terrain;
        r.trial = trial;
        r.laneZ = laneZ;
        r.laneHalfWidth = laneHalfWidth;
        r.finishX = finishX;
        r.evalTime = evalTime;
        r.motor = motor;
        r.rampStartX = lane.rampStart;
        r.rampEndX = lane.rampEnd;
        r.slopeAngle = slopeAngle;
        r.currentGear = cfg.adaptive ? cfg.speedGear : cfg.gearRatio;
        r.Build(pm, phaseDeg);
        return r;
    }

    // ------------------------------------------------------------------ build
    void Build(PhysicsMaterial pm, float phaseDeg)
    {
        var bodyMat = CourseBuilder.Mat(config.color, 0.5f);
        var darkMat = CourseBuilder.Mat(new Color(0.16f, 0.17f, 0.19f));
        var metalMat = CourseBuilder.Mat(new Color(0.62f, 0.64f, 0.67f), 0.7f);

        Vector3 hub = new Vector3(0f, WhegRadius + 0.03f, laneZ);

        var chassis = GameObject.CreatePrimitive(PrimitiveType.Cube);
        chassis.name = "Chassis";
        chassis.transform.SetParent(transform, false);
        chassis.transform.position = hub + Vector3.up * ChassisAboveHub;
        chassis.transform.localScale = ChassisSize;
        chassis.GetComponent<Renderer>().sharedMaterial = darkMat;
        var chassisCol = chassis.GetComponent<Collider>();
        chassisCol.sharedMaterial = pm;
        chassisRb = chassis.AddComponent<Rigidbody>();
        SetupBody(chassisRb, BaseChassisMass + payload);
        chassisRb.maxAngularVelocity = 50f;

        // Visual shell + sensor head (no colliders: shape of the controlled body stays a box)
        AddVisual(chassis.transform, PrimitiveType.Cube, new Vector3(0.8f, 0.14f, 0.42f), new Vector3(0f, 0.13f, 0f), bodyMat);
        AddVisual(chassis.transform, PrimitiveType.Cube, new Vector3(0.14f, 0.1f, 0.3f), new Vector3(0.45f, 0.15f, 0f), darkMat);
        AddVisual(chassis.transform, PrimitiveType.Sphere, new Vector3(0.07f, 0.07f, 0.07f), new Vector3(0.52f, 0.16f, 0.08f), metalMat);
        AddVisual(chassis.transform, PrimitiveType.Sphere, new Vector3(0.07f, 0.07f, 0.07f), new Vector3(0.52f, 0.16f, -0.08f), metalMat);

        foreach (int sx in new[] { 1, -1 })
        foreach (int sz in new[] { 1, -1 })
        {
            bool left = sz > 0; // robot faces +X, so its left side is +Z
            float phase = phaseDeg + (sx * sz > 0 ? 0f : 60f); // diagonal legs in phase (trot-like gait)
            var w = new GameObject(left ? "Wheg_L" : "Wheg_R");
            w.transform.SetParent(transform, false);
            w.transform.position = hub + new Vector3(sx * AxleX, 0f, sz * AxleZ);
            w.transform.rotation = Quaternion.Euler(0f, 0f, phase);

            for (int k = 0; k < SpokesPerWheg; k++)
            {
                float ang = k * 360f / SpokesPerWheg - 90f;
                var dir = new Vector3(Mathf.Cos(ang * Mathf.Deg2Rad), Mathf.Sin(ang * Mathf.Deg2Rad), 0f);
                var s = GameObject.CreatePrimitive(PrimitiveType.Capsule);
                s.name = "Spoke";
                s.transform.SetParent(w.transform, false);
                s.transform.localPosition = dir * 0.115f;
                s.transform.localRotation = Quaternion.Euler(0f, 0f, ang - 90f);
                s.transform.localScale = new Vector3(0.07f, 0.135f, 0.07f);
                s.GetComponent<Renderer>().sharedMaterial = metalMat;
                var col = s.GetComponent<Collider>();
                col.sharedMaterial = pm;
                Physics.IgnoreCollision(col, chassisCol);
            }
            var hubVis = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
            Object.DestroyImmediate(hubVis.GetComponent<Collider>());
            hubVis.name = "Hub";
            hubVis.transform.SetParent(w.transform, false);
            hubVis.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            hubVis.transform.localScale = new Vector3(0.14f, 0.03f, 0.14f);
            hubVis.GetComponent<Renderer>().sharedMaterial = bodyMat;

            var rb = w.AddComponent<Rigidbody>();
            SetupBody(rb, WhegMass);
            rb.maxAngularVelocity = 300f;
            var j = w.AddComponent<HingeJoint>();
            j.connectedBody = chassisRb;
            j.anchor = Vector3.zero;
            j.axis = Vector3.forward;
            j.enableCollision = false;
            whegs.Add(new Wheg { rb = rb, left = left });
        }
    }

    void SetupBody(Rigidbody rb, float mass)
    {
        rb.mass = mass;
        rb.solverIterations = 25;
        rb.solverVelocityIterations = 10;
        rb.interpolation = RigidbodyInterpolation.Interpolate;
        rb.collisionDetectionMode = CollisionDetectionMode.ContinuousDynamic;
        bodies.Add(rb);
    }

    static void AddVisual(Transform parent, PrimitiveType type, Vector3 worldSize, Vector3 worldOffset, Material m)
    {
        var go = GameObject.CreatePrimitive(type);
        Object.DestroyImmediate(go.GetComponent<Collider>());
        go.transform.SetParent(parent, false);
        Vector3 ps = parent.lossyScale;
        go.transform.localScale = new Vector3(worldSize.x / ps.x, worldSize.y / ps.y, worldSize.z / ps.z);
        go.transform.localPosition = new Vector3(worldOffset.x / ps.x, worldOffset.y / ps.y, worldOffset.z / ps.z);
        go.GetComponent<Renderer>().sharedMaterial = m;
    }

    // ------------------------------------------------------------------ simulate
    void FixedUpdate()
    {
        if (chassisRb == null || Done) return;
        float dt = Time.fixedDeltaTime;
        Transform ct = chassisRb.transform;

        if (status == RunStatus.Settling)
        {
            settleTimer += dt;
            if (settleTimer >= SettleTime)
            {
                status = RunStatus.Running;
                outcome = "Running";
                startX = ct.position.x;
            }
            return;
        }

        elapsed += dt;
        Vector3 axis = -ct.forward; // positive drive rotation rolls the mech toward +X

        // Heading hold (IMU-style): slow one side to stay straight in the lane
        Vector3 fwd = ct.right; fwd.y = 0f;
        float yaw = fwd.sqrMagnitude > 1e-4f ? Vector3.SignedAngle(Vector3.right, fwd, Vector3.up) : 0f;
        float desired = Mathf.Clamp((ct.position.z - laneZ) * 20f, -25f, 25f);
        float err = yaw - desired;
        float leftT = 1f, rightT = 1f;
        if (err > 0f) leftT = Mathf.Max(0.3f, 1f - err * 0.04f);
        else rightT = Mathf.Max(0.3f, 1f + err * 0.04f);
        float ramp = Mathf.Clamp01(elapsed / SoftStart); // soft start (motor procedure)

        // Gear shifting procedure: clutch disengaged briefly during a shift
        bool clutch = shiftClutch > 0f;
        if (clutch) shiftClutch -= dt;

        float rot = 0f, instLoad = 0f;
        foreach (var w in whegs)
        {
            float wRel = Vector3.Dot(w.rb.angularVelocity - chassisRb.angularVelocity, axis);
            rot += wRel * dt;
            if (clutch) continue;
            var s = GearedMotor.Evaluate(motor, currentGear, wRel, (w.left ? leftT : rightT) * ramp);
            w.rb.AddTorque(axis * s.outputTorque);
            chassisRb.AddTorque(-axis * s.outputTorque); // reaction torque on the body
            energy += s.electricalPower * dt;
            instLoad += Mathf.Abs(s.current) / motor.StallCurrent;
        }
        wheelRotation += rot / whegs.Count;
        if (!clutch) load = Mathf.Lerp(load, instLoad / whegs.Count, dt / 0.4f);
        float k = dt / 0.8f;
        groundSpeed = Mathf.Lerp(groundSpeed, chassisRb.linearVelocity.x, k);
        legSpeed = Mathf.Lerp(legSpeed, rot / whegs.Count / dt, k);

        if (config.adaptive && !clutch) AdaptiveShift(dt);

        // Measurements
        Vector3 pos = ct.position;
        distance = Mathf.Max(0f, Mathf.Min(pos.x, finishX) - startX);
        Vector3 n = TerrainNormal(pos.x);
        maxTilt = Mathf.Max(maxTilt, Vector3.Angle(ct.up, n));
        Vector3 av = chassisRb.angularVelocity;
        Vector3 wob = av - Vector3.Dot(av, Vector3.up) * Vector3.up;
        wobbleSq += wob.sqrMagnitude; wobbleSamples++;

        historyTimer += dt;
        if (historyTimer >= 0.25f)
        {
            historyTimer = 0f;
            history.Enqueue(new Vector3(elapsed, pos.x, wheelRotation));
            while (history.Count > 1 && history.Peek().x < elapsed - StallWindow) history.Dequeue();
        }

        // Outcomes / error diagnosis
        if (pos.x >= finishX) { Finish(RunStatus.Completed, "Completed"); return; }
        if (Vector3.Dot(ct.up, n) < 0.2f) tipTimer += dt; else tipTimer = 0f;
        if (tipTimer > 1f) { Finish(RunStatus.Failed, "Tipped over"); return; }
        if (pos.y < -1.5f) { Finish(RunStatus.Failed, "Fell off the track"); return; }
        if (Mathf.Abs(pos.z - laneZ) > laneHalfWidth) { Finish(RunStatus.Failed, "Drove off the track"); return; }
        if (elapsed > StallWindow + 0.5f && history.Count > 0)
        {
            Vector3 old = history.Peek();
            if (elapsed - old.x >= StallWindow - 0.3f && pos.x - old.y < 0.15f)
            {
                bool legsTurning = (wheelRotation - old.z) * WhegRadius > 0.4f;
                Finish(RunStatus.Failed, legsTurning ? "Stuck (legs slipping)" : "Stalled (motor too weak)");
                return;
            }
        }
        if (elapsed >= evalTime) { Finish(RunStatus.Failed, "Out of time"); return; }
    }

    void AdaptiveShift(float dt)
    {
        shiftCooldown -= dt;
        if (shiftCooldown > 0f) return;
        bool inSpeedGear = Mathf.Approximately(currentGear, config.speedGear);
        // Downshift to torque when the motors are heavily loaded or the legs are slipping (traction control)
        if (inSpeedGear && elapsed > 1.5f && (load > 0.65f || Slip > 0.55f)) Shift(config.torqueGear);
        // Upshift to speed when cruising easily: light load, good grip, already near torque-gear top speed
        else if (!inSpeedGear && load < 0.3f && Slip < 0.25f && groundSpeed > 0.6f) Shift(config.speedGear);
    }

    void Shift(float gear)
    {
        currentGear = gear;
        gearShifts++;
        shiftClutch = 0.15f;
        shiftCooldown = 1.5f;
    }

    Vector3 TerrainNormal(float x)
    {
        if (x >= rampStartX && x <= rampEndX) return Quaternion.Euler(0f, 0f, slopeAngle) * Vector3.up;
        return Vector3.up;
    }

    void Finish(RunStatus s, string why)
    {
        status = s;
        outcome = why;
        foreach (var b in bodies) b.isKinematic = true; // freeze where it ended
    }
}
