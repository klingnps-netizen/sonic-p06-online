using System; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection; using System.Text.RegularExpressions; using System.Xml; using HarmonyLib; using UnityEngine; using UnityEngine.SceneManagement;
// The original game's two-player object layouts, placed over P-06's stages with the game's own layout importer.
// layouts.txt (built into the DLL): T = types the importer knows, "@scene mode", O = object, G = group (what happens once its enemies are beaten), E = event -> what it opens.
public static class Layout {
    class Grp { public string name, ev; public List<string> who = new List<string>(); public int[] mem; public bool idle, done; public GameObject root; }
    static readonly Dictionary<string, Grp> grps = new Dictionary<string, Grp>(); static readonly Dictionary<string, string[]> evs = new Dictionary<string, string[]>(); static readonly HashSet<string> told = new HashSet<string>();
    static Dictionary<string, string[]> data; static HashSet<string> types; static Transform holder; public static bool Active; static bool native; public static string Report = "";
    static readonly Regex Num = new Regex(@"[\d ()]+$"), Native = new Regex(@"^(orca\d+|glassbreak\d+|explosion_\d+)$"), KeepName = new Regex(@"^(Physicsglass|impulsesphere|bldgexplode)");
    static readonly HashSet<string> KeepType = new HashSet<string> { "changelight", "common_path_obj", "particle", "particlesphere", "pointlight", "common_water_collision", "windswitch", "windroad", "ignorecollision", "wvo_orca", "csctornado" };
    static readonly HashSet<string> Hidden = new HashSet<string> { "player_goal", "switch_collector", "common_laser", "common_object_event", "common_warphole", "eventbox", "vehicle", "wvo_doorA", "wvo_doorB", "dtd_door", "dtd_sandwave", "dtd_pillar_eagle", "wap_door", "wap_pathsnowball", "physicspath", "flc_door", "flamesingle", "flamesequence", "freezedmantle", "flc_flamecore", "kdv_door", "eagle", "pendulum", "aqa_door", "aqa_balancer", "common_stopplayercollision" };
    static readonly HashSet<string> Fresh = new HashSet<string> { "common_laser", "switch_collector", "common_switch", "common_cage", "eventbox", "common_warphole", "player_start2", "savepoint", "vehicle" }; // wired by hand below, so never reuse the stage's own
    static string Base(string n) { return Num.Replace(n, ""); }

    static void Read() {
        if (data != null) return; data = new Dictionary<string, string[]>(); List<string> cur = null; string key = null;
        using (var r = new StreamReader(typeof(Layout).Assembly.GetManifestResourceStream("layouts.txt"))) { string l; while ((l = r.ReadLine()) != null) { if (l.StartsWith("T|")) { types = new HashSet<string>(l.Substring(2).Split('|')); continue; } if (l[0] == '@') { if (key != null) data[key] = cur.ToArray(); key = l.Substring(1); cur = new List<string>(); } else cur.Add(l); } }
        data[key] = cur.ToArray();
    }
    public static bool Has(string scene) { Read(); return data.ContainsKey(scene + " battle"); }

    public static void Apply() {
        Active = false; grps.Clear(); evs.Clear(); told.Clear(); Report = ""; if (!MP.On) return; var sc = SceneManager.GetActiveScene(); string key = sc.name + (MP.Battle ? " battle" : " tag"); Read(); string[] lines; if (!data.TryGetValue(key, out lines)) return;
        var ci = System.Threading.Thread.CurrentThread.CurrentCulture; System.Threading.Thread.CurrentThread.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        try { Place(sc, lines, key); } catch (Exception e) { MP.Log.LogError("Layout " + key + ": " + e); } finally { System.Threading.Thread.CurrentThread.CurrentCulture = ci; if (holder) UnityEngine.Object.DestroyImmediate(holder.gameObject); holder = null; }
    }
    static XmlElement El(XmlDocument d, XmlNode par, string n, params string[] kv) { var e = d.CreateElement(n); for (int i = 0; i < kv.Length; i += 2) e.SetAttribute(kv[i], kv[i + 1]); par.AppendChild(e); return e; }

    static void Place(Scene sc, string[] lines, string key) {
        float t0 = Time.realtimeSinceStartup; var top = GameObject.FindGameObjectWithTag("StageManager").transform.Find("Objects"); Func<string, Transform> home = n => top.Find(n) ?? top; var S = home("Static"); var P = home("Physics"); var En = home("Enemies"); var H = home("Static_DHide");
        // the layout as the XML the importer reads; other objects are referred to by position in the list, so unused ones stay in it
        var doc = new XmlDocument(); var pl = El(doc, El1(doc), "objectplacement"); var type = new List<string>(); var par = new List<string[]>(); var nodes = new List<XmlElement>();
        foreach (var l in lines) {
            var a = l.Split('|');
            if (a[0] == "O") {
                var o = El(doc, pl, "object", "type", a[2], "name", a[1]); El(doc, o, "position", "x", a[3], "y", a[4], "z", a[5]); El(doc, o, "rotation", "x", a[6], "y", a[7], "z", a[8], "w", a[9]); var ps = a[10] == "\u0001" ? new string[0] : a[10].Split('~');
                foreach (var p in ps) { var v = p.Split(';'); if (v.Length == 3) El(doc, o, "parameter", "param", v[0], "param2", v[1], "param3", v[2]); else El(doc, o, "parameter", "param", p); } type.Add(a[2]); par.Add(ps); nodes.Add(o);
            } else if (a[0] == "G") grps[a[1]] = new Grp { name = a[1], ev = a[3] == "" && a[2].StartsWith("next_set") ? "" : a[2], mem = a[3] == "" ? new int[0] : a[3].Split(',').Select(int.Parse).ToArray() };
            else if (a[0] == "E") evs[a[1]] = a.Skip(2).ToArray();
        }
        var old = new List<Transform>(); foreach (Transform g in top) if (g.name != "Effects" && !g.name.ToLower().Contains("path")) Solo(g, old, true);
        var pool = old.Where(x => !Fresh.Contains(Base(x.name))).GroupBy(x => Base(x.name)).ToDictionary(g => g.Key, g => g.ToList());
        holder = new GameObject("MPLayout").transform; holder.gameObject.SetActive(false); var go = new GameObject[nodes.Count]; int reused = 0, made = 0; var old0 = new HashSet<Transform>(old); var failed = new List<string>(); var list = pl.ChildNodes; Making = true;
        try { for (int i = 0; i < nodes.Count; i++) {
            var ty = type[i]; if (ty == "-" || KeepType.Contains(ty) || KeepName.IsMatch(ty) || KeepName.IsMatch(nodes[i].GetAttribute("name"))) continue; string nm = nodes[i].GetAttribute("name"); GameObject g = null;
            if (ty == "common_chaosemerald") { // Tag's finish: everyone runs through a goal ring around the Emerald
                var gem = Make(nodes[i], ty, list); if (gem) { foreach (var c in gem.GetComponentsInChildren<Collider>(true)) UnityEngine.Object.DestroyImmediate(c); gem.name = "mp_emerald"; gem.transform.SetParent(H, true); }
                g = Make(nodes[i], "goalring", list); if (g) { g.transform.position += Vector3.up * 1.2f; nm = "goalring01"; ty = "goalring"; }
            } else g = Make(nodes[i], ty, list);
            if (!g) { failed.Add(nm + "(" + ty + " " + (par[i].Length > 0 ? par[i][0] : "") + ")"); continue; }
            List<Transform> cand; if (pool.TryGetValue(ty, out cand)) { var m = cand.FirstOrDefault(x => Same(x, g)); if (m) { if (Dbg != null) Diff(ty, nm, par[i], m.gameObject, g); cand.Remove(m); old.Remove(m); UnityEngine.Object.DestroyImmediate(g); g = m.gameObject; reused++; } }
            if (!old0.Contains(g.transform)) MPLaunch.Add(g, sc.name, nm);
            if (Dbg != null && !old0.Contains(g.transform)) Dbg("NEW\t" + ty + "\t" + nm + "\t" + string.Join("~", par[i])); g.name = nm; go[i] = g; made++;
        } } finally { Making = false; }
        foreach (var x in old) if (x) UnityEngine.Object.DestroyImmediate(x.gameObject);
        // links the importer leaves open
        for (int i = 0; i < go.Length; i++) { if (!go[i]) continue; var q = par[i]; Func<int, GameObject> at = k => { int ix; return k < q.Length && int.TryParse(q[k], out ix) && ix >= 0 && ix < go.Length ? go[ix] : null; };
            if (type[i] == "common_laser") { var b = at(1); go[i].GetComponent<Common_Laser>().PairSettings = b ? b.GetComponent<Common_Laser>() : null; }
            else if (type[i] == "physicspath" && q.Length > 2 && q[2] != "") { var c = go[i].GetComponent<PhysicsPath>(); if (!c.AutoStart && !c.StartOnCollision) { c.PingPong = true; if (q[0].StartsWith("flc")) c.AutoStart = c.PlayAnim = true; else c.StartOnCollision = true; } } // as P-06 sets its own
            else if (type[i] == "switch_collector") { var c = go[i].GetComponent<Switch_Collector>(); for (int k = 0; k < 9; k++) { var b = at(1 + k); if (b) AccessTools.Field(typeof(Switch_Collector), "Target" + k + "Settings").SetValue(c, b.GetComponent<Common_Switch>()); } }
            else if (type[i] == "common_cage") { var c = go[i].GetComponent<Common_Cage>(); var mid = go[i].transform.position + go[i].transform.up * 1.75f * c.Scale; float r = 2.3f * c.Scale; c.ObjectsInside = go.Where(x => x && x != go[i] && (x.GetComponent<Common_Switch>() || x.GetComponent<ItemBox>()) && Vector3.Distance(x.transform.position, mid) < r).ToArray(); }
        }
        byName.Clear(); foreach (var x in go) if (x) { List<GameObject> bl; if (!byName.TryGetValue(x.name, out bl)) byName[x.name] = bl = new List<GameObject>(); bl.Add(x); } Late = H.gameObject.AddComponent<LayoutLate>();
        foreach (var g in grps.Values) foreach (var m in g.mem) if (go[m]) g.who.Add(go[m].name);
        // groups that wait for something else to start them
        Func<string, IEnumerable<string>> next = null; next = e => e.Split(';').SelectMany(x => { var y = x.Split('/'); if (y.Length == 2 && y[0] == "next_set") return new[] { y[1] }; string[] ac; return evs.TryGetValue(x, out ac) ? ac.Where(z => z.StartsWith("N:")).Select(z => z.Substring(2)) : new string[0]; });
        foreach (var g in grps.Values) foreach (var n in next(g.ev)) if (n != g.name && grps.ContainsKey(n)) grps[n].idle = true;
        var seeds = new List<string>(); for (int i = 0; i < go.Length; i++) if (go[i] && (type[i] == "eventbox" || type[i] == "common_switch" || type[i] == "switch_collector" || type[i] == "wap_searchlight")) foreach (var q in par[i]) seeds.AddRange(next(q)); foreach (var n in seeds) if (grps.ContainsKey(n)) grps[n].idle = true;
        var seen = new HashSet<string>(seeds); var todo = new Queue<string>(seeds.Concat(grps.Values.Where(g => !g.idle).Select(g => g.name))); while (todo.Count > 0) { Grp g; if (!grps.TryGetValue(todo.Dequeue(), out g)) continue; foreach (var n in next(g.ev)) if (seen.Add(n)) todo.Enqueue(n); }
        foreach (var g in grps.Values) if (g.idle && !seen.Contains(g.name)) { g.idle = false; Report += " unreachable:" + g.name; }
        var owner = new Dictionary<int, Grp>(); foreach (var g in grps.Values) if (g.idle) { g.root = new GameObject("mpgroup_" + g.name); g.root.SetActive(false); g.root.transform.SetParent(H, false); foreach (var m in g.mem) if (!owner.ContainsKey(m)) owner[m] = g; }
        foreach (var g in grps.Values) if (!g.idle) foreach (var m in g.mem) owner.Remove(m); // also in a group that is there from the start
        var where = new Transform[go.Length]; for (int i = 0; i < go.Length; i++) if (go[i]) { var ty = type[i]; where[i] = ty == "enemy" || ty == "enemyextra" ? En : ty.StartsWith("objectphysics") ? P : Hidden.Contains(ty) || ty.StartsWith("cameraevent") ? H : S; }
        foreach (var g in grps.Values) {
            var box = g.mem.Where(m => go[m] && type[m] == "eventbox").Select(m => go[m].GetComponent<EventBox>()).ToArray(); if (g.ev == "" || g.ev == "clear") continue;
            foreach (var b in box) b.OnIntersect = "mp:" + g.name + (string.IsNullOrEmpty(b.OnIntersect) ? "" : ";" + b.OnIntersect); if (box.Length > 0) continue;
            var tr = new GameObject("mpdone_" + g.name); tr.SetActive(false); tr.transform.SetParent(g.idle ? g.root.transform : H, false); var tg = tr.AddComponent<ObjectEventTrigger>(); tg.LockObjects = g.mem.Where(m => go[m]).Select(m => go[m]).ToList(); tg.ObjectGroup = new GameObject[0]; tg.EventMode = 0; tg.EventName = "mp:" + g.name; tr.SetActive(true);
        }
        for (int i = 0; i < go.Length; i++) if (go[i]) { Grp g; bool wait = owner.TryGetValue(i, out g); if (wait) go[i].AddComponent<LayoutHome>().Home = where[i]; go[i].transform.SetParent(wait ? g.root.transform : where[i], true); if (!go[i].activeSelf && go[i].transform.parent.GetComponent<ObjectManager>() == null) go[i].SetActive(true); }
        Tidy(top); Active = true;
        Report = key + ": " + made + " objects (" + reused + " already there), " + old.Count + " single-player ones out, " + grps.Count + " groups (" + grps.Values.Count(g => g.idle) + " waiting), " + (Time.realtimeSinceStartup - t0).ToString("0.0") + "s" + (failed.Count > 0 ? ", not in P-06: " + string.Join(" ", failed.ToArray()) : "") + Report; MP.Log.LogInfo("Layout " + Report);
    }
    static XmlNode El1(XmlDocument d) { var e = d.CreateElement("set"); d.AppendChild(e); return e; }
    // Everything in the stage that belongs to the single-player run.
    static void Solo(Transform t, List<Transform> to, bool root) {
        var ot = root ? null : Base(t.name); if (!root && KeepName.IsMatch(t.name)) return;
        if (!root && !KeepType.Contains(ot) && (types.Contains(ot) || t.GetComponent<EventStation>() || t.GetComponent<EnemyBase>() || t.GetComponent<GroupHelper>() || t.GetComponent<TimedObjActivation>() || t.GetComponent<CutsceneArea>() || t.GetComponent<CameraEvents>() || t.GetComponent<AmigoCollision>() || t.GetComponent<AmigoArea>() || t.GetComponent<AmigoSwitch>() || t.GetComponent<Common_Hint>() || t.GetComponent<Common_Hint_Collison>() || t.GetComponent<PlayerStart>() || t.GetComponent<PhysicsObj>() || t.GetComponent<Ring>() || t.GetComponent<ItemBox>() || t.GetComponent<MedalOfRoyal_Silver>() || t.GetComponent<MemoryShard>() || t.GetComponent<Gem>() || t.GetComponent<GoalRing>())) { to.Add(t); return; }
        if (!root && KeepType.Contains(ot)) return; foreach (Transform k in t) Solo(k, to, false);
    }
    public static bool Making; static GameObject Make(XmlNode n, string ty, XmlNodeList l) {
        int had = holder.childCount; try { return SETImporter.CreateObject(n, ty, l); } catch (Exception e) { var x = e as FormatException != null || e is OverflowException ? "number" : e.GetType().Name; if (x == "number") { bool ch = false; foreach (XmlElement c in n.ChildNodes) if (c.GetAttribute("param") == "4294967295") { c.SetAttribute("param", "-1"); ch = true; } while (holder.childCount > had) UnityEngine.Object.DestroyImmediate(holder.GetChild(holder.childCount - 1).gameObject); if (ch) return Make(n, ty, l); } else if (holder.childCount > had) { if (told.Add(ty)) MP.Log.LogWarning("Layout " + ty + ": " + e); while (holder.childCount > had) UnityEngine.Object.DestroyImmediate(holder.GetChild(holder.childCount - 1).gameObject); } return null; }
    }
    public static GameObject Spawn(string path) { var p = Resources.Load<GameObject>(path); return p ? UnityEngine.Object.Instantiate(p, holder) : null; }
    // The stage already has this very object (same kind, place and settings): keep it, with the fine tuning P-06 gave it.
    static bool Same(Transform a, GameObject b) {
        if (!a || Vector3.Distance(a.position, b.transform.position) > 0.3f || Quaternion.Angle(a.rotation, b.transform.rotation) > 6f) return false; bool any = false;
        foreach (var m in b.GetComponents<MonoBehaviour>()) { if (!m) continue; var o = a.GetComponent(m.GetType()); if (!o) return false; if (m is EnemyBase || m is PhysicsObj) foreach (var kind in new[] { "EnemyType", "objectType", "brokenPrefab" }) { var kf = m.GetType().GetField(kind, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic); if (kf != null && !Equals(kf.GetValue(o), kf.GetValue(m))) return false; } var set = m.GetType().GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).FirstOrDefault(x => x.Name == "SetParameters"); if (set == null) continue; any = true;
            foreach (var p in set.GetParameters()) { var f = AccessTools.Field(m.GetType(), p.Name.TrimStart('_')); if (f == null) continue; object u = f.GetValue(o), v = f.GetValue(m); if (u is float && v is float ? Mathf.Abs((float)u - (float)v) > 0.02f * Mathf.Max(1f, Mathf.Abs((float)v)) : u is Vector3 && v is Vector3 ? Vector3.Distance((Vector3)u, (Vector3)v) > 0.3f : u is UnityEngine.Object || v is UnityEngine.Object ? false : !Equals(u ?? "", v ?? "")) return false; } }
        if (!any) { var c = a.GetComponent<BoxCollider>(); var d = b.GetComponent<BoxCollider>(); if (c && d && Vector3.Distance(c.size, d.size) > 0.1f) return false; } return true;
    }
    public static Action<string> Dbg; static void Diff(string ty, string nm, string[] p, GameObject a, GameObject b) { // test aid: what P-06's own copy has that a fresh one lacks
        var ma = a.GetComponentsInChildren<MonoBehaviour>(true); var mb = b.GetComponentsInChildren<MonoBehaviour>(true); if (ma.Length != mb.Length) { Dbg("DIFF\t" + ty + "\tparts\t" + ma.Length + "\t" + mb.Length + "\t" + nm); return; }
        for (int i = 0; i < ma.Length; i++) { if (!ma[i] || !mb[i] || ma[i].GetType() != mb[i].GetType()) continue; foreach (var f in ma[i].GetType().GetFields(BindingFlags.Instance | BindingFlags.Public)) { object u = f.GetValue(ma[i]), v = f.GetValue(mb[i]); string x, y; if (f.FieldType.IsPrimitive || f.FieldType.IsEnum || f.FieldType == typeof(string) || f.FieldType == typeof(Vector3)) { x = (u ?? "") + ""; y = (v ?? "") + ""; } else if (u is Array && v is Array) { x = "len" + ((Array)u).Length; y = "len" + ((Array)v).Length; } else if (typeof(UnityEngine.Object).IsAssignableFrom(f.FieldType)) { x = (UnityEngine.Object)u ? ((UnityEngine.Object)u).name : "-"; y = (UnityEngine.Object)v ? ((UnityEngine.Object)v).name : "-"; } else continue; if (x != y) Dbg("DIFF\t" + ty + "\t" + ma[i].GetType().Name + "." + f.Name + "\t" + x + "\t" + y + "\t" + nm + "\t" + string.Join("~", p)); } }
    }
    // Drop links to things that were taken out.
    static void Tidy(Transform top) {
        foreach (var m in top.GetComponentsInChildren<MonoBehaviour>(true)) { if (!m) continue; foreach (var f in m.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) { if (f.FieldType == typeof(GameObject[])) { var v = (GameObject[])f.GetValue(m); if (v != null && v.Any(x => (object)x != null && !x)) f.SetValue(m, v.Where(x => x).ToArray()); } else if (f.FieldType == typeof(List<GameObject>)) { var v = (List<GameObject>)f.GetValue(m); if (v != null) v.RemoveAll(x => !x); } } }
    }

    // ---- while playing ----
    static void Begin(string n) {
        Grp g; if (!grps.TryGetValue(n, out g)) { Game.StartEntityByName(n); return; } if (!g.idle || !g.root) return; g.idle = false; MP.Log.LogInfo("Layout: group " + n + " appears"); var mg = new HashSet<ObjectManager>();
        foreach (var t in g.root.transform.Cast<Transform>().ToArray()) { var h = t.GetComponent<LayoutHome>(); var to = h ? h.Home : g.root.transform.parent; if (h) UnityEngine.Object.Destroy(h); t.SetParent(to, true); var om = to.GetComponent<ObjectManager>(); if (om) mg.Add(om); } foreach (var om in mg) om.gameObject.AddComponent<LayoutJoin>(); UnityEngine.Object.Destroy(g.root);
    }
    static void Send(string o, string msg) { Grp g; if (grps.TryGetValue(o, out g)) { foreach (var n in g.who) if (n != o) Send(n, msg); return; } if (!Net.On && Late.Keep(o, msg)) return; if (msg == "OnEventSignal") Game.Signal(o); else Game.ProcessMessage(o, msg, null); }
    // false: handled here
    public static bool Fire(EventStation st, string stage, string part, string name, GameObject tx) {
        if (!Active || native || string.IsNullOrEmpty(name)) return true;
        foreach (var n in name.Split(';')) {
            if (n.StartsWith("mp:")) { Grp g; if (grps.TryGetValue(n.Substring(3), out g) && !g.done) { g.done = true; if (g.idle) Begin(g.name); MP.Log.LogInfo("Layout: group " + g.name + " done -> " + g.ev); Fire(st, stage, part, g.ev, tx); } continue; }
            int k = n.IndexOf('/'); if (k > 0) { string a = n.Substring(0, k), b = n.Substring(k + 1); if (a == "signal") Send(b, "OnEventSignal"); else if (a == "next_set") Begin(b); else if (a == "door_open") Send(b, "GateOpen"); continue; }
            if (Native.IsMatch(n)) { native = true; try { st.SetFunction(stage, part, n, tx); } finally { native = false; } continue; }
            string[] ac; if (!evs.TryGetValue(n, out ac)) { if (told.Add(n)) MP.Log.LogInfo("Layout: nothing listens to " + n); continue; }
            foreach (var x in ac) { var y = x.Split(':'); if (y[0] == "S") Send(y[1], "OnEventSignal"); else if (y[0] == "P") Send(y[1], y[2]); else Begin(y[1]); }
        } return false;
    }
    public static readonly Dictionary<string, List<GameObject>> byName = new Dictionary<string, List<GameObject>>(); static LayoutLate Late;
    public static List<string> Opens(HashSet<string> what) { // test aid: every event that opens something, and what it opens
        var l = new List<string>(); foreach (var e in evs) { if (e.Value.Any(x => x.EndsWith("GateClose"))) continue; var t = e.Value.Where(x => x[0] != 'N').Select(x => x.Split(':')[1]).ToArray(); if (t.Length == 0) continue; l.Add(e.Key); what.UnionWith(t); }
        foreach (var g in grps.Values) if (g.ev.StartsWith("signal/") || g.ev.StartsWith("door_open/")) { l.Add(g.ev); what.Add(g.ev.Split('/')[1]); } return l;
    }
    public static int Waiting { get { return grps.Values.Count(g => g.idle); } }
}
public class LayoutHome : MonoBehaviour { public Transform Home; }
// On one screen: a signal for something asleep far away waits until a player is near it (Online.cs does the same between PCs).
public class LayoutLate : MonoBehaviour {
    class It { public string msg; public GameObject g; public float awake; } readonly List<It> l = new List<It>();
    public bool Keep(string o, string msg) { List<GameObject> t; if (GameObject.Find(o) || !Layout.byName.TryGetValue(o, out t)) return false; var g = t.FirstOrDefault(x => x); if (!g) return false; l.Add(new It { msg = msg, g = g }); return true; }
    void Update() { for (int i = 0; i < l.Count; i++) { var x = l[i]; if (!x.g) { l.RemoveAt(i--); continue; } if (!x.g.activeInHierarchy) { x.awake = 0; continue; } if (x.awake == 0) { x.awake = Time.time; continue; } if (Time.time - x.awake < 0.2f) continue; l.RemoveAt(i--); x.g.SendMessage(x.msg, SendMessageOptions.DontRequireReceiver); } }
}
public class LayoutJoin : MonoBehaviour { System.Collections.IEnumerator Start() { yield return null; yield return null; var om = GetComponent<ObjectManager>(); if (om) om.AddObject(); Destroy(this); } } // newcomers set themselves up before the distance switch sees them
// Springs and jump panels the layout adds. P-06's own were set by hand, one by one; without that a spring holds on until the player lands and throws them past the platform.
// With a target: fly the arc that reaches it. Without one: hand back control when the original's timer runs out.
public class MPLaunch : MonoBehaviour {
    public int How; // 0 as imported, 1 fly to the target, 2 straight for the whole timer, then let go (the original's way), 3 falling from the start, let go after the timer at running speed at most, 4 fly to the target at the launcher's own angle, 5 hold on, 6 like 3 without the speed limit, 7 like 3 after one second, 8 like 1 but slower
    // found by firing every launcher in every way: these land safely only like this
    static readonly Dictionary<string, int> Special = new Dictionary<string, int> { { "csc_b_sn jumppanel01 -122 61 -115", 4 }, { "csc_b_sn spring22 0 9 353", 0 }, { "csc_b_sn spring23 -42 40 461", 3 }, { "csc_b_sn spring592 -118 83 -225", 3 }, { "wvo_a_bz spring04 -259 5 -568", 3 }, { "dtd_b_sd jumppanel05 204 -29 121", 4 }, { "kdv_a_sn spring48 -85 46 26", 3 }, { "aqa_a_sn spring07 -131 19 -379", 4 }, { "wvo_a_bz spring31 -258 21 -567", 8 } };
    public static void Add(GameObject g, string scene, string nm) {
        var m = (MonoBehaviour)g.GetComponent<Spring>() ?? g.GetComponent<JumpPanel>(); if (!m) return; var p = g.transform.position; var l = g.AddComponent<MPLaunch>();
        int how; string id = (scene + " " + nm + " " + p.x.ToString("F0") + " " + p.y.ToString("F0") + " " + p.z.ToString("F0")); l.Set(Special.TryGetValue(id, out how) ? how : Target(m) != Vector3.zero ? 1 : 2);
    }
    public static Vector3 Target(MonoBehaviour m) { return (Vector3)AccessTools.DeclaredField(m.GetType(), "TargetPosition").GetValue(m); }
    public void Set(int how) { How = how; var m = (MonoBehaviour)GetComponent<Spring>() ?? GetComponent<JumpPanel>(); AccessTools.DeclaredField(m.GetType(), "AlwaysLocked").SetValue(m, how == 1 || how == 8 || how == 4 || how == 5); AccessTools.DeclaredField(m.GetType(), "UseTimerToExit").SetValue(m, m is Spring && (how == 3 || how == 6 || how == 7)); if (how == 8) { AccessTools.DeclaredField(m.GetType(), "Speed").SetValue(m, 15f); AccessTools.DeclaredField(m.GetType(), "Timer").SetValue(m, 0.5f); } if (how == 7) AccessTools.DeclaredField(m.GetType(), "Timer").SetValue(m, 1f); AccessTools.DeclaredField(m.GetType(), "UseTimerToRelease").SetValue(m, how == 2 || how == 6); }
    // constant speed for "hold" seconds, then the 9.81 a held launch falls with; of the arcs that reach the target, the one closest to the launcher's own angle
    public static Vector3 Arc(Vector3 d, Vector3 was, float speed, float hold) {
        var flat = new Vector3(d.x, 0, d.z); float h = flat.magnitude; if (h < 1f || speed < 1f) { while (d.y > 0 && speed * hold + speed * speed / 19.62f < d.y + 1f) speed += 1f; return d.normalized * speed; } flat /= h; float own = Mathf.Atan2(was.y, new Vector2(was.x, was.z).magnitude) * Mathf.Rad2Deg;
        for (float s = speed; s < speed * 2.5f; s *= 1.04f) { float best = 1e9f, pick = 0, prev = 0; for (float a = -85f; a <= 86f; a += 0.25f) { float c = Mathf.Cos(a * Mathf.Deg2Rad), t = h / (s * c), q = Mathf.Max(0f, t - hold), miss = s * Mathf.Sin(a * Mathf.Deg2Rad) * t - 4.905f * q * q - d.y; if (a > -85f && miss * prev <= 0 && Mathf.Abs(miss - prev) < 60f && Mathf.Abs(a - own) < best) { best = Mathf.Abs(a - own); pick = a - 0.25f * Mathf.Abs(miss) / Mathf.Max(0.0001f, Mathf.Abs(miss - prev)); } prev = miss; }
            if (best < 1e8f) return (flat * Mathf.Cos(pick * Mathf.Deg2Rad) + Vector3.up * Mathf.Sin(pick * Mathf.Deg2Rad)) * s; }
        return was;
    }
    // same, but keeps the angle and finds the speed
    public static Vector3 ArcAt(Vector3 d, float own, float speed, float hold) {
        var flat = new Vector3(d.x, 0, d.z); float h = flat.magnitude, best = 1e9f, pick = 0; if (h < 1f) return d.normalized * speed; flat /= h; float c = Mathf.Cos(own * Mathf.Deg2Rad), si = Mathf.Sin(own * Mathf.Deg2Rad);
        for (float s = speed * 0.3f; s < speed * 2.5f; s += 0.05f) { float t = h / (s * c), q = Mathf.Max(0f, t - hold), miss = Mathf.Abs(s * si * t - 4.905f * q * q - d.y); if (miss < best) { best = miss; pick = s; } }
        return best < 2f ? (flat * c + Vector3.up * si) * pick : Vector3.zero;
    }
    public static void Aim(MonoBehaviour m, PlayerManager pm, ref Vector3 v, ref Vector3 start) {
        var l = m.GetComponent<MPLaunch>(); if (!MP.On || !l || (l.How != 1 && l.How != 4 && l.How != 8) || !pm) return; float hold = (float)AccessTools.DeclaredField(m.GetType(), "Timer").GetValue(m), sp = (float)AccessTools.DeclaredField(m.GetType(), "Speed").GetValue(m);
        var d = Target(m) + Vector3.up * 0.4f - pm.transform.position; var at = Vector3.zero; if (l.How == 4) { var j = m as JumpPanel; at = ArcAt(d, j ? (float)AccessTools.DeclaredField(typeof(JumpPanel), "YOffset").GetValue(j) : Mathf.Atan2(v.y, new Vector2(v.x, v.z).magnitude) * Mathf.Rad2Deg, sp, hold); }
        v = at != Vector3.zero ? at : Arc(d, v, sp, hold); start = v.normalized; var f = new Vector3(v.x, 0, v.z); if (f.sqrMagnitude > 0.01f) pm.transform.forward = f.normalized;
    }
}
[HarmonyPatch] static class LayoutPatches {
    [HarmonyPatch(typeof(Spring), "StateSpringStart"), HarmonyPostfix] static void Aim1(Spring __instance, PlayerManager ___PM, ref Vector3 ___LaunchVelocity, ref Vector3 ___StartLaunchVelocity) { MPLaunch.Aim(__instance, ___PM, ref ___LaunchVelocity, ref ___StartLaunchVelocity); }
    [HarmonyPatch(typeof(JumpPanel), "StateJumpPanelStart"), HarmonyPostfix] static void Aim2(JumpPanel __instance, PlayerManager ___PM, ref Vector3 ___LaunchVelocity, ref Vector3 ___StartLaunchVelocity) { MPLaunch.Aim(__instance, ___PM, ref ___LaunchVelocity, ref ___StartLaunchVelocity); }
    [HarmonyPatch(typeof(SETImporter), "InstantiateResource"), HarmonyPrefix] static bool Inst(string Path, ref GameObject __result) { if (!Layout.Making) return true; __result = Layout.Spawn(Path); return false; }
    // A warp hole works for every racer, not just the first one there.
    static readonly Dictionary<long, float> warped = new Dictionary<long, float>();
    [HarmonyPatch(typeof(Common_WarpHole), "OnTriggerEnter"), HarmonyPrefix] static bool Warp(Common_WarpHole __instance, Collider __0) {
        if (!MP.On) return true; var p = __0 ? __0.GetComponent<PlayerBase>() : null; var s = p ? MP.Of(p) : null; if (s == null || (Net.On && s.id != 0)) return false;
        long k = (long)__instance.GetInstanceID() * 8 + s.id; float t; if (warped.TryGetValue(k, out t) && Time.time - t < 4f) return false; warped[k] = Time.time; __instance.Warped = false; return true;
    }
    [HarmonyPatch(typeof(EventStation), "SetFunction"), HarmonyPrefix] static bool Func(EventStation __instance, string __0, string __1, string __2, GameObject __3) { return Layout.Fire(__instance, __0, __1, __2, __3); }
}
