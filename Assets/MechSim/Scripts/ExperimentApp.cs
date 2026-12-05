using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

/// <summary>One planned trial.</summary>
public class TrialSpec
{
    public GearSetup gear;
    public TerrainKind terrain;
    public int trial;        // 1, 2, 3 ...
    public int seed;         // decides the random parts of this trial (same for every gear)
    public float legStartDeg;
    public int roughSeed;
}

/// <summary>Measured result of one trial (one row of the CSV).</summary>
public class TrialResult
{
    public TrialSpec spec;
    public bool completed;
    public string outcome;
    public float time, distance, speed, energy, cot, maxTilt, tiltRms, steps, cadence, stride;
    public int shifts;
}

/// <summary>
/// Runs the experiment: gear ratios × terrains × trials.
///
/// How a run works
///   • Trials run ONE AT A TIME. Each trial builds a fresh course and a fresh robot, so robots never
///     share a physics scene and cannot affect each other.
///   • Physics is stepped by this script (Physics.Simulate) with a fixed time step, so a trial gives the
///     same numbers whether you watch it in real time or run it fast.
///   • Trials differ only in what you allow on screen ("trial-to-trial variation"): the leg starting angle
///     and the layout of rough ground. Trial k uses the SAME random values for every gear (fair comparison).
///     Turn variation off and every trial repeats exactly.
/// </summary>
public class ExperimentApp : MonoBehaviour
{
    // ======================= CONTROLLED VARIABLES (Inspector only) =======================
    [Header("Controlled variables: same for every trial (edit before pressing Play)")]
    public RobotDesign robot = new RobotDesign();
    public FailureRules rules = new FailureRules();
    [Tooltip("Friction coefficient of the ground and the legs")] [Range(0.1f, 1.5f)] public float groundFriction = 0.8f;
    public float gravity = 9.81f;
    [Tooltip("Physics time step (s). Smaller = more accurate but slower.")] public float timeStep = 0.0025f;

    // ======================= EXPERIMENT (also editable on screen) =======================
    [Header("Experiment defaults (can also be changed on screen)")]
    public List<float> gearRatios = new List<float> { 20f, 50f, 100f };
    public bool includeAdaptive = false;
    public bool useFlat = true, useSlope = true, useSteps = false, useRough = false;
    public TerrainSettings terrain = new TerrainSettings();
    public int trialsPerCondition = 5;
    public float courseLength = 10f;
    public float timeLimit = 60f;
    public bool randomLegStart = true;
    public bool newRoughLayoutEachTrial = true;
    public int baseSeed = 1;

    // ======================= runtime =======================
    enum Mode { Idle, Experiment, Watch }
    Mode mode = Mode.Idle;
    static readonly string[] SpeedNames = { "Fast", "×0.5", "×1", "×2", "×4" };
    static readonly float[] SpeedValues = { -1f, 0.5f, 1f, 2f, 4f };
    int viewSpeed = 2;
    bool paused, stopRequested, showPanels = true;
    float stepAccumulator;

    GameObject world;
    Course course;
    Mech mech;
    PhysicsMaterial groundMat;
    MotorSpec motor;
    SimCamera cam;

    List<TrialSpec> plan = new List<TrialSpec>();
    int planIndex;
    readonly List<TrialResult> results = new List<TrialResult>();
    List<Summary> summaries = new List<Summary>();
    List<GearSetup> resultGears = new List<GearSetup>();
    List<TerrainKind> resultTerrains = new List<TerrainKind>();
    string savedMsg = "", bestMsg = "", lastWatchMsg = "";

    // watch-one-run choices
    int watchGear, watchTerrain, watchTrial = 1;

    // sweep helper
    float sweepFrom = 10f, sweepTo = 150f, sweepStep = 20f;

    class Summary
    {
        public GearSetup gear; public TerrainKind terrain;
        public int n, completed;
        public float meanSpeed = float.NaN, sdSpeed = float.NaN, meanTime = float.NaN, meanCot = float.NaN, meanMaxTilt;
        public string topFailure = "";
        public float Rate => n > 0 ? (float)completed / n : 0f;
    }

    static readonly CultureInfo CI = CultureInfo.InvariantCulture;

    // ================================================================== lifecycle
    void Awake()
    {
        Physics.simulationMode = SimulationMode.Script; // we step physics ourselves
        Application.runInBackground = true;
        var mainCam = Camera.main;
        if (mainCam == null)
        {
            var go = new GameObject("Main Camera") { tag = "MainCamera" };
            mainCam = go.AddComponent<Camera>();
        }
        cam = mainCam.GetComponent<SimCamera>();
        if (cam == null) cam = mainCam.gameObject.AddComponent<SimCamera>();
    }

    void OnDestroy() => Physics.simulationMode = SimulationMode.FixedUpdate;

    void Start()
    {
        if (gearRatios.Count == 0) gearRatios.Add(50f);
        var specs = new TrialSpec
        {
            gear = BuildGearSetups()[0], terrain = SelectedTerrains().FirstOrDefault(), trial = 1, seed = baseSeed * 1000 + 1,
        };
        StartCoroutine(BuildWorld(specs)); // preview only, no physics steps
    }

    Action pendingAction; // buttons only queue actions; they run in Update (keeps IMGUI layout consistent)

    void Update()
    {
        if (pendingAction != null) { var a = pendingAction; pendingAction = null; a(); }
        if (mode == Mode.Idle || mech == null || paused) return;
        AdvancePhysics();
    }

    // ================================================================== plan
    List<GearSetup> BuildGearSetups()
    {
        var list = new List<GearSetup>();
        for (int i = 0; i < gearRatios.Count; i++)
            list.Add(new GearSetup
            {
                label = $"{Letter(i)}  1:{gearRatios[i].ToString("0.#", CI)}", gearRatio = gearRatios[i],
                color = Look.GearColors[i % Look.GearColors.Length]
            });
        if (includeAdaptive && gearRatios.Count >= 2)
        {
            float lo = gearRatios.Min(), hi = gearRatios.Max();
            list.Add(new GearSetup
            {
                label = $"Auto  1:{lo.ToString("0.#", CI)}/1:{hi.ToString("0.#", CI)}", adaptive = true,
                gearRatio = lo, speedGear = lo, torqueGear = hi, color = Look.AdaptiveColor
            });
        }
        return list;
    }

    static string Letter(int i) => ((char)('A' + i)).ToString();

    List<TerrainKind> SelectedTerrains()
    {
        var t = new List<TerrainKind>();
        if (useFlat) t.Add(TerrainKind.Flat);
        if (useSlope) t.Add(TerrainKind.Slope);
        if (useSteps) t.Add(TerrainKind.Steps);
        if (useRough) t.Add(TerrainKind.Rough);
        return t;
    }

    TrialSpec MakeSpec(GearSetup g, TerrainKind t, int trial)
    {
        int seed = baseSeed * 1000 + trial;
        var rng = new System.Random(seed);
        float leg = randomLegStart ? (float)rng.NextDouble() * 360f / robot.spokes : 0f;
        return new TrialSpec
        {
            gear = g, terrain = t, trial = trial, seed = seed, legStartDeg = leg,
            roughSeed = newRoughLayoutEachTrial ? seed : baseSeed * 1000,
        };
    }

    // ================================================================== running
    void StartExperiment()
    {
        var gears = BuildGearSetups();
        var terrains = SelectedTerrains();
        if (gears.Count == 0 || terrains.Count == 0) return;
        plan = new List<TrialSpec>();
        foreach (var t in terrains)
            for (int k = 1; k <= trialsPerCondition; k++)
                foreach (var g in gears)
                    plan.Add(MakeSpec(g, t, k));
        results.Clear();
        summaries.Clear();
        resultGears = gears;
        resultTerrains = terrains;
        savedMsg = bestMsg = "";
        if (viewSpeed == 2) viewSpeed = 0; // default to fast for a full experiment
        StartCoroutine(RunPlan(Mode.Experiment));
    }

    void ShowPreview()
    {
        if (mode != Mode.Idle) return;
        motor = robot.BuildMotor();
        var gs = BuildGearSetups();
        StartCoroutine(BuildWorld(new TrialSpec { gear = gs[0], terrain = SelectedTerrains().FirstOrDefault(), trial = 1, seed = baseSeed * 1000 + 1 }));
    }

    void StartWatch()
    {
        var gears = BuildGearSetups();
        var terrains = SelectedTerrains();
        if (gears.Count == 0 || terrains.Count == 0) return;
        var g = gears[Mathf.Clamp(watchGear, 0, gears.Count - 1)];
        var t = terrains[Mathf.Clamp(watchTerrain, 0, terrains.Count - 1)];
        plan = new List<TrialSpec> { MakeSpec(g, t, Mathf.Max(1, watchTrial)) };
        lastWatchMsg = "";
        if (viewSpeed == 0) viewSpeed = 2;
        StartCoroutine(RunPlan(Mode.Watch));
    }

    IEnumerator RunPlan(Mode m)
    {
        mode = m;
        stopRequested = false;
        paused = false;
        motor = robot.BuildMotor();
        for (planIndex = 0; planIndex < plan.Count && !stopRequested; planIndex++)
        {
            var spec = plan[planIndex];
            yield return BuildWorld(spec);
            stepAccumulator = 0f;
            while (!mech.Done && !stopRequested) yield return null; // Update() advances the physics
            if (stopRequested) break;

            var r = MakeResult(spec, mech);
            if (m == Mode.Experiment) results.Add(r);
            else lastWatchMsg = $"{spec.gear.label} on {terrain.Describe(spec.terrain)}, trial {spec.trial}: {Describe(r)}";
            if (SpeedValues[viewSpeed] > 0f) yield return new WaitForSecondsRealtime(0.6f); // let the viewer see the end
        }
        if (m == Mode.Experiment && results.Count > 0)
        {
            summaries = BuildSummaries();
            bestMsg = BestGearMessage();
            WriteCsv(stopRequested);
        }
        mode = Mode.Idle;
    }

    IEnumerator BuildWorld(TrialSpec spec)
    {
        if (world != null)
        {
            course?.Dispose();
            Destroy(world);
            world = null; mech = null; course = null;
            yield return null; // wait until the old objects are really gone
        }
        Physics.gravity = new Vector3(0f, -gravity, 0f);
        if (groundMat == null) groundMat = new PhysicsMaterial("Ground and legs");
        groundMat.staticFriction = groundMat.dynamicFriction = groundFriction;
        groundMat.bounciness = 0f;
        groundMat.frictionCombine = PhysicsMaterialCombine.Average;
        groundMat.bounceCombine = PhysicsMaterialCombine.Minimum;
        if (motor == null) motor = robot.BuildMotor();

        world = new GameObject("World (rebuilt every trial)");
        course = Course.Build(world.transform, spec.terrain, terrain, courseLength, spec.roughSeed, groundMat);
        mech = Mech.Spawn(world.transform, robot, motor, rules, course, spec.gear, spec.legStartDeg, timeLimit, groundMat);
        Physics.SyncTransforms();
        cam.Follow(mech.ChassisTransform, true);
    }

    void AdvancePhysics()
    {
        float dt = timeStep;
        float speed = SpeedValues[viewSpeed];
        if (speed < 0f)
        {
            // Fast: simulate as many steps as fit into ~14 ms of real time per frame
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!mech.Done && sw.Elapsed.TotalMilliseconds < 14.0) StepOnce(dt);
        }
        else
        {
            stepAccumulator += Mathf.Min(Time.unscaledDeltaTime, 0.1f) * speed;
            while (stepAccumulator >= dt && !mech.Done)
            {
                StepOnce(dt);
                stepAccumulator -= dt;
            }
        }
    }

    void StepOnce(float dt)
    {
        mech.Step(dt);
        Physics.Simulate(dt);
    }

    TrialResult MakeResult(TrialSpec s, Mech m) => new TrialResult
    {
        spec = s, completed = m.status == RunStatus.Completed, outcome = m.outcome,
        time = m.elapsed, distance = m.distance, speed = m.AvgSpeed, energy = m.energy, cot = m.CostOfTransport,
        maxTilt = m.maxTilt, tiltRms = m.TiltRms, steps = m.Steps, cadence = m.Cadence, stride = m.StrideLength,
        shifts = m.gearShifts,
    };

    static string Describe(TrialResult r) =>
        r.completed ? $"finished in {r.time:0.0} s ({r.speed:0.00} m/s)" : $"{r.outcome} after {r.distance:0.0} m";

    // ================================================================== analysis
    List<Summary> BuildSummaries()
    {
        var list = new List<Summary>();
        foreach (var t in resultTerrains)
            foreach (var g in resultGears)
            {
                var rs = results.Where(r => r.spec.terrain == t && r.spec.gear == g).ToList();
                if (rs.Count == 0) continue;
                var s = new Summary { gear = g, terrain = t, n = rs.Count, completed = rs.Count(r => r.completed) };
                var done = rs.Where(r => r.completed).Select(r => r.speed).ToList();
                if (done.Count > 0)
                {
                    s.meanSpeed = done.Average();
                    s.sdSpeed = done.Count > 1 ? Mathf.Sqrt(done.Sum(v => (v - s.meanSpeed) * (v - s.meanSpeed)) / (done.Count - 1)) : 0f;
                    s.meanTime = rs.Where(r => r.completed).Average(r => r.time);
                }
                var moved = rs.Where(r => r.distance > 0.5f).ToList();
                if (moved.Count > 0) s.meanCot = moved.Average(r => r.cot);
                s.meanMaxTilt = rs.Average(r => r.maxTilt);
                var fails = rs.Where(r => !r.completed).GroupBy(r => r.outcome).OrderByDescending(x => x.Count()).FirstOrDefault();
                s.topFailure = fails == null ? "-" : $"{fails.Key} ×{fails.Count()}";
                list.Add(s);
            }
        return list;
    }

    /// Decision rule (decide it BEFORE looking at results):
    /// a gear must finish at least 90% of runs on every terrain; among those, the fastest on Flat wins
    /// (or the fastest on average if Flat was not tested).
    string BestGearMessage()
    {
        var ok = resultGears.Where(g => resultTerrains.All(t =>
        {
            var s = summaries.FirstOrDefault(x => x.gear == g && x.terrain == t);
            return s != null && s.Rate >= 0.9f;
        })).ToList();
        if (ok.Count == 0) return "No gear finished 90% of its runs on every terrain. Try other gear ratios or easier terrain.";
        float Score(GearSetup g)
        {
            var flat = summaries.FirstOrDefault(x => x.gear == g && x.terrain == TerrainKind.Flat);
            if (flat != null) return flat.meanSpeed;
            return summaries.Where(x => x.gear == g).Average(x => x.meanSpeed);
        }
        var best = ok.OrderByDescending(Score).First();
        return $"Best gear by the rule: {best.label.Replace("  ", " ")}  ({ok.Count} of {resultGears.Count} gears passed the 90% rule)";
    }

    // ================================================================== CSV
    void WriteCsv(bool partial)
    {
        try
        {
            string dir = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "SimulationResults"));
            Directory.CreateDirectory(dir);
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss", CI) + (partial ? "_partial" : "");
            string F(float v) => float.IsNaN(v) ? "" : v.ToString("0.####", CI);
            string Q(string s) => "\"" + s.Replace("\"", "'") + "\"";

            var sb = new StringBuilder();
            sb.AppendLine("terrain,terrain_value,gear_label,gear_ratio,adaptive,trial,seed,leg_start_deg,completed,outcome," +
                          "time_s,distance_m,avg_speed_mps,energy_J,cost_of_transport,max_tilt_deg,tilt_rms_deg,steps,cadence_steps_per_s,stride_m,gear_shifts," +
                          "robot_type,total_mass_kg,spokes,leg_radius_m,motor_stall_torque_Nm,motor_free_rpm,gear_efficiency,friction,gravity,time_step_s,course_length_m,time_limit_s");
            foreach (var r in results)
            {
                var s = r.spec;
                sb.AppendLine(string.Join(",", new[]
                {
                    s.terrain.ToString(), F(terrain.Value(s.terrain)), Q(s.gear.label), F(s.gear.adaptive ? s.gear.speedGear : s.gear.gearRatio),
                    s.gear.adaptive ? "1" : "0", s.trial.ToString(CI), s.seed.ToString(CI), F(s.legStartDeg),
                    r.completed ? "1" : "0", Q(r.outcome), F(r.time), F(r.distance), F(r.speed), F(r.energy), F(r.cot),
                    F(r.maxTilt), F(r.tiltRms), F(r.steps), F(r.cadence), F(r.stride), r.shifts.ToString(CI),
                    robot.locomotion.ToString(), F(robot.TotalMass), robot.spokes.ToString(CI), F(robot.legRadius), F(robot.motorStallTorque), F(robot.motorFreeRpm),
                    F(robot.gearEfficiency), F(groundFriction), F(gravity), F(timeStep), F(courseLength), F(timeLimit),
                }));
            }
            string trialsPath = Path.Combine(dir, $"trials_{stamp}.csv");
            File.WriteAllText(trialsPath, sb.ToString());

            var ss = new StringBuilder();
            ss.AppendLine("terrain,gear_label,gear_ratio,adaptive,runs,completed,completion_rate,mean_speed_mps,sd_speed_mps,mean_time_s,mean_cost_of_transport,mean_max_tilt_deg,most_common_failure");
            foreach (var s in summaries)
                ss.AppendLine(string.Join(",", new[]
                {
                    s.terrain.ToString(), Q(s.gear.label), F(s.gear.adaptive ? s.gear.speedGear : s.gear.gearRatio), s.gear.adaptive ? "1" : "0",
                    s.n.ToString(CI), s.completed.ToString(CI), F(s.Rate), F(s.meanSpeed), F(s.sdSpeed), F(s.meanTime), F(s.meanCot),
                    F(s.meanMaxTilt), Q(s.topFailure),
                }));
            File.WriteAllText(Path.Combine(dir, $"summary_{stamp}.csv"), ss.ToString());
            savedMsg = $"Saved: SimulationResults/trials_{stamp}.csv (+ summary)";
        }
        catch (Exception e)
        {
            savedMsg = "Could not save CSV: " + e.Message;
        }
    }

    // ================================================================== GUI
    GUIStyle sPanel, sTitle, sHead, sBody, sHint, sCell, sCellHead, sButton, sBig, sField, sToggle, sSmallBtn, sSelect, sCheckOn, sCheckOff;
    Texture2D texPanel;
    readonly Dictionary<string, string> fieldText = new Dictionary<string, string>();
    Vector2 scrollLeft, scrollRight;
    Rect leftRect, rightRect, hudRect;

    void Styles()
    {
        if (sPanel != null) return;
        texPanel = MakeTex(new Color(0.08f, 0.09f, 0.11f, 0.92f));
        sPanel = new GUIStyle { padding = new RectOffset(14, 14, 10, 10) };
        sPanel.normal.background = texPanel;
        sTitle = Lbl(20, FontStyle.Bold, Color.white);
        sHead = Lbl(15, FontStyle.Bold, new Color(1f, 0.83f, 0.4f));
        sBody = Lbl(14, FontStyle.Normal, new Color(0.93f, 0.94f, 0.96f));
        sHint = Lbl(12, FontStyle.Normal, new Color(0.66f, 0.70f, 0.76f));
        sCell = Lbl(13, FontStyle.Normal, new Color(0.93f, 0.94f, 0.96f)); sCell.wordWrap = false; sCell.clipping = TextClipping.Clip;
        sCellHead = Lbl(12, FontStyle.Bold, new Color(1f, 0.83f, 0.4f)); sCellHead.wordWrap = false;
        sButton = new GUIStyle(GUI.skin.button) { fontSize = 14, padding = new RectOffset(10, 10, 5, 5) };
        sSmallBtn = new GUIStyle(GUI.skin.button) { fontSize = 12, padding = new RectOffset(6, 6, 2, 2) };
        sBig = new GUIStyle(GUI.skin.button) { fontSize = 17, fontStyle = FontStyle.Bold, padding = new RectOffset(16, 16, 9, 9) };
        sField = new GUIStyle(GUI.skin.textField) { fontSize = 14, alignment = TextAnchor.MiddleCenter };
        sToggle = new GUIStyle(GUI.skin.toggle) { fontSize = 14, wordWrap = true };
        sCheckOn = new GUIStyle(GUI.skin.label) { fontSize = 14, wordWrap = true, fontStyle = FontStyle.Bold };
        sCheckOn.normal.textColor = sCheckOn.hover.textColor = new Color(0.55f, 0.85f, 1f);
        sCheckOff = new GUIStyle(sCheckOn) { fontStyle = FontStyle.Normal };
        sCheckOff.normal.textColor = new Color(0.62f, 0.65f, 0.70f); sCheckOff.hover.textColor = Color.white;
        sSelect = new GUIStyle(sSmallBtn);
        sSelect.onNormal.background = sSelect.onHover.background = sSelect.onActive.background = MakeTex(new Color(0.20f, 0.45f, 0.80f));
        sSelect.onNormal.textColor = sSelect.onHover.textColor = Color.white;
        sToggle.normal.textColor = sToggle.onNormal.textColor = sToggle.hover.textColor = sToggle.onHover.textColor = Color.white;
    }

    static Texture2D MakeTex(Color c) { var t = new Texture2D(1, 1); t.SetPixel(0, 0, c); t.Apply(); return t; }

    static GUIStyle Lbl(int size, FontStyle fs, Color c)
    {
        var s = new GUIStyle(GUI.skin.label) { fontSize = size, fontStyle = fs, wordWrap = true, richText = true };
        s.normal.textColor = c;
        return s;
    }

    void OnGUI()
    {
        Styles();
        float scale = Mathf.Clamp(Screen.height / 900f, 0.7f, 2.5f);
        HandleCameraAndKeys(scale);
        GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
        float W = Screen.width / scale, H = Screen.height / scale;

        if (!showPanels)
        {
            GUI.Label(new Rect(10, 10, 300, 24), "Press H to show the panels", sHint);
            return;
        }

        leftRect = new Rect(10, 10, 410, H - 20);
        bool hasResults = results.Count > 0;
        rightRect = hasResults ? new Rect(W - 600, 10, 590, H - 20) : Rect.zero;
        float hudLeft = leftRect.xMax + 10, hudRight = hasResults ? rightRect.x - 10 : W - 10;
        hudRect = new Rect(hudLeft, 10, Mathf.Min(520, hudRight - hudLeft), mode == Mode.Idle ? 0 : 168);

        DrawSetup(leftRect);
        if (mode != Mode.Idle && hudRect.width > 200) DrawHud(hudRect);
        if (hasResults) DrawResults(rightRect);
    }

    void HandleCameraAndKeys(float scale)
    {
        var e = Event.current;
        Vector2 gp = e.mousePosition / scale;
        bool overPanel = showPanels && (leftRect.Contains(gp) || rightRect.Contains(gp) || hudRect.Contains(gp));
        if (e.type == EventType.MouseDrag && e.button == 1 && !overPanel) { cam.Orbit(e.delta); e.Use(); }
        else if (e.type == EventType.ScrollWheel && !overPanel) { cam.Zoom(e.delta.y); e.Use(); }
        else if (e.type == EventType.KeyDown && GUIUtility.keyboardControl == 0)
        {
            if (e.keyCode == KeyCode.H) { showPanels = !showPanels; e.Use(); }
            else if (e.keyCode == KeyCode.Space && mode != Mode.Idle) { paused = !paused; e.Use(); }
            else if (e.keyCode == KeyCode.R) { cam.ResetView(); e.Use(); }
        }
    }

    // ---------------------------------------------------------------- left: setup
    void DrawSetup(Rect r)
    {
        GUILayout.BeginArea(r, sPanel);
        scrollLeft = GUILayout.BeginScrollView(scrollLeft, false, false, GUIStyle.none, GUI.skin.verticalScrollbar);
        GUILayout.Label("Mech Gear-Ratio Experiment", sTitle);
        GUILayout.Label("Only the gear ratio and the terrain change. Everything else stays the same.", sHint);

        GUI.enabled = mode == Mode.Idle;

        // 1. gears
        Section("Robot type (same for every trial)");
        int loco = GUILayout.Toolbar((int)robot.locomotion, new[] { "Whegs", "Wheels", "Legs (4)" }, sSelect);
        if (loco != (int)robot.locomotion) { robot.locomotion = (Locomotion)loco; pendingAction = ShowPreview; }
        GUILayout.Label(
            robot.locomotion == Locomotion.Whegs ? "Wheel-legs: each spoke lands like a foot (Whegs II). 1 motor per wheg." :
            robot.locomotion == Locomotion.Wheels ? "Round wheels. 1 motor per wheel. Smoothest ride, no stepping." :
            "Four legs, hip + knee motor in each (8 motors). Trot gait: the gear sets how fast the joints can move. Legs are slower: try a longer time limit (120 s) or a gentler slope (10°).",
            sHint);

        Section("1. Gear ratios to compare (1 : n)");
        GUILayout.Label("Bigger n = slower legs, more torque (values per leg, from the gear rule).", sHint);
        int remove = -1;
        for (int i = 0; i < gearRatios.Count; i++)
        {
            GUILayout.BeginHorizontal();
            Swatch(Look.GearColors[i % Look.GearColors.Length]);
            GUILayout.Label(Letter(i), sBody, GUILayout.Width(16));
            GUILayout.Label("1 :", sBody, GUILayout.Width(26));
            gearRatios[i] = NumField("gear" + i, gearRatios[i], 1f, 2000f, 56);
            var m = robot.BuildMotor();
            float legRpm = GearedMotor.LegFreeSpeed(m, gearRatios[i]) * 60f / (2f * Mathf.PI);
            float legTorque = GearedMotor.LegStallTorque(m, gearRatios[i]);
            GUILayout.Label($"{(robot.locomotion == Locomotion.Legs ? "joint" : "leg")} max {legRpm:0} rpm · {legTorque:0.0} N·m", sHint, GUILayout.Width(170));
            if (gearRatios.Count > 1 && GUILayout.Button("X", sSmallBtn, GUILayout.Width(24))) remove = i;
            GUILayout.EndHorizontal();
        }
        if (remove >= 0) { gearRatios.RemoveAt(remove); ClearFields("gear"); }
        GUILayout.BeginHorizontal();
        if (gearRatios.Count < 8 && GUILayout.Button("+ Add gear", sSmallBtn, GUILayout.Width(90)))
        { gearRatios.Add(gearRatios.Count > 0 ? gearRatios.Max() * 1.5f : 50f); ClearFields("gear"); }
        GUILayout.FlexibleSpace();
        GUILayout.EndHorizontal();

        GUILayout.BeginHorizontal();
        GUILayout.Label("Sweep", sHint, GUILayout.Width(40));
        sweepFrom = NumField("swF", sweepFrom, 1f, 2000f, 44);
        GUILayout.Label("to", sHint, GUILayout.Width(16));
        sweepTo = NumField("swT", sweepTo, 1f, 2000f, 44);
        GUILayout.Label("step", sHint, GUILayout.Width(28));
        sweepStep = NumField("swS", sweepStep, 1f, 1000f, 40);
        if (GUILayout.Button("Fill list", sSmallBtn, GUILayout.Width(64)))
        {
            var list = new List<float>();
            for (float g = sweepFrom; g <= sweepTo + 1e-3f && list.Count < 8; g += sweepStep) list.Add(g);
            if (list.Count > 0) { gearRatios = list; ClearFields("gear"); }
        }
        GUILayout.EndHorizontal();
        GUILayout.Label("Sweep fills up to 8 gears (use it to look for the best ratio).", sHint);
        includeAdaptive = Check(includeAdaptive, "Add adaptive gear (lowest ↔ highest n)");

        // 2. terrains
        Section("2. Terrains");
        GUILayout.BeginHorizontal(); useFlat = Check(useFlat, "Flat", 110); GUILayout.EndHorizontal();
        GUILayout.BeginHorizontal();
        useSlope = Check(useSlope, "Slope", 110);
        terrain.slopeDeg = NumField("slope", terrain.slopeDeg, 0f, 45f, 50); GUILayout.Label("degrees", sHint);
        GUILayout.EndHorizontal();
        GUILayout.BeginHorizontal();
        useSteps = Check(useSteps, "Steps", 110);
        terrain.stepHeight = NumField("step", terrain.stepHeight * 100f, 0f, 30f, 50) / 100f; GUILayout.Label("cm per step", sHint);
        GUILayout.EndHorizontal();
        GUILayout.BeginHorizontal();
        useRough = Check(useRough, "Rough", 110);
        terrain.roughHeight = NumField("rough", terrain.roughHeight * 100f, 0f, 30f, 50) / 100f; GUILayout.Label("cm tallest bump", sHint);
        GUILayout.EndHorizontal();

        // 3. trials
        Section("3. Trials");
        Row("Trials per condition", () => trialsPerCondition = Mathf.RoundToInt(NumField("trials", trialsPerCondition, 1f, 100f, 50)));
        Row("Course length (m)", () => courseLength = NumField("len", courseLength, 3f, 50f, 50));
        Row("Time limit (s)", () => timeLimit = NumField("limit", timeLimit, 5f, 600f, 50));
        GUILayout.Label("Trial-to-trial variation (same for every gear):", sBody);
        randomLegStart = Check(randomLegStart, "Random leg starting angle");
        newRoughLayoutEachTrial = Check(newRoughLayoutEachTrial, "New rough-ground layout each trial");
        Row("Seed", () => baseSeed = Mathf.RoundToInt(NumField("seed", baseSeed, 0f, 99999f, 60)));
        GUILayout.Label("Both off → every trial repeats exactly (good for checking the simulation).", sHint);

        // controlled
        Section("Controlled (fixed, change in Inspector)");
        var mm = robot.BuildMotor();
        GUILayout.Label(
            $"Robot {robot.TotalMass:0.#} kg · {robot.Describe()} · {robot.MotorCount} motors\n" +
            $"Motor (all the same): stall {robot.motorStallTorque:0.###} N·m, free {robot.motorFreeRpm:0} rpm, η = {robot.gearEfficiency:0.##}\n" +
            $"Friction μ = {groundFriction:0.##} · gravity {gravity:0.##} m/s² · time step {timeStep * 1000f:0.#} ms\n" +
            $"Tipped: tilt > {rules.tipAngle:0}° for {rules.tipHoldTime:0.#} s · Stuck: < {rules.stuckDistance * 100f:0} cm in {rules.stuckWindow:0} s",
            sHint);

        // run
        var gs = BuildGearSetups();
        var ts = SelectedTerrains();
        int total = gs.Count * ts.Count * trialsPerCondition;
        GUILayout.Space(8);
        GUILayout.Label($"{gs.Count} gears × {ts.Count} terrains × {trialsPerCondition} trials = <b>{total} runs</b>", sBody);
        GUI.enabled = mode == Mode.Idle && total > 0;
        if (GUILayout.Button("Run experiment", sBig)) pendingAction = StartExperiment;

        // watch one
        Section("Watch one run (not saved)");
        GUI.enabled = mode == Mode.Idle && gs.Count > 0 && ts.Count > 0;
        if (gs.Count > 0) watchGear = GUILayout.SelectionGrid(Mathf.Clamp(watchGear, 0, gs.Count - 1), gs.Select(g => g.label.Replace("  ", " ")).ToArray(), 3, sSelect);
        if (ts.Count > 0) watchTerrain = GUILayout.SelectionGrid(Mathf.Clamp(watchTerrain, 0, ts.Count - 1), ts.Select(t => terrain.Describe(t)).ToArray(), 4, sSelect);
        GUILayout.BeginHorizontal();
        GUILayout.Label("Trial #", sBody, GUILayout.Width(50));
        watchTrial = Mathf.RoundToInt(NumField("wtrial", watchTrial, 1f, 100f, 44));
        if (GUILayout.Button("Watch", sButton)) pendingAction = StartWatch;
        GUILayout.EndHorizontal();
        if (lastWatchMsg != "") GUILayout.Label(lastWatchMsg, sHint);

        GUI.enabled = true;
        GUILayout.Space(6);
        GUILayout.Label("Right-drag: rotate view · Wheel: zoom · R: reset view · Space: pause · H: hide panels", sHint);
        GUILayout.EndScrollView();
        GUILayout.EndArea();
    }

    // Checkbox drawn as text so it is easy to see on the dark panel
    bool Check(bool value, string label, float width = -1f)
    {
        var style = value ? sCheckOn : sCheckOff;
        string text = (value ? "[x]  " : "[  ]  ") + label;
        bool clicked = width > 0f ? GUILayout.Button(text, style, GUILayout.Width(width)) : GUILayout.Button(text, style);
        return clicked ? !value : value;
    }

    void Section(string title) { GUILayout.Space(10); GUILayout.Label(title, sHead); }

    void Row(string label, Action field)
    {
        GUILayout.BeginHorizontal();
        GUILayout.Label(label, sBody, GUILayout.Width(170));
        field();
        GUILayout.FlexibleSpace();
        GUILayout.EndHorizontal();
    }

    float NumField(string key, float value, float min, float max, float width)
    {
        if (!fieldText.TryGetValue(key, out var text)) text = value.ToString("0.###", CI);
        string next = GUILayout.TextField(text, sField, GUILayout.Width(width));
        fieldText[key] = next;
        if (float.TryParse(next, NumberStyles.Float, CI, out var v)) return Mathf.Clamp(v, min, max);
        return value;
    }

    void ClearFields(string prefix)
    {
        foreach (var k in fieldText.Keys.Where(k => k.StartsWith(prefix)).ToList()) fieldText.Remove(k);
        GUIUtility.keyboardControl = 0;
    }

    void Swatch(Color c)
    {
        var rect = GUILayoutUtility.GetRect(14, 14, GUILayout.Width(14), GUILayout.Height(18));
        var old = GUI.color; GUI.color = c;
        GUI.DrawTexture(new Rect(rect.x, rect.y + 3, 12, 12), Texture2D.whiteTexture);
        GUI.color = old;
    }

    // ---------------------------------------------------------------- top: live
    void DrawHud(Rect r)
    {
        GUILayout.BeginArea(r, sPanel);
        var spec = plan.Count > 0 ? plan[Mathf.Clamp(planIndex, 0, plan.Count - 1)] : null;
        if (mode == Mode.Experiment)
        {
            GUILayout.Label($"Run {Mathf.Min(planIndex + 1, plan.Count)} / {plan.Count}", sHead);
            var bar = GUILayoutUtility.GetRect(100, 8, GUILayout.ExpandWidth(true));
            GUI.DrawTexture(bar, MakeOnce(ref texBarBg, new Color(0.25f, 0.27f, 0.31f)));
            GUI.DrawTexture(new Rect(bar.x, bar.y, bar.width * planIndex / Mathf.Max(1, plan.Count), bar.height), MakeOnce(ref texBarFg, new Color(0.35f, 0.75f, 0.45f)));
        }
        else GUILayout.Label("Watching one run", sHead);

        if (spec != null && mech != null)
        {
            GUILayout.Label($"<b>{spec.gear.label.Replace("  ", " ")}</b> · {terrain.Describe(spec.terrain)} · trial {spec.trial} (leg start {spec.legStartDeg:0}°)", sBody);
            string gearNow = spec.gear.adaptive ? $" · now 1:{mech.currentGear:0}" : "";
            GUILayout.Label(
                $"t = {mech.elapsed:0.0} s   distance {mech.distance:0.00} / {courseLength:0} m   speed {mech.liveSpeed:0.00} m/s\n" +
                $"motor {mech.liveMotorRpm:0} rpm   leg torque {mech.liveLegTorque:0.0} N·m   load {mech.liveLoad * 100f:0}%   tilt {mech.liveTilt:0}°{gearNow}",
                sCell);
            GUILayout.Label(mech.status == RunStatus.Settling ? "Settling on the ground..." : mech.outcome, sHint);
        }

        GUILayout.BeginHorizontal();
        GUILayout.Label("View", sHint, GUILayout.Width(34));
        viewSpeed = GUILayout.Toolbar(viewSpeed, SpeedNames, sSelect, GUILayout.Width(250));
        if (GUILayout.Button(paused ? "Resume" : "Pause", sSmallBtn, GUILayout.Width(64))) paused = !paused;
        if (GUILayout.Button("Stop", sSmallBtn, GUILayout.Width(50))) stopRequested = true;
        GUILayout.EndHorizontal();
        GUILayout.Label("The view speed does not change the results.", sHint);
        GUILayout.EndArea();
    }

    Texture2D texBarBg, texBarFg;
    static Texture2D MakeOnce(ref Texture2D t, Color c) { if (t == null) t = MakeTex(c); return t; }

    // ---------------------------------------------------------------- right: results
    void DrawResults(Rect r)
    {
        GUILayout.BeginArea(r, sPanel);
        scrollRight = GUILayout.BeginScrollView(scrollRight, false, false, GUIStyle.none, GUI.skin.verticalScrollbar);
        GUILayout.Label(mode == Mode.Experiment ? "Results so far" : "Results", sTitle);
        var sums = summaries.Count > 0 && mode != Mode.Experiment ? summaries : BuildSummaries();

        foreach (var t in resultTerrains)
        {
            var rows = sums.Where(s => s.terrain == t).ToList();
            if (rows.Count == 0) continue;
            GUILayout.Space(6);
            GUILayout.Label(terrain.Describe(t), sHead);
            GUILayout.BeginHorizontal();
            Cell("Gear", 120, sCellHead); Cell("Finished", 64, sCellHead); Cell("Speed m/s", 96, sCellHead);
            Cell("Time s", 52, sCellHead); Cell("CoT", 44, sCellHead); Cell("Max tilt", 58, sCellHead); Cell("Main failure", 120, sCellHead);
            GUILayout.EndHorizontal();
            foreach (var s in rows)
            {
                GUILayout.BeginHorizontal();
                Swatch(s.gear.color);
                Cell(s.gear.label.Replace("  ", " "), 106, sCell);
                Cell($"{s.completed}/{s.n}", 64, sCell);
                Cell(float.IsNaN(s.meanSpeed) ? "-" : $"{s.meanSpeed:0.00} ± {s.sdSpeed:0.00}", 96, sCell);
                Cell(float.IsNaN(s.meanTime) ? "-" : $"{s.meanTime:0.0}", 52, sCell);
                Cell(float.IsNaN(s.meanCot) ? "-" : $"{s.meanCot:0.00}", 44, sCell);
                Cell($"{s.meanMaxTilt:0}°", 58, sCell);
                Cell(s.topFailure, 120, sCell);
                GUILayout.EndHorizontal();
            }
        }
        GUILayout.Label("Speed = mean ± SD of finished runs only. CoT = energy ÷ (weight × distance), lower is more efficient.", sHint);

        var fixedGears = resultGears.Where(g => !g.adaptive).ToList();
        if (fixedGears.Count >= 2)
        {
            GUILayout.Space(8);
            GUILayout.Label("Average speed of finished runs vs gear ratio", sHead);
            Chart(sums, fixedGears, s => s.meanSpeed, "m/s", false);
            GUILayout.Label("Completion rate vs gear ratio", sHead);
            Chart(sums, fixedGears, s => s.Rate * 100f, "%", true);
            GUILayout.BeginHorizontal();
            foreach (var t in resultTerrains)
            {
                Swatch(Look.TerrainLineColor(t));
                GUILayout.Label(terrain.Describe(t), sHint, GUILayout.Width(110));
            }
            GUILayout.EndHorizontal();
        }

        if (bestMsg != "") { GUILayout.Space(8); GUILayout.Label(bestMsg, sBody); }
        GUILayout.Label("Rule: at least 90% finished on every terrain, then fastest on Flat. Decide your rule before you look at the results.", sHint);
        if (savedMsg != "") GUILayout.Label(savedMsg, sHint);
        GUILayout.EndScrollView();
        GUILayout.EndArea();
    }

    void Cell(string text, float w, GUIStyle s) => GUILayout.Label(text, s, GUILayout.Width(w));

    void Chart(List<Summary> sums, List<GearSetup> gears, Func<Summary, float> value, string unit, bool percent)
    {
        Rect area = GUILayoutUtility.GetRect(520, 150, GUILayout.Width(520), GUILayout.Height(150));
        Rect plot = new Rect(area.x + 44, area.y + 8, area.width - 60, area.height - 30);
        var old = GUI.color;
        GUI.color = new Color(1f, 1f, 1f, 0.06f);
        GUI.DrawTexture(plot, Texture2D.whiteTexture);
        GUI.color = old;

        float xMin = gears.Min(g => g.gearRatio), xMax = gears.Max(g => g.gearRatio);
        float yMax = percent ? 100f : 0.1f;
        if (!percent)
            foreach (var s in sums) { float v = value(s); if (!float.IsNaN(v)) yMax = Mathf.Max(yMax, v * 1.15f); }
        float X(float g) => plot.x + (xMax > xMin ? (g - xMin) / (xMax - xMin) : 0.5f) * plot.width;
        float Y(float v) => plot.yMax - Mathf.Clamp01(v / yMax) * plot.height;

        GUI.Label(new Rect(area.x, plot.y - 8, 42, 18), $"{yMax:0.##}", sHint);
        GUI.Label(new Rect(area.x, plot.yMax - 10, 42, 18), "0", sHint);
        GUI.Label(new Rect(area.x, plot.center.y - 9, 42, 18), unit, sHint);
        foreach (var g in gears)
            GUI.Label(new Rect(X(g.gearRatio) - 20, plot.yMax + 2, 40, 18), "1:" + g.gearRatio.ToString("0.#", CI), new GUIStyle(sHint) { alignment = TextAnchor.UpperCenter });

        foreach (var t in resultTerrains)
        {
            Color c = Look.TerrainLineColor(t);
            Vector2? prev = null;
            foreach (var g in gears.OrderBy(g => g.gearRatio))
            {
                var s = sums.FirstOrDefault(x => x.terrain == t && x.gear == g);
                if (s == null) { prev = null; continue; }
                float v = value(s);
                if (float.IsNaN(v)) { prev = null; continue; }
                var p = new Vector2(X(g.gearRatio), Y(v));
                if (prev.HasValue) Line(prev.Value, p, c, 2f);
                GUI.color = c;
                GUI.DrawTexture(new Rect(p.x - 3, p.y - 3, 6, 6), Texture2D.whiteTexture);
                GUI.color = old;
                prev = p;
            }
        }
    }

    // Draws a line as a row of small squares (works with any GUI scaling and inside scroll views)
    static void Line(Vector2 a, Vector2 b, Color c, float width)
    {
        if (Event.current.type != EventType.Repaint) return;
        var old = GUI.color;
        GUI.color = c;
        int n = Mathf.Max(1, Mathf.CeilToInt((b - a).magnitude / 1.5f));
        for (int i = 0; i <= n; i++)
        {
            Vector2 p = Vector2.Lerp(a, b, (float)i / n);
            GUI.DrawTexture(new Rect(p.x - width * 0.5f, p.y - width * 0.5f, width, width), Texture2D.whiteTexture);
        }
        GUI.color = old;
    }
}

/// <summary>Makes sure the app exists even if someone opens an empty scene.</summary>
static class ExperimentBootstrap
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Ensure()
    {
        if (UnityEngine.Object.FindAnyObjectByType<ExperimentApp>() == null)
            new GameObject("Experiment App").AddComponent<ExperimentApp>();
    }
}
