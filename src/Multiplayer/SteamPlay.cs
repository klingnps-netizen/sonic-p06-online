// Steam friends, invites and connections, and the menus for them. Steam is only contacted once you open Play Online.
using System; using System.Collections; using System.Collections.Generic; using System.IO; using System.Linq; using System.Runtime.CompilerServices; using System.Runtime.InteropServices; using System.Net; using System.Net.Sockets; using System.Text;
using BepInEx; using UnityEngine; using UnityEngine.UI; using Steamworks;

public class Friend { public ulong id, lobby; public string name; public bool here; }
public class Invite { public ulong from, lobby; public string name; public float at; }

// A room code is the part of a Steam lobby's number that changes, mixed up and written in 32 easy letters and digits. The last 3 bits catch typing mistakes.
public static class RoomCode {
    public const string Letters = "0123456789ABCDEFGHJKMNPQRSTVWXYZ"; public const int Length = 7; const ulong Top = 0x01860000; const uint Mul = 0x9E3779B1, Inv = 0x0E8B2F51;
    static uint Check(uint v) { v ^= v >> 16; v ^= v >> 8; v ^= v >> 4; return (v ^ (v >> 3)) & 7; }
    public static string From(ulong lobby) { if (lobby >> 32 != Top) return ""; uint v = unchecked((uint)lobby * Mul); ulong n = ((ulong)v << 3) | Check(v); var c = new char[Length]; for (int i = Length - 1; i >= 0; i--) { c[i] = Letters[(int)(n & 31)]; n >>= 5; } return new string(c); }
    public static ulong To(string code) { code = Clean(code); if (code.Length != Length) return 0; ulong n = 0; foreach (var c in code) n = (n << 5) | (uint)Letters.IndexOf(c); uint v = (uint)(n >> 3); return Check(v) != (n & 7) ? 0 : (Top << 32) | unchecked(v * Inv); }
    public static string Clean(string s) { return new string((s ?? "").ToUpperInvariant().Select(c => c == 'O' ? '0' : c == 'I' || c == 'L' ? '1' : c == 'U' ? 'V' : c).Where(c => Letters.IndexOf(c) >= 0).Take(Length).ToArray()); }
    public static string Pretty(string c) { return c.Length <= 3 ? c : c.Substring(0, 3) + "-" + c.Substring(3); }
}

public static class Social { // safe to call whether or not Steam is there
    public static bool Ready, Tried; public static string Problem = ""; public static readonly List<Invite> Invites = new List<Invite>(); static float nextList; public static List<Friend> Friends = new List<Friend>();
    public static bool InLobby { get { return Ready && SteamPart.Lobby != 0; } }
    public static bool Begin() {
        if (Ready) return true; Tried = true;
        try { if (SteamPart.Init(out Problem)) { Ready = true; Application.runInBackground = true; Problem = ""; MP.Log.LogInfo("Online: connected to Steam"); } } catch (Exception e) { Problem = "The Steam files are missing from BepInEx/plugins/P06Online. Install the online mod again."; MP.Log.LogError("Steam: " + e); }
        return Ready;
    }
    public static void Tick() { if (!Ready) return; SteamPart.Run(); Invites.RemoveAll(i => Time.realtimeSinceStartup - i.at > 120f); if (NetUI.Open && Time.realtimeSinceStartup > nextList) { nextList = Time.realtimeSinceStartup + 2f; Friends = SteamPart.List(); NetUI.Refresh(); } }
    public static void HostGame() { if (Begin()) SteamPart.Create(); }
    public static void JoinGame(ulong lobby) { Invites.RemoveAll(i => i.lobby == lobby); if (Begin()) SteamPart.Enter(lobby); }
    public static string Code { get { return InLobby ? RoomCode.From(SteamPart.Lobby) : ""; } }
    public static bool Ask(ulong friend) { return InLobby && SteamPart.Ask(friend); }
    public static void LobbyClosed() { if (Ready) SteamPart.LeaveLobby(); }
    public static void LobbyChanged(int players) { if (InLobby) SteamPart.Joinable(Net.State == Net.St.Lobby && players < Net.Max); }
    public static void Shutdown() { if (Ready) { Ready = false; SteamPart.Stop(); } }
    public static void Invited(ulong from, string name, ulong lobby) { Invites.RemoveAll(i => i.from == from); Invites.Insert(0, new Invite { from = from, name = name, lobby = lobby, at = Time.realtimeSinceStartup }); if (Invites.Count > 5) Invites.RemoveAt(5); NetUI.Toast(name + " invited you to play!"); NetUI.Refresh(); }
}

static class SteamPart {
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibrary(string p);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)] static extern IntPtr LoadLibraryEx(string p, IntPtr zero, uint flags);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string n);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern bool SetEnvironmentVariable(string n, string v);
    public static ulong Lobby; static readonly List<object> keep = new List<object>(); static CallResult<LobbyCreated_t> made; static CallResult<LobbyEnter_t> entered; public static SteamLink Link; static bool entering;
    [MethodImpl(MethodImplOptions.NoInlining)] public static bool Init(out string why) {
        why = ""; var dll = Path.Combine(Path.GetDirectoryName(typeof(SteamPart).Assembly.Location), "P06Online/steam_api64.dll"); if (!File.Exists(dll)) dll = Path.Combine(Paths.PluginPath, "P06Online/steam_api64.dll");
        if (LoadLibrary(dll) == IntPtr.Zero) { why = "Could not load " + dll + ". Install the online mod again."; return false; }
        // Steam's overlay hides Xbox-style controllers from the game. Steam doesn't load it if a library with its name is already there, so load an empty one (NoOverlay.cs).
        if (GetModuleHandle("gameoverlayrenderer64.dll") == IntPtr.Zero && LoadLibraryEx(Path.Combine(Path.GetDirectoryName(dll), "gameoverlayrenderer64.dll").Replace('/', '\\'), IntPtr.Zero, 1) == IntPtr.Zero) MP.Log.LogWarning("Online: P06Online/gameoverlayrenderer64.dll is missing, so a controller may stop working in online play");
        SetEnvironmentVariable("SteamAppId", "480"); SetEnvironmentVariable("SteamGameId", "480"); // Valve's public test app: P-06 is a free fan game with no Steam page of its own
        if (!SteamAPI.Init()) { why = "Steam isn't running. Open Steam, sign in, then try again."; return false; }
        SteamNetworkingUtils.InitRelayNetworkAccess(); made = CallResult<LobbyCreated_t>.Create(OnMade); entered = CallResult<LobbyEnter_t>.Create(OnEntered);
        keep.Add(Callback<LobbyInvite_t>.Create(OnInvite)); keep.Add(Callback<GameLobbyJoinRequested_t>.Create(e => Social.Invited(e.m_steamIDFriend.m_SteamID, Name(e.m_steamIDFriend), e.m_steamIDLobby.m_SteamID)));
        keep.Add(Callback<SteamNetworkingMessagesSessionRequest_t>.Create(OnAsk)); SteamFriends.SetRichPresence("p06", Net.Version); return true;
    }
    static float since; static void Wait() { entering = true; since = Time.realtimeSinceStartup; }
    public static void Run() { SteamAPI.RunCallbacks(); if (entering && Time.realtimeSinceStartup - since > 20f) { entering = false; made.Cancel(); entered.Cancel(); Net.Notice = "Steam didn't answer. Check that Steam is online, then try again."; MP.Log.LogWarning("Online: Steam didn't answer"); NetUI.Refresh(); } if (asks.Count > 0) Answer(); }
    public static void Stop() { LeaveLobby(); SteamAPI.Shutdown(); }
    static string Name(CSteamID id) { return SteamFriends.GetFriendPersonaName(id); }
    public static string MyName { get { return SteamFriends.GetPersonaName(); } }
    static bool IsFriend(CSteamID id) { return SteamFriends.HasFriend(id, EFriendFlags.k_EFriendFlagImmediate); }
    static void OnInvite(LobbyInvite_t e) { var who = new CSteamID(e.m_ulSteamIDUser); if (e.m_ulGameID % 0x1000000 != 480 || !IsFriend(who)) return; Social.Invited(e.m_ulSteamIDUser, Name(who), e.m_ulSteamIDLobby); }
    public static void Create() { if (entering) return; Wait(); MP.Log.LogInfo("Online: creating a game"); Net.Notice = "Creating the game..."; NetUI.Refresh(); made.Set(SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypePublic, 50)); } // public so a room code works for people who aren't Steam friends. The host lets in 5 players; the extra room is for strangers testing other games on app 480, who never become players
    static void OnMade(LobbyCreated_t r, bool fail) {
        entering = false; if (fail || r.m_eResult != EResult.k_EResultOK) { Net.Notice = "Steam couldn't create the game (" + r.m_eResult + "). Try again."; NetUI.Refresh(); return; }
        ulong lob = r.m_ulSteamIDLobby; Link = new SteamLink(); Net.Host(Link, MyName); Lobby = lob; try { Link.Pc = new LocalHost(lob); } catch (Exception e) { MP.Log.LogWarning("Online: a second window on this PC can't join (" + e.Message + ")"); } MP.Log.LogInfo("Online: game created, lobby open"); SteamMatchmaking.SetLobbyData(new CSteamID(lob), "p06", Net.Version); SteamFriends.SetRichPresence("p06lobby", lob.ToString()); NetUI.Go(NetUI.Page.Lobby);
    }
    static ulong going; public static void Enter(ulong lob) {
        if (entering || (Net.State == Net.St.Joining && lob == going)) return; going = lob; Net.Leave(true);
        var pc = LocalLink.Find(lob); if (pc != null) { MP.Log.LogInfo("Online: that game is on this PC, connecting directly"); Net.Join(pc, 1, MyName + " (2)"); Net.Notice = "Joining..."; return; } Wait(); Net.Notice = "Joining..."; NetUI.Refresh(); entered.Set(SteamMatchmaking.JoinLobby(new CSteamID(lob))); }
    static void OnEntered(LobbyEnter_t r, bool fail) {
        entering = false; var lob = new CSteamID(r.m_ulSteamIDLobby); MP.Log.LogInfo("Online: Steam answered the join: " + (fail ? "failed" : ((EChatRoomEnterResponse)r.m_EChatRoomEnterResponse).ToString().Replace("k_EChatRoomEnterResponse", ""))); if (fail || r.m_EChatRoomEnterResponse != (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess) { Net.Notice = "Couldn't join. That game is closed, full or already started."; NetUI.Refresh(); return; }
        if (SteamMatchmaking.GetLobbyData(lob, "p06") != Net.Version) { var v = SteamMatchmaking.GetLobbyData(lob, "p06"); SteamMatchmaking.LeaveLobby(lob); Net.Notice = !v.StartsWith("P06") ? "That game is closed." : "You and the host have different versions of the online mod."; NetUI.Refresh(); return; }
        var host = SteamMatchmaking.GetLobbyOwner(lob); if (host == SteamUser.GetSteamID()) { Net.Notice = "That game is hosted by your own Steam account. Each player needs their own."; NetUI.Refresh(); return; } // not leaving: that would close the host's lobby
        Link = new SteamLink(); Net.Join(Link, host.m_SteamID, MyName); Net.Notice = "Joining..."; Lobby = lob.m_SteamID; SteamFriends.SetRichPresence("p06lobby", "");
    }
    public static bool Member(ulong who) { if (Lobby == 0) return false; var l = new CSteamID(Lobby); int n = SteamMatchmaking.GetNumLobbyMembers(l); for (int i = 0; i < n; i++) if (SteamMatchmaking.GetLobbyMemberByIndex(l, i).m_SteamID == who) return true; return false; }
    static void OnAsk(SteamNetworkingMessagesSessionRequest_t e) { var id = e.m_identityRemote; if (Net.Active) asks[id.GetSteamID64()] = Time.realtimeSinceStartup + 10f; Answer(); }
    static readonly Dictionary<ulong, float> asks = new Dictionary<ulong, float>(); // the lobby list can be a moment behind, so a request waits a little before it is ignored
    static void Answer() { foreach (var k in asks.Keys.ToArray()) { if (Member(k)) { var id = new SteamNetworkingIdentity(); id.SetSteamID64(k); SteamNetworkingMessages.AcceptSessionWithUser(ref id); asks.Remove(k); } else if (Time.realtimeSinceStartup > asks[k]) asks.Remove(k); } } // only people in this lobby may connect
    public static void LeaveLobby() { if (Lobby != 0) { if (Net.IsHost) { SteamMatchmaking.SetLobbyJoinable(new CSteamID(Lobby), false); SteamMatchmaking.SetLobbyData(new CSteamID(Lobby), "p06", "closed"); } SteamMatchmaking.LeaveLobby(new CSteamID(Lobby)); Lobby = 0; SteamFriends.SetRichPresence("p06lobby", ""); } }
    public static void Joinable(bool on) { if (!Net.IsHost) return; SteamMatchmaking.SetLobbyJoinable(new CSteamID(Lobby), on); SteamFriends.SetRichPresence("p06lobby", on ? Lobby.ToString() : ""); }
    public static bool Ask(ulong f) { return SteamMatchmaking.InviteUserToLobby(new CSteamID(Lobby), new CSteamID(f)); }
    public static List<Friend> List() {
        var l = new List<Friend>(); int n = SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate);
        for (int i = 0; i < n; i++) {
            var id = SteamFriends.GetFriendByIndex(i, EFriendFlags.k_EFriendFlagImmediate); if (SteamFriends.GetFriendPersonaState(id) == EPersonaState.k_EPersonaStateOffline) continue; var f = new Friend { id = id.m_SteamID, name = Name(id) }; FriendGameInfo_t g;
            if (SteamFriends.GetFriendGamePlayed(id, out g) && g.m_gameID.AppID().m_AppId == 480) { SteamFriends.RequestFriendRichPresence(id); f.here = SteamFriends.GetFriendRichPresence(id, "p06").StartsWith("P06"); ulong.TryParse(SteamFriends.GetFriendRichPresence(id, "p06lobby"), out f.lobby); }
            l.Add(f);
        }
        return l.OrderBy(f => f.lobby != 0 ? 0 : f.here ? 1 : 2).ThenBy(f => f.name, StringComparer.OrdinalIgnoreCase).ToList();
    }
}

public class SteamLink : Link {
    readonly IntPtr[] got = new IntPtr[64]; readonly Queue<KeyValuePair<ulong, byte[]>> q = new Queue<KeyValuePair<ulong, byte[]>>(); bool closed; internal LocalHost Pc;
    public override void Tick() { if (Pc != null && !closed) Pc.Pump((id, d) => q.Enqueue(new KeyValuePair<ulong, byte[]>(id, d))); }
    public SteamLink() { MyId = SteamUser.GetSteamID().m_SteamID; }
    static SteamNetworkingIdentity Id(ulong u) { var i = new SteamNetworkingIdentity(); i.SetSteamID64(u); return i; }
    public override void Send(ulong to, byte[] d, bool rel) {
        if (closed) return; if (LocalHost.Is(to)) { if (Pc != null) Pc.Send(to, d, rel); return; } var id = Id(to); var h = GCHandle.Alloc(d, GCHandleType.Pinned); int flags = rel ? Constants.k_nSteamNetworkingSend_Reliable : Constants.k_nSteamNetworkingSend_UnreliableNoNagle; flags |= Constants.k_nSteamNetworkingSend_AutoRestartBrokenSession;
        try { SteamNetworkingMessages.SendMessageToUser(ref id, h.AddrOfPinnedObject(), (uint)d.Length, flags, 6); } finally { h.Free(); }
    }
    public override bool Recv(out ulong from, out byte[] d) {
        if (q.Count == 0 && !closed) { int n = SteamNetworkingMessages.ReceiveMessagesOnChannel(6, got, got.Length); for (int i = 0; i < n; i++) { var m = (SteamNetworkingMessage_t)Marshal.PtrToStructure(got[i], typeof(SteamNetworkingMessage_t)); ulong who = m.m_identityPeer.GetSteamID64(); if (m.m_cbSize > 0 && m.m_cbSize <= 16384 && (Net.Known(who) || Allowed(who))) { var b = new byte[m.m_cbSize]; Marshal.Copy(m.m_pData, b, 0, b.Length); q.Enqueue(new KeyValuePair<ulong, byte[]>(who, b)); } SteamNetworkingMessage_t.Release(got[i]); } }
        if (q.Count == 0) { from = 0; d = null; return false; } var k = q.Dequeue(); from = k.Key; d = k.Value; return true;
    }
    public override bool Allowed(ulong who) { return LocalHost.Is(who) ? Pc != null && Pc.Has(who) : SteamPart.Member(who); }
    public override bool Here(ulong who) { return Allowed(who); }
    public override void Drop(ulong who) { if (LocalHost.Is(who)) { if (Pc != null) Pc.Drop(who); return; } var id = Id(who); if (who != 0) SteamNetworkingMessages.CloseSessionWithUser(ref id); }
    public override void Close() { closed = true; if (Pc != null) Pc.Close(); } // sessions time out by themselves, so a last goodbye still arrives
}

// Two windows on one PC share one Steam account, so Steam can't tell them apart. They connect straight to each other instead (this PC only).
// The host leaves a small note in the temp folder with the port and a random key; it is deleted when the game closes.
class LocalPipe {
    readonly Socket s; readonly List<byte> rx = new List<byte>(); readonly List<byte> tx = new List<byte>(); readonly byte[] buf = new byte[65536]; public bool Dead; public float Since = Time.realtimeSinceStartup;
    public LocalPipe(Socket k) { s = k; s.NoDelay = true; s.Blocking = false; }
    public void Send(byte[] d, bool rel) { if (Dead || (!rel && tx.Count > 262144)) return; tx.AddRange(BitConverter.GetBytes(d.Length)); tx.AddRange(d); Flush(); }
    public void Flush() { while (!Dead && tx.Count > 0) { int n = Math.Min(tx.Count, buf.Length); tx.CopyTo(0, buf, 0, n); SocketError e; int k = s.Send(buf, 0, n, SocketFlags.None, out e); if (e == SocketError.WouldBlock) return; if (e != SocketError.Success) { Dead = true; return; } tx.RemoveRange(0, k); if (k < n) return; } }
    public void Pump(Action<byte[]> got) {
        Flush(); while (!Dead) { SocketError e; int n = s.Receive(buf, 0, buf.Length, SocketFlags.None, out e); if (e == SocketError.WouldBlock) break; if (e != SocketError.Success || n == 0) { Dead = true; break; } for (int i = 0; i < n; i++) rx.Add(buf[i]); }
        int at = 0; while (rx.Count - at >= 4) { int n = rx[at] | rx[at + 1] << 8 | rx[at + 2] << 16 | rx[at + 3] << 24; if (n < 0 || n > 16384) { Dead = true; break; } if (rx.Count - at < 4 + n) break; got(rx.GetRange(at + 4, n).ToArray()); at += 4 + n; } if (at > 0) rx.RemoveRange(0, at);
    }
    public void Close() { Flush(); try { s.Shutdown(SocketShutdown.Send); } catch (Exception) { } s.Close(2); Dead = true; }
}
class LocalHost {
    readonly TcpListener srv; readonly string note, key; readonly List<LocalPipe> fresh = new List<LocalPipe>(); readonly Dictionary<ulong, LocalPipe> on = new Dictionary<ulong, LocalPipe>(); ulong next = 2;
    public static string Note(ulong lobby) { return Path.Combine(Path.GetTempPath(), "p06online_" + lobby + ".txt"); }
    public LocalHost(ulong lobby) { note = Note(lobby); key = Guid.NewGuid().ToString("N"); srv = new TcpListener(IPAddress.Loopback, 0); srv.Start(); File.WriteAllText(note, ((IPEndPoint)srv.LocalEndpoint).Port + " " + key); }
    public static bool Is(ulong id) { return id > 1 && id < 1000; } public bool Has(ulong id) { LocalPipe p; return on.TryGetValue(id, out p) && !p.Dead; }
    public void Send(ulong to, byte[] d, bool rel) { LocalPipe p; if (on.TryGetValue(to, out p)) p.Send(d, rel); }
    public void Pump(Action<ulong, byte[]> got) {
        while (srv.Pending()) { var k = srv.AcceptSocket(); if (fresh.Count >= 8 || next > 900) k.Close(); else fresh.Add(new LocalPipe(k)); }
        foreach (var p in fresh.ToArray()) { ulong id = 0; p.Pump(d => { if (id != 0) got(id, d); else if (Encoding.ASCII.GetString(d) == key) { id = next++; on[id] = p; } else p.Dead = true; }); if (id != 0) fresh.Remove(p); else if (p.Dead || Time.realtimeSinceStartup - p.Since > 5f) { p.Close(); fresh.Remove(p); } }
        foreach (var k in on.ToArray()) { ulong id = k.Key; k.Value.Pump(d => got(id, d)); }
    }
    public void Drop(ulong id) { LocalPipe p; if (on.TryGetValue(id, out p)) { p.Close(); on.Remove(id); } }
    public void Close() { try { srv.Stop(); File.Delete(note); } catch (Exception) { } foreach (var p in on.Values.Concat(fresh)) p.Close(); on.Clear(); fresh.Clear(); }
}
public class LocalLink : Link { // the second window's side
    readonly LocalPipe p; readonly Queue<byte[]> q = new Queue<byte[]>(); LocalLink(LocalPipe k) { p = k; MyId = 2; }
    public static LocalLink Find(ulong lobby) {
        var note = LocalHost.Note(lobby); if (!File.Exists(note)) return null;
        try { var a = File.ReadAllText(note).Split(' '); var k = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp); k.Connect(IPAddress.Loopback, int.Parse(a[0])); var l = new LocalLink(new LocalPipe(k)); l.p.Send(Encoding.ASCII.GetBytes(a[1]), true); return l; }
        catch (Exception e) { MP.Log.LogInfo("Online: old note from a closed game removed (" + e.Message + ")"); try { File.Delete(note); } catch (Exception) { } return null; }
    }
    public override void Tick() { p.Pump(q.Enqueue); } public override void Send(ulong to, byte[] d, bool rel) { p.Send(d, rel); }
    public override bool Recv(out ulong from, out byte[] d) { from = 1; d = q.Count > 0 ? q.Dequeue() : null; return d != null; }
    public override bool Here(ulong who) { return !p.Dead; } public override void Close() { p.Close(); }
}

// ---------------------------------------------------------------- menus
public class NetUI : MonoBehaviour {
    public enum Page { Hub, Online, Lobby, Invite, Code } public static NetUI I; public static bool Open { get { return I; } }
    MainMenu menu; Page page; int row, col, opened, scroll; Text title, help; Transform body; readonly bool[] was = new bool[4]; float hold; bool dirty; static Text toast; static float toastTill; string said = ""; float saidTill; readonly HashSet<ulong> asked = new HashSet<ulong>();
    class Item { public string text; public Action act; public Action<int> turn; public bool dim; } List<Item> items = new List<Item>();
    static readonly Color Gold = new Color(1, 0.85f, 0.3f), Dim = new Color(0.5f, 0.55f, 0.65f), Blue = new Color(0.75f, 0.85f, 1f);
    static readonly Color[] CharCol = { new Color(0.15f, 0.35f, 0.95f), new Color(0.1f, 0.2f, 0.55f), new Color(0.55f, 0.1f, 0.12f), new Color(0.55f, 0.65f, 0.7f), new Color(0.95f, 0.65f, 0.1f), new Color(0.85f, 0.15f, 0.15f), new Color(0.95f, 0.45f, 0.65f), new Color(0.75f, 0.35f, 0.7f), new Color(0.6f, 0.2f, 0.1f), new Color(0.5f, 0.3f, 0.75f) };

    public static void Show(MainMenu m, Page p) { if (!I) { var c = MPRunner.MakeCanvas("MP Online", 100); I = c.gameObject.AddComponent<NetUI>(); I.Build(c.transform); } I.menu = m; if (p == Page.Hub && Net.State >= Net.St.Lobby) p = Page.Lobby; I.To(p); }
    public static void Go(Page p) { if (I) I.To(p); } public static void Refresh() { if (I) I.dirty = true; } public static void CloseAll() { if (I) { DestroyImmediate(I.gameObject); I = null; } }
    void To(Page p) { page = p; row = col = scroll = 0; opened = Time.frameCount; dirty = true; if (p == Page.Online) Social.Begin(); if (p == Page.Invite) asked.Clear(); if (p == Page.Code) { typed = ""; Net.Notice = ""; } }
    void OnDestroy() { if (I == this) I = null; if (cursorSet) { Cursor.visible = hadCursor; Cursor.lockState = hadLock; } }
    // mouse: point to highlight, click to choose
    struct Spot { public RectTransform r; public int row, col; } readonly List<Spot> spots = new List<Spot>(); Vector3 lastMouse; bool cursorSet, hadCursor; CursorLockMode hadLock;
    void Spots(RectTransform r, int ro, int co) { spots.Add(new Spot { r = r, row = ro, col = co }); }
    bool Mouse() {
        if (!cursorSet) { cursorSet = true; hadCursor = Cursor.visible; hadLock = Cursor.lockState; } if (!Cursor.visible) Cursor.visible = true; if (Cursor.lockState != CursorLockMode.None) Cursor.lockState = CursorLockMode.None;
        var m = Input.mousePosition; bool moved = (m - lastMouse).sqrMagnitude > 1f, click = Input.GetMouseButtonDown(0); lastMouse = m; return (moved || click) && Point(m, click);
    }
    bool Point(Vector3 m, bool click) {
        foreach (var s in spots) if (s.r && RectTransformUtility.RectangleContainsScreenPoint(s.r, m, null)) {
            if (row != s.row || (s.row < GridRows && col != s.col)) { row = s.row; if (s.row < GridRows) col = s.col; dirty = true; } if (!click) return false;
            var it = s.row < GridRows ? null : items[s.row - GridRows]; if (it != null && it.act == null && it.turn != null) { it.turn(m.x < Screen.width * 0.5f ? -1 : 1); menu.PlayAudio(0); dirty = true; } else Press(); return true;
        }
        return false;
    }
    static string keys; static string Keys() { if (keys == null) keys = "A" + KeyOf("Button A") + ", or click: choose    B" + KeyOf("Button B") + ": back"; return keys; }
    static string KeyOf(string a) { try { var e = Singleton<RInput>.Instance.P.controllers.maps.GetFirstButtonMapWithAction(Rewired.ControllerType.Keyboard, a, true); return e == null ? "" : " / " + e.elementIdentifierName; } catch (Exception) { return ""; } }
    static RectTransform Box(Transform t, Color c, float x, float y, float w, float h) { var i = new GameObject("Box").AddComponent<Image>(); i.transform.SetParent(t, false); i.color = c; i.raycastTarget = false; var r = i.rectTransform; r.anchorMin = r.anchorMax = new Vector2(0.5f, 0.5f); r.sizeDelta = new Vector2(w, h); r.anchoredPosition = new Vector2(x, y); return r; }
    static Text Label(Transform t, string s, int size, TextAnchor a, Color c, float x, float y, float w, float h) { var l = MPRunner.MakeText(t, size, a, c); l.supportRichText = false; var r = l.rectTransform; r.anchorMin = r.anchorMax = new Vector2(0.5f, 0.5f); r.sizeDelta = new Vector2(w, h); r.anchoredPosition = new Vector2(x, y); l.text = s; return l; }
    void Build(Transform t) { var b = Box(t, new Color(0.02f, 0.04f, 0.12f, 0.95f), 0, 0, 0, 0); b.anchorMin = Vector2.zero; b.anchorMax = Vector2.one; title = Label(t, "", 44, TextAnchor.MiddleCenter, Gold, 0, 305, 1000, 60); help = Label(t, "", 20, TextAnchor.MiddleCenter, Blue, 0, -315, 1200, 60); body = new GameObject("Body").AddComponent<RectTransform>(); body.SetParent(t, false); }
    void Say(string s) { said = s; saidTill = Time.unscaledTime + 4f; dirty = true; }

    bool Grid { get { return page == Page.Lobby; } } int GridRows { get { return Grid ? 2 : page == Page.Code ? 4 : 0; } } int Cols { get { return page == Page.Code ? 8 : 5; } }
    // room code entry: pick letters with the controller or mouse, or type or paste them
    string typed = ""; float keyAt = -1;
    void Type(string t) { int n = typed.Length; foreach (var c in t) { if (c == '\b') { if (typed.Length > 0) typed = typed.Substring(0, typed.Length - 1); } else typed = RoomCode.Clean(typed + c); } Net.Notice = ""; saidTill = 0; if (typed.Length == RoomCode.Length && n < RoomCode.Length) row = GridRows; dirty = true; }
    void Paste() { var c = RoomCode.Clean(GUIUtility.systemCopyBuffer); if (RoomCode.To(c) == 0) { menu.PlayAudio(2); Say("There's no room code to paste. Copy the code first."); return; } typed = ""; Type(c); }
    void JoinTyped() { ulong l = RoomCode.To(typed); if (typed.Length < RoomCode.Length) { menu.PlayAudio(2); Say("A room code has 7 letters and numbers."); } else if (l == 0) { menu.PlayAudio(2); Say("That code isn't right. Check it with the host."); } else Social.JoinGame(l); }
    bool Keyboard() { // true while the keyboard is in use, so typing a letter isn't also taken as a menu button
        var kb = Rewired.ReInput.controllers.Keyboard; if (Input.inputString != "" || (kb != null && kb.GetAnyButton())) keyAt = Time.unscaledTime; if (Time.unscaledTime - keyAt > 0.15f || keyAt < 0) return false;
        if (Input.GetKeyDown(KeyCode.Escape)) { Back(); return true; } if ((Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl)) && Input.GetKeyDown(KeyCode.V)) { Paste(); return true; }
        if (Input.GetKeyDown(KeyCode.UpArrow)) Move(0); if (Input.GetKeyDown(KeyCode.DownArrow)) Move(1); if (Input.GetKeyDown(KeyCode.LeftArrow)) Move(2); if (Input.GetKeyDown(KeyCode.RightArrow)) Move(3);
        if (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter)) { if (typed.Length == RoomCode.Length && row < GridRows) JoinTyped(); else Press(); return true; }
        var t = new string(Input.inputString.Where(c => c == '\b' || char.IsLetterOrDigit(c)).ToArray()); if (t != "") { menu.PlayAudio(0); Type(t); } return true;
    }
    void Fill() {
        items = new List<Item>(); switch (page) {
            case Page.Hub: title.text = "MULTIPLAYER"; Add("PLAY ONLINE  (2-5 players)", () => To(Page.Online)); Add("SPLIT-SCREEN: TAG STORY", () => Split(MPMode.TagStory)); Add("SPLIT-SCREEN: TAG TRIAL", () => Split(MPMode.TagTrial)); Add("SPLIT-SCREEN: BATTLE", () => Split(MPMode.Battle)); Add("BACK", Back); break;
            case Page.Online: title.text = "PLAY ONLINE"; if (!Social.Ready) { Add("TRY AGAIN", () => { Social.Begin(); dirty = true; }); Add("BACK", Back); break; }
                Add("HOST A GAME", Social.HostGame); Add("JOIN WITH A ROOM CODE", () => To(Page.Code)); foreach (var i in Social.Invites) { var x = i; Add("JOIN " + x.name + "  (invited you)", () => Social.JoinGame(x.lobby)); }
                foreach (var f in Social.Friends) if (f.lobby != 0 && !Social.Invites.Any(i => i.from == f.id)) { var x = f; Add("JOIN " + x.name + "  (hosting now)", () => Social.JoinGame(x.lobby)); } Add("BACK", Back); break;
            case Page.Lobby: title.text = Net.IsHost ? "YOUR GAME" : "LOBBY"; if (Net.IsHost) { items.Add(new Item { text = "MODE:   <  " + ModeName(Net.Mode) + "  >", turn = d => Net.SetMatch((MPMode)(((int)Net.Mode + d + 3) % 3), Net.StageIx) }); items.Add(new Item { text = "STAGE:   " + (Net.Mode == MPMode.TagStory ? "All seven stages in a row" : "<  " + Stages.All[Net.StageIx].name + "  >"), dim = Net.Mode == MPMode.TagStory, turn = d => { if (Net.Mode != MPMode.TagStory) Net.SetMatch(Net.Mode, Net.StageIx + d); } }); AddCode(); Add("INVITE FRIENDS", () => To(Page.Invite)); items.Add(new Item { text = "START" + (Net.WhyNotStart() == null ? "" : "   (" + Net.WhyNotStart() + ")"), dim = Net.WhyNotStart() != null, act = () => { if (Net.WhyNotStart() != null) { menu.PlayAudio(2); Say(Net.WhyNotStart()); } else Net.StartMatch(); } }); }
                else AddCode(); Add(Net.IsHost ? "CLOSE THIS GAME" : "LEAVE", () => { Net.Leave(true); To(Page.Online); }); break;
            case Page.Invite: title.text = "INVITE FRIENDS"; foreach (var f in Social.Friends) { var x = f; bool inGame = Net.P.Any(p => p.id == x.id); items.Add(new Item { text = x.name + (inGame ? "   in your lobby" : asked.Contains(x.id) ? "   INVITED" : x.here ? "   INVITE" : "   online, but not in P-06"), dim = !x.here || inGame, act = () => { if (inGame) return; if (!x.here) { menu.PlayAudio(2); Say(x.name + " has to open P-06 and go to Multiplayer > Play Online first"); return; } if (Social.Ask(x.id)) { asked.Add(x.id); dirty = true; } else Say("Steam couldn't send that invite. Try again."); } }); }
                Add("BACK TO THE LOBBY", () => To(Page.Lobby)); break;
            case Page.Code: title.text = "ENTER THE ROOM CODE"; items.Add(new Item { text = "JOIN", dim = typed.Length < RoomCode.Length, act = JoinTyped }); Add("DELETE LAST LETTER", () => Type("\b")); Add("PASTE", Paste); Add("BACK", Back); break;
        }
    }
    void AddCode() { var c = RoomCode.Pretty(Social.Code); if (c != "") Add("ROOM CODE:   " + c + "   (press to copy)", () => { GUIUtility.systemCopyBuffer = c; Say("Copied! Send it to your friends."); }); }
    static string ModeName(MPMode m) { return m == MPMode.Battle ? "BATTLE" : m == MPMode.TagStory ? "TAG STORY" : "TAG TRIAL"; }
    void Add(string s, Action a) { items.Add(new Item { text = s, act = a }); }
    void Split(MPMode m) { var mm = menu; CloseAll(); MPSetup.Show(mm, m); }
    void Back() { menu.PlayAudio(3); if (page == Page.Hub) CloseAll(); else if (page == Page.Invite) To(Page.Lobby); else if (page == Page.Online) To(Page.Hub); else if (page == Page.Code) To(Page.Online); }

    void Draw() {
        dirty = false; spots.Clear(); Fill(); row = Mathf.Clamp(row, 0, GridRows + items.Count - 1); for (int i = body.childCount - 1; i >= 0; i--) { var c = body.GetChild(i).gameObject; c.SetActive(false); Destroy(c); }
        float top = 190, gap = Grid ? 36 : page == Page.Code ? 42 : 48; int show = 9;
        if (Grid) {
            top = -80; show = 6; var me = Net.Mine;
            for (int i = 0; i < Net.Max; i++) { var p = Net.ByNo(i); float x = -480 + i * 240; Box(body, p == null ? new Color(1, 1, 1, 0.05f) : new Color(0.1f, 0.16f, 0.32f, 1f), x, 215, 225, 84); if (p == null) { Label(body, "open", 20, TextAnchor.MiddleCenter, Dim, x, 215, 220, 40); continue; } Label(body, p.name + (p.no == Net.Me ? " (you)" : p.no == 0 ? " (host)" : ""), 18, TextAnchor.MiddleCenter, Net.Colors[p.no], x, 232, 220, 30); Label(body, p.pick < 0 ? "choosing..." : p.Char, 18, TextAnchor.MiddleCenter, p.pick < 0 ? Dim : Color.white, x, 203, 220, 30); }
            for (int c = 0; c < 10; c++) { float x = -480 + c % 5 * 240, y = c < 5 ? 115 : 35; bool cur = row == c / 5 && col == c % 5; var own = Net.P.FirstOrDefault(p => p.pick == c); if (cur) Box(body, Gold, x, y, 233, 76); var k = CharCol[c]; Spots(Box(body, own != null ? new Color(k.r * 0.4f, k.g * 0.4f, k.b * 0.4f) : k, x, y, 225, 68), c / 5, c % 5); Label(body, MPSetup.Chars[c, 0].Replace(" (SKIN)", ""), 22, TextAnchor.MiddleCenter, own != null && own.no != Net.Me ? Dim : Color.white, x, y + (own != null ? 11 : 0), 220, 30); if (own != null) Label(body, own.no == Net.Me ? "YOUR PICK" : "taken by " + own.name, 15, TextAnchor.MiddleCenter, Net.Colors[own.no], x, y - 16, 220, 24); }
            if (!Net.IsHost) Label(body, ModeName(Net.Mode) + "   -   " + (Net.Mode == MPMode.TagStory ? "All seven stages" : Stages.All[Net.StageIx].name) + "\n" + (me != null && me.pick >= 0 ? "Waiting for the host to start" : "Pick your character"), 24, TextAnchor.MiddleCenter, Color.white, 0, -130, 1000, 70);
            if (!Net.IsHost) top = -205;
        }
        if (page == Page.Code) {
            top = -115; for (int i = 0; i < RoomCode.Length; i++) { float x = -225 + i * 70 + (i > 2 ? 30 : 0); Box(body, i == typed.Length ? new Color(0.2f, 0.3f, 0.55f) : new Color(0.1f, 0.16f, 0.32f), x, 225, 60, 70); if (i < typed.Length) Label(body, typed[i].ToString(), 40, TextAnchor.MiddleCenter, Gold, x, 225, 60, 60); }
            for (int i = 0; i < 32; i++) { float x = -280 + i % 8 * 80, y = 140 - i / 8 * 60; if (row == i / 8 && col == i % 8) Box(body, Gold, x, y, 76, 56); Spots(Box(body, new Color(0.12f, 0.2f, 0.42f), x, y, 70, 50), i / 8, i % 8); Label(body, RoomCode.Letters[i].ToString(), 28, TextAnchor.MiddleCenter, Color.white, x, y, 70, 44); }
        }
        int sel = row - GridRows; if (sel >= 0) { if (sel < scroll) scroll = sel; if (sel >= scroll + show) scroll = sel - show + 1; } scroll = Mathf.Clamp(scroll, 0, Mathf.Max(0, items.Count - show));
        for (int i = scroll; i < items.Count && i < scroll + show; i++) Spots(Label(body, items[i].text, 26, TextAnchor.MiddleCenter, i == sel ? Gold : items[i].dim ? Dim : Color.white, 0, top - (i - scroll) * gap, 1100, Mathf.Min(gap, 40)).rectTransform, i + GridRows, 0);
        string h = Time.unscaledTime < saidTill ? said : page == Page.Hub ? "" : page == Page.Online ? (!Social.Ready ? Social.Problem : Net.Notice != "" ? Net.Notice : "Invites from friends show up here. Friends hosting a game can be joined directly.") : page == Page.Code ? (Net.Notice != "" ? Net.Notice : "The host sees the code in their lobby. You can also type it or press Ctrl+V.") : page == Page.Invite ? (Social.Friends.Count == 0 ? "None of your Steam friends are online right now." : "Your friend sees the invite in their game.") : "Each character can only be used by one player.";
        help.text = h + "\n" + (page == Page.Code ? "A / Enter, or click: choose    B / Esc: back" : Keys());
    }
    void Update() {
        if (page == Page.Lobby && Net.State != Net.St.Lobby && Net.State < Net.St.Loading) To(Page.Online); if ((page == Page.Online || page == Page.Code) && Net.State == Net.St.Lobby) To(Page.Lobby); if (saidTill > 0 && Time.unscaledTime > saidTill) { saidTill = 0; dirty = true; } if (dirty) Draw(); if (Time.frameCount <= opened + 1) return; if (Mouse()) return; if (page == Page.Code && Keyboard()) { for (int i = 0; i < 4; i++) was[i] = true; return; }
        var p = Singleton<RInput>.Instance.P; float x = p.GetAxis("Left Stick X") + p.GetAxis("D-Pad X"), y = p.GetAxis("Left Stick Y") + p.GetAxis("D-Pad Y"); bool A = p.GetButtonDown("Button A") || p.GetButtonDown("Start"), B = p.GetButtonDown("Button B");
        var now = new[] { y > 0.5f, y < -0.5f, x < -0.5f, x > 0.5f }; bool any = now.Any(q => q), rep = false; if (!any) hold = 0; else { hold += Time.unscaledDeltaTime; if (hold > 0.45f) { hold -= 0.12f; rep = true; } }
        for (int i = 0; i < 4; i++) { if (now[i] && (!was[i] || rep)) Move(i); was[i] = now[i]; } if (A) Press(); else if (B) Cancel();
    }
    void Move(int d) { int n = GridRows + items.Count; if (n == 0) return; if (d < 2) row = (row + (d == 0 ? n - 1 : 1)) % n; else if (row < GridRows) col = (col + (d == 2 ? Cols - 1 : 1)) % Cols; else { var it = items[row - GridRows]; if (it.turn != null) it.turn(d == 2 ? -1 : 1); else return; } menu.PlayAudio(0); dirty = true; }
    void Press() {
        if (page == Page.Code && row < GridRows) { menu.PlayAudio(1); Type(RoomCode.Letters[row * 8 + col].ToString()); return; }
        if (row < GridRows) { int c = row * 5 + col; if (Net.Taken(c, Net.Me)) { menu.PlayAudio(2); Say("That character is taken"); return; } menu.PlayAudio(1); Net.ChooseCharacter(Net.Mine != null && Net.Mine.pick == c ? -1 : c); return; }
        var it = items[row - GridRows]; if (it.act != null) { menu.PlayAudio(1); it.act(); } else if (it.turn != null) { it.turn(1); menu.PlayAudio(0); } dirty = true;
    }
    void Cancel() { if (page == Page.Code && typed != "") { menu.PlayAudio(3); Type("\b"); return; } if (page != Page.Lobby) { Back(); return; } if (Net.Mine != null && Net.Mine.pick >= 0) { menu.PlayAudio(3); Net.ChooseCharacter(-1); } else { row = GridRows + items.Count - 1; dirty = true; } }

    // a small notice that shows anywhere in the game
    public static void Toast(string s) { if (!toast) { var c = MPRunner.MakeCanvas("MP Toast", 200); DontDestroyOnLoad(c.gameObject); c.gameObject.AddComponent<ToastTimer>(); var b = Box(c.transform, new Color(0.05f, 0.1f, 0.3f, 0.95f), 0, 300, 760, 70); toast = Label(b, "", 22, TextAnchor.MiddleCenter, Color.white, 0, 0, 740, 64); } toast.text = s + "\nMultiplayer > Play Online to join"; toast.canvas.enabled = true; toastTill = Time.unscaledTime + 10f; }
    class ToastTimer : MonoBehaviour { void Update() { if (toast && toast.canvas.enabled && Time.unscaledTime > toastTill) toast.canvas.enabled = false; } }
}
