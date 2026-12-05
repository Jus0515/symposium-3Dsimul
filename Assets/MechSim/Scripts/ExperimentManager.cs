using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;
using UnityEngine.InputSystem;

/// <summary>
/// Mech gear-ratio experiment.
///   1. SETUP   - the user chooses biome, mech strength, gears and test settings (nothing is pre-chosen)
///   2. RUNNING - every mech shows a progress bar and a plain-language status
///   3. RESULTS - plain-English summary per biome + hypothesis check, detailed numbers on demand
/// Independent variables : gear ratio, terrain (biome)
/// Dependent variables   : speed, completion, time, errors, stride, cadence, energy, tilt
/// Controlled variables  : robot structure, gravity, friction, starting posture, time limit, gear rule
/// </summary>
public class ExperimentManager : MonoBehaviour
{
    enum AppState { Setup, Running, Results }
    enum CompareMode { None, Gears, Sweep }

    // ---------------- user answers (required ones start unanswered) ----------------
    bool useFlat, useSlope, useRough;
    float slopeAngle = 20f, rockHeight = 0.20f;
    float friction = 0.65f;
    float stallTorque = 0.5f, topRpm = 5730f, payload = 0f, gearEfficiency = 0.8f;
    CompareMode compare = CompareMode.None;
    float gearA = 125f, gearB = 125f, gearC = 125f;
    bool useGearC, adaptive;
    float sweepFrom = 20f, sweepTo = 200f, sweepStep = 30f;
    int trials = 3;
    float courseLength = 20f, timeLimit = 90f;
    int terrainSeed = 7;
    const float Gravity = 9.81f; // Earth gravity - controlled variable
    readonly HashSet<string> touched = new HashSet<string>(); // required sliders the user has set

    static string FrictionWord(float mu) => mu < 0.25f ? "like ice" : mu < 0.5f ? "like mud" : mu < 0.9f ? "like dry dirt" : "like a rubber mat";
    static string StrengthWord(float t) => t < 0.2f ? "small hobby motor" : t < 0.45f ? "standard robot motor" : t < 0.7f ? "strong motor" : "heavy-duty motor";

    static readonly Color ColA = new Color(1f, 0.58f, 0.15f);
    static readonly Color ColB = new Color(0.25f, 0.55f, 1f);
    static readonly Color ColC = new Color(0.75f, 0.4f, 1f);
    static readonly Color ColAdaptive = new Color(0.3f, 0.85f, 0.4f);
    static readonly Color Good = new Color(0.45f, 0.95f, 0.5f);
    static readonly Color Bad = new Color(1f, 0.45f, 0.4f);
    static readonly Color Meh = new Color(1f, 0.82f, 0.35f);

    // ---------------- runtime ----------------
    AppState state = AppState.Setup;
    int step;
    bool paused, showPanels = true, showDetails;
    float simSpeed = 1f;
    CompareMode runMode;
    MotorSpec motor;
    readonly List<MechRobot> robots = new List<MechRobot>();
    readonly List<(string label, Vector3 pos)> biomeTags = new List<(string, Vector3)>();
    readonly List<(int state, string text)> verdicts = new List<(int, string)>();
    List<Summary> finalSummaries = new List<Summary>();
    Transform experimentRoot;
    SimCamera simCam;
    int batchId, followIndex = -1;
    string csvPath, savedMsg = "";
    Vector2 scrollWizard, scrollRight;

    class Summary
    {
        public string label, shortName; public float gear; public bool adaptive; public TerrainType terrain; public Color color;
        public int n, done, completed;
        public float meanTime = float.NaN, meanSpeed, cadence, stride, jPerM, maxTilt, wobble, mobility, shifts;
        public Dictionary<string, int> errors = new Dictionary<string, int>();
        public float CompletionRate => n > 0 ? (float)completed / n : 0f;
        public MechRobot first;
        public string TopError => errors.Count == 0 ? null : errors.OrderByDescending(e => e.Value).First().Key;
    }

    // ================================================================= lifecycle
    void Start()
    {
        Application.runInBackground = true;
        csvPath = Path.GetFullPath(Path.Combine(Application.dataPath, "..", "SimulationResults", "mech_trials.csv"));
        simCam = Camera.main != null ? Camera.main.GetComponent<SimCamera>() : null;
        if (simCam != null) { simCam.inputEnabled = false; simCam.SetOverview(new Vector3(10f, 0f, 10f), 30f); }
    }

    void Update()
    {
        Time.timeScale = state == AppState.Running && paused ? 0f : simSpeed;
        if (simCam != null) simCam.inputEnabled = state != AppState.Setup;

        var kb = Keyboard.current;
        if (kb != null && state != AppState.Setup && GUIUtility.keyboardControl == 0)
        {
            if (kb.hKey.wasPressedThisFrame) showPanels = !showPanels;
            if (kb.spaceKey.wasPressedThisFrame && state == AppState.Running) paused = !paused;
            if (kb.tabKey.wasPressedThisFrame && robots.Count > 0)
            {
                followIndex = (followIndex + 1) % robots.Count;
                simCam?.Follow(robots[followIndex].ChassisTransform);
            }
            if (kb.oKey.wasPressedThisFrame) Overview();
        }
        if (state == AppState.Running && robots.Count > 0 && robots.All(r => r.Done)) FinishBatch();
    }

    // ================================================================= experiment
    MotorSpec BuildMotor()
    {
        var m = new MotorSpec { voltage = 24f, gearEfficiency = gearEfficiency };
        float wFree = topRpm * 2f * Mathf.PI / 60f;
        m.torqueConstant = m.voltage / wFree;
        m.resistance = m.torqueConstant * m.voltage / stallTorque;
        return m;
    }

    List<MechConfig> BuildConfigs()
    {
        var list = new List<MechConfig>();
        if (compare == CompareMode.Gears)
        {
            void AddGear(float n, string name, Color c) =>
                list.Add(new MechConfig { label = $"Gear {name} (1:{n:0})", shortName = name, gearRatio = n, color = c });
            AddGear(gearA, "A", ColA);
            AddGear(gearB, "B", ColB);
            if (useGearC) AddGear(gearC, "C", ColC);
            if (adaptive && list.Count >= 2)
            {
                float lo = list.Min(x => x.gearRatio), hi = list.Max(x => x.gearRatio);
                list.Add(new MechConfig { label = $"Adaptive (1:{lo:0}↔1:{hi:0})", shortName = "Auto", adaptive = true, gearRatio = lo, speedGear = lo, torqueGear = hi, color = ColAdaptive });
            }
        }
        else if (compare == CompareMode.Sweep)
        {
            int count = SweepCount();
            for (int i = 0; i < count; i++)
            {
                float n = sweepFrom + i * sweepStep;
                float t = count > 1 ? (float)i / (count - 1) : 0f;
                list.Add(new MechConfig { label = $"1:{n:0}", shortName = $"1:{n:0}", gearRatio = n, color = Color.Lerp(ColA, ColB, t) });
            }
        }
        return list;
    }

    int SweepCount() => sweepTo > sweepFrom && sweepStep >= 1f ? Mathf.FloorToInt((sweepTo - sweepFrom) / sweepStep + 0.001f) + 1 : 0;

    List<TerrainType> SelectedTerrains()
    {
        var t = new List<TerrainType>();
        if (useFlat) t.Add(TerrainType.Flat);
        if (useSlope) t.Add(TerrainType.Slope);
        if (useRough) t.Add(TerrainType.Rough);
        return t;
    }

    void StartTest()
    {
        ClearScene();
        var cfgs = BuildConfigs();
        var terrains = SelectedTerrains();
        if (cfgs.Count == 0 || terrains.Count == 0) return;

        state = AppState.Running;
        runMode = compare;
        paused = false;
        showDetails = false;
        batchId++;
        motor = BuildMotor();
        Physics.gravity = new Vector3(0f, -Gravity, 0f);
        Time.fixedDeltaTime = 0.005f;
        float mu = friction;
        var pm = new PhysicsMaterial("Ground surface")
        {
            staticFriction = mu, dynamicFriction = mu, bounciness = 0f,
            frictionCombine = PhysicsMaterialCombine.Average, bounceCombine = PhysicsMaterialCombine.Minimum
        };

        experimentRoot = new GameObject("Experiment").transform;
        var courses = new GameObject("Courses").transform; courses.SetParent(experimentRoot);
        var mechs = new GameObject("Mechs").transform; mechs.SetParent(experimentRoot);

        float lw = CourseBuilder.LaneWidth;
        int lane = 0;
        for (int g = 0; g < terrains.Count; g++)
        {
            var t = terrains[g];
            float firstZ = lane * lw + g * 3f;
            for (int trial = 0; trial < trials; trial++)
            {
                int seed = terrainSeed + trial * 101;   // same terrain for every gear (controlled)
                float phase = (trial * 47f) % 120f;     // same starting posture for every gear (controlled)
                foreach (var cfg in cfgs)
                {
                    float z = lane * lw + g * 3f;
                    var info = CourseBuilder.BuildLane(courses, t, z, courseLength, slopeAngle, rockHeight, seed, pm);
                    robots.Add(MechRobot.Spawn(mechs, cfg, t, trial, z, lw * 0.5f - 0.1f, courseLength, timeLimit,
                        motor, pm, phase, info, t == TerrainType.Slope ? slopeAngle : 0f, payload));
                    lane++;
                }
            }
            float lastZ = (lane - 1) * lw + g * 3f;
            biomeTags.Add((BiomeName(t).ToUpper(), new Vector3(-2.5f, 1.5f, (firstZ + lastZ) * 0.5f)));
        }
        Overview();
    }

    void Overview()
    {
        followIndex = -1;
        if (simCam == null || robots.Count == 0) return;
        float zMax = robots.Max(r => r.laneZ);
        simCam.SetOverview(new Vector3(courseLength * 0.5f, 0f, zMax * 0.5f), Mathf.Max(zMax, courseLength) + 10f);
    }

    void ClearScene()
    {
        robots.Clear();
        biomeTags.Clear();
        verdicts.Clear();
        finalSummaries.Clear();
        savedMsg = "";
        if (experimentRoot != null) Destroy(experimentRoot.gameObject);
        experimentRoot = null;
    }

    void FinishBatch()
    {
        state = AppState.Results;
        paused = false;
        finalSummaries = BuildSummaries();
        if (runMode == CompareMode.Gears) EvaluateHypothesis(finalSummaries);
        else EvaluateSweep(finalSummaries);
        WriteCsv();
    }

    string BiomeName(TerrainType t) =>
        t == TerrainType.Flat ? "Plains (flat)" :
        t == TerrainType.Slope ? $"Hill ({slopeAngle:0}° ramp)" :
        $"Rubble (rocks up to {rockHeight * 100f:0} cm)";

    // ================================================================= analysis
    List<Summary> BuildSummaries()
    {
        var list = new List<Summary>();
        foreach (var grp in robots.GroupBy(r => (r.config.label, r.terrain)))
        {
            var rs = grp.ToList();
            var c = rs[0].config;
            var s = new Summary
            {
                label = c.label, shortName = c.shortName, gear = c.gearRatio, adaptive = c.adaptive, terrain = grp.Key.terrain, color = c.color,
                n = rs.Count, done = rs.Count(r => r.Done), completed = rs.Count(r => r.status == RunStatus.Completed), first = rs[0]
            };
            var comp = rs.Where(r => r.status == RunStatus.Completed).ToList();
            if (comp.Count > 0) s.meanTime = comp.Average(r => r.elapsed);
            s.meanSpeed = rs.Average(r => r.AvgSpeed);
            s.cadence = rs.Average(r => r.Cadence);
            var strideRuns = rs.Where(r => r.Steps > 0.05f).ToList();
            s.stride = strideRuns.Count > 0 ? strideRuns.Average(r => r.StrideLength) : 0f;
            s.jPerM = rs.Average(r => r.EnergyPerMeter);
            s.maxTilt = rs.Average(r => r.maxTilt);
            s.wobble = rs.Average(r => r.WobbleRms);
            s.mobility = rs.Average(r => r.status == RunStatus.Completed ? r.AvgSpeed : 0f);
            s.shifts = (float)rs.Average(r => r.gearShifts);
            foreach (var r in rs.Where(r => r.status == RunStatus.Failed))
                s.errors[r.outcome] = s.errors.TryGetValue(r.outcome, out int k) ? k + 1 : 1;
            list.Add(s);
        }
        return list;
    }

    void EvaluateHypothesis(List<Summary> sums)
    {
        verdicts.Clear();
        var fixedGears = sums.Where(s => !s.adaptive).Select(s => s.gear).Distinct().OrderBy(g => g).ToList();
        if (fixedGears.Count < 2)
        {
            verdicts.Add((0, "Enter two different gear ratios to test the hypothesis."));
            return;
        }
        float speedG = fixedGears.First(), torqueG = fixedGears.Last();
        Summary Get(float g, TerrainType t) => sums.FirstOrDefault(x => !x.adaptive && Mathf.Approximately(x.gear, g) && x.terrain == t);
        var checks = new List<(int, string)>();

        var fs = Get(speedG, TerrainType.Flat); var ft = Get(torqueG, TerrainType.Flat);
        if (fs != null && ft != null)
        {
            if (ft.meanSpeed < fs.meanSpeed)
                checks.Add((1, $"Plains: the torque gear was slower ({ft.meanSpeed:0.00} vs {fs.meanSpeed:0.00} m/s), as predicted."));
            else
                checks.Add((-1, $"Plains: the torque gear was NOT slower ({ft.meanSpeed:0.00} vs {fs.meanSpeed:0.00} m/s)."));
        }
        foreach (var t in new[] { TerrainType.Slope, TerrainType.Rough })
        {
            var s = Get(speedG, t); var q = Get(torqueG, t);
            if (s == null || q == null) continue;
            string name = BiomeName(t);
            string nums = $"finished {q.completed}/{q.n} vs {s.completed}/{s.n}";
            if (q.CompletionRate > s.CompletionRate)
                checks.Add((1, $"{name}: the torque gear finished more often ({nums})."));
            else if (q.CompletionRate < s.CompletionRate)
                checks.Add((-1, $"{name}: the speed gear finished more often ({nums})."));
            else if (q.completed == 0)
                checks.Add((0, $"{name}: neither gear finished, so this can't be judged. Try an easier setting."));
            else if (q.wobble < s.wobble)
                checks.Add((0, $"{name}: both finished equally often ({nums}); the torque gear wobbled less. Your plan counts equal mobility as not supporting."));
            else
                checks.Add((-1, $"{name}: both finished equally often ({nums}) and the torque gear was not steadier."));
        }
        if (!useFlat) checks.Add((0, "Plains was not tested, so the 'slower on flat ground' part was not checked."));
        if (!useSlope && !useRough) checks.Add((0, "No hill or rubble was tested, so the 'better on rough ground' part was not checked."));

        int worst = checks.Count > 0 ? checks.Min(c => c.Item1) : 0;
        bool all = checks.Count > 0 && checks.All(c => c.Item1 == 1);
        verdicts.Add((all ? 1 : worst < 0 ? -1 : 0, all ? "SUPPORTED" : worst < 0 ? "NOT SUPPORTED" : "PARTLY SUPPORTED / UNCLEAR"));
        verdicts.Add((0, $"Speed gear = 1:{speedG:0}  ·  Torque gear = 1:{torqueG:0}"));
        verdicts.AddRange(checks);

        var ad = sums.Where(x => x.adaptive).ToList();
        if (ad.Count > 0)
        {
            float a = ad.Average(x => x.mobility);
            float sp = sums.Where(x => !x.adaptive && Mathf.Approximately(x.gear, speedG)).Average(x => x.mobility);
            float tq = sums.Where(x => !x.adaptive && Mathf.Approximately(x.gear, torqueG)).Average(x => x.mobility);
            bool better = a > sp && a > tq;
            verdicts.Add((better ? 1 : 0, $"Extension: the adaptive gear {(better ? "beat" : "did not beat")} both fixed gears overall " +
                                           $"(mobility {a:0.00} vs {sp:0.00} / {tq:0.00} m/s)."));
        }
    }

    void EvaluateSweep(List<Summary> sums)
    {
        verdicts.Clear();
        var best = sums.GroupBy(x => x.gear).Select(g => (gear: g.Key, mob: g.Average(x => x.mobility),
            comp: g.Sum(x => x.completed) / (float)Mathf.Max(1, g.Sum(x => x.n)))).OrderByDescending(x => x.mob).FirstOrDefault();
        verdicts.Add((1, $"Best gear ratio in this sweep: 1:{best.gear:0}"));
        verdicts.Add((0, $"It finished {best.comp:P0} of its runs, with a mobility score of {best.mob:0.00} m/s."));
    }

    // ================================================================= data export
    void WriteCsv()
    {
        try
        {
            const string header = "timestamp,batch,mode,config,gear_ratio,adaptive,terrain,trial,slope_deg,rock_height_m,friction,gravity," +
                              "motor_stall_torque_Nm,motor_top_rpm,payload_kg,total_mass_kg,time_limit_s,completed,outcome,time_s,distance_m," +
                              "avg_speed_mps,steps,cadence_steps_per_s,stride_m,energy_J,energy_J_per_m,cost_of_transport,max_tilt_deg,wobble_rms_rad_s,gear_shifts";
            Directory.CreateDirectory(Path.GetDirectoryName(csvPath));
            // If an older file has different columns, keep it under another name and start a fresh file
            if (File.Exists(csvPath) && File.ReadLines(csvPath).FirstOrDefault() != header)
                File.Move(csvPath, Path.Combine(Path.GetDirectoryName(csvPath), $"mech_trials_old_{DateTime.Now:yyyyMMdd_HHmmss}.csv"));
            bool newFile = !File.Exists(csvPath);
            var ci = CultureInfo.InvariantCulture;
            var sb = new StringBuilder();
            if (newFile) sb.AppendLine(header);
            string stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", ci);
            string F(float v) => v.ToString("0.####", ci);
            foreach (var r in robots)
            {
                sb.AppendLine(string.Join(",", new[]
                {
                    stamp, batchId.ToString(ci), runMode.ToString(), "\"" + r.config.label + "\"", F(r.config.adaptive ? r.config.speedGear : r.config.gearRatio),
                    r.config.adaptive ? "1" : "0", r.terrain.ToString(), (r.trial + 1).ToString(ci),
                    F(r.terrain == TerrainType.Slope ? slopeAngle : 0f), F(r.terrain == TerrainType.Rough ? rockHeight : 0f),
                    F(friction), F(Gravity),
                    F(stallTorque), F(topRpm), F(payload), F(r.TotalMass), F(timeLimit),
                    r.status == RunStatus.Completed ? "1" : "0", "\"" + r.outcome + "\"", F(r.elapsed), F(r.distance), F(r.AvgSpeed),
                    F(r.Steps), F(r.Cadence), F(r.StrideLength), F(r.energy), F(r.EnergyPerMeter), F(r.CostOfTransport),
                    F(r.maxTilt), F(r.WobbleRms), r.gearShifts.ToString(ci)
                }));
            }
            File.AppendAllText(csvPath, sb.ToString());
            savedMsg = $"Saved {robots.Count} runs to SimulationResults/mech_trials.csv";
        }
        catch (Exception e)
        {
            savedMsg = "Could not save the CSV: " + e.Message;
        }
    }

    // ================================================================= GUI styles
    GUIStyle sSlider, sThumb;
    GUIStyle sWorldLabel, sPanel, sTitle, sHeading, sBody, sHint, sCardOn, sCardOff, sButton, sBigButton, sField, sBadge, sTag, sCell, sCellHead;
    Texture2D texPanel, texCardOn, texCardOff, texBarBg, texWhite, texButton, texButtonHover;

    static Texture2D Tex(Color c) { var t = new Texture2D(1, 1); t.SetPixel(0, 0, c); t.Apply(); return t; }

    // 1 x 26 texture: a 10 px bar in the middle, transparent above and below
    static Texture2D TrackTex(Color c)
    {
        var t = new Texture2D(1, 26) { wrapMode = TextureWrapMode.Clamp };
        for (int y = 0; y < 26; y++) t.SetPixel(0, y, y >= 8 && y < 18 ? c : Color.clear);
        t.Apply();
        return t;
    }

    // Anti-aliased filled circle with a dark outline
    static Texture2D CircleTex(Color c)
    {
        const int s = 52;
        var t = new Texture2D(s, s) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
        float r = s * 0.5f - 1f;
        for (int y = 0; y < s; y++)
        for (int x = 0; x < s; x++)
        {
            float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), new Vector2(s * 0.5f, s * 0.5f));
            float a = Mathf.Clamp01(r - d + 0.5f);
            Color col = d > r - 3f ? new Color(0.1f, 0.12f, 0.16f) : c;
            col.a = a;
            t.SetPixel(x, y, col);
        }
        t.Apply();
        return t;
    }

    void Styles()
    {
        if (sPanel != null) return;
        texPanel = Tex(new Color(0.08f, 0.09f, 0.11f, 0.93f));
        texCardOn = Tex(new Color(0.16f, 0.36f, 0.62f, 1f));
        texCardOff = Tex(new Color(0.19f, 0.21f, 0.25f, 1f));
        texBarBg = Tex(new Color(0.22f, 0.24f, 0.28f, 1f));
        texButton = Tex(new Color(0.26f, 0.29f, 0.34f, 1f));
        texButtonHover = Tex(new Color(0.33f, 0.37f, 0.43f, 1f));
        texWhite = Texture2D.whiteTexture;

        sPanel = new GUIStyle { padding = new RectOffset(16, 16, 12, 12) };
        sPanel.normal.background = texPanel;
        sTitle = Label(24, FontStyle.Bold, Color.white);
        sHeading = Label(17, FontStyle.Bold, new Color(1f, 0.83f, 0.4f));
        sWorldLabel = new GUIStyle(sHeading) { wordWrap = false, alignment = TextAnchor.MiddleRight, clipping = TextClipping.Overflow };
        sBody = Label(15, FontStyle.Normal, new Color(0.93f, 0.94f, 0.96f));
        sHint = Label(13, FontStyle.Normal, new Color(0.68f, 0.72f, 0.78f));
        sCell = Label(14, FontStyle.Normal, new Color(0.93f, 0.94f, 0.96f)); sCell.wordWrap = false; sCell.clipping = TextClipping.Clip;
        sCellHead = Label(13, FontStyle.Bold, new Color(1f, 0.83f, 0.4f)); sCellHead.wordWrap = false;
        sTag = new GUIStyle(sHint) { fontSize = 12, alignment = TextAnchor.MiddleCenter, wordWrap = false, padding = new RectOffset(4, 4, 1, 1) };
        sTag.normal.background = texPanel; sTag.normal.textColor = Color.white;
        sBadge = Label(22, FontStyle.Bold, Color.white);

        sCardOff = new GUIStyle(GUI.skin.button) { fontSize = 15, richText = true, wordWrap = true, alignment = TextAnchor.MiddleLeft, padding = new RectOffset(14, 10, 8, 8), margin = new RectOffset(4, 4, 4, 4) };
        sCardOff.normal.background = texCardOff; sCardOff.hover.background = texButtonHover; sCardOff.active.background = texCardOn;
        sCardOff.normal.textColor = sCardOff.hover.textColor = sCardOff.active.textColor = new Color(0.9f, 0.92f, 0.95f);
        sCardOn = new GUIStyle(sCardOff);
        sCardOn.normal.background = sCardOn.hover.background = texCardOn;
        sCardOn.normal.textColor = sCardOn.hover.textColor = Color.white;

        sButton = new GUIStyle(GUI.skin.button) { fontSize = 15, padding = new RectOffset(14, 14, 7, 7) };
        sButton.normal.background = texButton; sButton.hover.background = texButtonHover; sButton.active.background = texCardOn;
        sButton.normal.textColor = sButton.hover.textColor = sButton.active.textColor = Color.white;
        sBigButton = new GUIStyle(sButton) { fontSize = 18, fontStyle = FontStyle.Bold, padding = new RectOffset(22, 22, 10, 10) };
        sBigButton.normal.background = Tex(new Color(0.18f, 0.55f, 0.3f)); sBigButton.hover.background = Tex(new Color(0.22f, 0.65f, 0.36f));

        // Thick, easy-to-grab sliders: 10 px track inside a 26 px row, 26 px round handle
        sSlider = new GUIStyle(GUI.skin.horizontalSlider)
        {
            fixedHeight = 26, border = new RectOffset(0, 0, 0, 0), padding = new RectOffset(0, 0, 0, 0),
            margin = new RectOffset(4, 4, 6, 6), overflow = new RectOffset(0, 0, 0, 0)
        };
        sSlider.normal.background = TrackTex(new Color(0.32f, 0.35f, 0.41f));
        sSlider.hover.background = sSlider.active.background = sSlider.focused.background = TrackTex(new Color(0.4f, 0.44f, 0.52f));
        sThumb = new GUIStyle(GUI.skin.horizontalSliderThumb)
        {
            fixedHeight = 26, fixedWidth = 26, border = new RectOffset(0, 0, 0, 0), padding = new RectOffset(0, 0, 0, 0),
            margin = new RectOffset(0, 0, 0, 0), overflow = new RectOffset(0, 0, 0, 0)
        };
        sThumb.normal.background = CircleTex(new Color(0.45f, 0.72f, 1f));
        sThumb.hover.background = sThumb.focused.background = CircleTex(new Color(0.7f, 0.86f, 1f));
        sThumb.active.background = CircleTex(Color.white);

        sField = new GUIStyle(GUI.skin.textField) { fontSize = 18, alignment = TextAnchor.MiddleCenter, padding = new RectOffset(6, 6, 5, 5) };
    }

    static GUIStyle Label(int size, FontStyle fs, Color c)
    {
        var s = new GUIStyle(GUI.skin.label) { fontSize = size, fontStyle = fs, wordWrap = true, richText = true };
        s.normal.textColor = c;
        return s;
    }

    // ================================================================= GUI root
    void OnGUI()
    {
        Styles();
        float scale = Mathf.Max(0.75f, Screen.height / 900f);
        GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
        float W = Screen.width / scale, H = Screen.height / scale;

        if (state == AppState.Setup) { DrawWizard(W, H); return; }

        DrawWorldTags(scale);
        DrawTopBar(W);
        if (!showPanels) return;
        if (state == AppState.Running) DrawLive(new Rect(W - 480, 76, 470, H - 86));
        else DrawResults(new Rect(W - 640, 76, 630, H - 86));
        DrawLegend(new Rect(10, H - 134, 330, 124));
    }

    // ================================================================= SETUP WIZARD
    static readonly string[] StepTitles = { "Where will the mech walk?", "How strong is the mech?", "Which gears do you want to compare?", "How should the test run?" };

    void DrawWizard(float W, float H)
    {
        float pw = Mathf.Min(880f, W - 40f);
        var r = new Rect((W - pw) * 0.5f, 30f, pw, H - 60f);
        GUI.Box(r, GUIContent.none, sPanel);
        GUILayout.BeginArea(new Rect(r.x + 24, r.y + 18, r.width - 48, r.height - 36));

        GUILayout.Label("MECH GEAR-RATIO EXPERIMENT", sHint);
        GUILayout.Label($"Step {step + 1} of 4  ·  {StepTitles[step]}", sTitle);
        DrawStepDots();
        GUILayout.Space(8);

        scrollWizard = GUILayout.BeginScrollView(scrollWizard);
        switch (step)
        {
            case 0: StepBiome(); break;
            case 1: StepStrength(); break;
            case 2: StepGears(); break;
            case 3: StepRun(); break;
        }
        GUILayout.EndScrollView();

        GUILayout.Space(8);
        string problem = StepProblem(step);
        GUILayout.BeginHorizontal();
        if (step > 0 && GUILayout.Button("◀  Back", sButton, GUILayout.Width(130))) { step--; scrollWizard = Vector2.zero; }
        GUILayout.FlexibleSpace();
        if (problem != null)
        {
            var old = sBody.normal.textColor; sBody.normal.textColor = Meh;
            GUILayout.Label(problem, sBody, GUILayout.Width(420));
            sBody.normal.textColor = old;
        }
        GUI.enabled = problem == null;
        if (step < 3)
        {
            if (GUILayout.Button("Next  ▶", sBigButton, GUILayout.Width(170))) { step++; scrollWizard = Vector2.zero; }
        }
        else if (GUILayout.Button("▶  Start the test", sBigButton, GUILayout.Width(230))) StartTest();
        GUI.enabled = true;
        GUILayout.EndHorizontal();
        GUILayout.EndArea();
    }

    void DrawStepDots()
    {
        Rect line = GUILayoutUtility.GetRect(200, 10);
        for (int i = 0; i < 4; i++)
        {
            var old = GUI.color;
            GUI.color = i < step ? Good : i == step ? Color.white : new Color(1, 1, 1, 0.25f);
            GUI.DrawTexture(new Rect(line.x + i * 64, line.y + 3, 56, 5), texWhite);
            GUI.color = old;
        }
    }

    string StepProblem(int s)
    {
        switch (s)
        {
            case 0:
                if (!useFlat && !useSlope && !useRough) return "Choose at least one terrain.";
                if (useSlope && !touched.Contains("slope")) return "Set how steep the hill is.";
                if (useRough && !touched.Contains("rocks")) return "Set how big the rocks are.";
                if (!touched.Contains("friction")) return "Set the ground grip.";
                return null;
            case 1:
                return !touched.Contains("torque") ? "Set the motor strength." : null;
            case 2:
                if (compare == CompareMode.None) return "Choose how to compare gears.";
                if (compare == CompareMode.Gears)
                {
                    if (!touched.Contains("gearA") || !touched.Contains("gearB")) return "Set Gear A and Gear B.";
                    if (useGearC && !touched.Contains("gearC")) return "Set Gear C (or turn it off).";
                    if (Mathf.Approximately(gearA, gearB)) return "Gear A and Gear B should be different.";
                    return null;
                }
                if (!touched.Contains("sweepFrom") || !touched.Contains("sweepTo") || !touched.Contains("sweepStep")) return "Set From, To and Step.";
                if (sweepTo <= sweepFrom) return "'To' must be bigger than 'From'.";
                if (SweepCount() > 15) return "That is more than 15 gears. Use a bigger step.";
                return null;
            default:
                return null;
        }
    }

    // ---- Step 1: biome
    void StepBiome()
    {
        GUILayout.Label("A biome is the place the mech is tested in: the shape of the ground and how grippy it is. Gravity is always Earth's (9.81 m/s²).", sHint);
        Section("Terrain shape (pick one or more)");
        GUILayout.BeginHorizontal();
        if (Card(useFlat, "Plains", "Flat ground. Tests pure speed.")) useFlat = !useFlat;
        if (Card(useSlope, "Hill", "A steep ramp to climb.")) useSlope = !useSlope;
        if (Card(useRough, "Rubble", "Rocks and logs in the way.")) useRough = !useRough;
        GUILayout.EndHorizontal();
        if (useSlope)
            slopeAngle = Slider("slope", "How steep is the hill?", slopeAngle, 5f, 40f, 1f, $"{slopeAngle:0}°",
                slopeAngle < 15 ? "gentle" : slopeAngle < 25 ? "steep" : slopeAngle < 33 ? "very steep" : "extreme");
        if (useRough)
            rockHeight = Slider("rocks", "How big are the rocks?", rockHeight, 0.05f, 0.45f, 0.01f, $"up to {rockHeight * 100f:0} cm",
                rockHeight < 0.12f ? "small pebbles" : rockHeight < 0.22f ? "medium rocks" : rockHeight < 0.3f ? "big rocks (a leg is 25 cm)" : "boulders");

        Section("Ground grip");
        friction = Slider("friction", "Friction of the ground", friction, 0.1f, 1.2f, 0.05f, $"{friction:0.00}", FrictionWord(friction));
    }

    // ---- Step 2: strength
    void StepStrength()
    {
        GUILayout.Label("Every leg has its own motor. The motor stays the same during a test; the gears change how its power is used.", sHint);
        Section("Motor");
        stallTorque = Slider("torque", "Motor strength (torque)", stallTorque, 0.05f, 1.0f, 0.01f, $"{stallTorque:0.00} N·m", StrengthWord(stallTorque));
        topRpm = Slider(null, "Motor top speed (no load)", topRpm, 2000f, 12000f, 50f, $"{topRpm:0} rpm", null);

        Section("Body");
        payload = Slider(null, "Extra cargo carried", payload, 0f, 20f, 0.5f, $"{payload:0.0} kg", $"total mech weight {MechRobot.EmptyMass + payload:0.0} kg");
        gearEfficiency = Slider(null, "Gearbox efficiency", gearEfficiency, 0.5f, 1f, 0.01f, $"{gearEfficiency * 100f:0}%", "energy the gears keep (the rest is lost to friction)");
    }

    // ---- Step 3: gears
    void StepGears()
    {
        GUILayout.Label("A gear ratio 1:n makes each leg turn n times slower than the motor, but n times stronger.  Small n = fast and weak.  Big n = slow and strong.", sHint);
        Section("How do you want to compare?");
        GUILayout.BeginHorizontal();
        if (Card(compare == CompareMode.Gears, "Test my gears", "Pick 2–3 gear ratios and test the hypothesis.")) compare = CompareMode.Gears;
        if (Card(compare == CompareMode.Sweep, "Find the best gear", "Try a whole range of ratios and rank them.")) compare = CompareMode.Sweep;
        GUILayout.EndHorizontal();

        motor = BuildMotor();
        if (compare == CompareMode.Gears)
        {
            Section("Gear ratios");
            gearA = GearSlider("gearA", "Gear A", gearA, ColA);
            gearB = GearSlider("gearB", "Gear B", gearB, ColB);
            if (useGearC) gearC = GearSlider("gearC", "Gear C", gearC, ColC);
            GUILayout.Label("For the hypothesis, the smallest ratio is the speed gear and the biggest ratio is the torque gear.", sHint);
            Section("Extra mechs (optional)");
            GUILayout.BeginHorizontal();
            if (Card(useGearC, useGearC ? "Gear C: ON" : "Gear C: OFF", "Add a third gear ratio to compare.")) useGearC = !useGearC;
            if (Card(adaptive, adaptive ? "Adaptive mech: ON" : "Adaptive mech: OFF",
                     "Shifts between your smallest and biggest gear on its own, like a car gearbox."))
                adaptive = !adaptive;
            GUILayout.EndHorizontal();
        }
        else if (compare == CompareMode.Sweep)
        {
            Section("Range of gear ratios to try");
            sweepFrom = Slider("sweepFrom", "From", sweepFrom, 5f, 300f, 5f, $"1:{sweepFrom:0}", null);
            sweepTo = Slider("sweepTo", "To", sweepTo, 5f, 300f, 5f, $"1:{sweepTo:0}", null);
            sweepStep = Slider("sweepStep", "Step", sweepStep, 5f, 100f, 5f, $"{sweepStep:0}", null);
            if (StepProblem(2) == null)
                GUILayout.Label($"Gears to test ({SweepCount()}): {string.Join(", ", BuildConfigs().Select(c => c.label))}", sBody);
        }
    }

    float GearSlider(string key, string name, float n, Color c)
    {
        bool set = touched.Contains(key);
        string info = null;
        if (set)
        {
            float speed = GearedMotor.OutputFreeSpeed(motor, n) * MechRobot.NoSlipStride / (2f * Mathf.PI / MechRobot.SpokesPerWheg);
            float push = 4f * GearedMotor.OutputStallTorque(motor, n) / MechRobot.WhegRadius / ((MechRobot.EmptyMass + payload) * Gravity);
            string kind = push < 1.2f ? "fast but weak" : push < 3f ? "balanced" : "strong but slow";
            info = $"{kind}  ·  max leg speed ≈ {speed:0.0} m/s  ·  leg push ≈ {push:0.0}× its weight";
        }
        var old = GUI.color; GUI.color = c;
        GUI.DrawTexture(GUILayoutUtility.GetRect(60, 4, GUILayout.Width(60), GUILayout.Height(4)), texWhite);
        GUI.color = old;
        return Slider(key, $"<b>{name}</b>", n, 5f, 250f, 1f, $"1 : {n:0}", info);
    }

    // ---- Step 4: run settings + summary
    void StepRun()
    {
        Section("Test settings");
        trials = Mathf.RoundToInt(Slider(null, "Trials (repeats) for each gear in each terrain", trials, 1, 6, 1, $"{trials}", "more trials = a fairer completion rate"));
        courseLength = Slider(null, "Track length", courseLength, 10f, 40f, 1f, $"{courseLength:0} m", null);
        timeLimit = Slider(null, "Time limit per run", timeLimit, 30f, 240f, 10f, $"{timeLimit:0} s", "a mech that is not at the finish by then counts as 'out of time'");

        Section("Your experiment");
        var cfgs = BuildConfigs();
        var terr = SelectedTerrains();
        GUILayout.Label($"<b>Terrain:</b>  {string.Join(",  ", terr.Select(BiomeName))}", sBody);
        GUILayout.Label($"<b>Ground grip:</b>  friction {friction:0.00} ({FrictionWord(friction)})   ·   <b>Gravity:</b>  Earth, 9.81 m/s²", sBody);
        GUILayout.Label($"<b>Motor:</b>  {stallTorque:0.00} N·m, {topRpm:0} rpm, gearbox {gearEfficiency * 100f:0}%   ·   <b>Mech weight:</b>  {MechRobot.EmptyMass + payload:0.0} kg", sBody);
        GUILayout.Label($"<b>Gears:</b>  {string.Join(",  ", cfgs.Select(c => c.label))}", sBody);
        int total = cfgs.Count * terr.Count * trials;
        GUILayout.Label($"<b>Total:</b>  {cfgs.Count} gears × {terr.Count} terrains × {trials} trials = <b>{total} mechs</b> running side by side", sBody);
        if (total > 90) GUILayout.Label("That is a lot of mechs; the simulation may run slowly.", sHint);
        GUILayout.Space(6);
        GUILayout.Label("Kept the same for every mech (controlled): body and legs, motor, ground grip, gravity, starting pose, and the exact same terrain in each trial.", sHint);
    }

    // ---- wizard helpers
    void Section(string title) { GUILayout.Space(12); GUILayout.Label(title, sHeading); }

    bool Card(bool selected, string title, string sub)
    {
        string text = (selected ? "✓  " : "") + $"<b><size=17>{title}</size></b>\n<size=13>{sub}</size>";
        return GUILayout.Button(text, selected ? sCardOn : sCardOff, GUILayout.Height(66), GUILayout.MinWidth(150));
    }

    /// Slider row. If key is not null the slider is required: it shows "move the slider to choose"
    /// until the user changes it, and the wizard's Next button stays locked until then.
    float Slider(string key, string label, float v, float min, float max, float snap, string valueText, string hint)
    {
        bool required = key != null;
        bool set = !required || touched.Contains(key);
        GUILayout.BeginHorizontal();
        GUILayout.Label(label, sBody, GUILayout.Width(330));
        if (set)
        {
            GUILayout.Label($"<b>{valueText}</b>", sBody, GUILayout.Width(130));
            if (hint != null) GUILayout.Label(hint, sHint);
        }
        else
        {
            var old = sBody.normal.textColor; sBody.normal.textColor = Meh;
            GUILayout.Label("◀ move the slider to choose ▶", sBody);
            sBody.normal.textColor = old;
        }
        GUILayout.EndHorizontal();
        float nv = GUILayout.HorizontalSlider(v, min, max, sSlider, sThumb);
        GUILayout.Space(8);
        if (required && !Mathf.Approximately(nv, v)) touched.Add(key);
        return Mathf.Round(nv / snap) * snap;
    }

    // ================================================================= RUNNING / RESULTS
    void DrawTopBar(float W)
    {
        var r = new Rect(W * 0.5f - 420, 8, 840, 58);
        GUI.Box(r, GUIContent.none, sPanel);
        GUILayout.BeginArea(new Rect(r.x + 14, r.y + 10, r.width - 28, 40));
        GUILayout.BeginHorizontal();
        int done = robots.Count(x => x.Done);
        float t = robots.Count > 0 ? robots.Max(x => x.elapsed) : 0f;
        string status = state == AppState.Running
            ? (paused ? "PAUSED" : "TEST RUNNING") + $"   {done} of {robots.Count} mechs done   ·   {t:0} s"
            : $"TEST FINISHED   ·   {robots.Count} mechs";
        GUILayout.Label(status, sHeading, GUILayout.Height(36));
        GUILayout.FlexibleSpace();
        if (state == AppState.Running)
        {
            if (GUILayout.Button(paused ? "▶ Resume" : "❚❚ Pause", sButton, GUILayout.Width(105))) paused = !paused;
            if (GUILayout.Button("–", sButton, GUILayout.Width(34))) simSpeed = Mathf.Max(0.25f, simSpeed * 0.5f);
            GUILayout.Label($"speed ×{simSpeed:0.##}", sBody, GUILayout.Width(88), GUILayout.Height(34));
            if (GUILayout.Button("+", sButton, GUILayout.Width(34))) simSpeed = Mathf.Min(8f, simSpeed * 2f);
            if (GUILayout.Button("Stop", sButton, GUILayout.Width(70))) { ClearScene(); state = AppState.Setup; step = 3; }
        }
        else
        {
            if (GUILayout.Button("↻ Run again", sButton, GUILayout.Width(120))) StartTest();
            if (GUILayout.Button("Change settings", sButton, GUILayout.Width(170))) { ClearScene(); state = AppState.Setup; step = 0; }
        }
        GUILayout.EndHorizontal();
        GUILayout.EndArea();
    }

    void DrawLive(Rect r)
    {
        GUI.Box(r, GUIContent.none, sPanel);
        GUILayout.BeginArea(new Rect(r.x + 14, r.y + 10, r.width - 28, r.height - 20));
        GUILayout.Label("Live progress", sTitle);
        GUILayout.Label("Each bar shows how far a mech has walked toward the finish line. Click a name to follow it.", sHint);
        foreach (var cfg in robots.Select(x => x.config).Distinct().OrderBy(c => c.adaptive).ThenBy(c => c.gearRatio))
            ColoredLine(cfg.color, $"<b>{cfg.shortName}</b> = {cfg.label}");
        scrollRight = GUILayout.BeginScrollView(scrollRight);
        foreach (var t in SelectedTerrainsInRun())
        {
            GUILayout.Space(8);
            GUILayout.Label(BiomeName(t), sHeading);
            foreach (var m in robots.Where(x => x.terrain == t).OrderBy(x => x.config.gearRatio).ThenBy(x => x.config.adaptive).ThenBy(x => x.trial))
                MechRow(m);
        }
        GUILayout.EndScrollView();
        GUILayout.EndArea();
    }

    IEnumerable<TerrainType> SelectedTerrainsInRun() => robots.Select(x => x.terrain).Distinct();

    void MechRow(MechRobot m)
    {
        Rect row = GUILayoutUtility.GetRect(400, 24);
        var old = GUI.color;
        GUI.color = m.config.color;
        GUI.DrawTexture(new Rect(row.x, row.y + 5, 12, 14), texWhite);
        GUI.color = old;
        if (GUI.Button(new Rect(row.x + 16, row.y, 110, 24), $"{m.config.shortName}  #{m.trial + 1}", sCell)) simCam?.Follow(m.ChassisTransform);

        var bar = new Rect(row.x + 128, row.y + 5, 150, 14);
        GUI.DrawTexture(bar, texBarBg);
        float frac = Mathf.Clamp01(m.distance / courseLength);
        GUI.color = m.status == RunStatus.Failed ? Color.Lerp(m.config.color, Color.gray, 0.6f) : m.config.color;
        GUI.DrawTexture(new Rect(bar.x, bar.y, bar.width * frac, bar.height), texWhite);
        GUI.color = old;

        string text; Color c;
        if (m.status == RunStatus.Completed) { text = $"✓ finished in {m.elapsed:0.0} s"; c = Good; }
        else if (m.status == RunStatus.Failed) { text = "✗ " + m.outcome; c = Bad; }
        else if (m.status == RunStatus.Settling) { text = "getting ready…"; c = sHint.normal.textColor; }
        else { text = $"{m.AvgSpeed:0.00} m/s" + (m.config.adaptive ? $"  (in 1:{m.currentGear:0})" : ""); c = sCell.normal.textColor; }
        var o = sCell.normal.textColor; sCell.normal.textColor = c;
        GUI.Label(new Rect(row.x + 288, row.y + 1, row.width - 288, 22), text, sCell);
        sCell.normal.textColor = o;
    }

    void DrawResults(Rect r)
    {
        GUI.Box(r, GUIContent.none, sPanel);
        GUILayout.BeginArea(new Rect(r.x + 14, r.y + 10, r.width - 28, r.height - 20));
        GUILayout.BeginHorizontal();
        GUILayout.Label("Results", sTitle);
        GUILayout.FlexibleSpace();
        if (GUILayout.Button(showDetails ? "Show summary" : "Show all numbers", sButton)) showDetails = !showDetails;
        GUILayout.EndHorizontal();
        scrollRight = GUILayout.BeginScrollView(scrollRight);

        if (showDetails) DrawDetailTable();
        else
        {
            if (runMode == CompareMode.Gears) DrawHypothesisBox();
            else DrawSweepBox();

            foreach (var t in SelectedTerrainsInRun())
            {
                GUILayout.Space(10);
                GUILayout.Label(BiomeName(t), sHeading);
                var group = finalSummaries.Where(s => s.terrain == t).OrderBy(s => s.adaptive).ThenBy(s => s.gear).ToList();
                foreach (var s in group)
                {
                    string finished = $"finished <b>{s.completed} of {s.n}</b>";
                    string speed = $"avg speed {s.meanSpeed:0.00} m/s";
                    string prob = s.TopError != null ? $"  ·  main problem: {s.TopError.ToLower()}" : "";
                    ColoredLine(s.color, $"<b>{s.label}</b>:  {finished}  ·  {speed}{prob}");
                }
                var best = group.OrderByDescending(s => s.mobility).FirstOrDefault();
                if (best != null)
                    GUILayout.Label(best.mobility > 0 ? $"Best here: <b>{best.label}</b>" : "No gear made it to the finish here.", sHint);
            }
        }
        if (!string.IsNullOrEmpty(savedMsg)) { GUILayout.Space(10); GUILayout.Label(savedMsg, sHint); }
        GUILayout.EndScrollView();
        GUILayout.EndArea();
    }

    void DrawHypothesisBox()
    {
        GUILayout.Label("Hypothesis: switching from a high-speed gear to a high-torque gear makes the mech slower on flat ground, but steadier and more likely to finish on rough ground.", sHint);
        if (verdicts.Count == 0) return;
        var head = verdicts[0];
        var old = sBadge.normal.textColor;
        sBadge.normal.textColor = head.state > 0 ? Good : head.state < 0 ? Bad : Meh;
        GUILayout.Label(head.text, sBadge);
        sBadge.normal.textColor = old;
        for (int i = 1; i < verdicts.Count; i++)
        {
            var v = verdicts[i];
            string icon = v.state > 0 ? "✓" : v.state < 0 ? "✗" : "•";
            Color c = v.state > 0 ? Good : v.state < 0 ? Bad : sBody.normal.textColor;
            var o = sBody.normal.textColor; sBody.normal.textColor = c;
            GUILayout.Label($"{icon}  {v.text}", sBody);
            sBody.normal.textColor = o;
        }
    }

    void DrawSweepBox()
    {
        if (verdicts.Count > 0)
        {
            var o = sBadge.normal.textColor; sBadge.normal.textColor = Good;
            GUILayout.Label(verdicts[0].text, sBadge);
            sBadge.normal.textColor = o;
            for (int i = 1; i < verdicts.Count; i++) GUILayout.Label(verdicts[i].text, sBody);
        }
        GUILayout.Space(6);
        GUILayout.Label("Mobility score by gear ratio  (average speed over all runs; a run that didn't finish counts as 0)", sHint);
        var byGear = finalSummaries.GroupBy(x => x.gear).OrderBy(g => g.Key)
            .Select(g => (gear: g.Key, mob: g.Average(x => x.mobility), comp: g.Sum(x => x.completed) / (float)Mathf.Max(1, g.Sum(x => x.n)), col: g.First().color)).ToList();
        float max = Mathf.Max(0.01f, byGear.Count > 0 ? byGear.Max(x => x.mob) : 0.01f);
        foreach (var g in byGear)
        {
            Rect row = GUILayoutUtility.GetRect(560, 24);
            GUI.Label(new Rect(row.x, row.y, 70, 24), $"1:{g.gear:0}", sCell);
            GUI.DrawTexture(new Rect(row.x + 72, row.y + 5, 300, 14), texBarBg);
            var old = GUI.color; GUI.color = g.col;
            GUI.DrawTexture(new Rect(row.x + 72, row.y + 5, 300 * g.mob / max, 14), texWhite);
            GUI.color = old;
            GUI.Label(new Rect(row.x + 382, row.y, 200, 24), $"{g.mob:0.00} m/s  ·  {g.comp:P0} finished", sCell);
        }
    }

    void DrawDetailTable()
    {
        GUILayout.Label("Averages for each gear in each terrain (all of these are also in the CSV).", sHint);
        float[] w = { 150, 70, 62, 70, 66, 70, 64, 56, 70 };
        string[] head = { "Gear", "Terrain", "Finished", "Time (s)", "Speed", "Steps/s", "Stride", "Tilt°", "Energy" };
        GUILayout.BeginHorizontal();
        for (int i = 0; i < head.Length; i++) GUILayout.Label(head[i], sCellHead, GUILayout.Width(w[i]));
        GUILayout.EndHorizontal();
        foreach (var s in finalSummaries.OrderBy(s => s.terrain).ThenBy(s => s.adaptive).ThenBy(s => s.gear))
        {
            GUILayout.BeginHorizontal();
            var old = sCell.normal.textColor; sCell.normal.textColor = Color.Lerp(s.color, Color.white, 0.35f);
            GUILayout.Label(s.label, sCell, GUILayout.Width(w[0]));
            sCell.normal.textColor = old;
            GUILayout.Label(s.terrain.ToString(), sCell, GUILayout.Width(w[1]));
            GUILayout.Label($"{s.completed}/{s.n}", sCell, GUILayout.Width(w[2]));
            GUILayout.Label(float.IsNaN(s.meanTime) ? "-" : s.meanTime.ToString("0.0"), sCell, GUILayout.Width(w[3]));
            GUILayout.Label(s.meanSpeed.ToString("0.00"), sCell, GUILayout.Width(w[4]));
            GUILayout.Label(s.cadence.ToString("0.00"), sCell, GUILayout.Width(w[5]));
            GUILayout.Label(s.stride.ToString("0.00"), sCell, GUILayout.Width(w[6]));
            GUILayout.Label(s.maxTilt.ToString("0"), sCell, GUILayout.Width(w[7]));
            GUILayout.Label(s.jPerM.ToString("0"), sCell, GUILayout.Width(w[8]));
            GUILayout.EndHorizontal();
        }
        GUILayout.Space(8);
        GUILayout.Label("Speed = metres per second.  Steps/s = cadence (leg steps each second).  " +
                        $"Stride = metres per step; a perfect step with no slipping is {MechRobot.NoSlipStride:0.00} m, so shorter means the legs slipped.  " +
                        "Tilt = how far the body leaned (worst moment).  Energy = battery joules used per metre walked.", sHint);
    }

    void ColoredLine(Color c, string text)
    {
        GUILayout.BeginHorizontal();
        var old = GUI.color; GUI.color = c;
        GUI.DrawTexture(GUILayoutUtility.GetRect(12, 14, GUILayout.Width(12), GUILayout.Height(20)), texWhite);
        GUI.color = old;
        GUILayout.Label(text, sBody);
        GUILayout.EndHorizontal();
    }

    void DrawLegend(Rect r)
    {
        GUI.Box(r, GUIContent.none, sPanel);
        GUILayout.BeginArea(new Rect(r.x + 14, r.y + 10, r.width - 28, r.height - 20));
        GUILayout.Label("Camera", sHeading);
        GUILayout.Label("Right-drag: turn   ·   Wheel: zoom\nWASD: move   ·   Tab: follow next mech\nO: see everything   ·   Space: pause\nH: hide these panels", sHint);
        GUILayout.EndArea();
    }

    void DrawWorldTags(float scale)
    {
        var cam = Camera.main;
        if (cam == null) return;
        foreach (var g in biomeTags)
        {
            Vector3 sp = cam.WorldToScreenPoint(g.pos);
            if (sp.z <= 0) continue;
            GUI.Label(new Rect(sp.x / scale - 340, (Screen.height - sp.y) / scale - 14, 340, 28), g.label, sWorldLabel);
        }
        foreach (var m in robots)
        {
            Vector3 sp = cam.WorldToScreenPoint(m.ChassisTransform.position + Vector3.up * 0.6f);
            if (sp.z <= 0 || sp.z > 40f) continue;
            string st = m.status == RunStatus.Completed ? "  ✓" : m.status == RunStatus.Failed ? "  ✗" : "";
            var old = GUI.color; GUI.color = Color.Lerp(m.config.color, Color.white, 0.3f);
            GUI.Box(new Rect(sp.x / scale - 40, (Screen.height - sp.y) / scale - 12, 80, 20), m.config.shortName + st, sTag);
            GUI.color = old;
        }
    }
}
