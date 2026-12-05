# 3D Mech Gear-Ratio Simulation (Unity 6)

3D version of our Science Symposium project:
**"What conditions will maximize maneuverability of the mech in unpredicted environments?"**

The simulation tests the hypothesis that switching from a high-speed gear ratio to a high-torque
gear ratio makes the mech slower on flat ground, but more stable and more likely to finish on
rough or sloped ground.

## How to run

1. Open this folder with **Unity 6000.3** (Unity Hub → Add → this folder).
2. Open the scene `Assets/MechSim/MechSimulation.unity`.
3. Press **Play** and follow the 4-step setup:
   1. **Biome** – terrain (Plains / Hill / Rubble), hill steepness, rock size, ground friction
   2. **Strength** – motor torque, motor top speed, cargo, gearbox efficiency
   3. **Gears** – test 2–3 gear ratios (plus an optional adaptive gear), or sweep a range to find the best one
   4. **Test** – trials, track length, time limit
4. Watch the live progress, then read the results screen (hypothesis verdict + per-biome summary).

Every run is saved to `SimulationResults/mech_trials.csv` for analysis in Python (NumPy / Matplotlib).

## Variables

| Type | In the simulation |
|---|---|
| Independent | Gear ratio, terrain |
| Dependent | Speed, completion rate, time, errors (stalled / slipping / tipped over / off track / out of time), stride length, cadence, energy per metre, tilt |
| Controlled | Robot body and legs, motor, ground friction, gravity (9.81 m/s²), starting posture, identical terrain per trial, time limit, gear rule |

Gear rule used: `ω_out = ω_in / n`, `τ_out = η · n · τ_in`, with a linear DC-motor model.

## Code

`Assets/MechSim/Scripts/`

- `GearedMotor.cs` – DC motor + gearbox model
- `MechRobot.cs` – 4-leg "wheg" mech: physics, measurements, error detection, adaptive shifting
- `CourseBuilder.cs` – builds the Plains / Hill / Rubble test lanes
- `ExperimentManager.cs` – setup screens, running the experiment, results, CSV export
- `SimCamera.cs` – orbit / follow camera

Robot size and motor values are modelling choices, not measurements of a real robot.
