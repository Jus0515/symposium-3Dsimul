using UnityEngine;

/// <summary>
/// DC motor model (same motor for every trial).
///   current      I   = (V - Ke * w_motor) / R
///   motor torque τm  = Kt * I
/// Straight-line torque-speed curve: full torque when stopped, zero torque at free speed.
/// </summary>
[System.Serializable]
public class MotorSpec
{
    public float voltage = 12f;          // V
    public float torqueConstant = 0.04f; // N·m/A  (= back-EMF constant V·s/rad)
    public float resistance = 4f;        // Ω
    public float gearEfficiency = 0.8f;  // η

    public float FreeSpeed => voltage / torqueConstant;        // rad/s at the motor shaft
    public float StallCurrent => voltage / resistance;         // A
    public float StallTorque => torqueConstant * StallCurrent; // N·m at the motor shaft
}

public struct MotorState
{
    public float motorSpeed;      // rad/s at the motor shaft
    public float current;         // A
    public float motorTorque;     // N·m at the motor shaft
    public float outputTorque;    // N·m after the gearbox (at the leg)
    public float electricalPower; // W taken from the battery (never negative here)
}

/// <summary>
/// Gear rule from the research plan:
///   ω_out = ω_in / n        →  motor speed = n × leg speed
///   τ_out = η × n × τ_in
/// </summary>
public static class GearedMotor
{
    public static MotorState Evaluate(MotorSpec spec, float gearRatio, float legSpeed, float throttle)
    {
        MotorState s;
        s.motorSpeed = legSpeed * gearRatio;
        float v = spec.voltage * Mathf.Clamp(throttle, -1f, 1f);
        float i = (v - spec.torqueConstant * s.motorSpeed) / spec.resistance;
        s.current = Mathf.Clamp(i, -spec.StallCurrent, spec.StallCurrent);
        s.motorTorque = spec.torqueConstant * s.current;
        s.outputTorque = spec.gearEfficiency * gearRatio * s.motorTorque;
        s.electricalPower = Mathf.Max(0f, v * s.current);
        return s;
    }

    /// Leg speed with no load (rad/s) for gear ratio n.
    public static float LegFreeSpeed(MotorSpec spec, float n) => spec.FreeSpeed / n;

    /// Leg torque when stalled (N·m) for gear ratio n.
    public static float LegStallTorque(MotorSpec spec, float n) => spec.gearEfficiency * n * spec.StallTorque;
}
