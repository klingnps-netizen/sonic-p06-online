// Two-player split-screen for Sonic P-06: Tag (co-op) and Battle (race), rebuilt around P-06's own characters and moves.
using System; using System.Collections; using System.Collections.Generic; using System.Linq; using System.Reflection; using System.Reflection.Emit;
using BepInEx; using BepInEx.Logging; using HarmonyLib; using UnityEngine; using UnityEngine.SceneManagement; using UnityEngine.UI;
using UnityEngine.Rendering.PostProcessing;
#pragma warning disable 618
[assembly: System.Security.Permissions.SecurityPermission(System.Security.Permissions.SecurityAction.RequestMinimum, SkipVerification = true)]
[module: System.Security.UnverifiableCode]

[BepInPlugin("local.p06.multiplayer", "Two-player Tag and Battle", "2.0.0")]
[BepInDependency("local.p06.knucklestrial")]
public class MPPlugin : BaseUnityPlugin {
    void Awake() {
        MP.Log = Logger; MP.Run = new GameObject("MPRunner").AddComponent<MPRunner>(); DontDestroyOnLoad(MP.Run.gameObject);
        new Harmony("local.p06.multiplayer.menu").PatchAll(typeof(MPMenuPatches)); Net.Boot();
        Logger.LogInfo("Multiplayer ready (Main Menu > Multiplayer)");
    }
}

public enum MPMode { Battle, TagTrial, TagStory }

public class Slot {
    public int id; public string prefab = "sonic_new"; public bool metal; public int device;
    public PlayerBase P; public PlayerCamera Cam; public UI Hud; public GameManager Data; public Hurtbox Hurt;
    public Vector3 cpPos; public Quaternion cpRot; public HashSet<int> cps = new HashSet<int>(); public bool behind; public int teamCp; // behind: the team checkpoint is one this player has not reached yet
    public bool finished, respawning; public Camera GlowCam; public RenderTexture Tiny; public bool GlowOn, GlowBusy; public float GlowMax; public float frozenUntil, safeUntil, lastHit, backHeld, slow = 1f, slowed = 1f, finishTime, bannerUntil; public int skip; public int hits, falls;
    public RectTransform Panel; public Image Fade; public Text Banner, Info; public RenderTexture Pre, Blur;
    public Camera[] Cams; public int rings { get { return Data._PlayerData.rings; } }
}

public static class MP {
    public static ManualLogSource Log; public static MPRunner Run;
    public static bool On; public static MPMode Mode; public static bool Battle { get { return Mode == MPMode.Battle; } }
    public static readonly Slot[] Split = { new Slot { id = 0 }, new Slot { id = 1, prefab = "shadow" } }; public static Slot[] S = Split; static readonly Slot[] one = new Slot[1];
    public static Slot[] Locals { get { if (!Net.On) return S; one[0] = S[0]; return one; } } // players sitting at this PC
    public static int Ctx, Lives, Emeralds, StoryIndex; public static string Scene; public static bool SideBySide, Over;
    static float oldShadow = -1; static int oldCascades;
    // Drawing two views is the heavy part. If a stage runs slow, trim shadows and distant detail one step at a time; End() puts everything back.
    static float oldLod = -1, slowFor, warm; static int oldW, oldH; static ShadowQuality oldSh; public static int Trim;
    public static void AutoTrim(bool playing) {
        if (!playing || Trim >= 4 || !Application.isFocused) { warm = slowFor = 0; return; } float dt = Time.unscaledDeltaTime; warm += dt; if (warm < 1f) return;
        slowFor = Mathf.Max(0f, slowFor + (dt > 1f / (Trim == 3 ? 42f : 52f) ? dt : -dt)); if (slowFor < 0.8f) return; slowFor = warm = 0; Trim++;
        if (oldLod < 0) { oldLod = QualitySettings.lodBias; oldW = Screen.width; oldH = Screen.height; }
        if (Trim == 1) { QualitySettings.shadowDistance = Mathf.Min(QualitySettings.shadowDistance, 80f); QualitySettings.shadowCascades = 1; }
        else if (Trim == 2) Pixels(1080);
        else if (Trim == 3) { QualitySettings.lodBias = oldLod * 0.5f; QualitySettings.shadowDistance = Mathf.Min(QualitySettings.shadowDistance, 35f); }
        else { oldSh = QualitySettings.shadows; QualitySettings.shadows = ShadowQuality.Disable; }
        Log.LogInfo("Stage running slow (" + (1f / Mathf.Max(dt, 0.001f)).ToString("0") + " fps): detail step " + Trim);
    }
    static void Pixels(int h) { if (Screen.fullScreen && Screen.height > h) Screen.SetResolution(Mathf.RoundToInt(oldW * (h / (float)oldH)), h, Screen.fullScreenMode); }
    static void TrimReset() {
        if (Trim >= 4) QualitySettings.shadows = oldSh;
        if (oldLod >= 0) { QualitySettings.lodBias = oldLod; if (Screen.width != oldW || Screen.height != oldH) Screen.SetResolution(oldW, oldH, Screen.fullScreenMode); }
        oldLod = -1; Trim = 0; slowFor = warm = 0;
    }
    public static void LightShadows(bool on) { if (on && oldShadow < 0) { oldShadow = QualitySettings.shadowDistance; oldCascades = QualitySettings.shadowCascades; QualitySettings.shadowDistance = Mathf.Min(oldShadow, 180f); QualitySettings.shadowCascades = Mathf.Min(oldCascades, 2); } else if (!on && oldShadow >= 0) { QualitySettings.shadowDistance = oldShadow; QualitySettings.shadowCascades = oldCascades; oldShadow = -1; } }
    public static float GoTime; public static Vector3? GoalPos; static bool patched;
    public const int StartLives = 5;

    // ---- who does this object belong to? ----
    static readonly Dictionary<int, int> own = new Dictionary<int, int>(); static readonly HashSet<int> dyn = new HashSet<int>();
    static readonly Dictionary<Type, FieldInfo[]> refs = new Dictionary<Type, FieldInfo[]>();
    public static void ClearCache() { own.Clear(); dyn.Clear(); }
    public static Slot Of(PlayerBase p) { if (!p) return null; foreach (var s in S) if (s.P == p) return s; return null; }
    public static Slot Of(Transform t) { return t ? Of(t.GetComponentInParent<PlayerBase>()) : null; }
    static int Direct(object o) {
        var pb = o as PlayerBase; if ((object)pb != null) { for (int i = 0; i < S.Length; i++) if ((object)S[i].P == (object)pb) return i; return -1; }
        var pc = o as PlayerCamera; if ((object)pc != null) { for (int i = 0; i < S.Length; i++) if ((object)S[i].Cam == (object)pc) return i; return -1; }
        var ui = o as UI; if ((object)ui != null) { for (int i = 0; i < S.Length; i++) if ((object)S[i].Hud == (object)ui) return i; return -1; }
        var pm = o as PlayerManager; if ((object)pm != null) return pm ? Direct(pm.Base) : -1;
        var tr = o as Transform; if ((object)tr != null) return tr ? Direct(tr.GetComponentInParent<PlayerBase>()) : -1;
        return -1;
    }
    public static int Owner(object o) {
        if (o == null) return Ctx; int r = Direct(o); if (r >= 0) return r;
        var c = o as Component; if ((object)c == null || !c) return Ctx;
        int id = c.GetInstanceID(); if (own.TryGetValue(id, out r)) return r;
        if (!dyn.Contains(id)) {
            r = Direct(c.GetComponentInParent<PlayerBase>()); if (r < 0) r = Direct(c.GetComponentInParent<UI>()); if (r < 0) r = Direct(c.GetComponentInParent<PlayerCamera>());
            if (r >= 0) { own[id] = r; return r; } dyn.Add(id);
        }
        FieldInfo[] fs; var t = c.GetType();
        if (!refs.TryGetValue(t, out fs)) {
            var l = new List<FieldInfo>();
            for (var b = t; b != null && b != typeof(MonoBehaviour); b = b.BaseType) foreach (var f in b.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (typeof(PlayerBase).IsAssignableFrom(f.FieldType) || f.FieldType == typeof(PlayerManager) || f.FieldType == typeof(UI) || (f.FieldType == typeof(Transform) && f.Name == "Player")) l.Add(f);
            refs[t] = fs = l.ToArray();
        }
        foreach (var f in fs) { r = Direct(f.GetValue(c)); if (r >= 0) return r; }
        return Ctx;
    }
    public static Slot Near(Vector3 pos) {
        Slot b = null; float d = float.MaxValue;
        foreach (var s in S) if (s.P && !s.finished) { float x = (s.P.transform.position - pos).sqrMagnitude; if (x < d) { d = x; b = s; } }
        return b ?? (S[0].P || S.Length < 2 ? S[0] : S[1]);
    }

    // ---- replacements used by the transpiler ----
    public static GameManager GM(GameManager g, object self) { return On ? S[Owner(self)].Data : g; }
    public static void SetData(GameManager g, GameManager.PlayerData d, object self) { (On ? S[Owner(self)].Data : g)._PlayerData = d; }
    public static Collider[] FilterC(Collider[] a, object self) {
        if (!On || !Battle || a.Length == 0) return a; int me = Owner(self), n = 0; if (Net.On && me > 0) return a.Where(c => !c || !c.GetComponent<Hurtbox>()).ToArray(); // copies of online players' shots never hit anyone here
        foreach (var c in a) if (c && c.gameObject.layer == Hurtbox.Layer) { var h = c.GetComponent<Hurtbox>(); if (h && h.slot.id == me) n++; }
        if (n == 0) return a;
        return a.Where(c => { var h = c ? c.GetComponent<Hurtbox>() : null; return !h || h.slot.id != me; }).ToArray();
    }
    // Blast-type attacks query without trigger colliders, so add the opponent by distance.
    public static Collider[] Blast(Vector3 pos, float rad, object self) {
        var a = Physics.OverlapSphere(pos, rad); if (!On || !Battle) return a; int me = Owner(self); if (Net.On && me > 0) return a;
        foreach (var s in S) { var h = s.Hurt; if (s.id == me || !h || Vector3.Distance(h.transform.position, pos) > rad + h.Size || Array.IndexOf(a, h.Col) >= 0) continue; Array.Resize(ref a, a.Length + 1); a[a.Length - 1] = h.Col; }
        return a;
    }
    public static GameObject[] FilterT(GameObject[] a, object self) {
        if (!On || !Battle) return a; int me = Owner(self);
        return a.Where(g => { var h = g.GetComponentInParent<Hurtbox>(); return !h || (h.slot.id != me && h.Targetable); }).ToArray();
    }
    static Slot Pick(object self) {
        int r = Direct(self); if (r >= 0) return S[r]; var c = self as Component; if ((object)c == null || !c) return S[Ctx];
        r = Direct(c.GetComponentInParent<PlayerBase>()); if (r < 0) r = Direct(c.GetComponentInParent<UI>()); if (r < 0) r = Direct(c.GetComponentInParent<PlayerCamera>());
        return r >= 0 ? S[r] : null;
    }
    // Online, stage objects react to the player at this PC; only enemies look at everybody.
    static Slot Closest(object self) { var c = self as Component; return (object)c == null || !c ? S[Ctx] : Net.On && !(c is EnemyBase) ? S[0] : Near(c.transform.position); }
    public static PlayerBase PickPB(PlayerBase p, object self) { if (!On) return p; var s = Pick(self) ?? Closest(self); return s.P ? s.P : p; }
    public static PlayerManager PickPM(PlayerManager p, object self) { if (!On) return p; var s = Pick(self) ?? Closest(self); return s.P ? s.P.PlayerManager : p; }
    public static UI PickUI(UI u, object self) { if (!On) return u; var s = Pick(self) ?? S[Ctx]; return s.Hud ? s.Hud : u; }
    public static PlayerCamera PickCam(PlayerCamera u, object self) { if (!On) return u; var s = Pick(self) ?? S[Ctx]; return s.Cam ? s.Cam : u; }
    public static CameraEffects PickFX(CameraEffects u, object self) { if (!On) return u; var s = Pick(self) ?? S[Ctx]; return s.Cam ? s.Cam.CameraEffects : u; }
    public static GameObject PickTag(GameObject g, object self) {
        if (!On || !g || g.tag != "Player") return g; var s = Closest(self); return s.P ? s.P.gameObject : g;
    }
    public static float MinDist(Vector3 a, Vector3 b) {
        if (!On) return Vector3.Distance(a, b); float m = float.MaxValue;
        foreach (var s in Locals) { if (s.P) a = s.P.transform.position; else a = s.cpPos; a.y = b.y; m = Mathf.Min(m, Vector3.Distance(a, b)); } return m;
    }
    public static void SetTS(float v) { if (!On) Time.timeScale = v; }

    static IEnumerable<CodeInstruction> Route(IEnumerable<CodeInstruction> code, MethodBase __originalMethod) {
        bool st = __originalMethod.IsStatic; var dt = __originalMethod.DeclaringType; Func<CodeInstruction> me = () => new CodeInstruction(st ? OpCodes.Ldnull : OpCodes.Ldarg_0);
        Func<string, CodeInstruction> call = n => new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(MP), n));
        foreach (var c in code) {
            var m = c.operand as MethodInfo; var f = c.operand as FieldInfo;
            if (m != null && m.DeclaringType == typeof(Rewired.Player) && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(string) && In.Has(m.Name)) {
                var x = me(); x.labels.AddRange(c.labels); c.labels.Clear(); yield return x; yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(In), m.Name)); continue;
            }
            if (f != null && f.Name == "_PlayerData" && f.DeclaringType == typeof(GameManager)) {
                var x = me(); x.labels.AddRange(c.labels); c.labels.Clear(); yield return x;
                if (c.opcode == OpCodes.Stfld) yield return call("SetData"); else { yield return call("GM"); yield return c; } continue;
            }
            if (m != null && dt == typeof(CameraEffects) && m.Name == "set_timeScale") { c.opcode = OpCodes.Call; c.operand = AccessTools.Method(typeof(MP), "SetTS"); yield return c; continue; }
            if (m != null && dt == typeof(ObjectManager) && m.Name == "Distance" && m.DeclaringType == typeof(Vector3)) { c.operand = AccessTools.Method(typeof(MP), "MinDist"); yield return c; continue; }
            if (m != null && IsMake(m, dt)) { var x = me(); x.labels.AddRange(c.labels); c.labels.Clear(); yield return x; yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(Net), "Make")); continue; }
            if (m != null && IsBlast(m, dt)) { var x = me(); x.labels.AddRange(c.labels); c.labels.Clear(); yield return x; yield return call("Blast"); continue; }
            yield return c; if (m == null) continue; string post = PostFor(m, dt); if (post != null) { yield return me(); yield return call(post); }
        }
    }
    static bool IsMake(MethodInfo m, Type dt) { return typeof(PlayerBase).IsAssignableFrom(dt) && m.DeclaringType == typeof(UnityEngine.Object) && m.Name == "Instantiate" && m.IsGenericMethod && m.ReturnType == typeof(GameObject) && m.GetParameters().Length == 3 && m.GetParameters()[2].ParameterType == typeof(Quaternion); }
    static bool IsBlast(MethodInfo m, Type dt) { return (dt == typeof(PlayerBase) || dt == typeof(AttackBase) || dt == typeof(Bomb)) && m.DeclaringType == typeof(Physics) && m.Name == "OverlapSphere" && m.GetParameters().Length == 2; }
    static string PostFor(MethodInfo m, Type dt) {
        if (m.DeclaringType == typeof(Physics) && m.Name.StartsWith("Overlap") && m.ReturnType == typeof(Collider[]) && (typeof(PlayerBase).IsAssignableFrom(dt) || typeof(AttackBase).IsAssignableFrom(dt) || dt == typeof(Bomb) || dt == typeof(DummyRingBomb) || dt == typeof(DummyRing))) return "FilterC";
        if (m.DeclaringType == typeof(GameObject) && m.Name == "FindGameObjectsWithTag" && (typeof(PlayerBase).IsAssignableFrom(dt) || typeof(AttackBase).IsAssignableFrom(dt))) return "FilterT";
        if (m.DeclaringType == typeof(GameObject) && (m.Name == "FindGameObjectWithTag" || m.Name == "FindWithTag")) return "PickTag";
        if (m.DeclaringType == typeof(UnityEngine.Object) && m.Name == "FindObjectOfType" && m.IsGenericMethod) {
            var t = m.GetGenericArguments()[0]; return t == typeof(PlayerBase) ? "PickPB" : t == typeof(PlayerManager) ? "PickPM" : t == typeof(UI) ? "PickUI" : t == typeof(PlayerCamera) ? "PickCam" : t == typeof(CameraEffects) ? "PickFX" : null;
        }
        return null;
    }
    static readonly HashSet<string> NoRoute = new HashSet<string> { "MainMenu", "TitleScreen", "RInput", "Credits", "SplashScreens", "TGSMenu", "GoldMedalScreen", "PlayVideo", "DebugManager", "GameManager", "StageManager", "GameData", "ResultsScreen", "Settings", "TakeScreenshot" };
    static bool Wants(MethodBase m) {
        var dt = m.DeclaringType;
        foreach (var k in PatchProcessor.ReadMethodBody(m)) {
            var f = k.Value as FieldInfo; if (f != null && f.Name == "_PlayerData" && f.DeclaringType == typeof(GameManager)) return true;
            var c = k.Value as MethodInfo; if (c == null) continue;
            if (c.DeclaringType == typeof(Rewired.Player) && In.Has(c.Name)) return true;
            if (dt == typeof(CameraEffects) && c.Name == "set_timeScale") return true;
            if (dt == typeof(ObjectManager) && c.Name == "Distance") return true;
            if (PostFor(c, dt) != null || IsMake(c, dt)) return true;
        }
        return false;
    }
    public static bool EnsurePatched() {
        if (patched) return true; var sw = System.Diagnostics.Stopwatch.StartNew(); var h = new Harmony("local.p06.multiplayer"); int n = 0, bad = 0;
        var tr = new HarmonyMethod(AccessTools.Method(typeof(MP), "Route"));
        foreach (var t in typeof(PlayerBase).Assembly.GetTypes()) {
            if (t.IsNested || t.ContainsGenericParameters || NoRoute.Contains(t.Name) || (t.Namespace != null && t.Namespace.StartsWith("Rewired"))) continue;
            foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)) {
                if (m.IsAbstract || m.ContainsGenericParameters || m.GetMethodBody() == null) continue;
                try { if (Wants(m)) { h.Patch(m, transpiler: tr); n++; } } catch (Exception e) { bad++; Log.LogError("Route " + t.Name + "." + m.Name + ": " + e.Message); }
            }
        }
        foreach (var t in new[] { typeof(StagePatches), typeof(RulePatches), typeof(RidePatches), typeof(BallPatches), typeof(SlowPatches), typeof(GlowPatches), typeof(NetPatches), typeof(NetPatches.Hits), typeof(NetPatches.Flashes), typeof(NetPatches.Fx), typeof(LayoutPatches), typeof(StateGapPatches), typeof(RopePatches), typeof(GapAnimPatches) })
            try { h.PatchAll(t); } catch (Exception e) { bad++; Log.LogError(t.Name + ": " + e); }
        Log.LogInfo("Multiplayer patches: " + n + " methods routed, " + bad + " failed, " + sw.ElapsedMilliseconds + " ms"); patched = true; return bad == 0;
    }

    // ---- session ----
    public static void Begin(MPMode mode, string scene) {
        EnsurePatched(); S = Split; Mode = mode; On = true; Lives = StartLives; Emeralds = 0; StoryIndex = 0;
        LoadStage(mode == MPMode.TagStory ? Stages.Story[0] : scene);
    }
    public static void LoadStage(string scene) {
        Scene = scene; Over = false; Reset(); var g = Singleton<GameManager>.Instance;
        g._PlayerData = default(GameManager.PlayerData); g.StoredPlayerVars = null; g.LifeItemIDs.Clear();
        g.SetGameStory(scene.EndsWith("sd") ? "Shadow" : scene.EndsWith("sv") || scene.EndsWith("bz") ? "Silver" : "Sonic"); g.SetLoadingTo(scene, "");
    }
    public static void Reset() {
        Ctx = 0; ClearCache(); GoalPos = null; Time.timeScale = 1f; Run.StopAllCoroutines();
        foreach (var s in S) { s.P = null; s.Cam = null; s.Hud = null; s.Hurt = null; s.finished = s.respawning = false; s.safeUntil = s.lastHit = s.backHeld = s.frozenUntil = 0; s.slow = s.slowed = 1f; s.hits = s.falls = 0; s.cps.Clear(); s.Data = null; }
        KnucklesTrial.Active = S.Any(s => s.prefab == "knuckles"); KnucklesTrial.MetalActive = false;
    }
    public static void End() { Net.StageOver(); Reset(); S = Split; TrimReset(); LightShadows(false); On = false; Over = false; KnucklesTrial.Active = false; Singleton<GameManager>.Instance._PlayerData = default(GameManager.PlayerData); Singleton<GameManager>.Instance.CountTime = true; }
    public static void ToMenu() { End(); var g = Singleton<GameManager>.Instance; g.GameState = GameManager.State.Menu; g.StoredPlayerVars = null; g.GoToActSelect = false; SceneManager.LoadScene("MainMenu"); g.ResetTimeScaleAndSoundPitch(); }

    public static PlayerBase Spawn(Slot s, Vector3 pos, Quaternion rot) {
        Ctx = s.id; var go = (GameObject)UnityEngine.Object.Instantiate(Resources.Load("DefaultPrefabs/Player/" + s.prefab), pos, rot); var p = go.GetComponent<PlayerBase>();
        if (Net.On) Net.BindLocal(p); s.P = p; p.Camera = s.Cam; p.HUD = s.Hud; if (s.Cam) { p.StageManager = s.Cam.StageManager; s.Cam.PlayerBase = p; }
        return p;
    }
    public static void Init(Slot s) {
        Ctx = s.id; KnucklesTrial.MetalActive = s.metal && s.prefab == "sonic_new";
        try { s.P.SetPlayer(s.id, s.prefab); } finally { KnucklesTrial.MetalActive = false; }
        s.P.StartPlayer(false); s.safeUntil = Time.time + 2.5f; s.slow = s.slowed = 1f;
        foreach (var a in s.P.GetComponentsInChildren<AudioSource>(true)) a.spatialBlend = 0f; // both players hear both characters
        Hurtbox.Make(s);
    }
    public static void Finish(Slot s) {
        if (!On || Over || s.finished || Time.time < s.frozenUntil || !s.P || s.P.IsDead || s.respawning) return;
        s.finished = true; s.finishTime = Singleton<GameManager>.Instance._PlayerData.time; Log.LogInfo("P" + (s.id + 1) + " reached the goal at " + s.finishTime.ToString("0.00"));
        if (s.Hurt) s.Hurt.Hold(null); s.P.StateMachine.ChangeState(s.Hurt.gameObject, s.Hurt.StateDone); s.P.PlayerVoice.PlayGoal(); if (Net.On) { Net.LocalFinish(s); return; }
        if (Battle || S.All(x => x.finished)) Run.StartCoroutine(Run.EndStage(s)); else Run.Say(s, "GOAL! WAITING FOR PARTNER", 999f);
    }
}

public static class Stages {
    public class Item { public string scene, name; public Item(string s, string n) { scene = s; name = n; } }
    // The original's own two-player maps: seven stages, each with a Tag and a Battle layout (Layout.cs).
    public static Item[] All = {
        new Item("wvo_a_bz","WAVE OCEAN"), new Item("dtd_b_sd","DUSTY DESERT"), new Item("wap_b_sn","WHITE ACROPOLIS"), new Item("csc_b_sn","CRISIS CITY"), new Item("flc_a_sn","FLAME CORE"), new Item("kdv_a_sn","KINGDOM VALLEY"), new Item("aqa_a_sn","AQUATIC BASE") };
    // Tag Story plays them in this order, one Chaos Emerald each.
    public static readonly string[] Story = { "wvo_a_bz", "dtd_b_sd", "wap_b_sn", "csc_b_sn", "flc_a_sn", "kdv_a_sn", "aqa_a_sn" };
    public static string Name(string sc) { foreach (var i in All) if (i.scene == sc) return i.name; return sc; }
}

// A checkpoint one player reaches counts for everyone, in Tag and in Battle, like the single post in the original.
public static class Team {
    // Someone running behind the team must not pull it back to a post the others skipped.
    // Stages wind about, so distance to the goal says nothing about order: they count again once they have been at the team's post (or warped or respawned there).
    public static bool Leads(Slot s, Checkpoint c) { return !s.behind; }
    public static void Watch() { foreach (var s in MP.Locals) if (s.behind && s.P && !s.P.IsDead && Vector3.Distance(s.P.transform.position, s.cpPos) < 20f) s.behind = false; }
    public static void Put(Slot s, Checkpoint c) { s.cpPos = c.transform.position + Vector3.up * 0.25f; s.cpRot = c.transform.rotation; s.behind = false; }
    public static void Share(Slot s, Checkpoint c) { if (Net.On) { World.Checked(c); return; } foreach (var o in MP.S) if (o != s) Got(o, c); }
    public static bool Got(Slot o, Checkpoint c) {
        int id = c.GetInstanceID(); if (o.finished || o.cps.Contains(id)) return false; Put(o, c); o.behind = true; o.teamCp = id; if (!c.IsActive) { c.IsActive = true; c.IsAlreadyTriggered = true; }
        if (o.Hud) { int k = MP.Ctx; MP.Ctx = o.id; try { o.Hud.OnCheckpoint(Singleton<GameManager>.Instance._PlayerData.time); } finally { MP.Ctx = k; } } return true;
    }
}

// ---------------------------------------------------------------- input
public static class In {
    static readonly string[] Btn = { "Button A", "Button B", "Button X", "Button Y", "Left Bumper", "Right Bumper", "Left Trigger", "Right Trigger", "Start", "Back", "Left Stick Button", "Right Stick Button" };
    static readonly string[] Ax = { "Left Stick X", "Left Stick Y", "Right Stick X", "Right Stick Y", "D-Pad X", "D-Pad Y" };
    public static readonly string[] Devices = { "Keyboard (full)", "Keyboard left half", "Keyboard right half", "Controller 1", "Controller 2" };
    public static readonly Dictionary<string, float>[] Fake = { new Dictionary<string, float>(), new Dictionary<string, float>() }; public static bool UseFake;
    class Pad { public int frame = -1; public bool[] now = new bool[12], prev = new bool[12]; public float[] ax = new float[6]; }
    static readonly Pad[] pads = { new Pad(), new Pad(), new Pad(), new Pad(), new Pad(), new Pad(), new Pad() };
    static readonly KeyCode[][][] Keys = {
        new[] { new[]{KeyCode.Space}, new[]{KeyCode.X}, new[]{KeyCode.Z}, new[]{KeyCode.C}, new[]{KeyCode.Q}, new[]{KeyCode.E}, new[]{KeyCode.LeftShift}, new[]{KeyCode.RightShift}, new[]{KeyCode.Return}, new[]{KeyCode.Backspace}, new[]{KeyCode.LeftControl}, new[]{KeyCode.RightControl} },
        new[] { new[]{KeyCode.Space}, new[]{KeyCode.G}, new[]{KeyCode.F}, new[]{KeyCode.R}, new[]{KeyCode.Q}, new[]{KeyCode.E}, new[]{KeyCode.LeftControl}, new[]{KeyCode.LeftShift}, new[]{KeyCode.Escape}, new[]{KeyCode.Tab}, new[]{KeyCode.Z}, new[]{KeyCode.X} },
        new[] { new[]{KeyCode.RightShift,KeyCode.Keypad0}, new[]{KeyCode.Period,KeyCode.Keypad2}, new[]{KeyCode.Slash,KeyCode.Keypad1}, new[]{KeyCode.Comma,KeyCode.Keypad3}, new[]{KeyCode.LeftBracket,KeyCode.Keypad4}, new[]{KeyCode.RightBracket,KeyCode.Keypad6}, new[]{KeyCode.Backslash,KeyCode.Keypad7}, new[]{KeyCode.RightControl,KeyCode.Keypad5}, new[]{KeyCode.Return,KeyCode.KeypadEnter}, new[]{KeyCode.Backspace}, new[]{KeyCode.O}, new[]{KeyCode.P} } };
    static readonly KeyCode[][] AxKeys = { // -X +X -Y +Y for left stick, right stick, d-pad
        new[]{KeyCode.LeftArrow,KeyCode.RightArrow,KeyCode.DownArrow,KeyCode.UpArrow, KeyCode.A,KeyCode.D,KeyCode.S,KeyCode.W, KeyCode.V,KeyCode.N,KeyCode.B,KeyCode.G},
        new[]{KeyCode.A,KeyCode.D,KeyCode.S,KeyCode.W, KeyCode.None,KeyCode.None,KeyCode.None,KeyCode.None, KeyCode.Alpha1,KeyCode.Alpha3,KeyCode.Alpha4,KeyCode.Alpha2},
        new[]{KeyCode.LeftArrow,KeyCode.RightArrow,KeyCode.DownArrow,KeyCode.UpArrow, KeyCode.None,KeyCode.None,KeyCode.None,KeyCode.None, KeyCode.J,KeyCode.L,KeyCode.K,KeyCode.I} };
    public static int PadCount { get { return Rewired.ReInput.isReady ? Rewired.ReInput.controllers.joystickCount : 0; } }
    public static void Defaults() { int n = PadCount; MP.S[0].device = n >= 1 ? 3 : 1; MP.S[1].device = n >= 2 ? 4 : n == 1 ? 0 : 2; }
    public static bool Has(string n) { return n == "GetButton" || n == "GetButtonDown" || n == "GetButtonUp" || n == "GetAxis"; }

    static float Tb(Rewired.IControllerTemplateButton b) { return b != null && b.value ? 1 : 0; }
    static void Read(int dev, Pad p) {
        if (p.frame == Time.frameCount) return; p.frame = Time.frameCount; var t = p.prev; p.prev = p.now; p.now = t;
        if (dev >= 5) { var fk = Fake[dev - 5]; float v; for (int i = 0; i < 12; i++) p.now[i] = fk.TryGetValue(Btn[i], out v) && v > 0.5f; for (int i = 0; i < 6; i++) p.ax[i] = fk.TryGetValue(Ax[i], out v) ? v : 0f; return; }
        if (dev < 3) {
            for (int i = 0; i < 12; i++) { bool b = false; foreach (var k in Keys[dev][i]) b |= Input.GetKey(k); p.now[i] = b; }
            var a = AxKeys[dev]; for (int i = 0; i < 6; i++) p.ax[i] = (a[i * 2 + 1] != KeyCode.None && Input.GetKey(a[i * 2 + 1]) ? 1 : 0) - (a[i * 2] != KeyCode.None && Input.GetKey(a[i * 2]) ? 1 : 0);
            float m = Mathf.Sqrt(p.ax[0] * p.ax[0] + p.ax[1] * p.ax[1]); if (m > 1f) { p.ax[0] /= m; p.ax[1] /= m; } return;
        }
        for (int i = 0; i < 12; i++) p.now[i] = false; for (int i = 0; i < 6; i++) p.ax[i] = 0f;
        int j = dev - 3; if (j >= PadCount) return; var g = Rewired.ReInput.controllers.Joysticks[j].GetTemplate<Rewired.IGamepadTemplate>(); if (g == null) return;
        var bs = new[] { Tb(g.actionBottomRow1), Tb(g.actionBottomRow2), Tb(g.actionTopRow1), Tb(g.actionTopRow2), Tb(g.leftBumper), Tb(g.rightBumper), g.leftTrigger.value, g.rightTrigger.value, Tb(g.start), Tb(g.back), Tb(g.leftStick.press), Tb(g.rightStick.press) };
        for (int i = 0; i < 12; i++) p.now[i] = bs[i] > 0.35f;
        p.ax[0] = Dead(g.leftStick.horizontal.value); p.ax[1] = Dead(g.leftStick.vertical.value); p.ax[2] = Dead(g.rightStick.horizontal.value); p.ax[3] = Dead(g.rightStick.vertical.value);
        p.ax[4] = Tb(g.dPad.right) - Tb(g.dPad.left); p.ax[5] = Tb(g.dPad.up) - Tb(g.dPad.down);
    }
    static float Dead(float v) { return Mathf.Abs(v) < 0.15f ? 0f : v; }
    static Pad P(int slot) { int d = UseFake ? 5 + slot : MP.S[slot].device; Read(d, pads[d]); return pads[d]; }
    static bool Blocked(int slot) {
        if (Net.On && slot > 0) return true;
        if (MP.Over || Time.time < MP.GoTime || Time.time < MP.S[slot].frozenUntil) return true; if (Singleton<GameManager>.Instance.GameState != GameManager.State.Paused) return false;
        var h = MP.S[slot].Hud; return !h || !h.IsPaused;
    }
    static bool B(int slot, string n, int kind) {
        if (Blocked(slot)) return false; var p = P(slot); int i = Array.IndexOf(Btn, n); if (i < 0) { i = Array.IndexOf(Ax, n); return i >= 0 && kind == 0 && p.ax[i] > 0.5f; }
        return kind == 0 ? p.now[i] : kind == 1 ? p.now[i] && !p.prev[i] : !p.now[i] && p.prev[i];
    }
    static bool Own(int slot) { return Net.On && slot == 0 && !UseFake; } // online: the game's normal controls, including any you remapped
    public static bool GetButton(Rewired.Player r, string n, object self) { if (!MP.On) return r.GetButton(n); int s = MP.Owner(self); return Own(s) ? !Blocked(s) && r.GetButton(n) : B(s, n, 0); }
    public static bool GetButtonDown(Rewired.Player r, string n, object self) { if (!MP.On) return r.GetButtonDown(n); int s = MP.Owner(self); return Own(s) ? !Blocked(s) && r.GetButtonDown(n) : B(s, n, 1); }
    public static bool GetButtonUp(Rewired.Player r, string n, object self) { if (!MP.On) return r.GetButtonUp(n); int s = MP.Owner(self); return Own(s) ? !Blocked(s) && r.GetButtonUp(n) : B(s, n, 2); }
    public static float GetAxis(Rewired.Player r, string n, object self) {
        if (!MP.On) return r.GetAxis(n); int s = MP.Owner(self); if (Blocked(s)) return 0f; if (Own(s)) return r.GetAxis(n); int i = Array.IndexOf(Ax, n); return i < 0 ? 0f : P(s).ax[i];
    }
    public static bool Raw(int slot, string n) { if (Own(slot)) return Singleton<RInput>.Instance.P.GetButton(n); return P(slot).now[Array.IndexOf(Btn, n)]; }
    public static bool RawDown(int slot, string n) { if (Own(slot)) return Singleton<RInput>.Instance.P.GetButtonDown(n); var p = P(slot); int i = Array.IndexOf(Btn, n); return p.now[i] && !p.prev[i]; }
}

// ---------------------------------------------------------------- stage set-up
static class StagePatches {
    [HarmonyPatch(typeof(StageManager), "Awake"), HarmonyPrefix, HarmonyPriority(Priority.First)]
    static bool Awake(StageManager __instance) {
        if (!MP.On) return true; var sm = __instance; Application.targetFrameRate = 60; MP.ClearCache(); Layout.Apply();
        var b = sm.BGMPlayer = sm.gameObject.AddComponent<AudioSource>(); b.clip = Singleton<Settings>.Instance.settings.E3XBLAMusic == 1 && sm.E3StageBGM ? sm.E3StageBGM : sm.StageBGM;
        b.outputAudioMixerGroup = Singleton<AudioManager>.Instance.MainMixer.FindMatchingGroups("Music")[0]; b.bypassReverbZones = true; b.playOnAwake = true; b.loop = true; b.dopplerLevel = 0; b.Play();
        sm.PlayerStarts = UnityEngine.Object.FindObjectsOfType<PlayerStart>(); var ps = sm.PlayerStarts.First(x => !x.Amigo);
        var real = Singleton<GameManager>.Instance; real._PlayerData = default(GameManager.PlayerData);
        MP.S[0].Data = real; for (int i = 1; i < MP.S.Length; i++) MP.S[i].Data = (GameManager)System.Runtime.Serialization.FormatterServices.GetUninitializedObject(typeof(GameManager)); // only holds the other players' rings and score
        if (Net.On) World.Build();
        if (!Net.On) MP.LightShadows(true); MP.Run.BuildScreen(); bool e3 = Singleton<Settings>.Instance.settings.DisplayType != 0;
        for (int i = 0; i < MP.Locals.Length; i++) {
            var s = MP.S[i]; MP.Ctx = i; var pos = Side(ps.transform, Net.On ? (Net.Me - 2) * 0.35f : i == 0 ? -0.6f : 0.6f); var rot = ps.transform.rotation; s.cpPos = pos; s.cpRot = rot; s.behind = false; s.teamCp = 0;
            s.Hud = ((GameObject)UnityEngine.Object.Instantiate(Resources.Load("DefaultPrefabs/UI/" + (e3 ? "UI_E3" : "UI_Retail")), Vector3.zero, Quaternion.identity)).GetComponent<UI>(); s.Hud.StageManager = sm;
            if (!Net.On) MP.Run.Dock(s); else if (MP.Battle && s.Hud.RetailLivesElement) s.Hud.RetailLivesElement.gameObject.SetActive(false); if (sm._Stage != StageManager.Stage.other) s.Hud.OpenCollectibles("Medal_Silver", 10);
            var p = MP.Spawn(s, pos, rot);
            s.Cam = ((GameObject)UnityEngine.Object.Instantiate(Resources.Load("DefaultPrefabs/Game/Camera"), pos - p.transform.forward * 7f, rot)).GetComponent<PlayerCamera>();
            s.Cam.StageManager = sm; s.Cam.PlayerBase = p; p.Camera = s.Cam; p.HUD = s.Hud; p.StageManager = sm;
            // Graphics settings only reach the first camera they find, so apply them to one camera at a time.
            if (i == 1) MP.S[0].Cam.gameObject.SetActive(false); Settings.SetLocalSettings(); if (i == 1) MP.S[0].Cam.gameObject.SetActive(true);
            s.Cam.Distance = s.Cam.CameraDistace(); MP.Init(s); if (!Net.On) MP.Run.SetupCamera(s);
        }
        if (Net.On) Net.BuildPuppets(ps.transform, sm);
        real.OnStageStart(true, false, false); real._PlayerData = default(GameManager.PlayerData);
        MP.Run.StageBegin(); return false;
    }
    public static Vector3 Side(Transform t, float x) {
        Vector3 o = t.position, w = o + t.right * x; RaycastHit h; int mask = LayerMask.GetMask("Default", "DefaultObject", "PlayerCollision", "PlayerCollisionObject");
        if (Physics.Linecast(o + Vector3.up * 0.5f, w + Vector3.up * 0.5f, mask)) return o;
        return Physics.Raycast(w + Vector3.up, Vector3.down, out h, 4f, mask) ? w : o;
    }
    // A spawned or swapped character keeps its own player's camera and HUD.
    [HarmonyPatch(typeof(PlayerBase), "SetPlayer"), HarmonyPrefix]
    static void SetPlayer(PlayerBase __instance) {
        if (!MP.On) return; var s = MP.Of(__instance) ?? MP.S[MP.Ctx]; s.P = __instance; if (s.Cam) { __instance.Camera = s.Cam; __instance.StageManager = s.Cam.StageManager; } if (s.Hud) __instance.HUD = s.Hud;
    }
    [HarmonyPatch(typeof(ObjectBase), "GetPlayer", new[] { typeof(Collider) }), HarmonyPostfix] static void Ctx1(PlayerBase __result) { var s = MP.On ? MP.Of(__result) : null; if (s != null) MP.Ctx = s.id; }
    [HarmonyPatch(typeof(ObjectBase), "GetPlayer", new[] { typeof(Transform) }), HarmonyPostfix] static void Ctx2(PlayerBase __result) { var s = MP.On ? MP.Of(__result) : null; if (s != null) MP.Ctx = s.id; }
    [HarmonyPatch(typeof(UI), "Update"), HarmonyPrefix] static void HudWho(UI __instance) { if (MP.On && __instance.PM && __instance.PM.Base && __instance.StageManager) __instance.StageManager.SetPlayer(__instance.PM.Base.PlayerPrefab.ToString()); }
    [HarmonyPatch(typeof(AmigoSwitch), "Start"), HarmonyPrefix] static bool NoPartner(AmigoSwitch __instance) { if (!MP.On) return true; UnityEngine.Object.Destroy(__instance.gameObject); return false; }
    [HarmonyPatch(typeof(AmigoCollision), "OnTriggerEnter"), HarmonyPrefix]
    static bool NoChaser(AmigoCollision __instance, Collider collider) {
        if (!MP.On) return true; if (!collider.GetComponent<PlayerBase>() || __instance.Triggered) return false; __instance.Triggered = true;
        if (__instance.ActivateObjects != null) foreach (var o in __instance.ActivateObjects) if (o) o.SetActive(true);
        if (__instance.DisableObjects != null) foreach (var o in __instance.DisableObjects) if (o) o.SetActive(false); return false;
    }
    [HarmonyPatch(typeof(CutsceneArea), "OnTriggerEnter"), HarmonyPrefix, HarmonyPriority(Priority.First)] static bool NoScene(CutsceneArea __instance) { if (MP.On) __instance.Activated = true; return !MP.On; } // marked as used, or the Knuckles mod keeps swapping Knuckles for its stand-in
}

// ---------------------------------------------------------------- rules
static class RulePatches {
    [HarmonyPatch(typeof(UI), "StartMessageBox"), HarmonyPrefix] static bool NoTalk(ref float __result) { if (!MP.On) return true; __result = 0f; return false; } // story chatter is about the solo story
    static IEnumerator Nothing() { yield break; }
    [HarmonyPatch(typeof(PlayerBase), "RestartStage"), HarmonyPrefix] static bool Restart(ref IEnumerator __result) { if (!MP.On) return true; __result = Nothing(); return false; }
    [HarmonyPatch(typeof(PlayerBase), "OnGoal"), HarmonyPrefix] static bool Goal(PlayerBase __instance) { if (!MP.On) return true; var s = MP.Of(__instance); if (s != null) MP.Finish(s); return false; }
    [HarmonyPatch(typeof(GoalRing), "OnTriggerEnter"), HarmonyPrefix]
    static bool Ring(Collider collider) { if (!MP.On) return true; var s = MP.Of(collider.GetComponent<PlayerBase>()); if (s != null) MP.Finish(s); return false; }
    [HarmonyPatch(typeof(EventBox), "OnTriggerEnter"), HarmonyPrefix]
    static bool ExitBox(EventBox __instance, Collider __0) { // section exits work for each player, not just the first one through
        if (!MP.On || __instance.OnIntersect == null || !MPRunner.Exit.IsMatch(__instance.OnIntersect)) return true; var s = __0 ? MP.Of(__0.GetComponent<PlayerBase>()) : null; if (s != null) MP.Finish(s); return false;
    }
    [HarmonyPatch(typeof(Game), "Result"), HarmonyPrefix] static bool Result() { if (!MP.On) return true; MP.Finish(MP.S[MP.Ctx]); return false; }
    [HarmonyPatch(typeof(Game), "ChangeArea"), HarmonyPrefix] static bool Area() { if (!MP.On) return true; MP.Finish(MP.S[MP.Ctx]); return false; }
    [HarmonyPatch(typeof(GameManager), "OnPlayerDeath"), HarmonyPrefix] static bool Death() { return !MP.On; }
    [HarmonyPatch(typeof(GameManager), "OnStageRestart"), HarmonyPrefix] static bool Again() { if (!MP.On) return true; if (Net.On) { Net.PauseRestart(); return false; } if (!MP.Battle && --MP.Lives < 0) MP.ToMenu(); else MP.LoadStage(MP.Scene); return false; }
    [HarmonyPatch(typeof(GameManager), "Exit"), HarmonyPrefix] static bool Exit() { if (!MP.On) return true; if (Net.On) Net.Quit(); else MP.ToMenu(); return false; }
    [HarmonyPatch(typeof(GameManager), "GetLifeCount"), HarmonyPrefix] static bool Lives(ref int __result) { if (!MP.On) return true; __result = Mathf.Max(0, MP.Lives); return false; }
    [HarmonyPatch(typeof(GameData), "SaveGameData"), HarmonyPrefix] static bool NoSave() { return !MP.On; } // two-player games never touch the save
    [HarmonyPatch(typeof(PlayerBase), "AddLife"), HarmonyPrefix]
    static bool OneUp(PlayerBase __instance) {
        if (!MP.On) return true; if (MP.Battle) return false; if (Net.On) { if (MP.Of(__instance) != MP.S[0]) return false; Net.OneUp(); } else MP.Lives++;
        Singleton<AudioManager>.Instance.PlayClip(__instance.OneUPSounds[Singleton<Settings>.Instance.settings.E3XBLAMusic], 1.25f); __instance.HUD.LifeAnimator.SetTrigger("On Play"); return false;
    }
    [HarmonyPatch(typeof(Checkpoint), "OnTriggerEnter"), HarmonyPrefix]
    static bool Check(Checkpoint __instance, Collider collider, out bool __state) {
        __state = false; if (!MP.On) return true; var s = MP.Of(collider.GetComponent<PlayerBase>()); if (s == null || s.P.IsDead) return false; MP.Ctx = s.id;
        int cid = __instance.GetInstanceID(); if (!s.cps.Add(cid)) return false; if (s.teamCp == cid) { s.behind = false; return false; } if (!Team.Leads(s, __instance)) return !__instance.IsActive; Team.Put(s, __instance); Team.Share(s, __instance);
        if (!__instance.IsActive) return true; s.Hud.OnCheckpoint(Singleton<GameManager>.Instance._PlayerData.time); __instance.Audio.PlayOneShot(__instance.Sound, __instance.Audio.volume); return false;
    }
    [HarmonyPatch(typeof(PlayerBase), "CanSetHomingTarget"), HarmonyPrefix]
    static bool Lock(PlayerBase __instance, GameObject Target, ref bool __result) {
        if (!MP.On || !Target) return true; var h = Target.GetComponentInParent<Hurtbox>(); if (!h) return true;
        __result = h.slot.P != __instance && h.Targetable && STHEngine.ExtensionMethods.C_LockOn_Homing.Inside(__instance.transform, Target.transform.position)
            && !Physics.Linecast(__instance.transform.position, Target.transform.position, STHEngine.ExtensionMethods.HomingBlock_Mask); return false;
    }
    // Shots: never burst on their own thrower, and enemy fire must reach the player instead of the hurtbox.
    static bool Mine(Component shot, Collider c, Transform thrower) { if (!MP.On || !c) return false; var h = c.GetComponent<Hurtbox>(); if (h && Net.On && thrower && MP.Of(thrower) != MP.S[0]) return true; return h && (!thrower || MP.Of(thrower) == null || MP.Of(thrower) == h.slot); }
    [HarmonyPatch(typeof(DummyRingBomb), "OnTriggerEnter"), HarmonyPrefix] static bool Shot1(DummyRingBomb __instance, Collider __0) { return !Mine(__instance, __0, __instance.Player); }
    [HarmonyPatch(typeof(KnifeSlash), "OnTriggerEnter"), HarmonyPrefix] static bool Shot2(KnifeSlash __instance, Collider __0) { return !Mine(__instance, __0, __instance.Player); }
    [HarmonyPatch(typeof(Missile), "OnTriggerEnter"), HarmonyPrefix] static bool Shot3(Missile __instance, Collider __0) { return !Mine(__instance, __0, null); }
    [HarmonyPatch(typeof(DarkShot), "OnTriggerEnter"), HarmonyPrefix] static bool Shot4(DarkShot __instance, Collider __0) { return !Mine(__instance, __0, null); }
    [HarmonyPatch(typeof(Forearm), "OnTriggerEnter"), HarmonyPrefix] static bool Shot5(Forearm __instance, Collider __0) { return !Mine(__instance, __0, null); }
    [HarmonyPatch(typeof(BossBomb), "OnTriggerEnter"), HarmonyPrefix] static bool Shot6(BossBomb __instance, Collider __0) { return !Mine(__instance, __0, null); }
    [HarmonyPatch(typeof(FireDevil), "OnTriggerEnter"), HarmonyPrefix] static bool Shot7(FireDevil __instance, Collider __0) { return !Mine(__instance, __0, null); }
    [HarmonyPatch(typeof(DummyRing), "OnTriggerEnter"), HarmonyPrefix]
    static bool Shot8(DummyRing __instance, Collider __0) { // Tails' fake rings stun a rival who touches them
        var h = MP.On && __0 ? __0.GetComponent<Hurtbox>() : null; if (!h) return true; var a = MP.Of(__instance.Player); if (a == null || (Net.On && a.id > 0) || a == h.slot || __instance.Destroyed || Time.time - __instance.Timer < 0.3f) return false; Pvp.Stun(a, h.slot, true); __instance.DestroyRing(); return false;
    }
    // Shadow asks an "Enemy" target for its health when he homes in; an opponent has rings instead.
    [HarmonyPatch(typeof(Shadow), "StateHomingStart"), HarmonyPrefix] static void NoHealth0() { Layers("EnemyTrigger"); }
    [HarmonyPatch(typeof(Shadow), "StateHomingStart"), HarmonyFinalizer] static void NoHealth1() { Layers("Enemy"); }
    static void Layers(string n) { if (MP.On) foreach (var s in MP.S) if (s.Hurt && s.Hurt.Lock) s.Hurt.Lock.layer = LayerMask.NameToLayer(n); }
    // Silver's close-range pushes skip trigger colliders, so check the opponent by distance.
    static IEnumerable<Slot> Reach(Silver si) { var me = MP.On && MP.Battle ? MP.Of(si) : null; if (me == null || (Net.On && me.id > 0)) yield break; foreach (var v in MP.S) if (v != me && v.Hurt && v.P) yield return v; }
    [HarmonyPatch(typeof(Silver), "DoPsychoThrow"), HarmonyPrefix]
    static void Smash(Silver __instance, Vector3 Position, float Radius, bool CapsuleRadius) {
        if (__instance.PickedObjects.Count > 0) return; var me = MP.On ? MP.Of(__instance) : null; foreach (var v in Reach(__instance)) { var q = v.Hurt.transform.position; var f = __instance.transform.forward;
        float t = CapsuleRadius ? Mathf.Clamp(Vector3.Dot(q - Position, f), 0f, 1.5f) : 0f; if (Vector3.Distance(q, Position + f * t) > Radius + v.Hurt.Size) continue;
        if (__instance.ThrowForce >= STHLua.Silver_Lua.c_psychosmash_power || __instance.IsAwakened) Pvp.Hit(me, v, f * 14f, 5); else Pvp.Stun(me, v, true); }
    }
    [HarmonyPatch(typeof(Silver), "DoPsychoShock"), HarmonyPrefix]
    static void Shock(Silver __instance, Vector3 Position, float Radius, bool Awaken) {
        var me = MP.On ? MP.Of(__instance) : null; foreach (var v in Reach(__instance)) { if (Vector3.Distance(v.Hurt.transform.position, Position) > Radius + v.Hurt.Size) continue;
        if (Awaken) Pvp.Hit(me, v, Vector3.zero, 5); else Pvp.Stun(me, v, true); }
    }
    // Silver can also lift his opponent; the game's own throw code then does the rest.
    [HarmonyPatch(typeof(Silver), "DoPsychokinesis"), HarmonyPostfix]
    static void Grab(Silver __instance, string RadiusType) {
        if (!MP.On || !MP.Battle || !__instance.ManipulateObjects || __instance.HUD.ActionDisplay <= 0) return; var s = MP.Of(__instance); if (s == null || (Net.On && s.id > 0)) return; foreach (var x in MP.S) if (x != s) GrabOne(__instance, s, x.Hurt, RadiusType); }
    static void GrabOne(Silver __instance, Slot s, Hurtbox v, string RadiusType) {
        if (!v || __instance.HUD.ActionDisplay <= 0 || __instance.PickedObjects.Contains(v.gameObject)) return;
        var d = v.transform.position - (__instance.transform.position + __instance.transform.up * 0.25f); bool all = RadiusType == "GrabAll";
        if (all ? d.magnitude > 7.5f : !(Vector3.Dot(d, __instance.transform.forward) > 0f && Vector3.Dot(d, __instance.transform.forward) < 8.25f && Vector3.Cross(d, __instance.transform.forward).magnitude < 1.75f)) return;
        if (!Pvp.CanGrab(s, v.slot)) return;
        __instance.HUD.DrainActionGauge(STHLua.Silver_Lua.c_psi_gauge_catch_one, false, false); __instance.PickedObjects.Add(v.gameObject);
        var pt = new GameObject("PickedObjectPoint" + __instance.PickedObjectPoints.Count); pt.transform.position = __instance.transform.position + __instance.transform.up * 1.6f + __instance.transform.forward * 1.2f; pt.transform.rotation = __instance.transform.rotation; pt.transform.SetParent(__instance.transform);
        __instance.PickedObjectPoints.Add(pt); v.Hold(pt.transform);
    }
}

// Stage objects put the player in a state by name. Most characters have no entry for chain jumps, ropes, poles, wind and so on: the game then threw an error,
// lost the player's movement and left them flying off in a straight line. Keep the name beside the character instead (the Knuckles mod does the same for him).
static class StateGapPatches {
    static readonly Dictionary<int, string> virt = new Dictionary<int, string>(); static readonly Dictionary<Type, FieldInfo> fld = new Dictionary<Type, FieldInfo>(); static readonly HashSet<string> told = new HashSet<string>();
    public static readonly Type[] Who = typeof(PlayerBase).Assembly.GetTypes().Where(t => t.IsSubclassOf(typeof(PlayerBase)) && t != typeof(Knuckles) && AccessTools.Inner(t, "State") != null && Enum.IsDefined(AccessTools.Inner(t, "State"), "Cutscene") && AccessTools.DeclaredMethod(t, "SetState") != null && AccessTools.DeclaredMethod(t, "GetState") != null).ToArray();
    static IEnumerable<MethodBase> TargetMethods() { foreach (var t in Who) yield return AccessTools.DeclaredMethod(t, "SetState"); }
    [HarmonyPatch, HarmonyPrefix] static bool Set(PlayerBase __instance, string __0, MethodBase __originalMethod) {
        var t = __originalMethod.DeclaringType; var st = AccessTools.Inner(t, "State"); int id = __instance.GetInstanceID(); if (Enum.IsDefined(st, __0)) { if (virt.Count > 0) virt.Remove(id); return true; }
        FieldInfo f; if (!fld.TryGetValue(t, out f)) fld[t] = f = AccessTools.DeclaredField(t, "PlayerState"); virt[id] = __0; f.SetValue(__instance, Enum.Parse(st, "Cutscene")); if (told.Add(t.Name + __0)) MP.Log.LogInfo(t.Name + " has no state '" + __0 + "': filled in"); return false;
    }
    public static string Name(PlayerBase p, string s) { string v; return s == "Cutscene" && virt.TryGetValue(p.GetInstanceID(), out v) ? v : s; }
}
static class GapAnimPatches {
    static IEnumerable<MethodBase> TargetMethods() { foreach (var t in StateGapPatches.Who) yield return AccessTools.DeclaredMethod(t, "GetState"); }
    [HarmonyPatch, HarmonyPostfix] static void Get(PlayerBase __instance, ref string __result) { if (__result == "Cutscene") __result = StateGapPatches.Name(__instance, __result); }
}
// Ropes and poles only take Sonic and Shadow; with friends, anyone may grab them. A move the character has no animation for gets the closest one it has.
static class RopePatches {
    static bool any; static readonly Dictionary<string, bool> has = new Dictionary<string, bool>();
    [HarmonyPatch(typeof(Rope), "OnTriggerEnter"), HarmonyPrefix, HarmonyPriority(Priority.Last)] static void In1() { any = MP.On; } [HarmonyPatch(typeof(Rope), "OnTriggerEnter"), HarmonyFinalizer] static void Out1() { any = false; }
    [HarmonyPatch(typeof(Pole), "OnTriggerEnter"), HarmonyPrefix, HarmonyPriority(Priority.Last)] static void In2() { any = MP.On; } [HarmonyPatch(typeof(Pole), "OnTriggerEnter"), HarmonyFinalizer] static void Out2() { any = false; }
    [HarmonyPatch(typeof(PlayerBase), "GetPrefab"), HarmonyPostfix] static void Is(string __0, ref bool __result) { if (any && __0 == "sonic_new") __result = true; }
    static bool Has(PlayerBase p, string trig) { string k = p.GetType().Name + "|" + trig; bool b; if (has.TryGetValue(k, out b)) return b; foreach (var q in p.Animator.parameters) if (q.name == trig) b = true; has[k] = b; if (!b) MP.Log.LogInfo(p.GetType().Name + " has no animation '" + trig + "': using a substitute"); return b; }
    [HarmonyPatch(typeof(PlayerBase), "PlayAnimation"), HarmonyPrefix] static void Anim(PlayerBase __instance, ref string __0, ref string __1) {
        if (!MP.On || __instance is Knuckles || !__instance.Animator || Has(__instance, __1)) return; if (__1 == "On Rope" && Has(__instance, "On Crouch")) { __0 = "Crouch"; __1 = "On Crouch"; } else if (Has(__instance, "On Spring")) { __0 = "Spring Jump"; __1 = "On Spring"; }
    }
}

// Stage objects remember one rider at a time, so player 2 rides a private copy.
public class TwinTag : MonoBehaviour { static readonly FieldInfo PS = AccessTools.Field(typeof(StateMachine), "playerState"); public Component Orig; public Renderer[] R; public MonoBehaviour[] Mine; void LateUpdate() { bool use = false; var p = MP.S[1].P; if (p && p.StateMachine) { var dl = PS.GetValue(p.StateMachine) as Delegate; var t = dl == null ? null : dl.Target as MonoBehaviour; use = t && Array.IndexOf(Mine, t) >= 0; } foreach (var r in R) if (r) r.enabled = use; } }
public static class RidePatches {
    static readonly Dictionary<int, TwinTag> twins = new Dictionary<int, TwinTag>(); static readonly Dictionary<int, float> last = new Dictionary<int, float>(); public static int Made;
    public static readonly Type[] Types = { typeof(Bungee), typeof(ChainJump), typeof(Common_DashRing), typeof(Common_RainbowRing), typeof(DashPanel), typeof(Eagle), typeof(JumpBoard), typeof(JumpPanel), typeof(Lotus), typeof(Orca), typeof(Pole), typeof(Rope), typeof(Spring), typeof(Tarzan), typeof(UpDownReel), typeof(Widespring), typeof(WindCollisionBox) };
    static IEnumerable<MethodBase> TargetMethods() { foreach (var t in Types) yield return AccessTools.DeclaredMethod(t, "OnTriggerEnter"); }
    [HarmonyPatch, HarmonyPrefix]
    static bool Enter(MonoBehaviour __instance, Collider __0) {
        if (!MP.On || !__0) return true; var s = MP.Of(__0.GetComponent<PlayerBase>()); if (s == null) return true; MP.Ctx = s.id; if (s.finished) return false;
        if (s.id == 0 || __instance.GetComponentInParent<TwinTag>()) return true;
        int id = __instance.GetInstanceID(); float t; if (last.TryGetValue(id, out t) && Time.time - t < 0.12f) return false; last[id] = Time.time;
        MP.Run.StartCoroutine(Ride(__instance, __0, s)); return false;
    }
    static IEnumerator Ride(MonoBehaviour o, Collider c, Slot s) {
        TwinTag tw; if (!twins.TryGetValue(o.GetInstanceID(), out tw) || !tw) {
            var riders = o.GetComponentsInChildren<PlayerBase>(true); var par = riders.Select(r => r.transform.parent).ToArray(); foreach (var r in riders) r.transform.SetParent(null, true); // never copy a player
            var g = UnityEngine.Object.Instantiate(o.gameObject, o.transform.position, o.transform.rotation); g.transform.localScale = o.transform.lossyScale; g.name = o.name + " (P2)";
            for (int i = 0; i < riders.Length; i++) riders[i].transform.SetParent(par[i], true);
            foreach (var x in g.GetComponentsInChildren<Collider>(true)) x.enabled = false;
            foreach (var x in g.GetComponentsInChildren<Transform>(true)) if (x.tag == "HomingTarget" || x.tag == "RailHomingTarget") x.tag = "Untagged";
            tw = g.AddComponent<TwinTag>(); tw.Orig = o; tw.R = g.GetComponentsInChildren<Renderer>(true).Where(r => r.enabled && !(r is ParticleSystemRenderer) && !(r is TrailRenderer)).ToArray(); tw.Mine = g.GetComponentsInChildren<MonoBehaviour>(true); twins[o.GetInstanceID()] = tw; Made++;
            yield return new WaitForFixedUpdate();
        }
        if (!tw || !c || !s.P || s.P.IsDead || s.finished) yield break; var m = (MonoBehaviour)tw.GetComponent(o.GetType()); MP.Ctx = s.id;
        try { AccessTools.DeclaredMethod(o.GetType(), "OnTriggerEnter").Invoke(m, new object[] { c }); } catch (Exception e) { MP.Log.LogError("Ride " + o.name + ": " + (e.InnerException ?? e)); }
    }
}

// Aquatic Base's rolling balls are physics objects: whoever goes second gets a fresh ball at the start point.
static class BallPatches {
    static readonly Dictionary<int, GameObject> spare = new Dictionary<int, GameObject>(); public static int Count { get { return spare.Count; } }
    public static void Prepare() {
        spare.Clear(); var sc = SceneManager.GetActiveScene(); foreach (var b in Resources.FindObjectsOfTypeAll<Aqa_Balancer>().Where(x => x.gameObject.scene == sc).ToArray()) {
            var g = UnityEngine.Object.Instantiate(b.gameObject, b.transform.position, b.transform.rotation); g.transform.localScale = b.transform.lossyScale; g.SetActive(false); g.name = b.name + " (spare)"; spare[b.GetInstanceID()] = g; }
    }
    [HarmonyPatch(typeof(Aqa_Balancer), "OnTriggerEnter"), HarmonyPrefix]
    static bool Mount(Aqa_Balancer __instance, Collider __0) {
        if (!MP.On || !__0) return true; var s = MP.Of(__0.GetComponent<PlayerBase>()); if (s == null) return true; if (s.finished || (__instance.PM && __instance.PM.Base != s.P && __instance.PM.Base.GetState() == "Balancer")) return false;
        MP.Ctx = s.id; GameObject g; if (spare.TryGetValue(__instance.GetInstanceID(), out g)) { spare.Remove(__instance.GetInstanceID()); if (g) MP.Run.StartCoroutine(Later(g, __instance.transform)); } return true;
    }
    static IEnumerator Later(GameObject g, Transform first) { float t = Time.time; while (g && first && (Time.time - t < 1.5f || Vector3.Distance(g.transform.position, first.position) < 4f)) yield return new WaitForSeconds(0.25f); if (g) g.SetActive(true); }
}

// Sonic's Red Gem: in Battle it halves only the opponent's speed (powered-up opponents shake it off).
static class SlowPatches {
    static IEnumerable<MethodBase> TargetMethods() { foreach (var t in new[] { typeof(SonicNew), typeof(Shadow), typeof(Silver), typeof(Tails), typeof(Amy), typeof(Knuckles), typeof(Blaze), typeof(Rouge), typeof(Omega), typeof(MetalSonic) }) { var m = AccessTools.DeclaredMethod(t, "FixedUpdate"); if (m != null) yield return m; } }
    [HarmonyPatch, HarmonyPrefix]
    static bool Pre(PlayerBase __instance) {
        if (!MP.On) return true; var s = MP.Of(__instance); if (s == null || (s.slow >= 1f && s.slowed >= 1f)) return true;
        if (s.slow < 1f && (s.skip++ & 1) == 1) return false; if (s.slowed < 1f) { __instance._Rigidbody.velocity /= s.slowed; s.slowed = 1f; } return true;
    }
    [HarmonyPatch, HarmonyPostfix]
    static void Post(PlayerBase __instance, bool __runOriginal) { if (!MP.On || !__runOriginal) return; var s = MP.Of(__instance); if (s == null || s.slow >= 1f) return; __instance._Rigidbody.velocity *= s.slow; s.slowed = s.slow; }
}

// The glow pass keeps one shared texture; each half of the screen needs its own.
static class GlowPatches {
    [HarmonyPatch(typeof(GlowPrePass), "OnRenderImage"), HarmonyPrefix] static void A(GlowPrePass __instance) { var s = Who(__instance); if (s != null) GlowPrePass.Blurred = s.Blur; }
    [HarmonyPatch(typeof(GlowComposite), "OnRenderImage"), HarmonyPrefix] static void B(GlowComposite __instance) { var s = Who(__instance); if (s != null) { Shader.SetGlobalTexture("_GlowPrePassTex", s.Pre); Shader.SetGlobalTexture("_GlowBlurredTex", s.Blur); } }
    // The glow pass redraws the whole stage. While nothing glows it only takes a sample a few times a second; once a sample shows glow it runs every frame.
    [HarmonyPatch(typeof(GlowPrePass), "OnRenderImage"), HarmonyPostfix] static void Sample(GlowPrePass __instance) {
        var s = Who(__instance); if (s == null || s.GlowBusy || !SystemInfo.supportsAsyncGPUReadback) return; if (s.GlowOn && Time.frameCount % 10 != 0) return;
        if (!s.Tiny) { s.Tiny = new RenderTexture(256, 128, 0, RenderTextureFormat.ARGBHalf); s.Tiny.useMipMap = true; s.Tiny.autoGenerateMips = true; }
        var act = RenderTexture.active; Graphics.Blit(s.Blur, s.Tiny); RenderTexture.active = act; s.GlowBusy = true;
        UnityEngine.Rendering.AsyncGPUReadback.Request(s.Tiny, 3, TextureFormat.RGBAFloat, q => {
            s.GlowBusy = false; if (q.hasError) { s.GlowOn = true; return; } float m = 0; var d = q.GetData<Color>(); for (int i = 0; i < d.Length; i++) m = Mathf.Max(m, Mathf.Max(d[i].r, Mathf.Max(d[i].g, d[i].b)));
            s.GlowMax = m; s.GlowOn = m > 0.0005f; });
    }
    public static void Gate(Slot s) { if (!s.GlowCam || !SystemInfo.supportsAsyncGPUReadback) return; s.GlowCam.enabled = s.GlowOn || Time.frameCount % 16 == s.id * 8; }
    static Slot Who(Component c) { if (!MP.On) return null; var s = MP.S[MP.Owner(c)]; return s.Blur ? s : null; }
}

// ---------------------------------------------------------------- player against player
public class Hurtbox : MonoBehaviour {
    public static int Layer = 15; public Slot slot; public GameObject Lock; public float freeUntil; public Collider Col { get { return col; } } public float Size { get { return col.radius; } } SphereCollider col; Transform held; float heldUntil; int mash; bool thrown;
    public bool Targetable { get { return slot.P && !slot.P.IsDead && !slot.finished && Time.time > slot.safeUntil; } } public bool Held { get { return held; } }
    public static void Make(Slot s) {
        if (s.Hurt) Destroy(s.Hurt.gameObject); var g = new GameObject("P" + (s.id + 1) + "Hurtbox"); g.layer = Layer = LayerMask.NameToLayer("EnemyTrigger");
        var rb = g.AddComponent<Rigidbody>(); rb.isKinematic = true; rb.useGravity = false; var h = g.AddComponent<Hurtbox>(); h.slot = s; h.col = g.AddComponent<SphereCollider>(); h.col.isTrigger = true; h.col.radius = s.prefab == "omega" ? 0.8f : 0.5f;
        if (MP.Battle) { h.Lock = new GameObject("P" + (s.id + 1) + "Lock"); h.Lock.transform.SetParent(g.transform, false); h.Lock.tag = "HomingTarget"; h.Lock.layer = LayerMask.NameToLayer("Enemy"); } else h.col.enabled = false; s.Hurt = h; h.Follow();
    }
    void Follow() { if (slot.P) { transform.position = slot.P.transform.position + slot.P.transform.up * (slot.prefab == "omega" ? 0.6f : 0.25f); } }
    void FixedUpdate() { Follow(); } void Update() { Follow(); if (Net.On && slot.id > 0) { if (held && Time.time > heldUntil) Released(); return; } if (held && In.RawDown(slot.id, "Button A")) mash++; }
    static Slot Foe(Slot s) { return Net.On ? (s.id > 0 ? MP.S[0] : MP.Near(s.P ? s.P.transform.position : Vector3.zero)) : MP.S[1 - s.id]; }
    void OnHit(HitInfo h) { if (h == null || !h.player) return; var a = MP.Of(h.player); if (a != null && a != slot && !(Net.On && a.id > 0)) Pvp.Hit(a, slot, h.force, h.damage); }
    bool Deaf { get { return Net.On && slot.id == 0; } }
    void OnFlash() { if (!Deaf) Pvp.Stun(Foe(slot), slot, false); }
    void FullStun() { if (!Deaf) Pvp.Stun(Foe(slot), slot, true); }
    void OnPsychoShock(Transform t) { if (!Deaf) Pvp.Stun(Foe(slot), slot, true); }
    public int holder = -1; // online: who is holding this PC's player
    // Caught by Silver
    public void Hold(Transform at) {
        if (Net.On && slot.id > 0) { if (at) { held = at; heldUntil = Time.time + 4f; Net.SendPvp(slot, Net.PV.Hold, Vector3.zero, 0, false); } else held = null; return; }
        if (!at) { if (held) Drop(); return; } held = at; mash = 0; heldUntil = Time.time + 2.5f; slot.P.transform.SetParent(null); slot.P.StateMachine.ChangeState(gameObject, StateHeld); MP.Run.Say(slot, "MASH JUMP TO BREAK FREE!", 2.5f); Pvp.Note("grab", slot);
    }
    void StateHeldStart() { slot.P._Rigidbody.isKinematic = false; }
    void StateHeld() {
        var p = slot.P; p.SetState("Hurt"); p.LockControls = true; p.CurSpeed = 0f; p.PlayAnimation("Hurt", "On Hurt"); p.GeneralMeshRotation = Quaternion.LookRotation(p.ForwardMeshRotation, p.UpMeshRotation);
        if (!held || Time.time > heldUntil || mash >= 8) { Drop(); return; }
        p._Rigidbody.velocity = Vector3.ClampMagnitude((held.position - p.transform.position) * 12f, 40f);
    }
    void StateHeldEnd() { }
    void Drop() {
        held = null; mash = 0; slot.bannerUntil = 0; freeUntil = Time.time + 2f; if (Net.On) { Net.Freed(holder); holder = -1; } else LetGo(MP.S[1 - slot.id].P as Silver);
        if (slot.P && !slot.P.IsDead && !slot.finished) { slot.P.LockControls = false; slot.P.SetMachineState("StateAir"); }
    }
    public void Released() { held = null; freeUntil = Time.time + 2f; LetGo(MP.S[0].P as Silver); } // online: the caught player broke free
    void LetGo(Silver si) {
        if (si && !thrown) { int i = si.PickedObjects.IndexOf(gameObject); if (i >= 0) { si.PickedObjects.RemoveAt(i); if (i < si.PickedObjectPoints.Count) { Destroy(si.PickedObjectPoints[i]); si.PickedObjectPoints.RemoveAt(i); } } }
    }
    void PsychoThrowSetup(List<GameObject> l) { }
    void OnReleasePsycho() { if (Net.On && slot.id > 0) { if (held) Net.SendPvp(slot, Net.PV.Release, Vector3.zero, 0, false); held = null; freeUntil = Time.time + 2f; return; } thrown = true; if (held) Drop(); thrown = false; }
    void OnPsychoThrow(HitInfo h) { if (Net.On && slot.id > 0) { if (held) Net.SendPvp(slot, Net.PV.Throw, h.force, 10, false); held = null; freeUntil = Time.time + 2f; return; } thrown = true; bool was = held; if (held) Drop(); thrown = false; var a = h.player ? MP.Of(h.player) : null; if (was && a != null) { slot.lastHit = 0; Pvp.Hit(a, slot, h.force, 10); } }
    // Standing still at the goal
    public void StateDone() { var p = slot.P; p.SetState("Result"); p.LockControls = true; p.CurSpeed = 0f; p._Rigidbody.velocity = Vector3.zero; p.GeneralMeshRotation = Quaternion.LookRotation(p.transform.forward, p.transform.up); }
    void StateDoneStart() { slot.P.PlayAnimation("GoalPose Start", "On Results"); } void StateDoneEnd() { }
}

public static class Pvp {
    public static readonly List<string> History = new List<string>();
    public static void Note(string what, Slot v) { History.Add(what + ">P" + (v.id + 1)); if (History.Count > 200) History.RemoveAt(0); }
    // 3: Super Sonic / Uninhibited Shadow. 1: Chaos Boost / ESP Awakening. 0: normal.
    public static int Tier(PlayerBase p) {
        var so = p as SonicNew; if (so) return so.IsSuper ? 3 : 0; var sd = p as Shadow; if (sd) return sd.IsFullPower ? 3 : sd.IsChaosBoost ? 1 : 0; var sv = p as Silver; return sv && sv.IsAwakened ? 1 : 0;
    }
    static bool Fair(Slot a, Slot v) { return MP.On && MP.Battle && !MP.Over && a.P && v.P && !v.finished && !a.finished && !v.P.IsDead && !v.respawning && Time.time > v.safeUntil; }
    public static void Knock(Slot s, Vector3 dir, float speed) {
        if (Net.On && s.id > 0) { Net.SendPvp(s, Net.PV.Knock, dir, speed, false); return; }
        dir.y = 0; if (dir.sqrMagnitude < 0.01f) dir = -s.P.transform.forward; dir.Normalize(); var p = s.P; if (p.GetState() == "Vehicle" || p.GetState() == "Grinding") return;
        p.transform.SetParent(null); if (p.GetState() != "Hurt") p.SetMachineState("StateAir"); if (p.IsGrounded() == false || p.GetState() != "Hurt") { p.CurSpeed = 0f; p._Rigidbody.velocity = dir * speed + Vector3.up * 5f; } else { p.transform.rotation = Quaternion.LookRotation(-dir); }
    }
    public static bool CanGrab(Slot a, Slot v) { return Fair(a, v) && Tier(v.P) < 3 && !v.P.HasInvincibility && !v.Hurt.Held && Time.time > v.Hurt.freeUntil && v.P.AttackLevel() < 1 && v.P.GetState() != "Vehicle" && (Net.On && v.id > 0 || Time.time > v.P.ImmunityTime) && !v.P.IsInvulnerable(2); }
    public static void Hit(Slot a, Slot v, Vector3 force, int damage) {
        if (!Fair(a, v) || Time.time - v.lastHit < 0.3f || v.P.HasInvincibility) return; if (Net.On && v.id > 0) { if (a.id == 0) { v.lastHit = Time.time; Net.SendPvp(v, Net.PV.Hit, force, damage, false); } return; } // the player who was hit works out the result
        Vector3 away = v.P.transform.position - a.P.transform.position; bool melee = away.magnitude < 3f; int ta = Tier(a.P), tv = Tier(v.P); v.lastHit = Time.time;
        if (tv == 3 && ta < 3) { if (melee) Knock(a, -away, 12f); Note("repelled", a); return; }
        if (tv == 3) { if (melee) { Knock(a, -away, 12f); Knock(v, away, 12f); a.lastHit = Time.time; } Note("clash", v); return; } // two ultimate forms cancel out
        var sv = v.P as Silver; if (!melee && sv && (sv.IsAwakened || sv.GetState() == "PsychoSmash")) { Note("deflect", v); Stun(v, a, false); return; } // shots bounce back at the shooter
        if (melee && ta <= tv) { int pa = Mathf.Max(0, a.P.AttackLevel()), pv = v.P.AttackLevel(); // equal attacks clash, stronger beats weaker
            if (pv >= 0 && pv >= pa && damage < 5) { Knock(a, -away, 10f); a.lastHit = Time.time; if (pv == pa) { Knock(v, away, 10f); Note("clash", v); } else Note("beaten", a); return; } }
        if (tv > ta && damage < 5) { // a boosted form spends its power instead of rings
            if (v.P is Shadow && v.Hud.ActionDisplay > 30f) { v.Hud.DrainActionGauge(30f, false, false); Note("armor", v); return; }
            if (sv && v.Hud.ESPMaturityDisplay > 20f) { v.Hud.ESPMaturityDisplay -= 20f; Note("armor", v); return; } }
        var so = v.P as SonicNew; bool thunder = so && so.UsingYellowGem; float imm = v.P.ImmunityTime; int before = v.rings;
        MP.Ctx = v.id; v.P.OnHurtEnter(2); if (v.P.ImmunityTime == imm && !v.P.IsDead) { Note("guarded", v); return; }
        if (thunder && melee) { Note("shocked", a); Stun(v, a, false); }
        if (Net.On) Net.HitDone(a, v.P.IsDead); else a.hits++; Note((thunder ? "thunderguard" : v.P.IsDead ? "ko" : "hit") + "(" + before + "->" + v.rings + ")", v); if (!v.P.IsDead && !thunder) Knock(v, force.sqrMagnitude > 1f && !melee ? force : away, Mathf.Clamp(force.magnitude, 6f, 18f));
        if (v.P.IsDead) MP.Run.Say(v, "KNOCKED OUT", 1.8f);
    }
    // Psychic and Chaos flashes stun without costing rings.
    public static void Stun(Slot a, Slot v, bool full) {
        if (!Fair(a, v) || Tier(v.P) >= 1 || v.P.HasInvincibility || Time.time - v.lastHit < 0.3f || (!(Net.On && v.id > 0) && (Time.time < v.P.ImmunityTime || v.P.IsInvulnerable(2)))) return; v.lastHit = Time.time; if (Net.On && v.id > 0) { Net.SendPvp(v, Net.PV.Stun, Vector3.zero, 0, full); return; } Note("stun", v);
        if (v.P.HasShield && !full) { v.P.RemoveShield(); v.P.ImmunityTime = Time.time + 0.5f; return; }
        if (v.P.IsGrounded()) v.P.SetMachineState("StateHurt"); else Knock(v, v.P.transform.position - a.P.transform.position, 5f);
    }
}

// ---------------------------------------------------------------- running a match
public class MPRunner : MonoBehaviour {
    public static Font Fnt; public Canvas Root; Text center, sub; Image divider; readonly List<Transform> sky = new List<Transform>(), bars = new List<Transform>(); float nextScan; bool waitKey; Action<bool> onKey;
    void OnEnable() { Camera.onPreCull += PreCull; }
    static Text Txt(Transform par, int size, TextAnchor al, Color c) {
        var g = new GameObject("Text"); g.transform.SetParent(par, false); var t = g.AddComponent<Text>(); t.font = Fnt ? Fnt : Resources.GetBuiltinResource<Font>("Arial.ttf"); t.fontSize = size; t.alignment = al; t.color = c; t.horizontalOverflow = HorizontalWrapMode.Overflow; t.verticalOverflow = VerticalWrapMode.Overflow; t.raycastTarget = false;
        var o = g.AddComponent<Outline>(); o.effectColor = new Color(0, 0, 0, 0.9f); o.effectDistance = new Vector2(2, -2); Fill(t.rectTransform); return t;
    }
    static void Fill(RectTransform r) { r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one; r.offsetMin = r.offsetMax = Vector2.zero; }
    public static Text MakeText(Transform p, int s, TextAnchor a, Color c) { return Txt(p, s, a, c); }
    public static Canvas MakeCanvas(string n, int order) { var g = new GameObject(n); var c = g.AddComponent<Canvas>(); c.renderMode = RenderMode.ScreenSpaceOverlay; c.sortingOrder = order; var sc = g.AddComponent<CanvasScaler>(); sc.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize; sc.referenceResolution = new Vector2(1280, 720); sc.matchWidthOrHeight = 1f; return c; }
    public void BuildScreen() {
        Root = MakeCanvas("MP Screen", 0); Root.pixelPerfect = false; bool side = MP.SideBySide;
        for (int i = 0; i < MP.Locals.Length; i++) {
            var s = MP.S[i]; var g = new GameObject("P" + (i + 1)); g.transform.SetParent(Root.transform, false); s.Panel = g.AddComponent<RectTransform>(); Fill(s.Panel); g.AddComponent<RectMask2D>();
            if (Net.On) { } else if (side) { s.Panel.anchorMin = new Vector2(i * 0.5f, 0); s.Panel.anchorMax = new Vector2(0.5f + i * 0.5f, 1); } else { s.Panel.anchorMin = new Vector2(0, i == 0 ? 0.5f : 0); s.Panel.anchorMax = new Vector2(1, i == 0 ? 1 : 0.5f); }
        }
        var top = MakeCanvas("MP Top", 50); top.transform.SetParent(Root.transform.parent, false);
        for (int i = 0; i < MP.Locals.Length; i++) {
            var s = MP.S[i]; var g = new GameObject("P" + (i + 1)); g.transform.SetParent(top.transform, false); var r = g.AddComponent<RectTransform>(); Fill(r); r.anchorMin = s.Panel.anchorMin; r.anchorMax = s.Panel.anchorMax;
            var f = new GameObject("Fade"); f.transform.SetParent(g.transform, false); s.Fade = f.AddComponent<Image>(); s.Fade.color = Color.clear; s.Fade.raycastTarget = false; Fill(s.Fade.rectTransform);
            s.Banner = Txt(g.transform, 34, TextAnchor.MiddleCenter, Color.white); s.Banner.text = ""; s.Info = Txt(g.transform, 20, TextAnchor.UpperRight, i == 0 ? new Color(0.55f, 0.8f, 1f) : new Color(1f, 0.65f, 0.45f)); s.Info.rectTransform.offsetMax = new Vector2(-24, -14); s.Info.text = "";
        }
        if (Net.On) Net.BuildHud(top.transform); var d = new GameObject("Divider"); d.SetActive(!Net.On); d.transform.SetParent(top.transform, false); divider = d.AddComponent<Image>(); divider.color = Color.black; divider.raycastTarget = false; var dr = divider.rectTransform;
        if (side) { dr.anchorMin = new Vector2(0.5f, 0); dr.anchorMax = new Vector2(0.5f, 1); dr.sizeDelta = new Vector2(4, 0); } else { dr.anchorMin = new Vector2(0, 0.5f); dr.anchorMax = new Vector2(1, 0.5f); dr.sizeDelta = new Vector2(0, 4); }
        center = Txt(top.transform, 64, TextAnchor.MiddleCenter, Color.white); sub = Txt(top.transform, 26, TextAnchor.MiddleCenter, Color.white); sub.rectTransform.offsetMax = new Vector2(0, -120); sub.rectTransform.offsetMin = new Vector2(0, -120); center.text = sub.text = "";
    }
    public void Dock(Slot s) { // shrink the HUD into its player's half
        var h = s.Hud; var sc = h.GetComponent<CanvasScaler>(); if (sc) DestroyImmediate(sc); h.transform.SetParent(s.Panel, false); var r = (RectTransform)h.transform; float k = MP.SideBySide ? 0.5f : 0.6f; var full = new Vector2(720f * Screen.width / Screen.height, 720f); if (MP.SideBySide) full.x *= 0.5f; else full.y *= 0.5f;
        r.anchorMin = r.anchorMax = r.pivot = new Vector2(0.5f, 0.5f); r.sizeDelta = full / k; r.localScale = Vector3.one * k; r.anchoredPosition = Vector2.zero; if (MP.Battle && h.RetailLivesElement) h.RetailLivesElement.gameObject.SetActive(false);
    }
    public void SetupCamera(Slot s) {
        int i = s.id; var rect = MP.SideBySide ? new Rect(i * 0.5f, 0, 0.5f, 1) : new Rect(0, i == 0 ? 0.5f : 0f, 1, 0.5f); s.Cams = s.Cam.GetComponentsInChildren<Camera>(true); float asp = rect.width * Screen.width / (rect.height * Screen.height);
        foreach (var c in s.Cams) { c.depth += i * 10; if (!c.targetTexture) c.rect = rect; else c.aspect = asp; }
        var pre = s.Cam.GetComponentInChildren<GlowPrePass>(true); if (pre) { int w = Mathf.Max(1, (int)(rect.width * Screen.width)), h = Mathf.Max(1, (int)(rect.height * Screen.height)); s.Pre = new RenderTexture(w, h, 24); s.Blur = new RenderTexture(w >> 1, h >> 1, 0); var c = pre.GetComponent<Camera>(); s.GlowCam = c; s.GlowOn = true; s.GlowBusy = false; c.targetTexture = s.Pre; c.rect = new Rect(0, 0, 1, 1); c.aspect = asp; }
        if (i == 1) foreach (var a in s.Cam.GetComponentsInChildren<AudioListener>(true)) a.enabled = false;
        // each camera only sees its own screen effects (vignette, low-health tint...)
        var main = s.Cam.Camera; var lay = main.GetComponent<PostProcessLayer>(); if (lay) { int mine = i == 0 ? 6 : 7; var vols = main.GetComponents<PostProcessVolume>(); var on = vols.Select(v => v.enabled).ToArray(); foreach (var v in vols) v.enabled = false; main.gameObject.layer = mine; for (int k = 0; k < vols.Length; k++) vols[k].enabled = on[k]; lay.volumeLayer = (lay.volumeLayer & ~(1 << 6) & ~(1 << 7)) | (1 << mine); }
        var mb = s.Cam.GetComponentInChildren<UnityStandardAssets.ImageEffects.LegacyMotionBlur>(true); if (mb) mb.enabled = false;
    }
    void PreCull(Camera c) {
        if (!MP.On) return; Slot s = null; foreach (var x in MP.S) if (x.Cams != null && Array.IndexOf(x.Cams, c) >= 0) s = x; if (s == null || !s.Cam) return; var p = s.Cam.Camera.transform.position; var f = -s.Cam.Camera.transform.forward;
        foreach (var t in sky) if (t) t.position = new Vector3(p.x, t.position.y, p.z); foreach (var t in bars) if (t) t.forward = f;
    }
    public void Say(Slot s, string t, float secs) { if (s.Banner) { s.Banner.text = t; s.bannerUntil = Time.unscaledTime + secs; } }
    public void StageBegin() { BallPatches.Prepare(); nextScan = 0; waitKey = false; MP.GoTime = float.MaxValue; Singleton<GameManager>.Instance.CountTime = false; if (!Net.On) StartCoroutine(Intro()); else StartCoroutine(NetIntro()); }
    // ---- online ----
    IEnumerator NetIntro() {
        var s = MP.S[0]; s.Fade.color = Color.black; for (float t = 0; t < 0.4f; t += Time.deltaTime) yield return null; FindGoal(); Time.timeScale = 0f; Net.StageLoaded(); center.text = ""; sub.text = "WAITING FOR THE OTHER PLAYERS...";
        while (!Net.GoSignal) yield return null;
        for (float t = 0; t < 0.4f; t += Time.unscaledDeltaTime) { s.Fade.color = new Color(0, 0, 0, 1 - t * 2.5f); yield return null; } s.Fade.color = Color.clear;
        sub.text = MP.Battle ? "REACH THE GOAL FIRST!" : (MP.Mode == MPMode.TagStory ? "STAGE " + (MP.StoryIndex + 1) + " OF 7:  " : "") + "EVERYONE HAS TO REACH THE GOAL!";
        for (int i = 3; i > 0; i--) { center.text = i.ToString(); yield return new WaitForSecondsRealtime(0.8f); }
        center.text = "GO!"; Time.timeScale = 1f; sub.text = ""; MP.GoTime = Time.time; Singleton<GameManager>.Instance.CountTime = true; s.safeUntil = Time.time + 2f; yield return new WaitForSeconds(0.8f); if (!MP.Over) center.text = "";
    }
    void NetUpdate() {
        var gm = Singleton<GameManager>.Instance; var s = MP.S[0]; if (!s.Hud || !Root) return; bool paused = gm.GameState == GameManager.State.Paused, started = Time.time >= MP.GoTime;
        if (s.Banner.text != "" && Time.unscaledTime > s.bannerUntil) s.Banner.text = ""; Net.HudUpdate(MP.GoalPos.HasValue ? Left(s) : 0f); if (!started) return;
        bool red = false, slowMe = false; foreach (var x in MP.S) { var so = x.P as SonicNew; if (so && so.UsingRedGem && !x.P.IsDead) { red = true; if (x != s) slowMe = true; } }
        if (!MP.Over) { float ts = !MP.Battle && red ? 0.5f : 1f; if (Time.timeScale != ts) Time.timeScale = Time.timeScale == 0f ? ts : Mathf.MoveTowards(Time.timeScale, ts, Time.unscaledDeltaTime * 3f); } // the match keeps running while someone has the pause menu open
        if (!s.P) return; if (s.frozenUntil > 0 && Time.time > s.frozenUntil) { s.frozenUntil = 0; if (Left(s) < 3f) MP.Finish(s); }
        if (s.P.IsDead && !s.respawning && !s.finished) StartCoroutine(Respawn(s, true));
        float want = MP.Battle && slowMe && !MP.Over && Pvp.Tier(s.P) == 0 && !s.P.HasInvincibility ? 0.5f : 1f; if (s.slow != want) { s.slow = want; if (want < 1f) Pvp.Note("slow", s); if (s.P.Animator) s.P.Animator.speed = want; }
        bool can = !paused && !MP.Over && !s.finished && !s.respawning && !s.P.IsDead;
        if (can && In.Raw(0, "Back")) { if (s.backHeld >= 0) { s.backHeld += Time.deltaTime; if (s.backHeld > 0.6f) Say(s, (MP.Battle ? "LET GO: LAST CHECKPOINT" : "LET GO: WARP TO A TEAMMATE") + "\nKEEP HOLDING: SKIP AHEAD", 0.2f); if (s.backHeld > 3f) { s.backHeld = -1f; SkipAhead(s); } } }
        else { if (can && s.backHeld > 0.6f) Rescue(s); s.backHeld = 0; }
    }
    public void NetRespawn() { StartCoroutine(Respawn(MP.S[0], false)); }
    public void Big(string a, string b) { if (center) { center.text = a; sub.text = b; } }
    public void AskHost(string a, string b, Action<bool> f) { Ask(a, b, f); }
    public void StopPlay() { Shut(); }
    public float LeftNow { get { return MP.GoalPos.HasValue ? Left(MP.S[0]) : 0f; } }
    IEnumerator Intro() {
        foreach (var s in MP.S) s.Fade.color = Color.black; for (float t = 0; t < 0.25f; t += Time.deltaTime) yield return null; FindGoal(); Time.timeScale = 0f; // everyone waits for GO, even in stages that open with an automatic run
       
        for (float t = 0; t < 0.5f; t += Time.unscaledDeltaTime) { foreach (var s in MP.S) s.Fade.color = new Color(0, 0, 0, 1 - t * 2); yield return null; } foreach (var s in MP.S) s.Fade.color = Color.clear;
        sub.text = MP.Battle ? "REACH THE GOAL FIRST!" : (MP.Mode == MPMode.TagStory ? "STAGE " + (MP.StoryIndex + 1) + " OF 7:  " : "") + "GET BOTH PLAYERS TO THE GOAL!";
        for (int i = 3; i > 0; i--) { center.text = i.ToString(); yield return new WaitForSecondsRealtime(0.8f); }
        center.text = "GO!"; Time.timeScale = 1f; sub.text = ""; MP.GoTime = Time.time; Singleton<GameManager>.Instance.CountTime = true; foreach (var s in MP.S) s.safeUntil = Time.time + 2f; yield return new WaitForSeconds(0.8f); center.text = "";
    }
    public static readonly System.Text.RegularExpressions.Regex Exit = new System.Text.RegularExpressions.Regex("^(goto_[a-z]|[A-F]\\d?to[A-F]\\d?)$");
    void FindGoal() {
        var sc = SceneManager.GetActiveScene(); var g = Resources.FindObjectsOfTypeAll<GoalRing>().FirstOrDefault(x => x.gameObject.scene == sc); if (g) { MP.GoalPos = g.transform.position; return; }
        var e = Resources.FindObjectsOfTypeAll<EventBox>().FirstOrDefault(x => x.gameObject.scene == sc && x.OnIntersect != null && Exit.IsMatch(x.OnIntersect)); if (!e) { MP.Log.LogWarning("No goal found in " + sc.name); return; }
        MP.GoalPos = e.transform.position; var m = new GameObject("MP Goal Marker"); m.transform.position = e.transform.position; var l = m.AddComponent<LineRenderer>(); l.positionCount = 2; l.SetPosition(0, e.transform.position + Vector3.down * 3); l.SetPosition(1, e.transform.position + Vector3.up * 60); l.startWidth = l.endWidth = 1.5f; l.material = new Material(Shader.Find("Sprites/Default")); l.startColor = new Color(1, 0.85f, 0.2f, 0.7f); l.endColor = new Color(1, 0.85f, 0.2f, 0f);
    }
    static float Left(Slot s) { return s.finished ? 0 : MP.GoalPos.HasValue && s.P ? Vector3.Distance(s.P.transform.position, MP.GoalPos.Value) : 0; }
    void Update() { MP.AutoTrim(MP.On && !MP.Over && MP.GoTime > 0 && Time.time > MP.GoTime && Time.timeScale > 0);
        if (waitKey) { for (int i = 0; i < MP.Locals.Length; i++) { if (In.RawDown(i, "Button A") || In.RawDown(i, "Start")) { waitKey = false; onKey(true); return; } if (In.RawDown(i, "Button B")) { waitKey = false; onKey(false); return; } } }
        if (Net.On) { NetUpdate(); return; }
        if (!MP.On || !MP.S[0].Hud || !MP.S[1].Hud || !Root) return; var gm = Singleton<GameManager>.Instance; MP.S[1].Data._PlayerData.time = gm._PlayerData.time;
        if (Time.time > nextScan) { nextScan = Time.time + 2f; sky.Clear(); bars.Clear(); foreach (var x in FindObjectsOfType<SkyboxModel>()) sky.Add(x.transform); foreach (var x in FindObjectsOfType<GaugeController>()) bars.Add(x.transform); }
        bool play = gm.GameState == GameManager.State.Playing; bool red = false;
        foreach (var s in MP.S) {
            if (s.Banner.text != "" && Time.unscaledTime > s.bannerUntil) s.Banner.text = "";
            var o = MP.S[1 - s.id]; if (MP.GoalPos.HasValue && !MP.Over) { float a = Left(s), b = Left(o); s.Info.text = "P" + (s.id + 1) + (MP.Battle ? (a <= b ? "  1ST" : "  2ND") : "") + "   GOAL " + a.ToString("0") + "m"; } else if (MP.Over) s.Info.text = "";
            if (s.P && play && s.frozenUntil > 0 && Time.time > s.frozenUntil) { s.frozenUntil = 0; if (Left(s) < 3f) MP.Finish(s); }
            if (!s.P) continue; if (s.P.IsDead && !s.respawning && !s.finished) StartCoroutine(Respawn(s, true)); if (!play) continue;
            var so = s.P as SonicNew; bool r = so && so.UsingRedGem && !s.P.IsDead; red |= r; float want = MP.Battle && r && o.P && Pvp.Tier(o.P) == 0 && !o.P.HasInvincibility && Time.time > MP.GoTime ? 0.5f : 1f;
            if (o.slow != want) { o.slow = want; if (want < 1f) Pvp.Note("slow", o); if (o.P && o.P.Animator) o.P.Animator.speed = want; }
            bool can = !s.finished && !s.respawning && !s.P.IsDead && Time.time > MP.GoTime;
            if (can && In.Raw(s.id, "Back")) { if (s.backHeld >= 0) { s.backHeld += Time.deltaTime; if (s.backHeld > 0.6f) Say(s, (MP.Battle ? "LET GO: LAST CHECKPOINT" : "LET GO: WARP TO PARTNER") + "\nKEEP HOLDING: SKIP AHEAD", 0.2f); if (s.backHeld > 3f) { s.backHeld = -1f; SkipAhead(s); } } }
            else { if (can && s.backHeld > 0.6f) Rescue(s); s.backHeld = 0; }
        }
        if (play && !MP.Over && Time.time >= MP.GoTime) { float ts = !MP.Battle && red ? 0.5f : 1f; if (Time.timeScale != ts) Time.timeScale = Mathf.MoveTowards(Time.timeScale, ts, Time.unscaledDeltaTime * 3f); }
    }
    void LateUpdate() { if (MP.On) Team.Watch(); if (MP.On) foreach (var s in MP.S) GlowPatches.Gate(s); if (MP.On) foreach (var s in MP.S) if (s.slow < 1f && s.P && s.P.Animator) s.P.Animator.speed = s.slow; }
    static Slot Mate(Slot s) { return MP.S.Where(x => x != s && x.P && !x.P.IsDead && !x.finished && !x.respawning && x.P.IsGrounded()).OrderBy(x => Vector3.Distance(x.P.transform.position, MP.GoalPos ?? Vector3.zero)).FirstOrDefault(); }
    void Rescue(Slot s) { // hold Back: Tag warps to the partner, Battle returns to the last checkpoint
        var o = Net.On ? Mate(s) : MP.S[1 - s.id]; if (!MP.Battle && o != null && o.P && !o.P.IsDead && !o.finished && o.P.IsGrounded()) { s.P.transform.SetParent(null); s.P.SetMachineState("StateAir"); s.P._Rigidbody.velocity = Vector3.zero; s.P.CurSpeed = 0; s.P.transform.position = o.P.transform.position + Vector3.up * 0.4f; s.P.transform.rotation = o.P.transform.rotation; s.Cam.Invoke("CameraReset", 0.01f); s.safeUntil = Time.time + 1.5f; s.behind = false; }
        else StartCoroutine(Respawn(s, false));
    }
    void SkipAhead(Slot s) { // for spots built for a character neither player picked; costs time in Battle
        if (s.behind) { MP.Log.LogInfo("P" + (s.id + 1) + " skipped ahead to the team checkpoint"); StartCoroutine(Respawn(s, false)); return; }
        var pos = s.P.transform.position; var sc = SceneManager.GetActiveScene(); float d0 = Left(s); var all = Resources.FindObjectsOfTypeAll<Checkpoint>().Where(x => x.gameObject.scene == sc && !s.cps.Contains(x.GetInstanceID()) && !x.GetComponentInParent<TwinTag>());
        var c = all.OrderBy(x => Vector3.Distance(x.transform.position, pos)).FirstOrDefault(); if (c) { s.cps.Add(c.GetInstanceID()); Team.Put(s, c); Team.Share(s, c); }
        else if (MP.GoalPos.HasValue) { s.cpPos = MP.GoalPos.Value + Vector3.up * 0.3f; }
        MP.Log.LogInfo("P" + (s.id + 1) + " skipped ahead to " + (c ? c.name : "the goal")); if (MP.Battle) { s.frozenUntil = Time.time + 8f; Say(s, "SKIP PENALTY: 8 SECONDS", 8f); } StartCoroutine(Respawn(s, false));
    }
    IEnumerator Respawn(Slot s, bool died) {
        s.respawning = true; if (s.Hurt) s.Hurt.Hold(null); if (died) { s.falls++; yield return new WaitForSeconds(1.3f); }
        for (float t = 0; t < 0.35f; t += Time.deltaTime) { s.Fade.color = new Color(0, 0, 0, t / 0.35f); yield return null; } s.Fade.color = Color.black;
        if (died && !MP.Battle && Net.On) { Net.Died(); if (MP.Over) yield break; }
        if (died && !MP.Battle && !Net.On && --MP.Lives < 0) { MP.Lives = 0; yield return GameOver(); yield break; }
        var old = s.P; var si = old as Silver; if (si) si.PickedObjects.Clear(); foreach (var ch in old.GetComponentsInChildren<Hurtbox>(true)) ch.transform.SetParent(null); old.gameObject.SetActive(false); Destroy(old.gameObject);
        s.Data._PlayerData.rings = 0; s.Data._PlayerData.maxCollectedRings = 0; MP.ClearCache(); s.behind = false; var p = MP.Spawn(s, s.cpPos, s.cpRot); MP.Init(s);
        foreach (var e in Resources.FindObjectsOfTypeAll<EnemyBase>()) if (e.gameObject.scene.IsValid() && (!e.Target || e.Target == old.gameObject)) e.Target = MP.Near(e.transform.position).P.gameObject; // enemies chasing the old body pick a new target
        s.Cam.UncancelableEvent = false; s.Cam.CanCancelCinematic = true; s.Cam.StateMachine.ChangeState(s.Cam.StateNormal); s.Cam.CameraState = PlayerCamera.State.Normal; s.Cam.Invoke("CameraReset", 0.02f); p.ImmunityTime = Time.time + 3f; s.safeUntil = Time.time + 3f; s.respawning = false;
        yield return new WaitForSeconds(0.1f); for (float t = 0; t < 0.3f; t += Time.deltaTime) { s.Fade.color = new Color(0, 0, 0, 1 - t / 0.3f); yield return null; } s.Fade.color = Color.clear;
    }
    void Ask(string big, string small, Action<bool> f) { center.text = big; sub.text = small; onKey = f; waitKey = true; }
    void Shut() { MP.Over = true; Time.timeScale = 1f; Singleton<GameManager>.Instance.CountTime = false; foreach (var s in MP.S) { if (s.Banner) s.Banner.text = ""; s.slow = 1f; if (s.P && s.P.Animator) s.P.Animator.speed = 1f; } }
    IEnumerator GameOver() { Shut(); MP.Log.LogInfo("Game over"); yield return new WaitForSeconds(0.5f); string sc = MP.Scene; var md = MP.Mode; Ask("GAME OVER", "A: try again      B: menu", ok => { if (ok) MP.Begin(md, sc); else MP.ToMenu(); }); }
    public IEnumerator EndStage(Slot w) {
        Shut(); foreach (var g in FindObjectsOfType<GoalRing>()) if (!g.IsTriggered) g.ActivateGoal(); var bgm = w.Cam.StageManager.BGMPlayer; for (float t = 0; t < 1f; t += Time.deltaTime) { if (bgm) bgm.volume = 1 - t; yield return null; }
        if (MP.Battle) { MP.Log.LogInfo("Winner P" + (w.id + 1)); Ask("PLAYER " + (w.id + 1) + " WINS!", Game.FormatTime(w.finishTime) + "     Hits  P1 " + MP.S[0].hits + " - " + MP.S[1].hits + " P2\nA: rematch      B: menu", ok => { if (ok) MP.LoadStage(MP.Scene); else MP.ToMenu(); }); yield break; }
        MP.Emeralds++; if (MP.Mode == MPMode.TagTrial) { Ask("STAGE CLEAR!", Game.FormatTime(w.finishTime) + "\nA: play again      B: menu", ok => { if (ok) { MP.Lives = Mathf.Max(MP.Lives, MP.StartLives); MP.LoadStage(MP.Scene); } else MP.ToMenu(); }); yield break; }
        if (++MP.StoryIndex >= Stages.Story.Length) { Ask("ALL 7 CHAOS EMERALDS!", "You cleared Tag Story together\nA or B: menu", ok => MP.ToMenu()); yield break; }
        center.text = "CHAOS EMERALD GET!"; sub.text = MP.Emeralds + " OF 7      Lives " + MP.Lives; yield return new WaitForSeconds(4f); MP.LoadStage(Stages.Story[MP.StoryIndex]);
    }
}

// ---------------------------------------------------------------- menu
static class MPMenuPatches {
    [HarmonyPatch(typeof(MainMenu), "Start"), HarmonyPostfix] static void Start(MainMenu __instance) { if (MP.On) MP.End(); Net.MenuReady(__instance); if (__instance.CommonText && __instance.CommonText.font) MPRunner.Fnt = __instance.CommonText.font; }
    // Once Discord closes, the game's Discord link fails (and writes to the log) every single frame: drop it.
    static readonly System.Reflection.FieldInfo discord = AccessTools.Field(typeof(GameManager), "discord");
    [HarmonyPatch(typeof(GameManager), "Update"), HarmonyFinalizer] static Exception NoDiscord(GameManager __instance, Exception __exception) { if (__exception == null || __exception.GetType().Name != "ResultException") return __exception; discord.SetValue(__instance, null); MP.Log.LogInfo("Discord isn't running: turned its status off"); return null; }
    [HarmonyPatch(typeof(MainMenu), "Update"), HarmonyPrefix] static bool Upd() { return !MPSetup.Open && !NetUI.Open; }
    [HarmonyPatch(typeof(MainMenu), "StateMainMenu"), HarmonyPrefix]
    static bool Pick(MainMenu __instance) {
        var m = __instance; var p = Singleton<RInput>.Instance.P; if (!(p.GetButtonDown("Button A") || p.GetButtonDown("Button X"))) return true;
        if (!m.IsSinglePlayer && !m.IsMultiPlayer && !m.IsExtras && m.MainMenuSelector == 1) { m.PlayAudio(1); NetUI.Show(m, NetUI.Page.Hub); return false; }
        if (m.IsMultiPlayer && !m.IsTag && m.MainMenuSelector == 1) { m.PlayAudio(1); MPSetup.Show(m, MPMode.Battle); return false; }
        if (m.IsMultiPlayer && m.IsTag) { m.PlayAudio(1); MPSetup.Show(m, m.MainMenuSelector == 0 ? MPMode.TagStory : MPMode.TagTrial); return false; }
        return true;
    }
}
public class MPSetup : MonoBehaviour {
    public static bool Open; public static MPSetup I; MainMenu menu; MPMode mode; int row, opened; Text[] label, val; Text help; readonly bool[] was = new bool[6]; float hold; static int stage; static readonly int[] pick = { 0, 2 };
    public static readonly string[,] Chars = { { "SONIC", "sonic_new" }, { "METAL SONIC (SKIN)", "sonic_new" }, { "SHADOW", "shadow" }, { "SILVER", "silver" }, { "TAILS", "tails" }, { "KNUCKLES", "knuckles" }, { "AMY", "amy" }, { "ROUGE", "rouge" }, { "OMEGA", "omega" }, { "BLAZE", "blaze" } };
    static readonly string[] Rows = { "PLAYER 1", "PLAYER 2", "P1 CONTROLS", "P2 CONTROLS", "STAGE", "SCREEN SPLIT", "START" };
    public static void Show(MainMenu m, MPMode md) {
        Open = true; var c = MPRunner.MakeCanvas("MP Setup", 100); I = c.gameObject.AddComponent<MPSetup>(); I.menu = m; I.mode = md; I.opened = Time.frameCount; MP.S = MP.Split; In.Defaults(); I.Build(c.transform);
    }
    void Build(Transform t) {
        var b = new GameObject("BG").AddComponent<Image>(); b.transform.SetParent(t, false); b.color = new Color(0.02f, 0.04f, 0.12f, 0.93f); var r = b.rectTransform; r.anchorMin = Vector2.zero; r.anchorMax = Vector2.one; r.offsetMin = r.offsetMax = Vector2.zero;
        var h = MPRunner.MakeText(t, 44, TextAnchor.UpperCenter, new Color(1, 0.85f, 0.3f)); h.rectTransform.offsetMax = new Vector2(0, -50); h.text = mode == MPMode.Battle ? "BATTLE" : mode == MPMode.TagStory ? "TAG STORY" : "TAG TRIAL";
        label = new Text[Rows.Length]; val = new Text[Rows.Length];
        for (int i = 0; i < Rows.Length; i++) { float y = 190 - i * 58; label[i] = MPRunner.MakeText(t, 26, TextAnchor.MiddleRight, Color.white); label[i].rectTransform.anchorMax = new Vector2(0.36f, 1); label[i].rectTransform.anchoredPosition = new Vector2(0, y); val[i] = MPRunner.MakeText(t, 26, TextAnchor.MiddleLeft, Color.white); val[i].rectTransform.anchorMin = new Vector2(0.41f, 0); val[i].rectTransform.anchoredPosition = new Vector2(0, y); }
        help = MPRunner.MakeText(t, 20, TextAnchor.LowerCenter, new Color(0.75f, 0.85f, 1f)); help.rectTransform.offsetMin = new Vector2(0, 34); Draw();
    }
    void Draw() {
        for (int i = 0; i < Rows.Length; i++) { label[i].text = Rows[i]; var c = i == row ? new Color(1, 0.85f, 0.3f) : Color.white; label[i].color = val[i].color = c; }
        for (int i = 0; i < 2; i++) { val[i].text = "<  " + Chars[pick[i], 0] + "  >"; val[2 + i].text = "<  " + In.Devices[MP.S[i].device] + (MP.S[i].device - 3 >= In.PadCount ? " (not connected)" : "") + "  >"; }
        val[4].text = mode == MPMode.TagStory ? "All seven stages in a row" : "<  " + Stages.All[stage].name + "  >"; val[5].text = "<  " + (MP.SideBySide ? "Left / right" : "Top / bottom") + "  >"; val[6].text = Ready() == null ? "Press A" : Ready();
        string k = row == 2 || row == 3 ? KeyHelp(MP.S[row - 2].device) : mode == MPMode.Battle ? "First to the Goal Ring wins. Hits knock out rings; a hit with no rings sends you to the last checkpoint anyone reached." : "Work together. Both players must reach the goal, and lives are shared."; help.text = k + "\nStuck? Hold Back/Select in the stage: release for a warp, keep holding to skip ahead.   A: choose    B: go back";
    }
    static string KeyHelp(int d) { return d == 1 ? "Move WASD   A Space   X F   B G   Y R   LB/RB Q/E   LT Ctrl   RT Shift   D-Pad 1-4   Start Esc   Back Tab" : d == 2 ? "Move arrows   A R-Shift   X /   B .   Y ,   LB/RB [ ]   LT \\   RT R-Ctrl   D-Pad IJKL   Start Enter   Back Backspace" : d == 0 ? "The game's normal keyboard controls: arrows, Space, Z, X, C, Q/E, Shift, WASD camera" : "Standard controller layout"; }
    string Ready() {
        if (pick[0] == pick[1]) return "Pick two different characters"; int a = MP.S[0].device, b = MP.S[1].device; if (a == b || (a < 3 && b < 3 && (a == 0 || b == 0))) return "Players need different controls";
        if (a - 3 >= In.PadCount || b - 3 >= In.PadCount) return "Connect the controller first"; return null;
    }
    public void Set(int r, int d) {
        if (r < 2) pick[r] = (pick[r] + d + Chars.GetLength(0)) % Chars.GetLength(0); else if (r < 4) MP.S[r - 2].device = (MP.S[r - 2].device + d + 5) % 5; else if (r == 4 && mode != MPMode.TagStory) stage = (stage + d + Stages.All.Length) % Stages.All.Length; else if (r == 5) MP.SideBySide = !MP.SideBySide; else return; menu.PlayAudio(0); Draw();
    }
    public bool Go() { if (Ready() != null) { menu.PlayAudio(2); return false; } menu.PlayAudio(1); for (int i = 0; i < 2; i++) { MP.S[i].prefab = Chars[pick[i], 1]; MP.S[i].metal = pick[i] == 1; } Open = false; MP.Begin(mode, Stages.All[stage].scene); return true; }
    void Close() { menu.PlayAudio(3); Open = false; Destroy(gameObject); NetUI.Show(menu, NetUI.Page.Hub); }
    void OnDestroy() { Open = false; }
    void Update() {
        if (Time.frameCount <= opened + 1) return; var p = Singleton<RInput>.Instance.P; float x = p.GetAxis("Left Stick X") + p.GetAxis("D-Pad X"), y = p.GetAxis("Left Stick Y") + p.GetAxis("D-Pad Y"); bool A = p.GetButtonDown("Button A") || p.GetButtonDown("Start"), B = p.GetButtonDown("Button B");
        var now = new[] { y > 0.5f, y < -0.5f, x < -0.5f, x > 0.5f }; bool any = now.Any(q => q); bool rep = false; if (!any) hold = 0; else { hold += Time.unscaledDeltaTime; if (hold > 0.45f) { hold -= 0.12f; rep = true; } }
        for (int i = 0; i < 4; i++) { if (now[i] && (!was[i] || rep)) { if (i < 2) { row = (row + (i == 0 ? Rows.Length - 1 : 1)) % Rows.Length; menu.PlayAudio(0); Draw(); } else Set(row, i == 2 ? -1 : 1); } was[i] = now[i]; }
        if (A) { if (row == Rows.Length - 1) Go(); else { row = Rows.Length - 1; menu.PlayAudio(1); Draw(); } } else if (B) Close();
    }
}
