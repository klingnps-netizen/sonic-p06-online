// Online play for up to five people. One player hosts; the host's PC decides characters, starts, lives and winners and passes messages on.
// Every PC runs its own player at full quality. Everyone else is a "puppet": the same character, driven by what its owner's PC reports.
using System; using System.Collections; using System.Collections.Generic; using System.IO; using System.Linq; using System.Reflection; using System.Text;
using BepInEx; using HarmonyLib; using UnityEngine; using UnityEngine.SceneManagement; using UnityEngine.UI;

// A way of getting bytes to another player. SteamLink is the real one.
public abstract class Link { public ulong MyId; public abstract void Send(ulong to, byte[] d, bool reliable); public abstract bool Recv(out ulong from, out byte[] d); public virtual bool Allowed(ulong who) { return true; } public virtual bool Here(ulong who) { return true; } public virtual void Drop(ulong who) { } public virtual void Tick() { } public virtual void Close() { } }

public static class W { // compact values
    public static void V(this BinaryWriter w, Vector3 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
    public static Vector3 V(this BinaryReader r) { return Safe(new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle())); }
    public static void H(this BinaryWriter w, float f) { w.Write(Mathf.FloatToHalf(f)); }
    public static float H(this BinaryReader r) { float f = Mathf.HalfToFloat(r.ReadUInt16()); return float.IsNaN(f) || float.IsInfinity(f) ? 0f : f; }
    public static void H3(this BinaryWriter w, Vector3 v) { w.H(v.x); w.H(v.y); w.H(v.z); }
    public static Vector3 H3(this BinaryReader r) { return new Vector3(r.H(), r.H(), r.H()); }
    public static void Q(this BinaryWriter w, Quaternion q) { w.Write((short)(q.x * 32767)); w.Write((short)(q.y * 32767)); w.Write((short)(q.z * 32767)); w.Write((short)(q.w * 32767)); }
    public static Quaternion Q(this BinaryReader r) { var q = new Quaternion(r.ReadInt16() / 32767f, r.ReadInt16() / 32767f, r.ReadInt16() / 32767f, r.ReadInt16() / 32767f); float m = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w); return m < 0.1f ? Quaternion.identity : new Quaternion(q.x / m, q.y / m, q.z / m, q.w / m); }
    static Vector3 Safe(Vector3 v) { for (int i = 0; i < 3; i++) if (float.IsNaN(v[i]) || float.IsInfinity(v[i]) || Mathf.Abs(v[i]) > 1e6f) throw new InvalidDataException("bad position"); return v; }
    public static string S(this BinaryReader r, int max) { var s = r.ReadString(); s = new string(s.Where(c => !char.IsControl(c) || c == '\n').ToArray()); return s.Length > max ? s.Substring(0, max) : s; }
}

public static class Net {
    public const int Max = 5; public const string Version = "P06-Online-6";
    public enum St { Off, Joining, Lobby, Loading, Playing }
    public enum PV { Hit, Stun, Knock, Hold, Release, Throw, Freed, Counted }
    public class Peer { public ulong id; public int no, pick = -1, sum, count; public string name = "Player"; public bool loaded; public float seen; public Slot slot; public Puppet pup; public string Char { get { return pick < 0 ? "" : MPSetup.Chars[pick, 0]; } } }
    // lobby -> everyone (1-31), in-stage (32+): [type][run][from][to] then the content
    const byte Hello = 1, Pick = 2, Loaded = 3, Bye = 4, Ping = 5, LobbyMsg = 10, Refuse = 11, Start = 12, Go = 13, LivesMsg = 14, EndMsg = 15, ToLobbyMsg = 16;
    public const byte GState = 32, GTrig = 33, GBits = 34, GSound = 35, GFx = 36, GSpawn = 37, GFree = 38, GEnd = 39, GHit = 40, GEvent = 41, GEnemy = 42, GKill = 43, GPvp = 44, GFields = 45, GCarry = 46, GFlash = 47, GGroup = 48, GCheck = 49, GFinish = 60, GDied = 61, GOneUp = 62;

    public static St State; public static bool IsHost, GoSignal, Applying; public static Link L; public static int Me; public static readonly List<Peer> P = new List<Peer>(); public static string Notice = "";
    public static MPMode Mode = MPMode.TagStory; public static int StageIx; public static byte Run; static ulong hostId; static float nextPing, nextSend, loadStart, joinStart; static bool ending; static MainMenu menu; static bool wantLobby;
    public static bool On { get { return MP.On && State >= St.Loading; } }
    public static bool Active { get { return State != St.Off; } }
    public static Peer Mine { get { return P.FirstOrDefault(p => p.no == Me); } }
    public static Peer ByNo(int no) { foreach (var p in P) if (p.no == no) return p; return null; }
    public static bool Known(ulong id) { return ById(id) != null || (!IsHost && id == hostId && State != St.Off); }
    static Peer ById(ulong id) { foreach (var p in P) if (p.id == id) return p; return null; }
    public static Slot SlotOf(int no) { var p = ByNo(no); return p == null ? null : p.slot; }
    public static int NoOf(Slot s) { foreach (var p in P) if (p.slot == s) return p.no; return -1; }
    public static long BytesOut, BytesIn; public static int BadPackets;

    public static void Boot() { new Harmony("local.p06.multiplayer.net").PatchAll(typeof(NetEarly)); var g = new GameObject("NetRunner"); UnityEngine.Object.DontDestroyOnLoad(g); g.AddComponent<NetRunner>(); }

    // ---- hosting and joining ----
    public static void Host(Link l, string name) { Leave(false); L = l; IsHost = true; Me = 0; State = St.Lobby; Notice = ""; Application.runInBackground = true; P.Add(new Peer { id = l.MyId, no = 0, name = Clean(name), seen = Now }); NetUI.Refresh(); }
    public static void Join(Link l, ulong host, string name) {
        Leave(false); L = l; IsHost = false; hostId = host; State = St.Joining; Notice = ""; joinStart = Now; Application.runInBackground = true;
        myName = Clean(name); SayHello(); NetUI.Refresh();
    }
    static string myName; static void SayHello() { Raw(hostId, Pack(Hello, w => { w.Write(Version); w.Write(GameHash()); w.Write(myName); }), true); }
    static string Clean(string s) { s = new string((s ?? "").Where(c => !char.IsControl(c) && c != '<' && c != '>').ToArray()).Trim(); return s.Length == 0 ? "Player" : s.Length > 20 ? s.Substring(0, 20) : s; }
    static string hash; static string GameHash() { if (hash == null) using (var f = File.OpenRead(typeof(PlayerBase).Assembly.Location.Length > 0 ? typeof(PlayerBase).Assembly.Location : Path.Combine(Paths.ManagedPath, "Assembly-CSharp.dll"))) using (var m = System.Security.Cryptography.MD5.Create()) hash = BitConverter.ToString(m.ComputeHash(f)).Replace("-", ""); return hash; }
    public static void Leave(bool tell) {
        if (L != null) { if (tell) { try { if (IsHost) Cast(Pack(Bye, null), true); else if (State != St.Off) Raw(hostId, Pack(Bye, null), true); } catch (Exception e) { MP.Log.LogWarning("Leaving: " + e.Message); } } L.Close(); }
        L = null; P.Clear(); State = St.Off; IsHost = false; GoSignal = false; ending = false; wantLobby = false; Social.LobbyClosed();
    }
    // Leave from the pause menu: the host takes everyone back to the lobby, others drop out.
    public static void Quit() { if (IsHost) HostToLobby(); else { Leave(true); Notice = "You left the game."; MP.ToMenu(); wantLobby = true; } }
    static void Lost(string why) { bool stage = MP.On; Leave(false); Notice = why; MP.Log.LogInfo("Online: " + why); if (stage) { MP.ToMenu(); wantLobby = true; } else NetUI.Refresh(); }
    public static void MenuReady(MainMenu m) { menu = m; if (State == St.Lobby || wantLobby) { wantLobby = false; MP.Run.StartCoroutine(OpenSoon(m)); } }
    static IEnumerator OpenSoon(MainMenu m) { yield return null; if (m) NetUI.Show(m, State == St.Lobby ? NetUI.Page.Lobby : NetUI.Page.Online); }

    public static bool Taken(int c, int byNo) { return P.Any(p => p.no != byNo && p.pick == c); }
    public static void ChooseCharacter(int c) { if (State != St.Lobby) return; if (IsHost) SetPick(Mine, c); else Raw(hostId, Pack(Pick, w => w.Write((sbyte)c)), true); }
    static void SetPick(Peer p, int c) { if (p == null || State != St.Lobby || c < -1 || c >= MPSetup.Chars.GetLength(0)) return; if (c < 0 || !Taken(c, p.no)) p.pick = c; SendLobby(); } // first come, first served
    public static void SetMatch(MPMode m, int stage) { if (!IsHost || State != St.Lobby) return; Mode = m; StageIx = (stage + Stages.All.Length) % Stages.All.Length; SendLobby(); }
    public static string WhyNotStart() { return P.Count < 2 ? "Waiting for a friend to join" : P.Any(p => p.pick < 0) ? "Waiting for everyone to pick a character" : null; }
    static void SendLobby() {
        foreach (var to in P) if (to.no != Me) { int you = to.no; Raw(to.id, Pack(LobbyMsg, w => { w.Write((byte)you); w.Write((byte)Mode); w.Write((byte)StageIx); w.Write((byte)P.Count); foreach (var p in P) { w.Write((byte)p.no); w.Write((sbyte)p.pick); w.Write(p.name); } }), true); }
        Social.LobbyChanged(P.Count); NetUI.Refresh();
    }
    public static bool StartMatch() { if (!IsHost || State != St.Lobby || WhyNotStart() != null) return false; MP.Lives = Lives0; MP.StoryIndex = MP.Emeralds = 0; HostLoad(Mode == MPMode.TagStory ? Stages.Story[0] : Stages.All[StageIx].scene); return true; }
    static void HostLoad(string scene) { Run++; Cast(Pack(Start, w => { w.Write(Run); w.Write((byte)Mode); w.Write(scene); w.Write((byte)MP.StoryIndex); w.Write((byte)Mathf.Clamp(MP.Lives, 0, 255)); }), true); BeginStage(scene); }
    static void HostToLobby() { Cast(Pack(ToLobbyMsg, null), true); BackToLobby(); }
    static void BackToLobby() { State = St.Lobby; foreach (var p in P) { p.loaded = false; p.slot = null; p.pup = null; } ending = false; MP.ToMenu(); if (IsHost) SendLobby(); }

    static void BeginStage(string scene) {
        MP.EnsurePatched(); NetUI.CloseAll(); State = St.Loading; GoSignal = false; ending = false; loadStart = Now; foreach (var p in P) { p.loaded = false; p.pup = null; p.seen = Now; }
        // slot 0 is always the player at this PC
        var l = new List<Slot>(); foreach (var p in P.OrderBy(x => x.no == Me ? -1 : x.no)) { var s = new Slot { id = l.Count, prefab = MPSetup.Chars[p.pick, 1], metal = p.pick == 1 }; p.slot = s; l.Add(s); }
        MP.S = l.ToArray(); MP.Mode = Mode; MP.On = true; FullPower(true); World.Clear(); Proj.Clear(); MP.LoadStage(scene);
    }
    // Everyone gets every gem and upgrade online, whatever their own save has. The save itself is put back afterwards and is never written.
    static GameData.GlobalData mySave; static bool swapped;
    public static readonly string[] Upgrades = { "aqa_sd", "aqa_sd_clear", "aqa_sn", "aqa_sn_clear", "aqa_sv", "aqa_sv_clear", "credits_played", "csc_sd", "csc_sd_clear", "csc_sn", "csc_sn_clear", "csc_sv", "csc_sv_clear", "dtd_sd", "dtd_sd_clear", "dtd_sn", "dtd_sn_clear", "dtd_sv", "dtd_sv_clear", "equip_shadow_boost_lv4", "equip_silver_upgrade_lv1", "equip_silver_upgrade_lv2", "equip_silver_upgrade_lv3", "flc_sd", "flc_sd_clear", "flc_sn", "flc_sn_clear", "flc_sv", "flc_sv_clear", "got_sd_reward", "got_sn_reward", "got_sv_reward", "kdv_sd", "kdv_sd_clear", "kdv_sn", "kdv_sn_clear", "kdv_sv", "kdv_sv_clear", "rct_sd", "rct_sd_clear", "rct_sn", "rct_sn_clear", "rct_sv", "rct_sv_clear", "stg_sd_all_clear", "stg_sn_all_clear", "stg_sv_all_clear", "tpj_rg", "tpj_rg_clear", "tpj_sn", "tpj_sn_clear", "tpj_sv", "tpj_sv_clear", "wap_sd", "wap_sd_clear", "wap_sn", "wap_sn_clear", "wap_sv", "wap_sv_clear", "wvo_bz", "wvo_bz_clear", "wvo_sd", "wvo_sd_clear", "wvo_sn", "wvo_sn_clear", "wvo_tl", "wvo_tl_clear" };
    static void FullPower(bool on) {
        var g = Singleton<GameData>.Instance; if (on == swapped) return; swapped = on; if (!on) { g.Game = mySave; return; }
        mySave = g.Game; var f = default(GameData.GlobalData); f.ObtainedGems = new List<int> { 0, 1, 2, 3, 4, 5, 6, 7, 8 }; f.StageRecords = new List<StageData>(); f.Flags = new HashSet<string>(Upgrades); f.LastSave = mySave.LastSave; f.Banner = mySave.Banner; g.Game = f;
    }
    public static void StageOver() { FullPower(false); World.Clear(); Proj.Clear(); hud = null; foreach (var p in P) p.pup = null; }

    // ---- packets ----
    static readonly MemoryStream ms = new MemoryStream(); static readonly BinaryWriter bw = new BinaryWriter(ms, Encoding.UTF8);
    public static byte[] Pack(byte type, Action<BinaryWriter> body) { ms.SetLength(0); bw.Write(type); if (body != null) body(bw); bw.Flush(); return ms.ToArray(); }
    static void Raw(ulong to, byte[] d, bool rel) { if (L == null) return; BytesOut += d.Length; L.Send(to, d, rel); }
    static void Cast(byte[] d, bool rel, int except = -1) { foreach (var p in P.ToArray()) if (p.no != Me && p.no != except) Raw(p.id, d, rel); }
    public static void Game(byte type, bool rel, Action<BinaryWriter> body, int to = 255) {
        if (!On) return; var d = Pack(type, w => { w.Write(Run); w.Write((byte)Me); w.Write((byte)to); body(w); });
        if (!IsHost) Raw(hostId, d, rel); else if (to == 255) Cast(d, rel); else if (to == Me) Handle(Mine, d); else { var p = ByNo(to); if (p != null) Raw(p.id, d, rel); }
    }
    static int Lives0 { get { return 3 + P.Count; } } // shared by the whole team
    static float Now { get { return Time.realtimeSinceStartup; } }

    public static void Tick() {
        if (L == null) return; L.Tick(); ulong from; byte[] d; int n = 0;
        while (L != null && n++ < 2000 && L.Recv(out from, out d)) {
            BytesIn += d.Length; if (d.Length < 1 || d.Length > 16384) continue;
            try { OnPacket(from, d); } catch (Exception e) { Applying = false; if (BadPackets++ < 20) MP.Log.LogWarning("Online: skipped a bad message (type " + d[0] + "): " + (e.InnerException ?? e)); }
        }
        if (L == null) return; float t = Now;
        if (t > nextPing) {
            nextPing = t + 1f; if (IsHost) Cast(Pack(Ping, null), false); else if (State == St.Joining) SayHello(); else Raw(hostId, Pack(Ping, null), false);
            float limit = State == St.Loading ? 120f : 20f;
            if (State == St.Joining && t - joinStart > 15f) { Lost("Couldn't reach that game. Check with the host that it's still open, then try again."); return; }
            if (IsHost) { foreach (var p in P.ToArray()) if (p.no != Me && (t - p.seen > limit || (t - p.seen > 3f && !L.Here(p.id)))) Gone(p, "lost connection"); } else if (State >= St.Lobby) { var h = ByNo(0); if (h != null && (t - h.seen > limit || (t - h.seen > 3f && !L.Here(hostId)))) { Lost("Lost connection to the host."); return; } }
        }
        if (IsHost && State == St.Loading && P.All(p => p.loaded)) { foreach (var p in P) if (p.sum != World.Sum) MP.Log.LogWarning("Online: " + p.name + "'s stage objects differ (" + p.count + " against " + World.Count + ")"); State = St.Playing; Cast(Pack(Go, w => w.Write(Run)), true); GoNow(); }
        if (State == St.Playing && MP.S[0].P && t > nextSend) { nextSend = Mathf.Max(nextSend + 0.05f, t - 0.05f); Local.Send(); World.Send(); }
    }
    static void GoNow() { State = St.Playing; GoSignal = true; MP.Log.LogInfo("Online: all " + P.Count + " players ready"); }
    static void Gone(Peer p, string why) {
        P.Remove(p); L.Drop(p.id); MP.Log.LogInfo("Online: " + p.name + " " + why); Feed(p.name + " " + why); RemovePuppet(p); if (!IsHost) return; SendLobby();
        if (State == St.Playing && !ending) { if (P.Count < 2) HostToLobby(); else CheckFinish(); }
    }
    static void RemovePuppet(Peer p) { if (p.pup != null) { p.pup.Remove(); p.pup = null; } if (p.slot != null) { MP.S = MP.S.Where(s => s != p.slot).ToArray(); for (int i = 0; i < MP.S.Length; i++) MP.S[i].id = i; MP.ClearCache(); p.slot = null; } }

    static void OnPacket(ulong from, byte[] d) {
        byte type = d[0]; var r = new BinaryReader(new MemoryStream(d, 1, d.Length - 1), Encoding.UTF8);
        if (IsHost) {
            var p = ById(from);
            if (type == Hello) {
                if (p != null) return; if (!L.Allowed(from)) return; string v = r.S(40), h = r.S(64), name = Clean(r.S(40));
                string no = State != St.Lobby ? "That game has already started." : P.Count >= Max ? "That game is full (5 players)." : v != Version ? "You and the host have different versions of the online mod." : h != GameHash() ? "You and the host have different versions of Sonic P-06." : null;
                if (no != null) { Raw(from, Pack(Refuse, w => w.Write(no)), true); return; }
                int k = Enumerable.Range(1, Max - 1).First(i => ByNo(i) == null); P.Add(new Peer { id = from, no = k, name = name, seen = Now }); MP.Log.LogInfo("Online: " + name + " joined as player " + (k + 1)); SendLobby(); return;
            }
            if (p == null) return; p.seen = Now;
            if (type == Ping) return; if (type == Bye) { Gone(p, "left"); return; } if (type == Pick) { SetPick(p, r.ReadSByte()); return; }
            if (type == Loaded) { if (r.ReadByte() == Run) { p.count = r.ReadInt32(); p.sum = r.ReadInt32(); p.loaded = true; } return; }
            if (type < 32 || d.Length < 4 || d[1] != Run || State < St.Loading) return;
            d[2] = (byte)p.no; int to = d[3]; // the host stamps who really sent it
            if (type >= GFinish) { HostEvent(p, type, r); return; }
            bool rel = type != GState && type != GEnemy && type != GCarry; if (to == 255) { Cast(d, rel, p.no); Handle(p, d); } else if (to == Me) Handle(p, d); else { var q = ByNo(to); if (q != null) Raw(q.id, d, rel); } return;
        }
        if (from != hostId) return; var hp = ByNo(0); if (hp != null) hp.seen = Now;
        switch (type) {
            case Refuse: Lost(r.S(120)); return;
            case Bye: Lost("The host closed the game."); return;
            case LobbyMsg: ReadLobby(r); return;
            case Start: { byte run = r.ReadByte(); var m = (MPMode)Mathf.Clamp(r.ReadByte(), 0, 2); var sc = r.S(20); int si = r.ReadByte(), li = r.ReadByte(); if (State == St.Joining || Mine == null || P.Any(p => p.pick < 0) || !Stages.All.Any(x => x.scene == sc)) return; Run = run; Mode = m; MP.StoryIndex = Mathf.Min(si, 6); MP.Emeralds = MP.StoryIndex; MP.Lives = li; BeginStage(sc); return; }
            case Go: if (r.ReadByte() == Run && State == St.Loading) GoNow(); return;
            case LivesMsg: if (r.ReadByte() == Run) MP.Lives = r.ReadByte(); return;
            case EndMsg: if (r.ReadByte() == Run && On) ShowEnd((EndKind)r.ReadByte(), r.ReadSByte(), r.ReadSingle(), r.S(400)); return;
            case ToLobbyMsg: if (State >= St.Loading) BackToLobby(); return;
            case Ping: return;
        }
        if (type >= 32 && type < GFinish && d.Length >= 4 && d[1] == Run && State >= St.Loading) { var p = ByNo(d[2]); if (p != null && p.no != Me) Handle(p, d); }
    }
    static void ReadLobby(BinaryReader r) {
        int me = r.ReadByte(); var m = (MPMode)Mathf.Clamp(r.ReadByte(), 0, 2); int st = Mathf.Min(r.ReadByte(), Stages.All.Length - 1), n = Mathf.Min(r.ReadByte(), Max); var keep = new HashSet<int>();
        for (int i = 0; i < n; i++) { int no = r.ReadByte(), pick = r.ReadSByte(); string nm = Clean(r.S(40)); if (no >= Max || pick >= MPSetup.Chars.GetLength(0)) throw new InvalidDataException("bad lobby"); keep.Add(no); var p = ByNo(no); if (p == null) P.Add(p = new Peer { no = no, seen = Now, id = no == 0 ? hostId : 0 }); p.pick = pick; p.name = nm; }
        foreach (var p in P.ToArray()) if (!keep.Contains(p.no)) { P.Remove(p); Feed(p.name + " left"); RemovePuppet(p); }
        P.Sort((a, b) => a.no.CompareTo(b.no)); Me = me; Mode = m; StageIx = st; if (State == St.Joining) { State = St.Lobby; Notice = ""; MP.Log.LogInfo("Online: joined as player " + (Me + 1)); if (menu) NetUI.Show(menu, NetUI.Page.Lobby); } NetUI.Refresh();
    }

    // ---- match flow ----
    public static void StageLoaded() { if (IsHost) { Mine.loaded = true; Mine.sum = World.Sum; } else Raw(hostId, Pack(Loaded, w => { w.Write(Run); w.Write(World.Count); w.Write(World.Sum); }), true); }
    public static void LocalFinish(Slot s) { float t = s.finishTime; MP.Run.Say(s, MP.Battle ? "GOAL!" : "GOAL! WAITING FOR YOUR TEAM", 999f); if (IsHost) Finished(Mine, t); else Game(GFinish, true, w => w.Write(t), 0); }
    public static void Died() { if (IsHost) LoseLife(); else Game(GDied, true, w => { }, 0); }
    public static void OneUp() { if (IsHost) { MP.Lives++; SendLives(); } else Game(GOneUp, true, w => { }, 0); }
    static void SendLives() { Cast(Pack(LivesMsg, w => { w.Write(Run); w.Write((byte)Mathf.Clamp(MP.Lives, 0, 255)); }), true); }
    static void LoseLife() { if (ending || MP.Battle) return; if (--MP.Lives < 0) { MP.Lives = 0; HostEnd(EndKind.GameOver, -1, 0); } else SendLives(); }
    static void HostEvent(Peer p, byte type, BinaryReader r) { r.ReadBytes(3); if (type == GFinish) Finished(p, r.ReadSingle()); else if (type == GDied) LoseLife(); else if (type == GOneUp && !MP.Battle && !ending) { MP.Lives = Mathf.Min(MP.Lives + 1, 99); SendLives(); } }
    static float lastTime; static void Finished(Peer p, float t) { if (State != St.Playing || ending || p.slot == null) return; p.slot.finished = true; lastTime = t; if (MP.Battle) HostEnd(EndKind.Winner, p.no, t); else { Feed(p.name + " reached the goal"); CheckFinish(); } }
    static void CheckFinish() { if (!ending && !MP.Battle && State == St.Playing && P.All(p => p.slot != null && p.slot.finished)) HostEnd(Mode == MPMode.TagStory ? MP.StoryIndex + 1 >= Stages.Story.Length ? EndKind.AllClear : EndKind.Emerald : EndKind.Clear, -1, lastTime); }
    public enum EndKind : byte { Winner, Clear, Emerald, AllClear, GameOver }
    static void HostEnd(EndKind k, int no, float t) {
        ending = true; var order = P.OrderBy(p => p.no == no ? -1f : p.no == Me ? MP.Run.LeftNow : p.pup != null ? p.pup.Left : 9999f).ToArray(); var sb = new StringBuilder();
        if (k == EndKind.Winner) for (int i = 0; i < order.Length; i++) sb.Append(i + 1).Append(". ").Append(order[i].name).Append(" (").Append(order[i].Char).Append(")   hits ").Append(order[i].slot.hits).Append('\n');
        string txt = sb.ToString(); Cast(Pack(EndMsg, w => { w.Write(Run); w.Write((byte)k); w.Write((sbyte)no); w.Write(t); w.Write(txt); }), true); ShowEnd(k, no, t, txt);
    }
    static void ShowEnd(EndKind k, int no, float t, string txt) {
        MP.Run.StopPlay(); foreach (var g in UnityEngine.Object.FindObjectsOfType<GoalRing>()) if (!g.IsTriggered && k != EndKind.GameOver) g.ActivateGoal(); var w = ByNo(no); if (k == EndKind.Emerald || k == EndKind.AllClear) MP.Emeralds = MP.StoryIndex + 1;
        string big = k == EndKind.Winner ? (no == Me ? "YOU WIN!" : (w == null ? "PLAYER" : w.name.ToUpper()) + " WINS!") : k == EndKind.Clear ? "STAGE CLEAR!" : k == EndKind.Emerald ? "CHAOS EMERALD GET!" : k == EndKind.AllClear ? "ALL 7 CHAOS EMERALDS!" : "GAME OVER";
        string small = k == EndKind.Winner ? global::Game.FormatTime(t) + "\n" + txt : k == EndKind.Emerald ? MP.Emeralds + " OF 7      Lives " + MP.Lives : k == EndKind.AllClear ? "You cleared Tag Story together" : k == EndKind.Clear ? global::Game.FormatTime(t) : "Out of lives"; MP.Log.LogInfo("Online: " + big + " " + small.Replace('\n', '|'));
        MP.Run.StartCoroutine(After(k, big, small));
    }
    static IEnumerator After(EndKind k, string big, string small) {
        MP.Run.Big(big, small); yield return new WaitForSecondsRealtime(k == EndKind.Emerald ? 4f : 1.5f); if (!IsHost) { MP.Run.Big(big, small + (k == EndKind.Emerald ? "" : "\nWaiting for the host...")); yield break; }
        if (k == EndKind.Emerald) { MP.StoryIndex++; HostLoad(Stages.Story[MP.StoryIndex]); yield break; } if (k == EndKind.AllClear) { MP.Run.AskHost(big, small + "\nA: back to the lobby", ok => HostToLobby()); yield break; }
        MP.Run.AskHost(big, small + "\nA: play again      B: back to the lobby", ok => { if (!ok) { HostToLobby(); return; } if (k != EndKind.Winner) MP.Lives = Mathf.Max(MP.Lives, Lives0); if (k == EndKind.GameOver) MP.StoryIndex = MP.Emeralds = 0; HostLoad(k == EndKind.GameOver && Mode == MPMode.TagStory ? Stages.Story[0] : MP.Scene); });
    }
    // "Restart" in the pause menu: back to your last checkpoint, without stopping anyone else.
    public static void PauseRestart() { var s = MP.S[0]; if (s.Hud.Pause) UnityEngine.Object.Destroy(s.Hud.Pause.gameObject); s.Hud.IsPaused = false; s.Hud.Pause = null; Singleton<GameManager>.Instance.GameState = GameManager.State.Playing; if (!s.finished && !s.respawning && !MP.Over) MP.Run.NetRespawn(); }

    // ---- players ----
    public static void BindLocal(PlayerBase p) { Local.Bind(p); }
    public static void BuildPuppets(Transform start, StageManager sm) { foreach (var p in P) if (p.no != Me) { p.pup = new Puppet(p, StagePatches.Side(start, (p.no - 2) * 0.35f), start.rotation, sm); } MP.Ctx = 0; }
    public static GameObject Make(GameObject prefab, Vector3 pos, Quaternion rot, object self) { var g = UnityEngine.Object.Instantiate(prefab, pos, rot); if (On && !Applying && MP.S[0].P && MP.Owner(self) == 0) Proj.Made(prefab, g); return g; }

    // ---- player against player: the PC of the player being hit decides ----
    public static void SendPvp(Slot to, PV k, Vector3 v, float n, bool full) { int no = NoOf(to); if (no >= 0) Game(GPvp, true, w => { w.Write((byte)k); w.V(v); w.Write(n); w.Write(full); }, no); }
    public static void Freed(int holder) { if (holder >= 0 && ByNo(holder) != null) Game(GPvp, true, w => { w.Write((byte)PV.Freed); w.V(Vector3.zero); w.Write(0f); w.Write(false); }, holder); }
    public static void HitDone(Slot a, bool ko) { int no = NoOf(a); if (no >= 0) SendPvp(a, PV.Counted, Vector3.zero, ko ? 1 : 0, false); }
    static void OnPvp(Peer p, BinaryReader r) {
        var k = (PV)r.ReadByte(); var v = r.V(); float n = r.ReadSingle(); bool full = r.ReadBoolean(); var me = MP.S[0]; if (!MP.Battle || p.slot == null || !me.P || !me.Hurt) return;
        switch (k) {
            case PV.Hit: Pvp.Hit(p.slot, me, Vector3.ClampMagnitude(v, 100f), Mathf.Clamp((int)n, 0, 10)); break;
            case PV.Stun: Pvp.Stun(p.slot, me, full); break;
            case PV.Knock: Pvp.Knock(me, v, Mathf.Clamp(n, 0f, 30f)); break;
            case PV.Hold: if (p.pup != null && !me.Hurt.Held && !me.P.IsDead && !me.finished && !me.respawning && Pvp.Tier(me.P) < 3) { me.Hurt.holder = p.no; me.Hurt.Hold(p.pup.Hand); } else Freed(p.no); break;
            case PV.Release: if (me.Hurt.Held && me.Hurt.holder == p.no) me.Hurt.Hold(null); break;
            case PV.Throw: if (me.Hurt.Held && me.Hurt.holder == p.no) { me.Hurt.Hold(null); me.lastHit = 0; Pvp.Hit(p.slot, me, Vector3.ClampMagnitude(v, 100f), 10); } break;
            case PV.Freed: p.slot.Hurt.Released(); break;
            case PV.Counted: me.hits++; if (n > 0) Feed("You knocked out " + p.name); break;
        }
    }
    static void Handle(Peer p, byte[] d) {
        var r = new BinaryReader(new MemoryStream(d, 4, d.Length - 4), Encoding.UTF8); if (!MP.S[0].P || p == null) return; byte t = d[0];
        if (t == GPvp) { OnPvp(p, r); return; } if (t >= GHit && t != GFields) { World.Receive(p, t, r); return; } if (p.pup != null) p.pup.Receive(t, r);
    }

    // ---- on-screen names and standings ----
    class Hud { public Transform root; public Text feed, board; public Dictionary<int, Text> tag = new Dictionary<int, Text>(); } static Hud hud; static readonly List<KeyValuePair<float, string>> feed = new List<KeyValuePair<float, string>>();
    public static readonly Color[] Colors = { new Color(0.45f, 0.75f, 1f), new Color(1f, 0.6f, 0.4f), new Color(0.55f, 1f, 0.55f), new Color(1f, 0.9f, 0.35f), new Color(0.95f, 0.6f, 1f) };
    public static void Feed(string s) { feed.Add(new KeyValuePair<float, string>(Now + 5f, s)); if (feed.Count > 4) feed.RemoveAt(0); }
    public static void BuildHud(Transform top) {
        feed.Clear(); hud = new Hud { root = top }; hud.feed = MPRunner.MakeText(top, 20, TextAnchor.MiddleLeft, Color.white); hud.feed.rectTransform.offsetMin = new Vector2(30, 60); hud.board = MPRunner.MakeText(top, 18, TextAnchor.UpperRight, Color.white); hud.board.rectTransform.offsetMax = new Vector2(-24, -110); hud.feed.text = hud.board.text = "";
        foreach (var p in P) if (p.no != Me) { var t = MPRunner.MakeText(top, 18, TextAnchor.LowerCenter, Colors[p.no]); t.supportRichText = false; t.rectTransform.anchorMin = t.rectTransform.anchorMax = Vector2.zero; t.rectTransform.sizeDelta = new Vector2(10, 10); t.text = ""; hud.tag[p.no] = t; } hud.feed.supportRichText = false; hud.board.supportRichText = false;
    }
    public static void HudUpdate(float left) {
        if (hud == null || !hud.root) return; feed.RemoveAll(f => Now > f.Key); hud.feed.text = string.Join("\n", feed.Select(f => f.Value).ToArray()); var cam = MP.S[0].Cam ? MP.S[0].Cam.Camera : null; float k = 720f / Screen.height;
        foreach (var e in hud.tag) {
            var p = ByNo(e.Key); var s = p == null ? null : p.slot; if (s == null || !s.P || !cam || p.pup == null || !p.pup.Seen || MP.Over) { e.Value.text = ""; continue; }
            var at = s.P.transform.position + Vector3.up * 1.3f; var v = cam.WorldToScreenPoint(at); if (v.z < 0.5f) { e.Value.text = ""; continue; }
            e.Value.rectTransform.anchoredPosition = new Vector2(v.x * k, v.y * k); e.Value.text = p.name + (v.z > 15f ? "  " + v.z.ToString("0") + "m" : "") + (s.finished ? "  GOAL" : "");
        }
        if (MP.Over) { hud.board.text = ""; return; } var sb = new StringBuilder(); int i = 1; foreach (var p in P.OrderBy(q => q.slot != null && q.slot.finished ? -1f : q.no == Me ? left : q.pup != null ? q.pup.Left : 9999f)) { float m = p.no == Me ? left : p.pup != null ? p.pup.Left : 0; sb.Append(MP.Battle ? i++ + ".  " : "").Append(p.name).Append(p.no == Me ? " (you)" : "").Append(p.slot != null && p.slot.finished ? "   GOAL" : "   " + m.ToString("0") + "m").Append('\n'); }
        hud.board.text = sb.ToString();
    }
}

public class NetRunner : MonoBehaviour {
    void Update() { Social.Tick(); Net.Tick(); if (Net.On) { foreach (var p in Net.P) if (p.pup != null) p.pup.Update(); World.Update(); } }
    void LateUpdate() { if (!Net.On) return; World.Follow(); Proj.Flush(); foreach (var p in Net.P) if (p.pup != null) p.pup.Late(); }
    void OnApplicationQuit() { Net.Leave(true); Social.Shutdown(); }
}

// Everything about one character object that others need to see, in an order that is the same on every PC.
public class Binding {
    const BindingFlags BF = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
    static readonly HashSet<string> Skip = new HashSet<string> { "PlayerPrefab", "PlayerNo", "AmigoIndex", "HasShield", "UseCharacterSway", "ComboScoreDiff", "ComboLevel", "ComboMinScore", "NewComboScoreDiff", "NewComboLevel", "ComboBonus", "NewComboBonus", "IdleIndex", "QueuedPress", "TriggerIndex" };
    static readonly HashSet<string> Floats = new HashSet<string> { "CurSpeed", "SinkPosition", "ComboShotTimer", "GrindSpeed" }, Vecs = new HashSet<string> { "AirMotionVelocity", "HomingDirection" };
    public readonly PlayerBase P; public readonly Transform[] T; public readonly Renderer[] R; public readonly AudioSource[] A; public readonly FieldInfo[] Small, F, V; public readonly AnimatorControllerParameter[] AP; public readonly List<string> Trig; public readonly Component Fx; public readonly MethodInfo[] FxM; public readonly HashSet<int> Own = new HashSet<int>();
    Dictionary<string, AudioClip> clips; readonly PlayerVoice[] voices;
    public Binding(PlayerBase p) {
        P = p; T = p.GetComponentsInChildren<Transform>(true).Where(t => !t.GetComponentInParent<CharacterTerrain>()).ToArray(); foreach (var t in T) Own.Add(t.GetInstanceID()); R = T.Select(t => t.GetComponent<Renderer>()).Where(r => r && !(r is ParticleSystemRenderer) && !(r is TrailRenderer)).ToArray(); A = T.SelectMany(t => t.GetComponents<AudioSource>()).ToArray(); voices = p.GetComponentsInChildren<PlayerVoice>(true);
        var l = new List<FieldInfo>(); for (var t = p.GetType(); t != typeof(MonoBehaviour); t = t.BaseType) l.AddRange(t.GetFields(BF)); l = l.OrderBy(f => f.DeclaringType.Name + "." + f.Name, StringComparer.Ordinal).ToList();
        Small = l.Where(f => (f.FieldType == typeof(bool) || f.FieldType == typeof(int) || f.FieldType.IsEnum) && !Skip.Contains(f.Name)).ToArray(); F = l.Where(f => f.FieldType == typeof(float) && Floats.Contains(f.Name)).ToArray(); V = l.Where(f => f.FieldType == typeof(Vector3) && Vecs.Contains(f.Name)).ToArray();
        var ap = p.Animator ? p.Animator.parameters : new AnimatorControllerParameter[0]; AP = ap.Where(a => a.type != AnimatorControllerParameterType.Trigger).ToArray(); Trig = ap.Where(a => a.type == AnimatorControllerParameterType.Trigger).Select(a => a.name).ToList();
        Fx = p.GetComponent<EffectsBase>(); FxM = Fx ? Methods(Fx.GetType()) : new MethodInfo[0];
    }
    static readonly Dictionary<Type, MethodInfo[]> fxm = new Dictionary<Type, MethodInfo[]>();
    public static MethodInfo[] Methods(Type t) { MethodInfo[] m; if (fxm.TryGetValue(t, out m)) return m; var l = new List<MethodInfo>(); for (var b = t; b != typeof(MonoBehaviour); b = b.BaseType) l.AddRange(b.GetMethods(BF).Where(IsFx)); return fxm[t] = l.OrderBy(x => x.DeclaringType.Name + "." + x.Name, StringComparer.Ordinal).ToArray(); }
    static readonly HashSet<Type> Args = new HashSet<Type> { typeof(int), typeof(bool), typeof(float), typeof(Vector3), typeof(Quaternion) };
    public static bool IsFx(MethodInfo m) { return m.ReturnType == typeof(void) && !m.IsVirtual && !m.IsStatic && (m.Name.StartsWith("Create") || m.Name.StartsWith("Play") || m.Name.StartsWith("Manage")) && m.Name != "CreateBreathFX" && m.GetParameters().All(a => Args.Contains(a.ParameterType)); }
    public static int Int(object v) { return v is bool ? ((bool)v ? 1 : 0) : Convert.ToInt32(v); }
    public void SetSmall(int i, int v) { var f = Small[i]; f.SetValue(P, f.FieldType == typeof(bool) ? (object)(v != 0) : f.FieldType.IsEnum ? Enum.ToObject(f.FieldType, v) : v); }
    public AudioClip Clip(string n) {
        AudioClip c; if (clips == null) { clips = new Dictionary<string, AudioClip>(); foreach (var m in P.GetComponentsInChildren<MonoBehaviour>(true)) if (m) for (var t = m.GetType(); t != typeof(MonoBehaviour) && t != null; t = t.BaseType) foreach (var f in t.GetFields(BF)) { if (f.FieldType == typeof(AudioClip)) Add((AudioClip)f.GetValue(m)); else if (f.FieldType == typeof(AudioClip[])) { var a = (AudioClip[])f.GetValue(m); if (a != null) foreach (var x in a) Add(x); } } }
        if (clips.TryGetValue(n, out c)) return c; foreach (var v in voices) { if (v.VoiceClip != null) foreach (var a in v.VoiceClip) foreach (var x in a) Add(x); if (v.WaitVoiceClip != null) foreach (var x in v.WaitVoiceClip) Add(x); } clips.TryGetValue(n, out c); return c;
    }
    void Add(AudioClip c) { if (c) clips[c.name] = c; }
    public bool Loop(int i) { return A[i].clip && A[i] != P.Audio && A[i] != P.VoicesAudio; }
}

// This PC's player: reports itself 20 times a second, plus one-off events as they happen.
public static class Local {
    public static Binding B; static int[] last; static byte[] lastBits;  public static int FxDepth; public static uint Tick;
    public static void Bind(PlayerBase p) { B = new Binding(p); last = null; lastBits = null; }
    static Component Mount(PlayerBase p, Slot s) {
        if (p.GetState() == "Balancer") foreach (var b in World.Balls) if (b && b.PM && b.PM.Base == p) return b; var sd = p as Shadow; if (sd && sd.CurVehicle && sd.GetState() == "Vehicle") return sd.CurVehicle;
        for (var t = p.transform.parent; t; t = t.parent) { var c = World.CompOn(t.gameObject); if (c) return c; } return null;
    }
    public static void Send() {
        var s = MP.S[0]; var p = s.P; if (B == null || B.P != p) return; var an = p.Animator; Tick++; var hud = s.Hud; var mt = Mount(p, s);
        Net.Game(Net.GState, false, w => {
            w.Write(Time.realtimeSinceStartup); w.V(p.transform.position); w.Q(p.transform.rotation); w.Q(p.Mesh ? p.Mesh.rotation : p.transform.rotation); w.H3(p._Rigidbody ? p._Rigidbody.velocity : Vector3.zero);
            w.Write((byte)((p.IsDead ? 1 : 0) | (s.finished ? 2 : 0) | (s.respawning ? 4 : 0) | (Time.time < s.safeUntil ? 8 : 0) | (mt ? 16 : 0) | (s.Hurt && s.Hurt.Held ? 32 : 0))); w.Write((ushort)Mathf.Clamp(s.rings, 0, 65535)); w.Write((byte)Mathf.Clamp(s.hits, 0, 255)); w.H(MP.Run.LeftNow); w.H(hud.ActionDisplay); w.H(hud.ChaosMaturityDisplay); w.H(hud.ESPMaturityDisplay);
            var g = hud.ActiveGemLevel; int n = g == null ? 0 : Mathf.Min(g.Length, 16); w.Write((byte)n); for (int i = 0; i < n; i++) w.Write((byte)g[i]);
            var si = an.GetCurrentAnimatorStateInfo(0); w.Write(si.fullPathHash); w.H(si.normalizedTime % 1f + (si.loop ? 0 : Mathf.Min(1, (int)si.normalizedTime))); w.H(an.speed);
            int bits = 0, k = 0; foreach (var a in B.AP) if (a.type == AnimatorControllerParameterType.Float) w.H(an.GetFloat(a.nameHash)); else if (a.type == AnimatorControllerParameterType.Int) w.Write((short)an.GetInteger(a.nameHash)); else if (k < 32) { if (an.GetBool(a.nameHash)) bits |= 1 << k; k++; } w.Write(bits);
            foreach (var f in B.F) w.H((float)f.GetValue(p)); foreach (var f in B.V) w.H3((Vector3)f.GetValue(p));
            if (mt) { w.Write(World.IdOf(mt)); w.V(mt.transform.position); w.Q(mt.transform.rotation); }
        });
        // values that only change now and then go separately, and only when they change
        if (last == null) { last = Enumerable.Repeat(int.MinValue, B.Small.Length).ToArray(); } var ch = new List<int>(); for (int i = 0; i < last.Length; i++) { int v = Binding.Int(B.Small[i].GetValue(p)); if (v != last[i]) { last[i] = v; ch.Add(i); } }
        if (ch.Count > 0) Net.Game(Net.GFields, true, w => { w.Write((ushort)ch.Count); foreach (var i in ch) { w.Write((ushort)i); w.Write(last[i]); } });
        var b = Bits(); if (lastBits == null || !b.SequenceEqual(lastBits)) { lastBits = b; Net.Game(Net.GBits, true, w => { w.Write((ushort)b.Length); w.Write(b); }); }
    }
    static byte[] Bits() {
        int n = B.T.Length + B.R.Length; var o = new byte[(n + 7) / 8 + B.A.Length]; int k = 0; foreach (var t in B.T) { if (t && t.gameObject.activeSelf) o[k >> 3] |= (byte)(1 << (k & 7)); k++; } foreach (var r in B.R) { if (r && r.enabled) o[k >> 3] |= (byte)(1 << (k & 7)); k++; }
        k = (n + 7) / 8; for (int i = 0; i < B.A.Length; i++) { var a = B.A[i]; o[k + i] = a && B.Loop(i) && a.isPlaying ? (byte)(1 + Mathf.RoundToInt(Mathf.Clamp01(a.volume) * 15)) : (byte)0; } return o;
    }
    public static void Trigger(string n) { int i = B.Trig.IndexOf(n); if (i >= 0) Net.Game(Net.GTrig, true, w => w.Write((byte)i)); }
    public static void Sound(AudioSource a, AudioClip c, float v) { int i = Array.IndexOf(B.A, a); if (i < 0 && a == B.P.VoicesAudio) i = 254; if (i >= 0 && c) Net.Game(Net.GSound, true, w => { w.Write((byte)i); w.Write(c.name); w.H(v); }); }
    public static void Effect(MethodBase m, object[] a) { int i = Array.IndexOf(B.FxM, m); if (i >= 0) Net.Game(Net.GFx, true, w => { w.Write((byte)i); foreach (var x in a) { if (x is int) w.Write((int)x); else if (x is bool) w.Write((bool)x); else if (x is float) w.Write((float)x); else if (x is Vector3) w.V((Vector3)x); else w.Q((Quaternion)x); } }); }
}

// Another player's character on this PC.
public class Puppet {
    struct Snap { public float t; public Vector3 pos, vel; public Quaternion rot, mesh; }
    readonly Net.Peer peer; public readonly Slot S; readonly Binding b; readonly List<Snap> buf = new List<Snap>(); float delay = float.MaxValue, lastT = -1; byte[] bits; public float Left = 9999f; public bool Seen { get { return buf.Count > 0; } } public readonly Transform Hand; readonly bool[] looping; float wrongAnim; int wantAnim; float wantTime; Vector3 speed; int mountId; Vector3 mPos; Quaternion mRot; float mUntil; Transform mount; int mountOf; readonly Dictionary<ushort, GameObject> made = new Dictionary<ushort, GameObject>();
    public Vector3 Speed { get { return speed; } } public Binding Bind { get { return b; } }
    public Puppet(Net.Peer p, Vector3 pos, Quaternion rot, StageManager sm) {
        peer = p; S = p.slot; MP.Ctx = S.id; var main = MP.S[0]; var go = (GameObject)UnityEngine.Object.Instantiate(Resources.Load("DefaultPrefabs/Player/" + S.prefab), pos, rot); go.name = S.prefab + " (online " + (p.no + 1) + ")"; var pl = S.P = go.GetComponent<PlayerBase>(); pl.enabled = false;
        b = new Binding(pl); looping = new bool[b.A.Length]; S.Hud = ((GameObject)UnityEngine.Object.Instantiate(Resources.Load("DefaultPrefabs/UI/UI_Retail"))).GetComponent<UI>(); S.Hud.gameObject.SetActive(false); S.Hud.StageManager = sm; S.Hud.PM = pl.PlayerManager; if (S.Hud.ActiveGemLevel == null || S.Hud.ActiveGemLevel.Length < 9) S.Hud.ActiveGemLevel = new int[9];
        pl.HUD = S.Hud; pl.Camera = main.Cam; pl.CameraFX = main.Cam.CameraEffects; pl.StageManager = sm; pl.PlayerNo = p.no; pl.IsVisible = true; if (pl.PlayerVoice) pl.PlayerVoice.Player = pl; if (pl.StateMachine) pl.StateMachine.enabled = false;
        foreach (var c in go.GetComponentsInChildren<Collider>(true)) c.enabled = false; if (pl._Rigidbody) { pl._Rigidbody.isKinematic = true; pl._Rigidbody.useGravity = false; pl._Rigidbody.interpolation = RigidbodyInterpolation.None; }
        if (S.metal) go.AddComponent<MetalSkin>(); foreach (var a in go.GetComponentsInChildren<AudioSource>(true)) { a.spatialBlend = 1f; a.minDistance = 6f; a.maxDistance = 70f; a.rolloffMode = AudioRolloffMode.Linear; a.dopplerLevel = 0f; }
        Hurtbox.Make(S); var h = new GameObject("Hand"); h.transform.SetParent(go.transform, false); h.transform.localPosition = new Vector3(0, 1.6f, 1.2f); Hand = h.transform; MP.ClearCache(); MP.Ctx = 0;
    }
    public void Remove() { foreach (var g in made.Values) if (g) UnityEngine.Object.Destroy(g); if (mount) UnityEngine.Object.Destroy(mount.gameObject); if (S.Hurt) UnityEngine.Object.Destroy(S.Hurt.gameObject); if (S.Hud) UnityEngine.Object.Destroy(S.Hud.gameObject); if (S.P) UnityEngine.Object.Destroy(S.P.gameObject); }
    public void Receive(byte type, BinaryReader r) {
        if (!S.P) return; var p = S.P; switch (type) {
            case Net.GState: State(r); return;
            case Net.GFields: { int n = r.ReadUInt16(); for (int i = 0; i < n; i++) { int k = r.ReadUInt16(), v = r.ReadInt32(); if (k < b.Small.Length) b.SetSmall(k, v); } return; }
            case Net.GBits: { int n = r.ReadUInt16(), want = (b.T.Length + b.R.Length + 7) / 8 + b.A.Length; var d = r.ReadBytes(n); if (d.Length != want) throw new InvalidDataException("character parts differ: " + n + " against " + want); bits = d; ApplyBits(); return; }
            case Net.GTrig: { int i = r.ReadByte(); if (i < b.Trig.Count) { p.Animator.SetTrigger(b.Trig[i]); wrongAnim = 0; } return; }
            case Net.GSound: { int i = r.ReadByte(); var c = b.Clip(r.S(80)); float v = Mathf.Clamp(r.H(), 0f, 5f); var a = i == 254 ? p.VoicesAudio : i < b.A.Length ? b.A[i] : null; if (a && c) { Net.Applying = true; try { a.PlayOneShot(c, v); } finally { Net.Applying = false; } } return; }
            case Net.GFx: { int i = r.ReadByte(); if (i >= b.FxM.Length) return; var m = b.FxM[i]; var a = m.GetParameters().Select(x => x.ParameterType == typeof(int) ? r.ReadInt32() : x.ParameterType == typeof(bool) ? r.ReadBoolean() : x.ParameterType == typeof(float) ? r.ReadSingle() : x.ParameterType == typeof(Vector3) ? (object)r.V() : r.Q()).ToArray(); Net.Applying = true; try { m.Invoke(b.Fx, a); } finally { Net.Applying = false; } return; }
            case Net.GSpawn: Proj.Spawn(this, made, r); return;
            case Net.GFree: { GameObject g; var id = r.ReadUInt16(); var pos = r.V(); var rot = r.Q(); var v = r.V(); if (made.TryGetValue(id, out g) && g) { g.transform.SetParent(null); g.transform.position = pos; g.transform.rotation = rot; var rb = g.GetComponent<Rigidbody>(); if (rb) { rb.isKinematic = false; rb.velocity = Vector3.ClampMagnitude(v, 200f); } } return; }
            case Net.GEnd: { GameObject g; var id = r.ReadUInt16(); if (made.TryGetValue(id, out g)) { made.Remove(id); if (g) { if (g == p.ShieldObject) { p.ShieldObject = null; p.HasShield = false; } UnityEngine.Object.Destroy(g); } } return; }
        }
    }
    void State(BinaryReader r) {
        float t = r.ReadSingle(), now = Time.realtimeSinceStartup; if (float.IsNaN(t) || t <= lastT) return; lastT = t; var p = S.P; var s = new Snap { t = t, pos = r.V(), rot = r.Q(), mesh = r.Q(), vel = r.H3() }; delay = Mathf.Min(delay == float.MaxValue ? now - t : delay + 0.0005f, now - t);
        if (buf.Count > 0 && Vector3.Distance(buf[buf.Count - 1].pos, s.pos) > 12f + buf[buf.Count - 1].vel.magnitude * 0.5f) buf.Clear(); buf.Add(s); if (buf.Count > 30) buf.RemoveAt(0);
        int f = r.ReadByte(); p.IsDead = (f & 1) != 0; S.finished = (f & 2) != 0; S.respawning = (f & 4) != 0; S.safeUntil = (f & 8) != 0 ? Time.time + 0.2f : 0f; S.Data._PlayerData.rings = r.ReadUInt16(); S.hits = r.ReadByte(); Left = r.H(); S.Hud.ActionDisplay = r.H(); S.Hud.ChaosMaturityDisplay = r.H(); S.Hud.ESPMaturityDisplay = r.H();
        int n = r.ReadByte(); for (int i = 0; i < n; i++) { int v = r.ReadByte(); if (i < S.Hud.ActiveGemLevel.Length) S.Hud.ActiveGemLevel[i] = v; }
        wantAnim = r.ReadInt32(); wantTime = r.H(); var an = p.Animator; an.speed = Mathf.Clamp(r.H(), 0f, 4f); var bools = new List<int>(); foreach (var a in b.AP) if (a.type == AnimatorControllerParameterType.Float) an.SetFloat(a.nameHash, r.H()); else if (a.type == AnimatorControllerParameterType.Int) an.SetInteger(a.nameHash, r.ReadInt16()); else bools.Add(a.nameHash);
        int bt = r.ReadInt32(); for (int i = 0; i < bools.Count && i < 32; i++) an.SetBool(bools[i], (bt >> i & 1) != 0);
        foreach (var x in b.F) x.SetValue(p, r.H()); foreach (var x in b.V) x.SetValue(p, r.H3()); if ((f & 16) != 0) { mountId = r.ReadInt32(); mPos = r.V(); mRot = r.Q(); mUntil = Time.time + 0.4f; }
        // If this copy's animation has drifted from its owner's for a moment, put it back in step.
        if (an.GetCurrentAnimatorStateInfo(0).fullPathHash == wantAnim || an.IsInTransition(0)) wrongAnim = 0; else if ((wrongAnim += 0.05f) > 0.3f) { wrongAnim = 0; if (an.HasState(0, wantAnim)) an.CrossFade(wantAnim, 0.08f, 0, Mathf.Clamp01(wantTime)); }
    }
    public void Update() {
        if (!S.P || buf.Count == 0) return; float t = Time.realtimeSinceStartup - delay - 0.11f; int i = buf.Count - 1; while (i > 0 && buf[i].t > t) i--; var a = buf[i]; Vector3 pos; Quaternion rot, mesh;
        if (i == buf.Count - 1) { float ahead = Mathf.Clamp(t - a.t, 0f, 0.2f); pos = a.pos + a.vel * ahead; rot = a.rot; mesh = a.mesh; } // nothing newer yet: carry on briefly
        else { var c = buf[i + 1]; float dt = Mathf.Max(0.001f, c.t - a.t), k = Mathf.Clamp01((t - a.t) / dt); pos = Vector3.Lerp(a.pos, c.pos, k); rot = Quaternion.Slerp(a.rot, c.rot, k); mesh = Quaternion.Slerp(a.mesh, c.mesh, k); }
        speed = a.vel; var tr = S.P.transform; tr.position = pos; tr.rotation = rot; if (S.P.Mesh) S.P.Mesh.rotation = mesh; S.P.GeneralMeshRotation = mesh;
        bool m = Time.time < mUntil; if (m && mountOf != mountId) { if (mount) UnityEngine.Object.Destroy(mount.gameObject); mount = World.Shell(mountId); mountOf = mountId; } if (mount) { if (mount.gameObject.activeSelf != m) mount.gameObject.SetActive(m); if (m) { mount.position = Vector3.Lerp(mount.position, mPos, Vector3.Distance(mount.position, mPos) > 8f ? 1f : Time.deltaTime * 14f); mount.rotation = Quaternion.Slerp(mount.rotation, mRot, Time.deltaTime * 14f); } }
    }
    void ApplyBits() {
        for (int i = 1; i < b.T.Length; i++) if (b.T[i] && b.T[i] != Hand) { bool on = Bit(i); if (b.T[i].gameObject.activeSelf != on) b.T[i].gameObject.SetActive(on); }
        int k = (b.T.Length + b.R.Length + 7) / 8; for (int i = 0; i < b.A.Length; i++) if (b.A[i] && b.Loop(i)) { int v = bits[k + i]; if (v > 0) { b.A[i].volume = (v - 1) / 15f; if (!looping[i]) b.A[i].Play(); } else if (looping[i]) b.A[i].Stop(); looping[i] = v > 0; }
    }
    bool Bit(int i) { return (bits[i >> 3] >> (i & 7) & 1) != 0; }
    public void Late() { if (bits == null || !S.P) return; for (int i = 0; i < b.R.Length; i++) if (b.R[i]) { bool on = Bit(b.T.Length + i); if (b.R[i].enabled != on) b.R[i].enabled = on; } }
}

// Shots, shields and other things a character creates. Copies on other PCs look right but never do damage themselves.
public static class Proj {
    class Item { public ushort id; public GameObject g; public bool held, body; } struct New { public int prefab; public GameObject g; }
    static readonly List<New> fresh = new List<New>(); static readonly List<Item> live = new List<Item>(); static ushort next; static readonly Dictionary<string, List<GameObject>> reg = new Dictionary<string, List<GameObject>>();
    const BindingFlags BF = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    public static void Clear() { fresh.Clear(); live.Clear(); }
    public static List<GameObject> Prefabs(string who) {
        List<GameObject> l; if (reg.TryGetValue(who, out l)) return l; reg[who] = l = new List<GameObject>(); var root = (GameObject)Resources.Load("DefaultPrefabs/Player/" + who);
        foreach (var m in root.GetComponentsInChildren<MonoBehaviour>(true)) if (m) foreach (var f in m.GetType().GetFields(BF).OrderBy(x => x.Name, StringComparer.Ordinal)) { if (f.FieldType == typeof(GameObject)) Add(l, (GameObject)f.GetValue(m), root); else if (f.FieldType == typeof(GameObject[])) { var a = (GameObject[])f.GetValue(m); if (a != null) foreach (var g in a) Add(l, g, root); } }
        return l;
    }
    static void Add(List<GameObject> l, GameObject g, GameObject root) { if (g && g.transform.root != root.transform && !l.Contains(g)) l.Add(g); }
    public static void Made(GameObject prefab, GameObject g) { if (Local.FxDepth > 0 || g.GetComponent<LostRing>()) return; int i = Prefabs(MP.S[0].prefab).IndexOf(prefab); if (i >= 0) fresh.Add(new New { prefab = i, g = g }); }
    static MonoBehaviour Core(GameObject g) { foreach (var m in g.GetComponentsInChildren<MonoBehaviour>(true)) if (m && Shooter(m) != null) return m; return null; }
    static FieldInfo Shooter(MonoBehaviour m) { var f = AccessTools.Field(m.GetType(), "Player"); return f != null && f.FieldType == typeof(Transform) ? f : null; }
    static FieldInfo[] Flags(Type t) { return t.GetFields(BF).Where(f => f.FieldType == typeof(bool)).OrderBy(f => f.Name, StringComparer.Ordinal).Take(16).ToArray(); }
    static FieldInfo Goal(MonoBehaviour m) { return AccessTools.Field(m.GetType(), "ClosestTarget"); }
    public static void Flush() { // after the character has finished setting its shot up
        var me = MP.S[0].P; if (!me || Local.B == null) { fresh.Clear(); return; }
        foreach (var n in fresh) {
            if (!n.g) continue; int par = -1; if (n.g.transform.parent) par = n.g.transform.parent == me.transform ? 0 : Array.IndexOf(Local.B.T, n.g.transform.parent); if (n.g.transform.parent && par < 0) par = 0; var rb = n.g.GetComponent<Rigidbody>(); var m = Core(n.g); int fl = 0, tk = 0, ti = 0;
            if (m) { var fs = Flags(m.GetType()); for (int i = 0; i < fs.Length; i++) if ((bool)fs[i].GetValue(m)) fl |= 1 << i; var gf = Goal(m); var go = gf == null ? null : gf.GetValue(m) as GameObject; if (go) { var hb = go.GetComponentInParent<Hurtbox>(); var en = go.GetComponentInParent<EnemyBase>(); if (hb) { tk = 1; ti = Net.NoOf(hb.slot); } else if (en) { tk = 2; ti = World.IdOf(en); } } }
            var it = new Item { id = ++next, g = n.g, held = par >= 0, body = rb }; if (it.held || rb || m) live.Add(it); var tr = n.g.transform; int pi = n.prefab;
            Net.Game(Net.GSpawn, true, w => { w.Write(it.id); w.Write((ushort)pi); w.Write((short)par); w.V(tr.position); w.Q(tr.rotation); w.V(tr.localScale); w.V(rb && !rb.isKinematic ? rb.velocity : Vector3.zero); w.Write(fl); w.Write((byte)tk); w.Write(ti); });
        }
        fresh.Clear();
        for (int i = live.Count - 1; i >= 0; i--) { var it = live[i]; if (!it.g) { live.RemoveAt(i); Net.Game(Net.GEnd, true, w => w.Write(it.id)); } else if (it.held && !it.g.transform.parent) { it.held = false; var rb = it.g.GetComponent<Rigidbody>(); Net.Game(Net.GFree, true, w => { w.Write(it.id); w.V(it.g.transform.position); w.Q(it.g.transform.rotation); w.V(rb ? rb.velocity : Vector3.zero); }); } }
    }
    public static void Spawn(Puppet u, Dictionary<ushort, GameObject> made, BinaryReader r) {
        ushort id = r.ReadUInt16(); int pi = r.ReadUInt16(), par = r.ReadInt16(); var pos = r.V(); var rot = r.Q(); var sc = r.V(); var v = r.V(); int fl = r.ReadInt32(); int tk = r.ReadByte(), ti = r.ReadInt32(); var l = Prefabs(u.S.prefab); if (pi >= l.Count || made.Count > 200) { if (made.Count > 200) foreach (var k in made.Where(x => !x.Value).Select(x => x.Key).ToArray()) made.Remove(k); if (pi >= l.Count) return; }
        var g = UnityEngine.Object.Instantiate(l[pi], pos, rot); if (par >= 0 && par < u.Bind.T.Length && u.Bind.T[par]) g.transform.SetParent(u.Bind.T[par], true); g.transform.localScale = Vector3.ClampMagnitude(sc, 50f); made[id] = g; var p = u.S.P;
        foreach (var a in g.GetComponentsInChildren<AudioSource>(true)) a.spatialBlend = Mathf.Max(a.spatialBlend, 0.9f);
        foreach (var x in g.GetComponentsInChildren<MonoBehaviour>(true)) { var sf = x ? Shooter(x) : null; if (sf != null) sf.SetValue(x, p.transform); }
        var m = Core(g); if (m) { var fs = Flags(m.GetType()); for (int i = 0; i < fs.Length; i++) fs[i].SetValue(m, (fl >> i & 1) != 0); var gf = Goal(m); if (gf != null) { GameObject go = null; if (tk == 1) { var s = Net.SlotOf(ti); go = s == null ? null : s.Hurt ? s.Hurt.gameObject : null; } else if (tk == 2) { var c = World.Get(ti); go = c ? c.gameObject : null; } gf.SetValue(m, go); } }
        var rb = g.GetComponent<Rigidbody>(); if (rb && par < 0 && v != Vector3.zero) rb.velocity = Vector3.ClampMagnitude(v, 200f); if (l[pi] == p.Shield) { p.ShieldObject = g; p.HasShield = true; }
    }
}

// Enemies, breakable things, switches and doors.
public static class World {
    static readonly Dictionary<int, Component> byId = new Dictionary<int, Component>(); static readonly Dictionary<int, int> ids = new Dictionary<int, int>(); static readonly List<EnemyBase> foes = new List<EnemyBase>(); static readonly HashSet<int> dead = new HashSet<int>(), clash = new HashSet<int>(); static readonly Dictionary<int, float> fired = new Dictionary<int, float>();
    public static readonly List<Aqa_Balancer> Balls = new List<Aqa_Balancer>(); public static int Sum, Count; static EventBox caller;
    class Auth { public int no; public float until; } static readonly Dictionary<int, Auth> claims = new Dictionary<int, Auth>();
    class Want { public Vector3 pos, cur; public Quaternion rot, face; public bool on; public float until; public int state = -1, no = -1; public bool carry; } static readonly Dictionary<int, Want> want = new Dictionary<int, Want>();
    class Wait { public int kind, id, dmg, no; public string ev; public bool tx; public Vector3 v, at; public bool hasAt; } static readonly List<Wait> waits = new List<Wait>(); static float nextWait, nextFoe; static int turn;
    class Carry { public Component c; public int id; public float until; } static readonly List<Carry> carries = new List<Carry>();
    public static Type[] Hittable; static readonly Dictionary<Type, MethodInfo> onHit = new Dictionary<Type, MethodInfo>();
    public static void FindTypes() { if (Hittable != null) return; Hittable = typeof(PlayerBase).Assembly.GetTypes().Where(t => typeof(MonoBehaviour).IsAssignableFrom(t) && !t.IsAbstract && t != typeof(ItemBox) && t != typeof(ReturnCollisionMessage) && t != typeof(ReturnTriggerMessage)).Where(t => { var m = Dec(t, "OnHit"); if (m == null) return false; var a = m.GetParameters(); if (a.Length != 1 || a[0].ParameterType != typeof(HitInfo)) return false; onHit[t] = m; return true; }).ToArray(); }
    public static MethodInfo Dec(Type t, string n) { return t.GetMethod(n, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly); }
    public static void Clear() { byId.Clear(); ids.Clear(); foes.Clear(); dead.Clear(); clash.Clear(); fired.Clear(); Balls.Clear(); claims.Clear(); want.Clear(); waits.Clear(); carries.Clear(); held.Clear(); named.Clear(); guarded.Clear(); Sum = Count = 0; }
    static int Fnv(string s) { unchecked { uint h = 2166136261; foreach (char c in s) { h ^= c; h *= 16777619; } return (int)h; } }
    static string PathOf(Transform t) { var sb = new StringBuilder(); for (; t; t = t.parent) sb.Append(t.name).Append('/'); return sb.ToString(); }
    // Every PC loads the same stage, so name + place gives each object the same number everywhere.
    public static void Build() {
        Clear(); FindTypes(); var sc = SceneManager.GetActiveScene(); var rides = new HashSet<Type>(RidePatches.Types); var hit = new HashSet<Type>(Hittable);
        foreach (var m in Resources.FindObjectsOfTypeAll<MonoBehaviour>()) {
            if (!m || m.gameObject.scene != sc) continue; List<GameObject> nl; if (!named.TryGetValue(m.name, out nl)) named[m.name] = nl = new List<GameObject>(); if (!nl.Contains(m.gameObject)) nl.Add(m.gameObject); var t = m.GetType(); var ot = m as ObjectEventTrigger; if (ot && ot.LockObjects.Any(g => g && g.GetComponent<EnemyBase>())) guarded.Add(m.GetInstanceID()); if (!(m is EnemyBase || m is Checkpoint || m is EventStation || m is VehicleBase || m is Aqa_Balancer || hit.Contains(t) || rides.Contains(t))) continue;
            var p = m.transform.position; Register(m, Fnv(PathOf(m.transform) + t.Name + Mathf.RoundToInt(p.x * 4) + "," + Mathf.RoundToInt(p.y * 4) + "," + Mathf.RoundToInt(p.z * 4)));
        }
        foreach (var i in clash) byId.Remove(i); Count = byId.Count; foreach (var i in byId.Keys) Sum ^= i; caller = new GameObject("NetEvents").AddComponent<EventBox>(); MP.Log.LogInfo("Online: " + Count + " shared stage objects (" + clash.Count + " unclear), check " + Sum.ToString("X"));
    }
    static void Register(MonoBehaviour m, int id) { if (id == 0) id = 1; if (byId.ContainsKey(id)) { clash.Add(id); return; } byId[id] = m; ids[m.GetInstanceID()] = id; if (m is EnemyBase) foes.Add((EnemyBase)m); if (m is Aqa_Balancer) Balls.Add((Aqa_Balancer)m); }
    public static int IdOf(Component c) { int i; return (object)c != null && ids.TryGetValue(c.GetInstanceID(), out i) && !clash.Contains(i) ? i : 0; }
    public static Component Get(int id) { Component c; return byId.TryGetValue(id, out c) && c ? c : null; }
    public static Component CompOn(GameObject g) { foreach (var m in g.GetComponents<MonoBehaviour>()) if (m && IdOf(m) != 0) return m; return null; }
    static readonly Dictionary<int, int> gen = new Dictionary<int, int>();
    public static void Respawned(EnemyRespawn r) { if (!r.Enemy || IdOf(r.Enemy) != 0) return; int g; int k = Fnv(r.name + Mathf.RoundToInt(r.StartPos.x * 4) + "," + Mathf.RoundToInt(r.StartPos.y * 4) + "," + Mathf.RoundToInt(r.StartPos.z * 4)); for (g = 1; byId.ContainsKey(unchecked(k + g * 7919)); ) g++; Register(r.Enemy, unchecked(k + g * 7919)); }

    // a hollow copy of something another player is riding
    public static Transform Shell(int id) {
        var c = Get(id); if (!c) return null; var hold = new GameObject("NetShell"); hold.SetActive(false); var riders = c.GetComponentsInChildren<PlayerBase>(true); var par = riders.Select(x => x.transform.parent).ToArray(); foreach (var x in riders) x.transform.SetParent(null, true);
        var g = UnityEngine.Object.Instantiate(c.gameObject, hold.transform); for (int i = 0; i < riders.Length; i++) riders[i].transform.SetParent(par[i], true); g.transform.localPosition = Vector3.zero; g.transform.localRotation = Quaternion.identity; g.transform.localScale = c.transform.lossyScale; g.SetActive(true);
        for (int pass = 0; pass < 3; pass++) foreach (var x in g.GetComponentsInChildren<Component>(true)) if (x && !(x is Transform) && !(x is Renderer) && !(x is MeshFilter) && !(x is Animator)) UnityEngine.Object.DestroyImmediate(x); foreach (var x in g.GetComponentsInChildren<Transform>(true)) x.tag = "Untagged"; return hold.transform;
    }

    // ---- things this PC's player did ----
    public static bool HitGate(Component c, HitInfo h, out bool tell) { // false: ignore this hit
        tell = false; if (!Net.On || Net.Applying) return true; var e = c as EnemyBase; bool thrown = e && e.PsychoThrown; var s = h != null && h.player ? MP.Of(h.player) : null; if (s != null && s.id > 0 && !thrown) return false; tell = (s != null && s.id == 0) || thrown; return true;
    }
    public static void Hit(Component c, HitInfo h) { int id = IdOf(c); if (id != 0) Net.Game(Net.GHit, true, w => { w.Write(id); w.V(h.force); w.Write((short)Mathf.Clamp(h.damage, -1, 1000)); }); }
    public static void Flash(Component e) { int id = IdOf(e); if (id != 0) Net.Game(Net.GFlash, true, w => w.Write(id)); }
    public static void Killed(EnemyBase e) { int id = IdOf(e); if (id != 0 && dead.Add(id) && !MP.Over) Net.Game(Net.GKill, true, w => w.Write(id)); }
    // ---- signals to things that are asleep ----
    // The game finds what a trigger opens by name, and that finds nothing while the thing is asleep because no player is near it. Keep the signal until it wakes.
    class Held { public string name, msg; public List<GameObject> to; public float awake; } static readonly List<Held> held = new List<Held>(); static readonly Dictionary<string, List<GameObject>> named = new Dictionary<string, List<GameObject>>(); static readonly HashSet<int> guarded = new HashSet<int>();
    static bool Asleep(GameObject g) { if (!g || g.activeInHierarchy) return false; for (var t = g.transform; t; t = t.parent) if (!t.gameObject.activeSelf && !(t.parent && t.parent.GetComponent<ObjectManager>())) return false; return true; }
    public static bool Signal(string name, string msg, object arg) { // false: kept for later
        List<GameObject> l; if (!Net.On || arg != null || string.IsNullOrEmpty(name) || GameObject.Find(name) || !named.TryGetValue(name, out l)) return true; var to = l.Where(Asleep).ToList(); if (to.Count == 0) return true;
        if (!held.Any(h => h.name == name && h.msg == msg)) { held.Add(new Held { name = name, msg = msg, to = to }); Say("keeping " + msg + " for " + name); } return false;
    }
    static void Deliver() {
        for (int i = 0; i < held.Count; i++) { var h = held[i]; var g = h.to.FirstOrDefault(x => x && x.activeInHierarchy); if (!g) { h.awake = 0; if (!h.to.Any(x => x)) held.RemoveAt(i--); continue; } if (h.awake == 0) { h.awake = Time.time; continue; } if (Time.time - h.awake < 0.2f) continue; held.RemoveAt(i--); Say(h.msg + " reached " + h.name); try { g.SendMessage(h.msg, SendMessageOptions.DontRequireReceiver); } catch (Exception x) { MP.Log.LogWarning("Online: " + x.Message); } }
    }
    static int said; static void Say(string s) { if (said++ < 3000) MP.Log.LogInfo("Online: " + s); }
    public static int HeldCount { get { return held.Count; } }
    // Triggers that switch a group of objects on or off without naming an event.
    static readonly int GroupKey = Fnv("#group"); static GameObject[] GroupOf(EventStation s) { var o = s as ObjectEventTrigger; if (o) return o.ObjectGroup; var b = s as EventBox; return b ? b.NullEventObjs : null; }
    public static void Group(EventStation s) {
        int id = IdOf(s); if (!Net.On || Net.Applying || id == 0 || (s is ObjectEventTrigger && !guarded.Contains(s.GetInstanceID()))) return; var l = GroupOf(s); if (l == null || l.Length == 0 || l.Any(g => g && (g.GetComponent<CameraEvents>() || g.GetComponent<StageEventLimiter>()))) return; // those belong to one player's screen
        int key = unchecked(id * 31 + GroupKey); if (fired.ContainsKey(key)) return; fired[key] = Time.time; Say("sent group " + s.name); Net.Game(Net.GGroup, true, w => w.Write(id));
    }
    public static void Checked(Checkpoint c) { int id = IdOf(c); if (id == 0) return; Say("sent checkpoint " + c.name); Net.Game(Net.GCheck, true, w => w.Write(id)); }
    static void Regroup(int id) {
        int key = unchecked(id * 31 + GroupKey); if (fired.ContainsKey(key)) return; fired[key] = Time.time; var s = Get(id) as EventStation; if (!s) return; var o = s as ObjectEventTrigger; if (o) { if (o.Triggered) return; o.Triggered = true; }
        Say("got group " + s.name); foreach (var g in GroupOf(s) ?? new GameObject[0]) if (g) g.SetActive(!g.activeSelf); UnityEngine.Object.Destroy(s.gameObject);
    }
    static readonly System.Text.RegularExpressions.Regex Nearby = new System.Text.RegularExpressions.Regex("^(lookatvolcano|billboard\\d+|move\\d*|t\\d{3}|trailer\\d+)$|destroy$"); // camera moments and shots at a player: only for those who are there
    static bool Repeats(EventStation s) { return s is Common_Switch || s is Lever || s is FlameSingleSwitch; }
    public static bool Event(EventStation s, string ev, GameObject tx) { // false: already happened
        if (Net.On && string.IsNullOrEmpty(ev) && s is EventBox) Group(s); if (!Net.On || string.IsNullOrEmpty(ev) || ev.StartsWith("goto") || MPRunner.Exit.IsMatch(ev)) return true; int id = IdOf(s), key = unchecked(id * 31 + Fnv(ev)); float t; bool seen = fired.TryGetValue(key, out t) && id != 0;
        if (!Net.Applying && seen && (Repeats(s) ? Time.time - t < 1f : true)) return false; fired[key] = Time.time; if (Net.Applying || id == 0) return true; bool hasTx = tx; Say("sent " + ev + " from " + s.name); Net.Game(Net.GEvent, true, w => { w.Write(id); w.Write(ev); w.Write(hasTx); }); return true;
    }
    public static void Holding(Silver si) { foreach (var g in si.PickedObjects) { if (!g) continue; var c = g.GetComponent<Hurtbox>() ? null : CompOn(g); if (!c) continue; int id = IdOf(c); var k = carries.FirstOrDefault(x => x.id == id); if (k == null) carries.Add(k = new Carry { c = c, id = id }); k.until = Time.time + 2f; } } // keep reporting for a moment after a throw

    // ---- what others did ----
    public static void Receive(Net.Peer p, byte t, BinaryReader r) {
        switch (t) {
            case Net.GHit: { var x = new Wait { kind = 0, id = r.ReadInt32(), v = r.V(), dmg = r.ReadInt16(), no = p.no }; if (!Try(x)) waits.Add(x); return; }
            case Net.GFlash: { var e = Get(r.ReadInt32()); if (e && e.gameObject.activeInHierarchy) { Net.Applying = true; try { e.SendMessage("OnFlash", SendMessageOptions.DontRequireReceiver); } finally { Net.Applying = false; } } return; }
            case Net.GKill: Kill(r.ReadInt32(), p.slot); return;
            case Net.GEvent: { var x = new Wait { kind = 1, id = r.ReadInt32(), ev = r.S(60), tx = r.ReadBoolean(), no = p.no }; if (x.ev.StartsWith("goto") || MPRunner.Exit.IsMatch(x.ev)) return; var c = Get(x.id); if (c && Nearby.IsMatch(x.ev)) { x.at = c.transform.position; x.hasAt = true; } Say("got " + x.ev + " from " + (c ? c.name : "?")); fired[unchecked(x.id * 31 + Fnv(x.ev))] = Time.time; var box = c as EventBox; if (box) UnityEngine.Object.Destroy(box.gameObject); var sw = c as Common_Switch; if (sw) { sw.SetActivation(x.ev == sw.EventColli); if ((int)sw.Type == 2) sw.Timer = Time.time; } if (!Try(x)) waits.Add(x); return; }
            case Net.GCheck: { var c = Get(r.ReadInt32()) as Checkpoint; if (c && Team.Got(MP.S[0], c)) { Say("got checkpoint " + c.name); Net.Feed(p.name.ToUpper() + " REACHED A CHECKPOINT"); } return; }
            case Net.GGroup: Regroup(r.ReadInt32()); return;
            case Net.GEnemy: { int n = r.ReadByte(); for (int i = 0; i < n; i++) { int id = r.ReadInt32(); var pos = r.V(); var rot = r.Q(); int st = r.ReadSByte(), tg = r.ReadSByte(), hp = r.ReadInt16(); Claim(id, p.no, 0.6f); Foe(id, pos, rot, st, tg, hp); } return; }
            case Net.GCarry: { int n = r.ReadByte(); for (int i = 0; i < n; i++) { int id = r.ReadInt32(); var pos = r.V(); var rot = r.Q(); Claim(id, p.no, 0.6f); want[id] = new Want { pos = pos, rot = rot, until = Time.time + 0.4f, carry = true }; } return; }
        }
    }
    static void Claim(int id, int no, float s) { Auth a; if (!claims.TryGetValue(id, out a)) claims[id] = a = new Auth(); if (Time.time > a.until || no <= a.no) { a.no = no; a.until = Time.time + s; } }
    static bool Try(Wait x) {
        var me = MP.S[0]; if (!me.P) return false; var s = Net.SlotOf(x.no) ?? me; Net.Applying = true; try {
            if (x.kind == 0) { var c = Get(x.id); if (!c) return true; if (!c.gameObject.activeInHierarchy) return false; MethodInfo m; if (onHit.TryGetValue(c.GetType(), out m)) m.Invoke(c, new object[] { new HitInfo((s.P ? s.P : me.P).transform, Vector3.ClampMagnitude(x.v, 500f), x.dmg) }); return true; }
            if (x.hasAt && Vector3.Distance(me.P.transform.position, x.at) > 110f) return false; caller.CallEvent(x.ev, x.tx ? (s.P ? s.P : me.P).gameObject : null); return true;
        } finally { Net.Applying = false; }
    }
    static void Kill(int id, Slot by) {
        dead.Add(id); var e = Get(id) as EnemyBase; if (!e || e.Destroyed) return; if (!e.gameObject.activeInHierarchy) { UnityEngine.Object.Destroy(e.gameObject); return; }
        Net.Applying = true; try { e.CurHealth = 0; e.HitTimer = 10f; var pl = by != null && by.P ? by.P : MP.S[0].P; MethodInfo m; if (onHit.TryGetValue(e.GetType(), out m)) m.Invoke(e, new object[] { new HitInfo(pl.transform, (e.transform.position - pl.transform.position).normalized * 12f, 100) }); } finally { Net.Applying = false; } if (e && !e.Destroyed) UnityEngine.Object.Destroy(e.gameObject, 0.3f);
    }

    // ---- enemy control: one PC at a time leads each enemy, the others follow it ----
    static readonly Dictionary<Type, string[]> states = new Dictionary<Type, string[]>(); static readonly FieldInfo PS = AccessTools.Field(typeof(StateMachine), "playerState");
    static string[] StatesOf(Type t) { string[] s; if (states.TryGetValue(t, out s)) return s; var l = new HashSet<string>(); for (var b = t; b != typeof(EnemyBase) && b != null; b = b.BaseType) foreach (var m in b.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)) if (m.Name.StartsWith("State") && m.ReturnType == typeof(void) && m.GetParameters().Length == 0 && !m.Name.EndsWith("Start") && !m.Name.EndsWith("End")) l.Add(m.Name); return states[t] = l.OrderBy(x => x, StringComparer.Ordinal).Take(120).ToArray(); }
    static string StateOf(EnemyBase e) { var d = e.StateMachine ? PS.GetValue(e.StateMachine) as Delegate : null; return d == null ? null : d.Method.Name; }
    static readonly System.Text.RegularExpressions.Regex Private = new System.Text.RegularExpressions.Regex("Damage|Stun|Caught|Transfer|Appear|Freeze"); // each PC handles these from the hits it is told about
    static int Leader(EnemyBase e) { int best = 99; var q = e.transform.position; foreach (var p in Net.P) if (p.slot != null && p.slot.P && p.no < best && (p.slot.P.transform.position - q).sqrMagnitude < 95f * 95f) best = p.no; return best; }
    public static void Send() {
        var si = MP.S[0].P as Silver; if (si) Holding(si); carries.RemoveAll(c => !c.c || Time.time > c.until); if (carries.Count > 0) { var l = carries.Take(12).ToArray(); Net.Game(Net.GCarry, false, w => { w.Write((byte)l.Length); foreach (var c in l) { w.Write(c.id); w.V(c.c.transform.position); w.Q(c.c.transform.rotation); } }); }
        if (Time.time < nextFoe) return; nextFoe = Time.time + 0.1f; var list = new List<EnemyBase>(); foes.RemoveAll(e => !e); for (int i = 0; i < foes.Count && list.Count < 24; i++) { var e = foes[(i + turn) % foes.Count]; if (e.gameObject.activeInHierarchy && !e.Destroyed && Leader(e) == Net.Me && !Claimed(IdOf(e))) list.Add(e); } turn += list.Count == 24 ? 24 : 0; if (list.Count == 0) return;
        Net.Game(Net.GEnemy, false, w => { w.Write((byte)list.Count); foreach (var e in list) { w.Write(IdOf(e)); w.V(e.transform.position); w.Q(e.Mesh ? e.Mesh.rotation : e.transform.rotation); w.Write((sbyte)Array.IndexOf(StatesOf(e.GetType()), StateOf(e))); var ts = e.Target ? MP.Of(e.Target.transform) : null; w.Write((sbyte)(ts == null ? -1 : Net.NoOf(ts))); w.Write((short)Mathf.Clamp(e.CurHealth, -1, 30000)); } });
    }
    static bool Claimed(int id) { Auth a; return claims.TryGetValue(id, out a) && Time.time < a.until && a.no < Net.Me; }
    static void Foe(int id, Vector3 pos, Quaternion rot, int st, int tg, int hp) {
        Auth a; if (claims.TryGetValue(id, out a) && a.no == Net.Me) return; var e = Get(id) as EnemyBase; if (!e || !e.gameObject.activeInHierarchy || e.Destroyed || dead.Contains(id)) return; Want w; if (!want.TryGetValue(id, out w)) want[id] = w = new Want(); if (w.carry && Time.time < w.until) return; w.carry = false; w.pos = pos; w.rot = rot; w.until = Time.time + 0.5f;
        var ts = tg < 0 ? null : Net.SlotOf(tg); if (ts != null && ts.P) e.Target = ts.P.gameObject; if (hp < e.CurHealth) e.CurHealth = Mathf.Max(0, hp); var l = StatesOf(e.GetType()); string cur = StateOf(e); if (st < 0 || st >= l.Length || st == w.state) return; w.state = st; if (cur == null || cur == l[st] || Private.IsMatch(l[st]) || Private.IsMatch(cur) || e.Stuned || e.IsPsychokinesis || e.PsychoThrown) return;
        var d = (StateMachine.PlayerState)Delegate.CreateDelegate(typeof(StateMachine.PlayerState), e, l[st], false, false); if (d != null) { MP.Ctx = 0; e.StateMachine.ChangeState(d); }
    }
    public static void Follow() { // after each enemy's own logic, put it where its leader's PC says it is
        float soft = 1f - Mathf.Exp(-10f * Time.deltaTime), quick = 1f - Mathf.Exp(-20f * Time.deltaTime);
        foreach (var kv in want) {
            var w = kv.Value; if (Time.time > w.until) { w.on = false; continue; } var c = Get(kv.Key); if (!c || !c.gameObject.activeInHierarchy) continue; var t = c.transform; var e = c as EnemyBase; if (!w.carry && e && (e.Stuned || e.IsPsychokinesis || e.PsychoThrown)) { w.on = false; continue; }
            if (!w.on) { w.on = true; w.cur = t.position; } w.cur = Vector3.Distance(w.cur, w.pos) > 6f ? w.pos : Vector3.Lerp(w.cur, w.pos, w.carry ? quick : soft); t.position = w.cur;
            if (w.carry) { t.rotation = Quaternion.Slerp(t.rotation, w.rot, quick); var rb = c.GetComponent<Rigidbody>(); if (rb && !rb.isKinematic) rb.velocity = Vector3.zero; } else if (e && e.Mesh) { if (w.face == new Quaternion(0, 0, 0, 0)) w.face = e.Mesh.rotation; w.face = Quaternion.Slerp(w.face, w.rot, soft); e.Mesh.rotation = w.face; }
        }
    }
    public static void Update() {
        if (Time.time < nextWait && nextWait - Time.time < 1f) return; nextWait = Time.time + 0.25f; for (int i = 0; i < waits.Count; i++) { bool done; try { done = Try(waits[i]); } catch (Exception x) { done = true; MP.Log.LogWarning("Online: " + (x.InnerException ?? x).Message); } if (done) waits.RemoveAt(i--); }
        Deliver();
        foreach (var e in foes) if (e && !e.Destroyed && e.gameObject.activeInHierarchy && dead.Contains(IdOf(e))) { Kill(IdOf(e), null); break; }
    }
    public static int Alive { get { return foes.Count(e => e && !e.Destroyed); } } public static int Pending { get { return waits.Count; } } public static IEnumerable<EnemyBase> Foes { get { return foes.Where(e => e && !e.Destroyed); } } public static IEnumerable<KeyValuePair<int, Component>> All { get { return byId; } }
}

// Installed at start-up, before the game has used these functions.
static class NetEarly {
    [HarmonyPatch(typeof(AudioSource), "PlayOneShot", new[] { typeof(AudioClip), typeof(float) }), HarmonyPrefix]
    static bool Shot(AudioSource __instance, AudioClip clip, float volumeScale) {
        if (!Net.On || Net.Applying || Local.B == null) return true; if (Local.B.Own.Contains(__instance.transform.GetInstanceID()) || __instance == Local.B.P.VoicesAudio) { Local.Sound(__instance, clip, volumeScale); return true; }
        foreach (var p in Net.P) if (p.pup != null && (p.pup.Bind.Own.Contains(__instance.transform.GetInstanceID()) || __instance == p.pup.S.P.VoicesAudio)) return false; return true; // puppets only make the sounds their owner reports
    }
    [HarmonyPatch(typeof(Animator), "SetTrigger", new[] { typeof(string) }), HarmonyPrefix] static void Trig(Animator __instance, string name) { if (Net.On && Local.B != null && (object)__instance == (object)Local.B.P.Animator) Local.Trigger(name); }
}
static class NetPatches {
    [HarmonyPatch(typeof(UI), "Update"), HarmonyPrefix] static bool Hud(UI __instance) { return !Net.On || (MP.S[0].P && __instance.PM && __instance.StageManager); } // its player is already gone while the next stage loads
    static bool Copy(Component c) { if (!Net.On || !c) return false; var s = MP.Of(c.transform); return s != null && s.id > 0; }
    [HarmonyPatch(typeof(PlayerBase), "AddScore"), HarmonyPrefix] static bool Score(PlayerBase __instance) { return !Copy(__instance); }
    [HarmonyPatch(typeof(PlayerBase), "AddRing"), HarmonyPrefix] static bool Ring(PlayerBase __instance) { return !Copy(__instance); }
    [HarmonyPatch(typeof(PlayerBase), "OnHurtEnter"), HarmonyPrefix] static bool Hurt(PlayerBase __instance) { return !Copy(__instance); }
    [HarmonyPatch(typeof(PlayerBase), "OnBulletHit"), HarmonyPrefix] static bool Bullet(PlayerBase __instance) { return !Copy(__instance); }
    [HarmonyPatch(typeof(StateMachine), "ChangeState", new[] { typeof(StateMachine.PlayerState) }), HarmonyPrefix] static bool Change(StateMachine __instance) { return !Copy(__instance); }
    [HarmonyPatch(typeof(StateMachine), "ChangeState", new[] { typeof(GameObject), typeof(StateMachine.PlayerState) }), HarmonyPrefix] static bool Change2(StateMachine __instance) { return !Copy(__instance); }
    [HarmonyPatch(typeof(EventStation), "CallEvent"), HarmonyPrefix] static bool Event(EventStation __instance, string EventName, GameObject Transmitter) { return World.Event(__instance, EventName, Transmitter); }
    [HarmonyPatch(typeof(Game), "Signal"), HarmonyPrefix] static bool Sig(string __0) { return World.Signal(__0, "OnEventSignal", null); }
    [HarmonyPatch(typeof(Game), "StartEntityByName"), HarmonyPrefix] static bool Sig2(string __0) { return World.Signal(__0, "StartGroup", null); }
    [HarmonyPatch(typeof(Game), "ProcessMessage"), HarmonyPrefix] static bool Sig3(string __0, string __1, object __2) { return World.Signal(__0, __1, __2); }
    [HarmonyPatch(typeof(ObjectEventTrigger), "Update"), HarmonyPrefix] static void Trig0(ObjectEventTrigger __instance, out bool __state) { __state = __instance.Triggered; }
    [HarmonyPatch(typeof(ObjectEventTrigger), "Update"), HarmonyPostfix] static void Trig1(ObjectEventTrigger __instance, bool __state) { if (!__state && __instance.Triggered && (int)__instance.EventMode != 0) World.Group(__instance); }
    [HarmonyPatch(typeof(EnemyBase), "OnDestroy"), HarmonyPrefix] static void Dead(EnemyBase __instance) { if (Net.On && !Net.Applying && __instance.Destroyed) World.Killed(__instance); }
    [HarmonyPatch(typeof(EnemyRespawn), "Update"), HarmonyPostfix] static void Again(EnemyRespawn __instance) { if (Net.On) World.Respawned(__instance); }
    // Metal Sonic's voice is loaded a moment after he appears; make sure it is his in every multiplayer mode.
    [HarmonyPatch(typeof(PlayerVoice), "Start"), HarmonyPrefix] static void Voice0(PlayerVoice __instance) { if (MP.On) { var s = MP.Of(__instance.Player); KnucklesTrial.MetalActive = s != null && s.metal; } }
    [HarmonyPatch(typeof(PlayerVoice), "Start"), HarmonyFinalizer] static void Voice1() { if (MP.On) KnucklesTrial.MetalActive = false; }

    [HarmonyPatch] public static class Hits {
        static IEnumerable<MethodBase> TargetMethods() { World.FindTypes(); foreach (var t in World.Hittable) yield return World.Dec(t, "OnHit"); }
        static bool Prefix(MonoBehaviour __instance, HitInfo __0, out bool __state) { bool ok = World.HitGate(__instance, __0, out __state); if (ok && __state) World.Hit(__instance, __0); return ok; }
        static void Postfix(MonoBehaviour __instance) { var e = __instance as EnemyBase; if (Net.On && !Net.Applying && e && e.Destroyed) World.Killed(e); }
    }
    [HarmonyPatch] public static class Flashes {
        static IEnumerable<MethodBase> TargetMethods() { foreach (var t in typeof(PlayerBase).Assembly.GetTypes()) if (typeof(EnemyBase).IsAssignableFrom(t) || t == typeof(FlameSequence) || t == typeof(FlameSingle)) { var m = World.Dec(t, "OnFlash"); if (m != null && m.GetParameters().Length == 0) yield return m; } }
        static void Prefix(MonoBehaviour __instance) { var e = __instance as EnemyBase; if (Net.On && !Net.Applying && !(e && e.Stuned)) World.Flash(__instance); }
    }
    [HarmonyPatch] public static class Fx { // sparkles, trails and flashes: the owner's PC says when
        static IEnumerable<MethodBase> TargetMethods() { foreach (var t in typeof(PlayerBase).Assembly.GetTypes()) if (typeof(EffectsBase).IsAssignableFrom(t)) foreach (var m in t.GetMethods(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)) if (Binding.IsFx(m)) yield return m; }
        static bool Prefix(EffectsBase __instance, MethodBase __originalMethod, object[] __args, out bool __state) {
            __state = false; if (!Net.On || Net.Applying) return true; var s = MP.Of(__instance.transform); if (s == null) return true; if (s.id > 0) return false; __state = true; if (Local.FxDepth++ == 0 && Local.B != null && Local.B.Fx == __instance) Local.Effect(__originalMethod, __args); return true;
        }
        static void Finalizer(bool __state) { if (__state) Local.FxDepth--; }
    }
}
