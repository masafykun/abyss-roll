using System.Collections.Generic;
using UnityEngine;

// ABYSS ROLL — a neon marble skating an endless, crumbling CATWALK over a starlit void.
// One input: LEAN (tilt) to steer. A constant forward "downhill" always carries the marble
// deeper into the abyss, so the skill is momentum: the marble has real lateral inertia, so you
// anticipate and feather the lean to hold a razor-thin winding ribbon of light. There is no goal
// and no clock — the ONLY death is rolling off the edge into the void. Behind you the catwalk
// crumbles and sinks into the dark, so you can never stop, only push on.
//
// This studio's tilt-maze family already has: gyro-maze (roll to a GOAL, Brio-labyrinth), rotor-run
// (time the spinning rotors) and chroma-roll (paint every tile). ABYSS ROLL is the distinct 4th
// core: the FLOOR ITSELF is the maze and the abyss is the only hazard — pure momentum traversal.
//   * FLOW / RIDE THE EDGE: hugging the rim of the catwalk (a GRAZE) pours FLOW into a meter; once
//     it ignites you enter BOOST — the marble turns molten gold, sheds a trail, scores double and
//     surges faster (faster = harder = the risk/reward that makes "one more" bite). Play safe up
//     the middle and you barely score; kiss the void and you soar.
//   * GEM CHAIN: energy gems strung along the ribbon climb a rising pentatonic run + combo mult.
//   * ENDLESS RAMP: the ribbon winds harder, pinches narrower and the downhill quickens with depth.
//
// 100% code-generated so it renders reliably in WebGL with engine-code stripping disabled:
//   NO Rigidbody / NO colliders anywhere. The marble is pure Transform-driven; the catwalk is a
//   smooth analytic centerline (cx(z), halfWidth(z)) sampled from control points — collision is
//   arithmetic (is the marble still over the ribbon?). Visual tiles are decoupled from that maths so
//   generation/culling can never desync the physics. Default scene camera/light are stripped and
//   rebuilt so we never double-light. Juice supplies strip-safe FX/BGM.
public class AbyssRoll : MonoBehaviour
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void Bootstrap()
    {
        Application.runInBackground = true;
        var go = new GameObject("__AbyssRoll");
        go.AddComponent<AbyssRoll>();
        DontDestroyOnLoad(go);
    }

    // ---- tuning ----
    const float MR = 0.46f;                 // marble radius
    const float STEER_ACCEL = 40f;          // lateral accel from full lean
    const float LAT_FRICTION = 3.4f;        // lateral drift decay (per sec, exp) -> recenters feel
    const float VX_MAX = 13f;               // lateral speed clamp
    const float TILT_LERP = 9f;             // lean easing
    const float MAX_LEAN = 26f;             // visual marble lean (deg) at full steer

    const float CRUISE_BASE = 8.0f;         // base forward "downhill" speed
    const float CRUISE_MAX  = 15.5f;        // top cruise at depth
    const float FWD_LERP = 2.2f;            // how fast vz eases to target
    const float BOOST_MUL = 1.20f;          // cruise multiplier while boosting

    const float TILE_DZ = 2.0f;             // visual tile spacing along z
    const float CTRL_DZ = 9.0f;             // control-point spacing (turn length)
    const float AHEAD = 74f;                // generate this far ahead of marble
    const float BEHIND = 20f;               // start crumbling tiles this far behind
    const float CULL = 30f;                 // remove tiles this far behind
    const float X_LIMIT = 8.5f;             // max centerline offset from world axis
    const float MAX_DT = 0.04f;

    const float GEM_R = 0.62f;              // gem grab radius
    const float DIST_SCORE = 1.3f;          // score per meter * mult

    // pentatonic run for the gem chain (C major pentatonic, ascending)
    static readonly float[] PENTA = { 523.25f, 587.33f, 659.25f, 783.99f, 880f, 1046.5f, 1174.66f, 1318.5f, 1568f };

    enum State { Play, Fall, Over }
    State state = State.Play;

    // ---------------------------------------------------------------- world data
    class Ctrl { public float z, x, hw; }                 // catwalk centerline control point
    class Tile { public float z, cx, hw; public Transform tr; public Material mat; public bool crumble; public float ct; public float baseY; }
    class Gem  { public float z, x; public bool taken, gold; public Transform tr; public Material mat; }

    readonly List<Ctrl> ctrls = new List<Ctrl>();
    readonly List<Tile> tiles = new List<Tile>();
    readonly List<Gem>  gems  = new List<Gem>();
    readonly List<Transform> trail = new List<Transform>();
    readonly List<float> trailAge = new List<float>();

    // ---------------------------------------------------------------- scene refs
    Transform cam; Camera camComp;
    Transform marblePos, marbleMesh, glowRing, leanNode;
    Material marbleMat, glowRingMat;
    Light sun;
    TextMesh hudScore, hudBest, hudDepth, comboText, banner, dbg, hint;
    Transform flowBarBG, flowBarFill, boostTint;
    Material flowFillMat, boostTintMat;
    Material tileMat, tileEdgeMat;

    // ---------------------------------------------------------------- run state
    float bx, bz, vx, vz;                    // marble world pos + velocity (X lateral, Z forward)
    float lean;                              // eased visual lean
    float genCtrlZ, genTileZ, genGemZ;
    int   score, best, comboC, comboMax;
    float mult = 1f;
    float flow;                              // 0..1 boost meter
    bool  boost;
    float grazeCd;                           // graze bonus cooldown
    float trailCd;
    float startedDepth;                      // bz where run began (for depth display)
    float bestDepth;

    // input
    Vector2 tiltTarget;                      // -1..1 lean
    bool ptrDown; Vector2 ptrOrigin;
    bool attract = true;

    // camera / hud
    Vector3 camVel; float camX;
    float halfH = 6f, halfW = 9f, hudScale = 1f;
    const float FOV = 52f;
    bool showDbg; float fps; float bannerTimer, overTimer;
    float fallY, fallT; Vector3 fallSpin;

    // ===================================================================== boot
    void Start()
    {
        foreach (var c in FindObjectsByType<Camera>(FindObjectsSortMode.None)) Destroy(c.gameObject);
        foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None)) Destroy(l.gameObject);
        foreach (var mr in FindObjectsByType<MeshRenderer>(FindObjectsSortMode.None))
            if (mr.gameObject.name == "Cube" || mr.gameObject.name == "Sphere") Destroy(mr.gameObject);

        best = PlayerPrefs.GetInt("abyssroll_best", 0);
        bestDepth = PlayerPrefs.GetFloat("abyssroll_bestdepth", 0f);

        BuildEnvironment();
        BuildCamera();
        BuildSky();
        BuildMarble();
        BuildHud();

        tileMat     = Mat(new Color(0.10f, 0.16f, 0.30f), 0.15f, 0.55f, 0.0f);
        tileEdgeMat = Mat(new Color(0.20f, 0.75f, 1f), 0.2f, 0.7f, 1.4f);

        NewGame();
    }

    // ===================================================================== materials
    static Material Mat(Color c, float metallic, float smooth, float emi)
    {
        var sh = Shader.Find("Universal Render Pipeline/Lit");
        if (sh == null) sh = Shader.Find("Standard");
        var m = new Material(sh);
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        if (m.HasProperty("_Color")) m.SetColor("_Color", c);
        if (m.HasProperty("_Metallic")) m.SetFloat("_Metallic", metallic);
        if (m.HasProperty("_Smoothness")) m.SetFloat("_Smoothness", smooth);
        if (m.HasProperty("_Glossiness")) m.SetFloat("_Glossiness", smooth);
        if (emi > 0f && m.HasProperty("_EmissionColor"))
        {
            m.EnableKeyword("_EMISSION");
            m.SetColor("_EmissionColor", c * emi);
        }
        return m;
    }

    // Full-bright unlit (Sprites/Default always present; URP/Unlit gets stripped in WebGL).
    static Material MatUnlit(Color c)
    {
        var sh = Shader.Find("Sprites/Default");
        if (sh == null) sh = Shader.Find("Universal Render Pipeline/Lit");
        var m = new Material(sh) { color = c };
        if (m.HasProperty("_BaseColor")) m.SetColor("_BaseColor", c);
        return m;
    }

    static void NoCollide(GameObject g) { var c = g.GetComponent<Collider>(); if (c) Destroy(c); }

    // ===================================================================== environment
    void BuildEnvironment()
    {
        sun = new GameObject("Sun").AddComponent<Light>();
        sun.type = LightType.Directional;
        sun.color = new Color(0.85f, 0.92f, 1f);
        sun.intensity = 1.12f;
        sun.transform.rotation = Quaternion.Euler(50f, 18f, 0f);
        sun.shadows = LightShadows.None;

        RenderSettings.ambientMode = UnityEngine.Rendering.AmbientMode.Trilight;
        RenderSettings.ambientSkyColor     = new Color(0.24f, 0.34f, 0.58f);
        RenderSettings.ambientEquatorColor = new Color(0.12f, 0.16f, 0.32f);
        RenderSettings.ambientGroundColor  = new Color(0.02f, 0.03f, 0.07f);

        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Linear;
        RenderSettings.fogColor = new Color(0.03f, 0.04f, 0.10f);
        RenderSettings.fogStartDistance = 40f;
        RenderSettings.fogEndDistance = 130f;
    }

    void BuildCamera()
    {
        var cgo = new GameObject("MainCamera");
        cgo.tag = "MainCamera";
        camComp = cgo.AddComponent<Camera>();
        camComp.clearFlags = CameraClearFlags.SolidColor;
        camComp.backgroundColor = new Color(0.02f, 0.03f, 0.08f);
        camComp.fieldOfView = FOV;
        camComp.farClipPlane = 320f;
        cgo.AddComponent<AudioListener>();
        cam = cgo.transform;
        cam.position = new Vector3(0f, 8f, -12f);
        cam.LookAt(new Vector3(0f, 0f, 8f));
    }

    void BuildSky()
    {
        var q = GameObject.CreatePrimitive(PrimitiveType.Quad);
        NoCollide(q); q.name = "Sky";
        var m = MatUnlit(Color.white); m.mainTexture = MakeSkyTex();
        q.GetComponent<Renderer>().sharedMaterial = m;
        q.transform.SetParent(cam, false);
        q.transform.localPosition = new Vector3(0f, 0f, 240f);
        q.transform.localScale = new Vector3(760f, 470f, 1f);
    }

    static Texture2D MakeSkyTex()
    {
        int W = 256, H = 256;
        var t = new Texture2D(W, H, TextureFormat.RGBA32, false);
        var top = new Color(0.01f, 0.02f, 0.06f);
        var hor = new Color(0.10f, 0.07f, 0.22f);     // faint violet glow low
        var rng = new System.Random(20260706);
        for (int y = 0; y < H; y++)
        {
            float f = y / (float)(H - 1);
            Color c = Color.Lerp(hor, top, Mathf.SmoothStep(0f, 1f, f));
            for (int x = 0; x < W; x++) t.SetPixel(x, y, c);
        }
        // scatter stars (denser up high)
        for (int i = 0; i < 900; i++)
        {
            int x = rng.Next(W);
            float yf = (float)rng.NextDouble(); yf = yf * yf;          // bias upward
            int y = (int)(yf * (H - 1));
            float b = 0.4f + (float)rng.NextDouble() * 0.6f;
            Color star = (rng.Next(4) == 0) ? new Color(0.7f, 0.85f, 1f) : new Color(1f, 1f, 1f);
            var cur = t.GetPixel(x, y);
            t.SetPixel(x, y, Color.Lerp(cur, star, b));
        }
        t.Apply(); t.wrapMode = TextureWrapMode.Clamp; t.filterMode = FilterMode.Bilinear;
        return t;
    }

    static Texture2D _discTex;
    static Texture2D DiscTex()
    {
        if (_discTex != null) return _discTex;
        int S = 96; var t = new Texture2D(S, S, TextureFormat.RGBA32, false);
        Vector2 c = new Vector2(S * 0.5f, S * 0.5f);
        for (int y = 0; y < S; y++)
            for (int x = 0; x < S; x++)
            {
                float d = Vector2.Distance(new Vector2(x + 0.5f, y + 0.5f), c) / (S * 0.5f);
                float a = Mathf.Clamp01(1f - d); a = a * a;
                t.SetPixel(x, y, new Color(1f, 1f, 1f, a));
            }
        t.Apply(); t.wrapMode = TextureWrapMode.Clamp; t.filterMode = FilterMode.Bilinear;
        _discTex = t; return t;
    }

    // ===================================================================== marble
    void BuildMarble()
    {
        marblePos = new GameObject("MarblePos").transform;
        leanNode = new GameObject("Lean").transform;
        leanNode.SetParent(marblePos, false);

        marbleMesh = GameObject.CreatePrimitive(PrimitiveType.Sphere).transform;
        NoCollide(marbleMesh.gameObject);
        marbleMesh.SetParent(leanNode, false);
        marbleMesh.localScale = Vector3.one * (MR * 2f);
        marbleMat = Mat(new Color(0.85f, 0.92f, 1f), 0.92f, 0.88f, 0.18f);
        marbleMesh.GetComponent<Renderer>().sharedMaterial = marbleMat;

        var g = GameObject.CreatePrimitive(PrimitiveType.Quad);
        NoCollide(g); g.name = "GlowRing";
        glowRingMat = MatUnlit(new Color(0.45f, 0.85f, 1f, 0.85f)); glowRingMat.mainTexture = DiscTex();
        g.GetComponent<Renderer>().sharedMaterial = glowRingMat;
        glowRing = g.transform;
        glowRing.SetParent(marblePos, false);
        glowRing.localRotation = Quaternion.Euler(90f, 0f, 0f);
        glowRing.localPosition = new Vector3(0f, -MR + 0.02f, 0f);
        glowRing.localScale = Vector3.one * (MR * 3.8f);
    }

    // ===================================================================== catwalk maths
    // difficulty 0..1 grows with depth
    float Diff() => Mathf.Clamp01((bz - startedDepth) / 720f);

    void AddCtrl()
    {
        var prev = ctrls[ctrls.Count - 1];
        float d = Diff();
        float z = prev.z + Mathf.Lerp(CTRL_DZ, CTRL_DZ * 0.72f, d);
        float turn = Mathf.Lerp(2.4f, 6.2f, d);
        float nx = prev.x + Random.Range(-turn, turn);
        // keep inside limits; if pushed to the wall, steer back
        if (nx > X_LIMIT) nx = X_LIMIT - Random.Range(0f, turn);
        if (nx < -X_LIMIT) nx = -X_LIMIT + Random.Range(0f, turn);
        float hw = Random.Range(Mathf.Lerp(3.1f, 1.9f, d), Mathf.Lerp(3.8f, 2.5f, d));
        if (Random.value < 0.16f + d * 0.14f) hw = Mathf.Lerp(2.0f, 1.35f, d);   // pinch / neck
        ctrls.Add(new Ctrl { z = z, x = nx, hw = hw });
    }

    // smooth sample of the centerline & half-width at world z (cosine-eased between control points)
    void Sample(float z, out float cx, out float hw)
    {
        if (ctrls.Count == 0) { cx = 0f; hw = 3.4f; return; }
        if (z <= ctrls[0].z) { cx = ctrls[0].x; hw = ctrls[0].hw; return; }
        var last = ctrls[ctrls.Count - 1];
        if (z >= last.z) { cx = last.x; hw = last.hw; return; }
        // find bracket (list is small; linear from the back is fine)
        for (int i = ctrls.Count - 2; i >= 0; i--)
        {
            if (z >= ctrls[i].z)
            {
                var a = ctrls[i]; var b = ctrls[i + 1];
                float t = (z - a.z) / Mathf.Max(0.001f, b.z - a.z);
                float s = t * t * (3f - 2f * t);            // smoothstep
                cx = Mathf.Lerp(a.x, b.x, s);
                hw = Mathf.Lerp(a.hw, b.hw, s);
                return;
            }
        }
        cx = ctrls[0].x; hw = ctrls[0].hw;
    }

    void AddTile(float z)
    {
        float cx, hw; Sample(z, out cx, out hw);
        var t = new Tile { z = z, cx = cx, hw = hw, baseY = -MR - 0.25f };
        var c = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(c);
        c.transform.localScale = new Vector3(hw * 2f, 0.5f, TILE_DZ * 1.06f);
        c.transform.position = new Vector3(cx, t.baseY, z);
        t.mat = new Material(tileMat);
        c.GetComponent<Renderer>().sharedMaterial = t.mat;
        t.tr = c.transform;
        tiles.Add(t);

        // glowing edge rails (thin unlit strips) for readability of the rim you graze
        AddRail(cx - hw + 0.05f, z, t);
        AddRail(cx + hw - 0.05f, z, t);
    }

    void AddRail(float x, float z, Tile owner)
    {
        var r = GameObject.CreatePrimitive(PrimitiveType.Cube); NoCollide(r);
        r.transform.localScale = new Vector3(0.14f, 0.62f, TILE_DZ * 1.06f);
        r.transform.position = new Vector3(x, owner.baseY + 0.28f, z);
        r.GetComponent<Renderer>().sharedMaterial = tileEdgeMat;
        r.transform.SetParent(owner.tr, true);
    }

    void AddGem(float z, bool gold)
    {
        float cx, hw; Sample(z, out cx, out hw);
        // gold gems sit out near the rim (risky); normal gems drift around the middle
        float off = gold ? (hw - 0.7f) * (Random.value < 0.5f ? -1f : 1f)
                         : Random.Range(-hw * 0.55f, hw * 0.55f);
        var g = new Gem { z = z, x = cx + off, gold = gold };
        var o = GameObject.CreatePrimitive(PrimitiveType.Sphere); NoCollide(o);
        o.transform.localScale = Vector3.one * (gold ? 0.6f : 0.44f);
        o.transform.position = new Vector3(g.x, 0.35f, z);
        g.mat = gold ? Mat(new Color(1f, 0.8f, 0.2f), 0.5f, 0.75f, 1.9f)
                     : Mat(new Color(0.4f, 1f, 0.85f), 0.4f, 0.7f, 1.7f);
        o.GetComponent<Renderer>().sharedMaterial = g.mat;
        g.tr = o.transform;
        gems.Add(g);
    }

    void GenerateAhead()
    {
        while (ctrls.Count < 2 || genCtrlZ < bz + AHEAD + CTRL_DZ)
        {
            AddCtrl();
            genCtrlZ = ctrls[ctrls.Count - 1].z;
        }
        while (genTileZ < bz + AHEAD)
        {
            genTileZ += TILE_DZ;
            AddTile(genTileZ);
        }
        while (genGemZ < bz + AHEAD)
        {
            float step = Random.Range(6f, 11f);
            genGemZ += step;
            if (genGemZ < bz + 6f) continue;
            bool gold = Random.value < 0.22f;
            AddGem(genGemZ, gold);
        }
    }

    void CullBehind()
    {
        for (int i = tiles.Count - 1; i >= 0; i--)
        {
            var t = tiles[i];
            if (t.z < bz - CULL)
            {
                if (t.tr) Destroy(t.tr.gameObject);
                tiles.RemoveAt(i);
            }
        }
        for (int i = gems.Count - 1; i >= 0; i--)
        {
            var g = gems[i];
            if (g.z < bz - 8f)
            {
                if (g.tr) Destroy(g.tr.gameObject);
                gems.RemoveAt(i);
            }
        }
    }

    // ===================================================================== HUD
    void BuildHud()
    {
        hudScore = MakeText(TextAnchor.UpperLeft, 34, new Color(1f, 1f, 1f));
        hudBest  = MakeText(TextAnchor.UpperRight, 26, new Color(0.7f, 0.85f, 1f));
        hudDepth = MakeText(TextAnchor.UpperLeft, 22, new Color(0.55f, 0.9f, 1f));
        comboText = MakeText(TextAnchor.MiddleCenter, 40, new Color(1f, 0.9f, 0.4f));
        banner   = MakeText(TextAnchor.MiddleCenter, 46, new Color(1f, 1f, 1f));
        hint     = MakeText(TextAnchor.LowerCenter, 22, new Color(0.82f, 0.9f, 1f));
        dbg      = MakeText(TextAnchor.UpperLeft, 16, new Color(0.6f, 1f, 0.7f));
        dbg.gameObject.SetActive(false);

        flowBarBG = MakeQuad(new Color(0.14f, 0.18f, 0.34f, 0.34f));
        flowFillMat = MatUnlit(new Color(1f, 0.55f, 0.15f, 0.95f));
        var fill = GameObject.CreatePrimitive(PrimitiveType.Quad); NoCollide(fill);
        fill.name = "FlowFill";
        fill.GetComponent<Renderer>().sharedMaterial = flowFillMat;
        fill.transform.SetParent(cam, false);
        flowBarFill = fill.transform;

        var bt = GameObject.CreatePrimitive(PrimitiveType.Quad); NoCollide(bt);
        bt.name = "BoostTint";
        boostTint = bt.transform;
        boostTint.SetParent(cam, false);
        boostTint.localPosition = new Vector3(0f, 0f, 6.2f);
        boostTint.localScale = new Vector3(60f, 40f, 1f);
        boostTintMat = MatUnlit(new Color(1f, 0.6f, 0.15f, 0f));
        bt.GetComponent<Renderer>().sharedMaterial = boostTintMat;
    }

    TextMesh MakeText(TextAnchor anchor, int size, Color col)
    {
        var go = new GameObject("T_" + anchor);
        go.transform.SetParent(cam, false);
        var tm = go.AddComponent<TextMesh>();
        tm.anchor = anchor; tm.alignment = TextAlignment.Center;
        tm.fontSize = size; tm.characterSize = 0.02f; tm.color = col;
        tm.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (tm.font == null) tm.font = Resources.GetBuiltinResource<Font>("Arial.ttf");
        var mr = go.GetComponent<MeshRenderer>();
        mr.sharedMaterial = tm.font != null ? tm.font.material : mr.sharedMaterial;
        return tm;
    }

    Transform MakeQuad(Color c)
    {
        var q = GameObject.CreatePrimitive(PrimitiveType.Quad); NoCollide(q);
        q.GetComponent<Renderer>().sharedMaterial = MatUnlit(c);
        q.transform.SetParent(cam, false);
        return q.transform;
    }

    // ===================================================================== game flow
    void NewGame()
    {
        foreach (var t in tiles) if (t.tr) Destroy(t.tr.gameObject);
        foreach (var g in gems) if (g.tr) Destroy(g.tr.gameObject);
        foreach (var t in trail) if (t) Destroy(t.gameObject);
        tiles.Clear(); gems.Clear(); ctrls.Clear(); trail.Clear(); trailAge.Clear();

        bx = 0f; bz = 0f; vx = 0f; vz = CRUISE_BASE;
        lean = 0f; camX = 0f;
        score = 0; comboC = 0; comboMax = 0; mult = 1f;
        flow = 0f; boost = false; grazeCd = 0f; trailCd = 0f;
        startedDepth = 0f;
        tiltTarget = Vector2.zero;

        // straight, generous run-in so entry is always safe & readable
        ctrls.Add(new Ctrl { z = -CTRL_DZ, x = 0f, hw = 3.6f });
        ctrls.Add(new Ctrl { z = 0f, x = 0f, hw = 3.6f });
        ctrls.Add(new Ctrl { z = 22f, x = 0f, hw = 3.5f });
        ctrls.Add(new Ctrl { z = 40f, x = 0f, hw = 3.3f });
        genCtrlZ = 40f;
        genTileZ = -6f; genGemZ = 10f;
        GenerateAhead();

        marblePos.position = new Vector3(bx, 0f, bz);
        marbleMesh.localScale = Vector3.one * (MR * 2f);
        marbleMesh.localRotation = Quaternion.identity;

        state = State.Play;
        bannerTimer = 0f; overTimer = 0f;
        ShowBanner("");
        banner.gameObject.SetActive(false);
    }

    Vector3 MarbleWorld() => marblePos != null ? marblePos.position : Vector3.zero;

    void Die()
    {
        if (state == State.Over) return;
        state = State.Fall; fallT = 0f; fallY = 0f;
        fallSpin = new Vector3(Random.Range(-1f, 1f), Random.Range(-1f, 1f), Random.Range(-1f, 1f)).normalized * 540f;
        comboC = 0; boost = false; flow = 0f;
        Juice.Lose();
        Juice.Pop(MarbleWorld(), new Color(1f, 0.35f, 0.35f), 16);

        float depth = bz - startedDepth;
        if (score > best) { best = score; PlayerPrefs.SetInt("abyssroll_best", best); }
        if (depth > bestDepth) { bestDepth = depth; PlayerPrefs.SetFloat("abyssroll_bestdepth", bestDepth); }
        PlayerPrefs.Save();
    }

    void ShowBanner(string s) { banner.text = s; bannerTimer = 1.1f; }

    // ===================================================================== update
    void Update()
    {
        float dt = Mathf.Min(Time.deltaTime, MAX_DT);
        fps = Mathf.Lerp(fps, 1f / Mathf.Max(1e-4f, Time.deltaTime), 0.1f);

        if (Input.GetKeyDown(KeyCode.F1)) { showDbg = !showDbg; dbg.gameObject.SetActive(showDbg); }

        ReadInput();

        if (state == State.Play) StepMarble(dt);
        else if (state == State.Fall)
        {
            fallT += dt;
            fallY -= (2f + fallT * 22f) * dt;
            marblePos.position = new Vector3(bx, fallY, bz);
            marbleMesh.Rotate(fallSpin * dt, Space.Self);
            if (fallT > 0.9f)
            {
                state = State.Over; overTimer = 0f;
                ShowBanner("INTO THE VOID");
            }
        }
        else if (state == State.Over)
        {
            overTimer += dt;
            if (attract && overTimer > 1.7f) NewGame();
        }

        UpdateTrail(dt);
        UpdateVisualsAndHud(dt);
    }

    void ReadInput()
    {
        Vector2 t = Vector2.zero; bool any = false;

        float kx = 0f;
        if (Input.GetKey(KeyCode.LeftArrow) || Input.GetKey(KeyCode.A)) kx -= 1f;
        if (Input.GetKey(KeyCode.RightArrow) || Input.GetKey(KeyCode.D)) kx += 1f;
        if (kx != 0f) { t = new Vector2(kx, 0f); any = true; }

        ptrDown = Input.GetMouseButton(0);
        if (Input.GetMouseButtonDown(0)) { ptrOrigin = (Vector2)Input.mousePosition; if (attract && state != State.Over) attract = false; }
        if (ptrDown)
        {
            Vector2 cur = (Vector2)Input.mousePosition;
            float dx = (cur.x - ptrOrigin.x) / (Screen.height * 0.16f);
            if (Mathf.Abs(dx) > 0.06f) { t = new Vector2(Mathf.Clamp(dx, -1f, 1f), 0f); any = true; }
        }

        if (any) { if (attract) attract = false; tiltTarget = t; }
        else if (!attract) tiltTarget = Vector2.zero;

        if (state == State.Over && !attract)
        {
            if (Input.GetKeyDown(KeyCode.R) || Input.GetKeyDown(KeyCode.Space) ||
                Input.GetMouseButtonDown(0) || Input.GetKeyDown(KeyCode.Return))
                NewGame();
        }
    }

    // autopilot: PD-steer the lean toward the centerline a little ahead
    void AutoSteer()
    {
        float lookZ = bz + Mathf.Clamp(vz * 0.55f, 3f, 9f);
        float cx, hw; Sample(lookZ, out cx, out hw);
        float desiredVx = (cx - bx) * 2.4f - vx * 0.5f;
        float leanX = Mathf.Clamp(desiredVx / STEER_ACCEL, -1f, 1f);
        // occasionally graze the rim for FLOW when it's safe & wide enough
        tiltTarget = new Vector2(leanX, 0f);
    }

    void StepMarble(float dt)
    {
        if (attract) AutoSteer();

        // ease visual lean
        lean = Mathf.Lerp(lean, tiltTarget.x, 1f - Mathf.Exp(-TILT_LERP * dt));

        // lateral momentum
        vx += tiltTarget.x * STEER_ACCEL * dt;
        vx *= Mathf.Exp(-LAT_FRICTION * dt);
        vx = Mathf.Clamp(vx, -VX_MAX, VX_MAX);

        // forward "downhill": eases toward a cruise that ramps with depth & boost
        float cruise = Mathf.Lerp(CRUISE_BASE, CRUISE_MAX, Diff()) * (boost ? BOOST_MUL : 1f);
        vz = Mathf.Lerp(vz, cruise, 1f - Mathf.Exp(-FWD_LERP * dt));

        bx += vx * dt;
        bz += vz * dt;

        GenerateAhead();
        CullBehind();

        // ---- on the catwalk? (the only death) ----
        float cx, hw; Sample(bz, out cx, out hw);
        float offset = bx - cx;
        float aoff = Mathf.Abs(offset);
        if (aoff > hw + MR * 0.35f) { Die(); return; }        // rolled off the rim

        // ---- FLOW: reward hugging the rim (GRAZE) ----
        float edgeFrac = aoff / Mathf.Max(0.1f, hw);          // 0 center .. 1 rim
        bool grazing = edgeFrac > 0.68f;
        if (grazing) flow += Mathf.Lerp(0.55f, 0.9f, edgeFrac) * dt;
        else flow -= 0.22f * dt;
        flow = Mathf.Clamp01(flow);
        bool wasBoost = boost;
        boost = flow > 0.6f;
        if (boost && !wasBoost) { Juice.Blip(1180f, 0.12f, 0.4f); Juice.Shake(0.18f); }

        // periodic graze bonus while riding the very edge
        grazeCd -= dt;
        if (grazing && edgeFrac > 0.8f && grazeCd <= 0f)
        {
            grazeCd = 0.35f;
            int g = Mathf.RoundToInt(12 * mult) * (boost ? 2 : 1);
            score += g;
            Juice.Blip(1400f, 0.05f, 0.3f);
            Juice.Pop(MarbleWorld(), new Color(1f, 0.7f, 0.25f), 5);
        }

        // ---- distance score ----
        float distMul = mult * (boost ? 2f : 1f);
        score += Mathf.RoundToInt(vz * dt * DIST_SCORE * distMul);

        // ---- gems ----
        for (int i = 0; i < gems.Count; i++)
        {
            var gm = gems[i];
            if (gm.taken) continue;
            if (Mathf.Abs(gm.z - bz) > 1.4f) continue;
            float dx = bx - gm.x, dz = bz - gm.z;
            if (dx * dx + dz * dz < (GEM_R + MR) * (GEM_R + MR))
            {
                gm.taken = true; if (gm.tr) gm.tr.gameObject.SetActive(false);
                comboC++; comboMax = Mathf.Max(comboMax, comboC);
                mult = Mathf.Clamp(1f + comboC * 0.12f, 1f, 9f);
                int gain = Mathf.RoundToInt((gm.gold ? 60 : 15) * mult) * (boost ? 2 : 1);
                score += gain;
                flow = Mathf.Clamp01(flow + (gm.gold ? 0.22f : 0.08f));
                int step = Mathf.Clamp(comboC - 1, 0, PENTA.Length - 1);
                Juice.Blip(PENTA[step], 0.09f, 0.4f);
                Juice.Pop(gm.tr != null ? gm.tr.position : MarbleWorld(),
                          gm.gold ? new Color(1f, 0.8f, 0.25f) : new Color(0.4f, 1f, 0.85f),
                          gm.gold ? 12 : 7);
                if (gm.gold) Juice.Shake(0.14f);
            }
        }
    }

    // trailing gold streak while boosting
    void UpdateTrail(float dt)
    {
        for (int i = trail.Count - 1; i >= 0; i--)
        {
            trailAge[i] += dt;
            var tr = trail[i];
            if (tr == null || trailAge[i] > 0.5f)
            {
                if (tr) Destroy(tr.gameObject);
                trail.RemoveAt(i); trailAge.RemoveAt(i);
                continue;
            }
            float a = 1f - trailAge[i] / 0.5f;
            tr.localScale = Vector3.one * (MR * 1.7f * a);
            var mr = tr.GetComponent<Renderer>();
            if (mr != null) { var c = mr.sharedMaterial.color; c.a = a * 0.7f; mr.sharedMaterial.color = c; }
        }
        trailCd -= dt;
        if (boost && state == State.Play && trailCd <= 0f)
        {
            trailCd = 0.045f;
            var q = GameObject.CreatePrimitive(PrimitiveType.Sphere); NoCollide(q);
            q.transform.position = MarbleWorld();
            q.transform.localScale = Vector3.one * (MR * 1.7f);
            q.GetComponent<Renderer>().sharedMaterial = MatUnlit(new Color(1f, 0.7f, 0.25f, 0.7f));
            trail.Add(q.transform); trailAge.Add(0f);
        }
    }

    // ===================================================================== visuals + hud
    void UpdateVisualsAndHud(float dt)
    {
        if (marblePos != null && state == State.Play)
            marblePos.position = new Vector3(bx, 0f, bz);

        // rolling spin from velocity
        if (state == State.Play && marbleMesh != null)
        {
            Vector3 mv = new Vector3(vx, 0f, vz);
            float sp = mv.magnitude;
            if (sp > 0.05f)
            {
                Vector3 axis = Vector3.Cross(Vector3.up, mv.normalized);
                marbleMesh.Rotate(axis, sp * dt / MR * Mathf.Rad2Deg, Space.World);
            }
            if (leanNode != null) leanNode.localRotation = Quaternion.Euler(0f, 0f, -lean * MAX_LEAN);
        }

        // crumble tiles behind the marble (sink + fade into the void)
        for (int i = 0; i < tiles.Count; i++)
        {
            var t = tiles[i];
            if (!t.crumble && t.z < bz - BEHIND) t.crumble = true;
            if (t.crumble && t.tr != null)
            {
                t.ct += dt;
                float drop = t.ct * t.ct * 6f;
                t.tr.position = new Vector3(t.cx, t.baseY - drop, t.z);
                t.tr.Rotate(new Vector3(6f, 0f, 3f) * dt * 30f, Space.Self);
            }
        }

        // marble / glow color: molten gold in boost
        Color baseC = boost ? new Color(1f, 0.75f, 0.28f) : new Color(0.85f, 0.92f, 1f);
        if (marbleMat != null && marbleMat.HasProperty("_EmissionColor"))
            marbleMat.SetColor("_EmissionColor", baseC * (boost ? 0.9f : 0.18f));
        if (marbleMat != null) { if (marbleMat.HasProperty("_BaseColor")) marbleMat.SetColor("_BaseColor", baseC); marbleMat.color = baseC; }
        if (glowRingMat != null)
            glowRingMat.color = boost ? new Color(1f, 0.7f, 0.28f, 0.95f) : new Color(0.45f, 0.85f, 1f, 0.8f);

        float tintTarget = boost ? 0.12f : 0f;
        if (boostTintMat != null)
        {
            var c = boostTintMat.color; c.a = Mathf.Lerp(c.a, tintTarget, dt * 5f);
            boostTintMat.color = c;
        }

        FrameCamera(dt);
        LayoutHud();
    }

    void FrameCamera(float dt)
    {
        float aspect = (Screen.height > 0) ? (float)Screen.width / Screen.height : 1.6f;

        // fit a lateral half-span so the ribbon + a little context is always visible; portrait pulls back
        float vHalf = FOV * 0.5f * Mathf.Deg2Rad;
        float hHalf = Mathf.Atan(Mathf.Tan(vHalf) * Mathf.Max(0.3f, aspect));
        const float LAT_FIT = 8.5f;
        float dist = LAT_FIT / Mathf.Max(0.05f, Mathf.Tan(hHalf));
        dist = Mathf.Clamp(dist, 11f, 24f);

        const float pitchCam = 34f * Mathf.Deg2Rad;
        float height = dist * Mathf.Sin(pitchCam) + 2.2f;
        float back   = dist * Mathf.Cos(pitchCam);

        camX = Mathf.Lerp(camX, bx * 0.7f, 1f - Mathf.Exp(-6f * dt));
        Vector3 look = new Vector3(camX, 0.3f, bz + Mathf.Lerp(7f, 11f, Diff()));
        Vector3 target = new Vector3(camX, height, bz - back);
        cam.position = Vector3.SmoothDamp(cam.position, target, ref camVel, 0.16f, 500f, dt);
        cam.LookAt(look);

        RenderSettings.fogStartDistance = back + 22f;
        RenderSettings.fogEndDistance   = back + AHEAD + 30f;

        float hz = 6.2f;
        halfH = Mathf.Tan(vHalf) * hz;
        halfW = halfH * aspect;
        hudScale = Mathf.Clamp(halfH / 5.4f, 0.85f, 1.3f);
    }

    void LayoutHud()
    {
        float pad = 0.5f * hudScale;
        bool portrait = halfW < halfH;

        Place(hudScore, new Vector3(-halfW + pad, halfH - pad, 6.2f), 34);
        Place(hudBest,  new Vector3(halfW - pad, halfH - pad, 6.2f), 26);
        Place(hudDepth, new Vector3(-halfW + pad, halfH - pad * 2.35f, 6.2f), 22);
        Place(comboText, new Vector3(0f, -halfH * 0.30f, 6.2f), portrait ? 32 : 38);
        Place(banner, new Vector3(0f, halfH * 0.12f, 6.1f), 46);
        Place(hint, new Vector3(0f, -halfH + pad * 1.1f, 6.2f), 22);
        Place(dbg, new Vector3(-halfW + pad, halfH - pad * 3.7f, 6.0f), 16);

        int depth = Mathf.Max(0, Mathf.RoundToInt(bz - startedDepth));
        int bestD = Mathf.RoundToInt(bestDepth);
        hudScore.text = "SCORE " + score;
        hudBest.text = "BEST " + best;
        hudDepth.text = "DEPTH " + depth + "m   BEST " + bestD + "m";
        hudDepth.color = boost ? new Color(1f, 0.78f, 0.3f) : new Color(0.55f, 0.9f, 1f);

        if (state == State.Play && (comboC >= 2 || boost))
        {
            string s = "";
            if (comboC >= 2) s += "CHAIN x" + comboC + "  (" + mult.ToString("0.0") + "x)";
            if (boost) s = (s.Length > 0 ? s + "\n" : "") + "BOOST x2";
            comboText.text = s;
            comboText.color = boost ? new Color(1f, 0.7f, 0.25f) : new Color(1f, 0.9f, 0.4f);
            comboText.gameObject.SetActive(true);
        }
        else comboText.gameObject.SetActive(false);

        if (bannerTimer > 0f) { bannerTimer -= Time.deltaTime; if (state != State.Over) banner.gameObject.SetActive(banner.text.Length > 0); }
        else if (state != State.Over) banner.gameObject.SetActive(false);

        if (state == State.Over)
        {
            banner.gameObject.SetActive(true);
            int depthNow = Mathf.Max(0, Mathf.RoundToInt(bz - startedDepth));
            banner.text = portrait ? ("INTO THE VOID\nSCORE " + score + "\nDEPTH " + depthNow + "m\nBEST " + best + "\nTAP / R")
                                   : ("INTO THE VOID   SCORE " + score + "   DEPTH " + depthNow + "m   BEST " + best + "   (TAP / R)");
            banner.fontSize = portrait ? 32 : 40;
            hint.gameObject.SetActive(false);
        }
        else
        {
            banner.fontSize = 46;
            hint.gameObject.SetActive(true);
            hint.text = attract ? "DEMO — press a key / tap to play"
                                : (portrait ? "LEAN to hold the catwalk — kiss the rim to BOOST"
                                            : "LEAN to steer (arrows / A,D / drag) — hug the glowing rim to BOOST, don't fall into the void");
        }

        // FLOW bar (top center, under the score row) — slim, subtle HUD track
        float barW = halfW * 0.88f;
        float barH = 0.17f * hudScale;
        float barY = halfH - pad * 3.0f;
        if (flowBarBG != null)
        {
            flowBarBG.localPosition = new Vector3(0f, barY, 6.15f);
            flowBarBG.localScale = new Vector3(barW + 0.12f, barH + 0.07f, 1f);
        }
        if (flowBarFill != null)
        {
            float f = Mathf.Clamp01(flow);
            flowBarFill.localScale = new Vector3(Mathf.Max(0.001f, barW * f), barH, 1f);
            flowBarFill.localPosition = new Vector3(-barW * 0.5f + barW * f * 0.5f, barY, 6.14f);
            Color cold = new Color(0.3f, 0.6f, 1f), hot = new Color(1f, 0.6f, 0.15f);
            flowFillMat.color = boost ? new Color(1f, 0.8f, 0.3f) : Color.Lerp(cold, hot, f);
        }

        if (showDbg)
        {
            float cx, hw; Sample(bz, out cx, out hw);
            dbg.text = string.Format(
                "fps {0:0}\nstate {1}  attract {2}\nbx {3:0.0} bz {4:0.0}\nvx {5:0.0} vz {6:0.0}\ncx {7:0.0} hw {8:0.0} off {9:0.0}\nflow {10:0.00} boost {11}\ncombo {12} mult {13:0.0}\ntiles {14} gems {15} ctrls {16}\ndiff {17:0.00}",
                fps, state, attract, bx, bz, vx, vz, cx, hw, bx - cx,
                flow, boost, comboC, mult, tiles.Count, gems.Count, ctrls.Count, Diff());
        }
    }

    void Place(TextMesh t, Vector3 lp, int size)
    {
        t.transform.localPosition = lp;
        t.transform.localRotation = Quaternion.identity;
        t.fontSize = size;
        t.characterSize = 0.026f * hudScale;
    }
}
