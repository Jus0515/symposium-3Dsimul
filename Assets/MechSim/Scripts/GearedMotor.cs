using UnityEngine;

/// <summary>
/// DC motor specification. Identical for every mech (controlled variable).
/// Linear DC motor model: I = (V - Ke*w) / R,  tau = Kt * I   (Kt = Ke in SI units)
/// </summary>
[System.Serializable]
public class MotorSpec
{
    public float voltage = 24f;          // V   supply voltage
    public float torqueConstant = 0.04f; // N*m/A  (= back-EMF constant V*s/rad)
    public float resistance = 3f;        // Ohm armature resistance
    public float gearEfficiency = 0.8f;  // eta  transmission efficiency

    public float FreeSpeed => voltage / torqueConstant;        // rad/s at the motor shaft (no load)
    public float StallCurrent => voltage / resistance;         // A
    public float StallTorque => torqueConstant * StallCurrent; // N*m at the motor shaft
}

public struct MotorState
{
    public float motorSpeed;      // rad/s at motor shaft
    public float current;         // A
    public float motorTorque;     // N*m at motor shaft
    public float outputTorque;    // N*m after the gearbox
    public float electricalPower; // W drawn from the battery (>= 0)
}

/// <summary>
/// Gear rule from the research plan (controlled "gear ratio rule"):
///   w_out   = w_in / n            ->  motor speed = n * output speed
///   tau_out = eta * n * tau_in
/// </summary>
public static class GearedMotor
{
    public static MotorState Evaluate(MotorSpec spec, float gearRatio, float outputSpeed, float throttle)
    {
        MotorState s;
        s.motorSpeed = outputSpeed * gearRatio;
        float v = spec.voltage * Mathf.Clamp(throttle, -1f, 1f);
        float i = (v - spec.torqueConstant * s.motorSpeed) / spec.resistance;
        s.current = Mathf.Clamp(i, -spec.StallCurrent, spec.StallCurrent);
        s.motorTorque = spec.torqueConstant * s.current;
        s.outputTorque = spec.gearEfficiency * gearRatio * s.motorTorque;
        s.electricalPower = Mathf.Max(0f, v * s.current);
        return s;
    }

    /// Theoretical output free speed (rad/s) for a gear ratio.
    public static float OutputFreeSpeed(MotorSpec spec, float n) => spec.FreeSpeed / n;

    /// Theoretical output stall torque (N*m) for a gear ratio.
    public static float OutputStallTorque(MotorSpec spec, float n) => spec.gearEfficiency * n * spec.StallTorque;
}
