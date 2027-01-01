using System; using System.Collections.Generic; using System.Reflection; using System.Reflection.Emit;
using BepInEx; using BepInEx.Logging; using HarmonyLib; using UnityEngine; using UnityEngine.UI;

#pragma warning disable 618
[assembly: System.Security.Permissions.SecurityPermission(System.Security.Permissions.SecurityAction.RequestMinimum, SkipVerification = true)]
[module: System.Security.UnverifiableCode]

[BepInPlugin("local.p06.knucklestrial", "Knuckles and Metal Sonic in Trial Select", "1.1.0")]
public class KnucklesTrial : BaseUnityPlugin {
    public static ManualLogSource Log;
    public static int Choice;        // shown in Trial Select: 0 Sonic, 1 Knuckles, 2 Metal Sonic skin
    public static bool Active;       // the running stage uses Knuckles
    public static bool MetalActive;  // the running stage uses the Metal Sonic skin
    void Awake() {
        Log = Logger;
        var h = new Harmony("local.p06.knucklestrial");
        foreach (var t in new[] { typeof(MenuPatches), typeof(SpawnPatches), typeof(StatePatches), typeof(ObjectPatches), typeof(ScenePatches), typeof(MetalPatches), typeof(MetalPatches.Attacks) })
            try { h.PatchAll(t); Log.LogInfo("Patched " + t.Name); } catch (Exception e) { Log.LogError(t.Name + " failed: " + e); }
    }
    public static T Get<T>(object o, string f) { return Traverse.Create(o).Field(f).GetValue<T>(); }

    public static GameObject Partner(string name) {
        foreach (var c in ((GameObject)Resources.Load("DefaultPrefabs/Objects/Amigo")).GetComponent<AmigoSwitch>().Characters) if (c.name == name) return c;
        return null;
    }

    // Replace the current player with another built-in character, same place, same shield.
    public static PlayerBase Swap(PlayerBase old, string prefab) {
        var go = (GameObject)UnityEngine.Object.Instantiate(Resources.Load("DefaultPrefabs/Player/" + prefab), old.transform.position, old.transform.rotation);
        var p = go.GetComponent<PlayerBase>();
        int no = old.PlayerNo;
        bool shield = old.HasShield; var so = old.ShieldObject;
        p.SetPlayer(no, prefab);
        p.StartPlayer(false);
        if (shield && so) {
            p.HasShield = true; p.ShieldObject = so;
            so.transform.SetParent(p.transform); so.transform.position = p.transform.position + p.transform.up * 0.25f;
        }
        foreach (var ai in UnityEngine.Object.FindObjectsOfType<AmigoAIBase>()) {
            var ft = Traverse.Create(ai).Field("FollowTarget");
            if (ft.GetValue() as PlayerBase == old) ft.SetValue(p);
        }
        old.gameObject.SetActive(false);
        UnityEngine.Object.Destroy(old.gameObject);
        Log.LogInfo("Swapped to " + prefab);
        return p;
    }
}

static class MenuPatches {
    static string origName;
    [HarmonyPatch(typeof(MainMenu), "Start"), HarmonyPrefix] static void Start() { KnucklesTrial.Active = KnucklesTrial.MetalActive = false; origName = null; }
    [HarmonyPatch(typeof(MainMenu), "StateActTrial"), HarmonyPrefix]
    static void Pre(MainMenu __instance) {
        var t = Traverse.Create(__instance);
        if (t.Field("IsActSelect").GetValue<bool>() || t.Field("CharSelected").GetValue<bool>() || t.Field("PlayerSelector").GetValue<int>() != 0) return;
        if (Singleton<RInput>.Instance.P.GetButtonDown("Button Y")) {
            KnucklesTrial.Choice = (KnucklesTrial.Choice + 1) % 3;
            t.Method("PlayAudio", new[] { typeof(int) }).GetValue(1);
        }
    }
    [HarmonyPatch(typeof(MainMenu), "StateActTrial"), HarmonyPostfix]
    static void Post(MainMenu __instance) {
        var t = Traverse.Create(__instance);
        var names = t.Field("PlayerText").GetValue<Text[]>();
        if (names != null && names.Length > 0 && names[0]) {
            if (origName == null) origName = names[0].text;
            names[0].text = KnucklesTrial.Choice == 1 ? "KNUCKLES" : KnucklesTrial.Choice == 2 ? "METAL SONIC" : origName;
        }
        if (t.Field("IsActSelect").GetValue<bool>() || t.Field("PlayerSelector").GetValue<int>() != 0) return;
        t.Field("CommonText").GetValue<Text>().text = KnucklesTrial.Choice == 1
            ? "Play Knuckles the Echidna Missions   (Y: Metal Sonic)" : KnucklesTrial.Choice == 2 ? "Play Sonic's Missions as Metal Sonic   (Y: Sonic)" : "Play Sonic the Hedgehog Missions   (Y: Knuckles)";
    }
    // Show the game's own model of the chosen character in Sonic's place.
    static readonly GameObject[] model = new GameObject[3]; static readonly Renderer[][] modelR = new Renderer[3][];
    [HarmonyPatch(typeof(MainMenu), "UpdateMeshes"), HarmonyPostfix]
    static void Meshes(MainMenu __instance) {
        int ch = KnucklesTrial.Choice;
        for (int i = 1; i < 3; i++) if (i != ch && model[i]) foreach (var r in modelR[i]) r.enabled = false;
        if (ch == 0) return;
        if (!model[ch]) {
            var sonic = __instance.PlayerModels[0].transform;
            var m = model[ch] = UnityEngine.Object.Instantiate(KnucklesTrial.Partner(ch == 1 ? "knuckles" : "metal_sonic"), sonic.parent); m.SetActive(true);
            m.transform.localPosition = sonic.localPosition; m.transform.localRotation = sonic.localRotation;
            foreach (var x in m.GetComponentsInChildren<Transform>(true)) x.gameObject.layer = sonic.gameObject.layer;
            foreach (var x in m.GetComponentsInChildren<MonoBehaviour>(true)) x.enabled = false;
            foreach (var x in m.GetComponentsInChildren<AudioSource>(true)) x.enabled = false;
            var an = m.GetComponentInChildren<Animator>(); if (an) { an.applyRootMotion = false; an.SetTrigger("On Ground"); }
            var keep = new List<Renderer>();
            foreach (var r in m.GetComponentsInChildren<Renderer>())
                if (r.enabled && !(r is ParticleSystemRenderer) && !(r is TrailRenderer) && r.name.ToLower().IndexOf("ball") < 0) keep.Add(r); else r.enabled = false;
            modelR[ch] = keep.ToArray();
        }
        bool show = __instance.MenuState == MainMenu.State.ActTrial && !__instance.IsActSelect && __instance.PlayerSelector == 0;
        foreach (var r in __instance.SonicRenderers) r.enabled = false;
        foreach (var r in modelR[ch]) r.enabled = show;
    }
    // Slots 0-8 are Sonic's stages; slot 9 is Tails' Wave Ocean.
    [HarmonyPatch(typeof(MainMenu), "StateLoad"), HarmonyPrefix]
    static void Load(MainMenu __instance) {
        var t = Traverse.Create(__instance);
        bool sonic = t.Field("PlayerSelector").GetValue<int>() == 0 && t.Field("ActSelector").GetValue<int>() < 9;
        KnucklesTrial.Active = sonic && KnucklesTrial.Choice == 1; KnucklesTrial.MetalActive = sonic && KnucklesTrial.Choice == 2;
    }
}

static class SpawnPatches {
    [HarmonyPatch(typeof(StageManager), "Awake"), HarmonyPrefix]
    static void Awake() {
        if (!KnucklesTrial.Active) return;
        foreach (var s in UnityEngine.Object.FindObjectsOfType<PlayerStart>()) {
            var f = Traverse.Create(s).Field("Player_Name"); var n = f.GetValue<string>();
            if (n != null && n.StartsWith("sonic_new")) f.SetValue(n.Replace("sonic_new", "knuckles"));
        }
    }
}

// Stage objects put the player in states by name; Knuckles has no entry for some of them.
static class StatePatches {
    static readonly Dictionary<int, string> virt = new Dictionary<int, string>();
    static readonly Type StateT = AccessTools.Inner(typeof(Knuckles), "State");
    static readonly FieldInfo StateF = AccessTools.Field(typeof(Knuckles), "PlayerState");
    [HarmonyPatch(typeof(Knuckles), "SetState"), HarmonyPrefix]
    static bool Set(Knuckles __instance, string StateName) {
        int id = __instance.GetInstanceID();
        if (Enum.IsDefined(StateT, StateName)) { virt.Remove(id); return true; }
        virt[id] = StateName; StateF.SetValue(__instance, Enum.Parse(StateT, "Cutscene")); return false;
    }
    [HarmonyPatch(typeof(Knuckles), "GetState"), HarmonyPostfix]
    static void GetS(Knuckles __instance, ref string __result) { string v; if (__result == "Cutscene" && virt.TryGetValue(__instance.GetInstanceID(), out v)) __result = v; }

    // If Knuckles' animator lacks a Sonic-only move, use the closest one it does have.
    static readonly string[][] Fallback = {
        new[]{"On Rodeo","Crouch","On Crouch"}, new[]{"On Water Slide","Crouch","On Crouch"}, new[]{"On Rope","Crouch","On Crouch"},
        new[]{"*","Spring Jump","On Spring"} };
    static readonly Dictionary<string, bool> has = new Dictionary<string, bool>();
    public static bool Has(Animator a, string trig) {
        bool b; if (has.TryGetValue(trig, out b)) return b;
        foreach (var p in a.parameters) if (p.name == trig) b = true;
        has[trig] = b; if (!b) KnucklesTrial.Log.LogInfo("Knuckles has no animation trigger '" + trig + "', using a substitute"); return b;
    }
    [HarmonyPatch(typeof(PlayerBase), "PlayAnimation"), HarmonyPrefix]
    static void Anim(PlayerBase __instance, ref string AnimState, ref string TriggerName) {
        if (!(__instance is Knuckles) || Has(__instance.Animator, TriggerName)) return;
        foreach (var f in Fallback) if ((f[0] == "*" || f[0] == TriggerName) && Has(__instance.Animator, f[2])) { AnimState = f[1]; TriggerName = f[2]; return; }
    }
}

static class ObjectPatches {
    public static bool SonicLike(PlayerBase p, string name) {
        return p.GetPrefab(name) || (KnucklesTrial.Active && name == "sonic_new" && p is Knuckles);
    }
    static IEnumerable<MethodBase> TargetMethods() {
        foreach (var t in new[] { typeof(Orca), typeof(WaterSlider), typeof(WaterslideBooster), typeof(JumpSplinter), typeof(Rope), typeof(Pole) })
            yield return AccessTools.Method(t, "OnTriggerEnter");
    }
    [HarmonyPatch, HarmonyTranspiler]
    static IEnumerable<CodeInstruction> Swap(IEnumerable<CodeInstruction> code) {
        var from = AccessTools.Method(typeof(PlayerBase), "GetPrefab"); var to = AccessTools.Method(typeof(ObjectPatches), "SonicLike");
        foreach (var c in code) { if (c.Calls(from)) { c.opcode = OpCodes.Call; c.operand = to; } yield return c; }
    }
}

static class ScenePatches {
    // In-stage scenes animate the player, so Sonic stands in for them.
    [HarmonyPatch(typeof(CutsceneArea), "OnTriggerEnter"), HarmonyPrefix]
    static void Enter(CutsceneArea __instance, ref Collider collider) {
        if (!KnucklesTrial.Active || KnucklesTrial.Get<bool>(__instance, "Activated")) return;
        var k = collider.GetComponent<Knuckles>();
        if (!k || k.IsDead) return;
        var s = KnucklesTrial.Swap(k, "sonic_new");
        s.gameObject.AddComponent<SonicStandIn>();
        collider = s.GetComponent<Collider>();
    }
    [HarmonyPatch(typeof(PlayerBase), "OnWaterSlideEnter"), HarmonyPostfix]
    static void Slide(PlayerBase __instance, string Spline, bool TriggerState, float Speed) {
        if (!(__instance is Knuckles)) return;
        var w = __instance.GetComponent<KnucklesWaterSlide>() ?? __instance.gameObject.AddComponent<KnucklesWaterSlide>();
        w.Enter(__instance, Spline, TriggerState, Speed);
    }
}

public class SonicStandIn : MonoBehaviour {
    PlayerBase p; bool began; float t0;
    void Start() { p = GetComponent<PlayerBase>(); t0 = Time.time; }
    void LateUpdate() {
        if (p.IsDead) { enabled = false; return; }
        var s = p.GetState();
        if (s == "Cutscene") { began = true; return; }
        if (s == "Result" || (!began && Time.time - t0 < 0.5f)) return;
        enabled = false; KnucklesTrial.Swap(p, "knuckles");
    }
}

// Lets Knuckles ride a water slide's path and steer side to side.
public class KnucklesWaterSlide : MonoBehaviour {
    PlayerBase p; string path; BezierCurve curve; float speed, time, shift, smooth; bool riding;
    public void Enter(PlayerBase pl, string spline, bool start, float sp) {
        p = pl;
        if (sp != 0f) { if (riding) speed = sp; else p.CurSpeed = sp; }
        if (!start) return;
        path = spline; p.StateMachine.ChangeState(new StateMachine.PlayerState(KSlide));
    }
    void KSlideStart() {
        riding = true; p.SetState("WaterSlide"); speed = Mathf.Min(p.CurSpeed, p.TopSpeed * 1.5f); time = shift = smooth = 0f;
        curve = Traverse.Create(p).Method("GetSpline", new[] { typeof(string) }).GetValue<BezierCurve>(path); Traverse.Create(p).Field("MaxRayLenght").SetValue(0.55f);
    }
    void KSlideEnd() { riding = false; Traverse.Create(p).Field("MaxRayLenght").SetValue(0.75f); }
    void KSlide() {
        if (!curve) { p.SetMachineState("StateAir"); return; }
        float dt = Time.fixedDeltaTime;
        p.SetState("WaterSlide"); p.PlayAnimation("Water Slide", "On Water Slide"); p.LockControls = true;
        speed = Mathf.Max(0f, speed - 7.5f * dt); p.CurSpeed = speed;
        float side = Vector3.Dot(transform.forward, p.Camera.transform.forward) > 0f ? 1f : -1f;
        smooth = Mathf.Lerp(smooth, -Singleton<RInput>.Instance.P.GetAxis("Left Stick X") * side, dt * STHLua.Common_Lua.c_waterslider_lr * 2f);
        shift = Mathf.Clamp(shift + smooth * dt, -1f, 1f);
        time += speed / curve.Length() * dt;
        if (time > 1f || (time > 0.25f && p.IsGrounded())) { p.SetMachineState("StateGround"); return; }
        if (speed <= 4f) { p.SetMachineState("StateAir"); return; }
        Vector3 dir = curve.GetTangent(time).normalized, right = Vector3.Cross(dir, Vector3.up).normalized;
        p._Rigidbody.MovePosition(curve.GetPosition(time) + transform.up * 0.25f + right * shift * 3f);
        p.GeneralMeshRotation = Quaternion.LookRotation(p.ForwardMeshRotation, p.UpMeshRotation);
        var flat = new Vector3(dir.x, 0f, dir.z); if (flat.sqrMagnitude > 0.0001f) transform.rotation = Quaternion.LookRotation(flat);
        p._Rigidbody.velocity = Vector3.zero;
    }
}

static class MetalPatches {
    [HarmonyPatch(typeof(PlayerBase), "SetPlayer"), HarmonyPostfix]
    static void Skin(PlayerBase __instance) {
        if (!KnucklesTrial.MetalActive || __instance.GetComponent<MetalSkin>()) return;
        if (__instance is SonicNew || __instance is SonicFast || __instance is SnowBoard || __instance is Princess) __instance.gameObject.AddComponent<MetalSkin>();
    }
    // Sonic only calls out on some attacks; with the skin on, every attack does.
    [HarmonyPatch] public static class Attacks {
        static IEnumerable<System.Reflection.MethodBase> TargetMethods() {
            foreach (var n in new[] { "Kick", "Slide", "Homing", "SpinDash", "BoundAttack", "Tornado", "HomingSmash", "LightAttack" }) yield return AccessTools.Method(typeof(SonicNew), "State" + n + "Start");
        }
        static void Postfix(SonicNew __instance) {
            if (!KnucklesTrial.MetalActive || !__instance.PlayerVoice || !__instance.VoicesAudio || __instance.VoicesAudio.isPlaying) return;
            var v = __instance.PlayerVoice.VoiceClip; if (v == null) return;
            var pick = new List<AudioClip>(); foreach (var g in AttackGroups) if (g < v.Count) pick.AddRange(v[g]);
            if (pick.Count > 0) Singleton<AudioManager>.Instance.PlayVoiceClip(__instance.VoicesAudio, pick[UnityEngine.Random.Range(0, pick.Count)], 1f, false);
        }
    }
    static readonly int[] AttackGroups = { 1, 5, 6, 7 }; // homing hit, jump dash, kick, slide
    // Your own clips (BepInEx/plugins/MetalSonicVoices/*.wav) replace Sonic's calls.
    [HarmonyPatch(typeof(PlayerVoice), "LoadVoiceClips"), HarmonyPostfix]
    static void Voices(PlayerVoice __instance) {
        if (!KnucklesTrial.MetalActive || !__instance.Player || !__instance.Player.GetComponent<MetalSkin>()) return;
        var own = MetalVoice.Custom(); if (own.Length == 0) return;
        for (int i = 0; i < __instance.VoiceClip.Count; i++) if (__instance.VoiceClip[i].Length > 0) __instance.VoiceClip[i] = own;
    }
}

// Puts the game's Metal Sonic model over Sonic and copies Sonic's pose onto it every frame.
public class MetalSkin : MonoBehaviour {
    struct Link { public Transform from, to; public Quaternion offset; }
    readonly List<Link> links = new List<Link>(); readonly List<Renderer> hide = new List<Renderer>(); UpgradeModels[] upgrades;
    SkinnedMeshRenderer body, metal; Transform sHips, mHips;
    static Dictionary<string, Quaternion> Bind(SkinnedMeshRenderer s) {
        var d = new Dictionary<string, Quaternion>(); var bp = s.sharedMesh.bindposes;
        for (int i = 0; i < s.bones.Length && i < bp.Length; i++) if (s.bones[i]) { var m = bp[i].inverse; d[s.bones[i].name] = Quaternion.LookRotation(m.GetColumn(2), m.GetColumn(1)); }
        return d;
    }
    void Awake() {
        foreach (var r in GetComponentsInChildren<SkinnedMeshRenderer>(true)) {
            var n = r.name.ToLower(); if (!n.StartsWith("sonic") && !n.StartsWith("ssonic")) continue;
            hide.Add(r); if (r.bones.Length > 40 && (!body || (r.enabled && !body.enabled))) body = r;
        }
        if (!body) { KnucklesTrial.Log.LogWarning("Metal skin: no Sonic body on " + name); return; }
        var holder = new GameObject("MetalSkinHolder"); holder.SetActive(false); holder.transform.SetParent(body.transform.parent, false);
        var g = Instantiate(KnucklesTrial.Partner("metal_sonic"), holder.transform); g.name = "MetalSkin"; g.SetActive(true);
        g.transform.localPosition = Vector3.zero; g.transform.localRotation = Quaternion.identity;
        foreach (var x in g.GetComponentsInChildren<MonoBehaviour>(true)) DestroyImmediate(x);
        foreach (var x in g.GetComponentsInChildren<Collider>(true)) DestroyImmediate(x);
        foreach (var x in g.GetComponentsInChildren<Animator>(true)) x.enabled = false;
        foreach (var x in g.GetComponentsInChildren<MeshRenderer>(true)) x.enabled = false;
        foreach (var x in g.GetComponentsInChildren<Transform>(true)) x.gameObject.layer = body.gameObject.layer;
        metal = g.GetComponentInChildren<SkinnedMeshRenderer>(true); metal.updateWhenOffscreen = true;
        holder.SetActive(true);
        var sb = Bind(body); var mb = Bind(metal); var src = new Dictionary<string, Transform>();
        foreach (var b in body.bones) if (b) src[b.name] = b;
        foreach (var t in g.GetComponentsInChildren<Transform>(true)) { // parents come before children
            Quaternion a, z; if (!src.ContainsKey(t.name) || !sb.TryGetValue(t.name, out a) || !mb.TryGetValue(t.name, out z)) continue;
            links.Add(new Link { from = src[t.name], to = t, offset = Quaternion.Inverse(a) * z });
            if (t.name == "Hips") { sHips = src[t.name]; mHips = t; }
        }
        var empty = new Mesh(); foreach (var r in hide) ((SkinnedMeshRenderer)r).sharedMesh = empty; // only this spawned copy
        // Sonic's body effects come off his hidden body, which is now empty: give them the metal body, or a plain ball if it can't be read.
        foreach (var ps in GetComponentsInChildren<ParticleSystem>(true)) {
            var sh = ps.shape; if (sh.shapeType != ParticleSystemShapeType.SkinnedMeshRenderer || !hide.Contains(sh.skinnedMeshRenderer)) continue;
            if (metal.sharedMesh.isReadable) sh.skinnedMeshRenderer = metal; else { sh.shapeType = ParticleSystemShapeType.Sphere; sh.radius = 0.35f; }
        }
        KnucklesTrial.Log.LogInfo("Metal skin on " + name + ": " + links.Count + " bones follow Sonic");
        upgrades = GetComponentsInChildren<UpgradeModels>(true);
        MetalVoice.Attach(GetComponent<PlayerBase>());
    }
    void LateUpdate() {
        if (!metal) return;
        bool vis = false; foreach (var r in hide) vis |= r.enabled && r.gameObject.activeInHierarchy;
        metal.enabled = vis; foreach (var u in upgrades) foreach (var r in u.Renderers) if (r) r.enabled = false; // bangles, added after spawn
        if (mHips) mHips.position = sHips.position;
        for (int i = 0; i < links.Count; i++) links[i].to.rotation = links[i].from.rotation * links[i].offset;
    }
}

// The game ships no Metal Sonic voice, so Sonic's calls are made robotic as they play.
public class MetalVoice : MonoBehaviour {
    double phase, rate; float held; int n;
    void Awake() { rate = AudioSettings.outputSampleRate; }
    void OnAudioFilterRead(float[] d, int ch) {
        for (int i = 0; i < d.Length; i += ch) {
            phase += 2 * Math.PI * 85 / rate; if (phase > 2 * Math.PI) phase -= 2 * Math.PI;
            float ring = (float)Math.Sin(phase);
            for (int k = 0; k < ch; k++) { float x = d[i + k]; if (k == 0) { if (n++ % 5 == 0) held = x; } d[i + k] = Mathf.Clamp((held * ring * 1.3f + held * 0.35f), -1f, 1f); }
        }
    }
    public static void Attach(PlayerBase p) {
        var o = p.VoicesAudio; if (!o) return;
        var g = new GameObject("MetalVoice"); g.transform.SetParent(o.transform, false);
        var a = g.AddComponent<AudioSource>(); a.outputAudioMixerGroup = o.outputAudioMixerGroup; a.volume = o.volume; a.pitch = o.pitch; a.playOnAwake = false;
        a.spatialBlend = o.spatialBlend; a.minDistance = o.minDistance; a.maxDistance = o.maxDistance; a.rolloffMode = o.rolloffMode; a.dopplerLevel = o.dopplerLevel;
        if (Custom().Length == 0) g.AddComponent<MetalVoice>();
        p.VoicesAudio = a;
    }
    static AudioClip[] own;
    public static AudioClip[] Custom() {
        if (own != null) return own;
        var l = new List<AudioClip>(); var dir = System.IO.Path.Combine(Paths.PluginPath, "MetalSonicVoices");
        if (System.IO.Directory.Exists(dir)) foreach (var f in System.IO.Directory.GetFiles(dir, "*.wav"))
            try { l.Add(Wav(f)); } catch (Exception e) { KnucklesTrial.Log.LogWarning("Skipped " + f + ": " + e.Message); }
        KnucklesTrial.Log.LogInfo("Metal voice: " + (l.Count > 0 ? l.Count + " custom clips" : "robotic filter")); return own = l.ToArray();
    }
    static AudioClip Wav(string f) {
        var b = System.IO.File.ReadAllBytes(f); int pos = 12, ch = 0, hz = 0, bits = 0, fmt = 0;
        while (pos + 8 <= b.Length) {
            string id = System.Text.Encoding.ASCII.GetString(b, pos, 4); int len = BitConverter.ToInt32(b, pos + 4); pos += 8;
            if (id == "fmt ") { fmt = BitConverter.ToInt16(b, pos); ch = BitConverter.ToInt16(b, pos + 2); hz = BitConverter.ToInt32(b, pos + 4); bits = BitConverter.ToInt16(b, pos + 14); }
            if (id == "data") {
                if (bits != 16 || (fmt != 1 && fmt != -2) || ch < 1) throw new Exception("save it as 16-bit PCM WAV");
                var s = new float[Math.Min(len, b.Length - pos) / 2 / ch * ch]; for (int i = 0; i < s.Length; i++) s[i] = BitConverter.ToInt16(b, pos + i * 2) / 32768f;
                var c = AudioClip.Create(System.IO.Path.GetFileNameWithoutExtension(f), s.Length / ch, ch, hz, false); c.SetData(s, 0); return c;
            }
            pos += len + (len & 1);
        }
        throw new Exception("not a WAV file");
    }
}
