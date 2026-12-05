using System;
using UnityEngine;

/// <summary>How the robot moves. Pick one per experiment (it is a controlled variable).</summary>
public enum Locomotion { Whegs, Wheels, Legs }

/// <summary>
/// CONTROLLED VARIABLES. Everything here stays the same for every trial.
/// Only the gear ratio and the terrain change during an experiment.
/// Edit these in the Inspector (select "Experiment App" in the scene) before you press Play.
/// If you change any of them, run the whole experiment again.
/// </summary>
[Serializable]
public class RobotDesign
{
    [Header("Robot type (also selectable on screen)")]
    [Tooltip("Whegs = wheel-legs (Whegs II style). Wheels = round wheels. Legs = four legs with hip and knee joints.")]
    public Locomotion locomotion = Locomotion.Whegs;

    [Header("Body")]
    [Tooltip("Mass of the chassis (kg)")] public float chassisMass = 10f;
    [Tooltip("Extra cargo on the chassis (kg)")] public float payload = 0f;
    [Tooltip("Chassis box size: length (x), height (y), width (z) in metres")]
    public Vector3 chassisSize = new Vector3(0.8f, 0.12f, 0.44f);
    [Tooltip("Distance between the front and rear axle / hips (m)")] public float wheelbase = 0.6f;
    [Tooltip("Distance between the left and right legs or wheels (m)")] public float trackWidth = 0.56f;

    [Header("Whegs and wheels")]
    [Tooltip("Spokes per wheg. 3 = Whegs II style (Allen et al. 2003).")]
    [Range(2, 12)] public int spokes = 3;
    [Tooltip("Spoke length / wheel radius (m)")] public float legRadius = 0.2f;
    [Tooltip("Mass of one axle with its two whegs or wheels (kg)")] public float axleMass = 1f;
    [Tooltip("Whegs: left and right legs half a step apart, diagonal legs together (Mini-Whegs gait).")]
    public bool diagonalPairs = true;

    [Header("Legs (four legs, hip + knee motor in each)")]
    [Tooltip("Upper leg length (m)")] public float thighLength = 0.15f;
    [Tooltip("Lower leg length (m)")] public float shinLength = 0.15f;
    [Tooltip("Mass of one leg segment (kg)")] public float legSegmentMass = 0.3f;
    [Tooltip("How far each foot moves back along the ground in one step (m)")] public float strideLength = 0.12f;
    [Tooltip("Hip height above the foot while standing (m). Less than thigh + shin, so the knee stays bent.")] public float standHeight = 0.25f;
    [Tooltip("How high a foot is lifted while it swings forward (m)")] public float footLift = 0.10f;
    [Tooltip("How far a foot pushes down in the middle of a step, so it keeps touching uneven ground (m)")] public float stancePress = 0.03f;
    [Tooltip("Fastest step rhythm allowed (cycles per second)")] public float maxGaitHz = 2.5f;
    [Tooltip("Friction of the rubber feet. Where a foot touches the ground the larger of this and the ground friction is used.")]
    public float footFriction = 1.2f;
    [Tooltip("Joint servo stiffness: the motor gives full torque when the joint is this far (deg) from its target")]
    public float servoFullTorqueDeg = 6f;

    [Header("Motor (all motors identical)")]
    [Tooltip("Motor shaft torque when the motor is held still (N·m), before the gearbox")]
    public float motorStallTorque = 0.3f;
    [Tooltip("Motor shaft speed with no load (rpm), before the gearbox")]
    public float motorFreeRpm = 3000f;
    [Tooltip("Gearbox efficiency η (0-1)")] [Range(0.3f, 1f)] public float gearEfficiency = 0.8f;
    [Tooltip("Battery voltage (V). Only used to compute current and energy.")] public float voltage = 12f;
    [Tooltip("Inertia of the spinning motor rotor (kg·m²). Through the gearbox the joint feels n² times this.")]
    public float motorRotorInertia = 1e-5f;

    public const int MotorsPerAxle = 2; // left + right wheg/wheel on the same axle
    public const int Axles = 2;         // front + rear

    public int MotorCount => locomotion == Locomotion.Legs ? 8 : Axles * MotorsPerAxle;
    public float TotalMass => chassisMass + payload + (locomotion == Locomotion.Legs ? 8f * legSegmentMass : Axles * axleMass);
    public float StepAngle => 2f * Mathf.PI / spokes;                                 // rad per wheg step
    public float NoSlipStride => 2f * legRadius * Mathf.Sin(Mathf.PI / spokes);       // m per wheg step

    public string Describe() =>
        locomotion == Locomotion.Whegs ? $"4 whegs × {spokes} spokes · leg radius {legRadius * 100f:0} cm" :
        locomotion == Locomotion.Wheels ? $"4 wheels · radius {legRadius * 100f:0} cm" :
        $"4 legs (hip + knee) · {(thighLength + shinLength) * 100f:0} cm long";

    public MotorSpec BuildMotor()
    {
        float wFree = motorFreeRpm * 2f * Mathf.PI / 60f;
        var m = new MotorSpec { voltage = voltage, gearEfficiency = gearEfficiency };
        m.torqueConstant = voltage / wFree;                           // Kt = Ke = V / w_free
        m.resistance = m.torqueConstant * voltage / motorStallTorque; // tau_stall = Kt * V / R
        return m;
    }
}

/// <summary>Rules that decide when a trial ends. Also controlled.</summary>
[Serializable]
public class FailureRules
{
    [Tooltip("Body tilt (relative to the ground under it) that counts as tipped over (deg)")]
    public float tipAngle = 45f;
    [Tooltip("How long the tilt must last to count as tipped over (s)")]
    public float tipHoldTime = 0.5f;
    [Tooltip("Stuck if the robot moves less than this distance (m) ...")]
    public float stuckDistance = 0.05f;
    [Tooltip("... during this many seconds")]
    public float stuckWindow = 3f;
}
