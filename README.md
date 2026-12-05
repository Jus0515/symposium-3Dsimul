# Mech Gear-Ratio Simulation v2 (Unity 6)

Science Symposium project: **"What conditions will maximize maneuverability of the mech in unpredicted environments?"**

Only two things change in an experiment: the **gear ratio** and the **terrain**. Everything else is fixed.

## How to run

1. Unity Hub → Add → this folder. Open with Unity 6 (made for 6000.3).
2. Open `Assets/MechSim/MechSim.unity` and press **Play**.
3. Left panel: pick gear ratios, terrains, number of trials → **Run experiment**.
4. Results appear on the right (table + two graphs). The data is saved to `SimulationResults/trials_<date>.csv` and `summary_<date>.csv`.
5. Graphs for the poster: `python Analysis/plot_results.py`.

"Watch one run" plays one trial in real time (it is not saved). Use it to see why a run failed.

## How a run works

| | |
|---|---|
| One trial at a time | Each trial builds a new course and a new robot. Robots never share the physics world. |
| Same result at any view speed | The script steps the physics itself with a fixed time step (`Physics.Simulate`). "Fast" and "×1" give the same numbers. |
| Where trial-to-trial differences come from | Only two things, both shown on screen: the leg starting angle and the rough-ground layout. Trial *k* uses the same values for every gear. Turn both off and every trial repeats exactly. |
| Planar (side-view) physics | A joint to the world keeps the body from sliding or rolling sideways, so no steering is needed. Wheelies and flipping backwards are still simulated. (Rigidbody freeze constraints are not used: combined with hinge joints they made PhysX unstable.) |

## The robot

Pick the robot type at the top of the setup panel (or in the Inspector). All three use the same body, the same motor and the same gear rule.

| Type | Drive | Notes |
|---|---|---|
| **Whegs** (default) | 4 whegs, 1 motor each | see below |
| **Wheels** | 4 round wheels, 1 motor each | smoothest; needs the least torque |
| **Legs (4)** | 4 legs, hip + knee motor in each (8 motors) | trot gait (diagonal legs together). Each foot slides back along the ground, then lifts 10 cm and swings forward; joint angles come from inverse kinematics. Each joint is a servo that can never give more torque than its geared motor allows. The step rhythm comes from the gear (faster joints → faster steps). Rubber feet (μ = 1.2). |

### Whegs

Four **whegs** (wheel-legs). A wheg is turned by its motor like a wheel, but each spoke lands like a foot, so the robot takes real steps (stride, cadence). The 3-spoke design comes from Whegs II (Allen et al. 2003). Left and right legs on one axle are half a step apart and diagonal legs move together (Mini-Whegs gait), so a spoke is always pushing. Spoke count and gait can be changed in the Inspector (a large spoke count behaves like a wheel).

Motor model (same motor for every gear):

```
I = (V − Ke·ω_motor) / R        τ_motor = Kt·I
ω_motor = n·ω_leg               τ_leg = η·n·τ_motor
leg inertia += n² × rotor inertia   (the leg "feels" the spinning rotor through the gearbox)
```

Default motor (each of 4): stall 0.3 N·m, free 3000 rpm, η = 0.8, rotor inertia 1e-5 kg·m².

## Variables

| Type | In the simulation |
|---|---|
| Independent | Gear ratio n (list or sweep, optional adaptive gear); terrain: Flat, Slope (deg), Steps (cm), Rough (cm) |
| Dependent | Completed or not, failure type, time, average speed, energy, cost of transport, max tilt, tilt RMS, steps, cadence, stride |
| Controlled | Robot body and legs, motor, gearbox efficiency, friction, gravity, starting position, time step, time limit, failure rules (Inspector: select **Experiment App**) |

## When a trial ends

| Result | Rule (change in Inspector → Failure Rules) |
|---|---|
| Completed | Body centre crosses the finish line |
| Tipped over | Body tilt (relative to the ground under it) above 45° for 0.5 s |
| Stuck (legs slipping) | Less than 5 cm forward in 3 s while the legs keep turning |
| Stalled (motor too weak) | Less than 5 cm forward in 3 s and the legs barely turn |
| Out of time | Time limit reached |

## Test run (Unity 6.6, default robot, 12-02)

Average speed of finished runs (m/s). Every trial finished unless noted.

| Gear | Flat | Slope 20° | Steps 8 cm | Rough 10 cm |
|---|---|---|---|---|
| 1:10 | stalled | stalled | stalled | stalled |
| 1:20 | 1.07 | 0.48 | 1.02 | |
| 1:30 | 1.03 | 0.54 | 0.95 (1/2) | 0.95 |
| 1:50 | 0.97 | **0.69** | 0.84 | 0.91 |
| 1:100 | 0.57 | 0.49 | 0.55 (3/5, flipped) | |
| 1:150 | 0.39 | 0.35 | 0.38 | 0.38 |
| Adaptive 1:20/1:100 | 1.08 | 0.52 | 1.01 | |

Other robot types (2 trials each):

| Gear | Wheels: Flat / Slope 20° / Steps | Legs: Flat / Slope 10° / Steps (limit 120 s) |
|---|---|---|
| 1:10 | 3.08 / 1.28 / 1.58 | |
| 1:20 | 2.58 / **1.70** / **1.65** | cannot stand |
| 1:30 | 1.91 / 1.42 / 1.53 | 0.29 (1/2) / stuck / stuck |
| 1:50 | 1.21 / 1.00 / 1.11 | **0.45** / **0.28** / stuck |
| 1:75 | 0.82 / 0.71 / 0.77 | 0.22 / 0.17 / **0.20** |
| 1:100 | 0.62 / 0.55 / 0.59 | 0.20 / 0.18 / 0.19 |
| 1:150 | 0.41 / 0.38 / 0.40 | 0.12 / 0.12 / 0.12 |

Wheels need little torque, so low gears win almost everywhere. Legs need much more torque (they carry the body on bent knees), so low gears cannot stand up and only high gears climb steps. Going uphill most of the weight moves onto the rear legs, which is why legs are slow on slopes.

The best gear depends on the terrain: low n is fastest on flat ground, 1:50 is fastest on the slope, 1:10 cannot lift the body, and very high n can flip the robot on steps.

Adaptive rule (IMU + motor current): switch to the torque gear when the body tilts more than 8° or the motors are almost stalled; switch back when level (< 4°) and load < 50%.

## Code (`Assets/MechSim/Scripts/`)

| File | What it does |
|---|---|
| `RobotDesign.cs` | Controlled variables: body, legs, motor, failure rules |
| `GearedMotor.cs` | DC motor + gearbox model |
| `Course.cs` | Builds the test course from a side profile (Flat / Slope / Steps / Rough) |
| `Mech.cs` | The robot: physics, measurements, end-of-trial rules, adaptive gear |
| `ExperimentApp.cs` | Setup panel, running trials, results, CSV |
| `SimCamera.cs` | Follow camera |

Robot size and motor values are modelling choices, not measurements of a real robot.
