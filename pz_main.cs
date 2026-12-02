// 可视化排轴器.exe —— 一个进程包办三件事，v1.26.0 起不再有第二个 exe / 任何 bat：
//   1) 打开排轴器页面：找 Edge / EdgeWebView2，用 --app 开一个无地址栏窗口
//   2) 悬浮提示条：兼容「悬浮条.exe」的 JSON + HTTP 协议，支持 6 种 kind
//      battle / combo / ultimate / heavy（语义与旧版完全一致）
//      normal（普攻，按键可配，默认鼠标左键 0x01）
//      wait  （等待，每步自带 ms，倒计时结束自动前进）
//   3) 协议处理器 + 自我注册：axis-overlay / -pro / -super / -rhythm / axis-author
//
// 编译（带管理员 manifest，双击即提权，不再需要「以管理员运行」bat）：
//   csc /nologo /out:可视化排轴器.exe /target:winexe /win32manifest:app.manifest pz_main.cs
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Diagnostics;
using System.Windows.Forms;

// ---------------- 极简 JSON ----------------
static class J
{
    public static string Esc(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        var sb = new StringBuilder(s.Length + 8);
        foreach (char ch in s)
        {
            switch (ch)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\n': sb.Append("\\n"); break;
                case '\r': sb.Append("\\r"); break;
                case '\t': sb.Append("\\t"); break;
                default:
                    if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4"));
                    else sb.Append(ch);
                    break;
            }
        }
        return sb.ToString();
    }

    public static object Parse(string s) { int i = 0; return Val(s, ref i); }
    static void Ws(string s, ref int i) { while (i < s.Length && char.IsWhiteSpace(s[i])) i++; }
    static object Val(string s, ref int i)
    {
        Ws(s, ref i);
        if (i >= s.Length) return null;
        char c = s[i];
        if (c == '{')
        {
            i++;
            var d = new Dictionary<string, object>();
            while (true)
            {
                Ws(s, ref i);
                if (i >= s.Length) break;
                if (s[i] == '}') { i++; break; }
                if (s[i] == ',') { i++; continue; }
                if (s[i] != '"') { i++; continue; }
                string k = Str(s, ref i);
                Ws(s, ref i);
                if (i < s.Length && s[i] == ':') i++;
                object v = Val(s, ref i);
                d[k] = v;
            }
            return d;
        }
        if (c == '[')
        {
            i++;
            var a = new List<object>();
            while (true)
            {
                Ws(s, ref i);
                if (i >= s.Length) break;
                if (s[i] == ']') { i++; break; }
                if (s[i] == ',') { i++; continue; }
                a.Add(Val(s, ref i));
            }
            return a;
        }
        if (c == '"') return Str(s, ref i);
        if (c == 't' && i + 3 < s.Length) { i += 4; return true; }
        if (c == 'f' && i + 4 < s.Length) { i += 5; return false; }
        if (c == 'n' && i + 3 < s.Length) { i += 4; return null; }
        int start = i;
        while (i < s.Length && "+-0123456789.eE".IndexOf(s[i]) >= 0) i++;
        double dv;
        if (double.TryParse(s.Substring(start, i - start), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out dv)) return dv;
        return null;
    }
    static string Str(string s, ref int i)
    {
        i++; // opening quote
        var sb = new StringBuilder();
        while (i < s.Length && s[i] != '"')
        {
            if (s[i] == '\\' && i + 1 < s.Length)
            {
                i++;
                char e = s[i];
                if (e == 'u' && i + 4 < s.Length)
                {
                    sb.Append((char)Convert.ToInt32(s.Substring(i + 1, 4), 16));
                    i += 4;
                }
                else if (e == 'n') sb.Append('\n');
                else if (e == 't') sb.Append('\t');
                else if (e == 'r') sb.Append('\r');
                else sb.Append(e);
            }
            else sb.Append(s[i]);
            i++;
        }
        i++;
        return sb.ToString();
    }
    public static Dictionary<string, object> Obj(object o) { return o as Dictionary<string, object>; }
    public static List<object> Arr(object o) { return o as List<object>; }
    public static string S(Dictionary<string, object> d, string k, string def)
    {
        object v; if (d != null && d.TryGetValue(k, out v) && v != null) return v as string ?? v.ToString();
        return def;
    }
    public static int I(Dictionary<string, object> d, string k, int def)
    {
        object v; if (d != null && d.TryGetValue(k, out v) && v != null)
        {
            try { return (int)Math.Round(Convert.ToDouble(v)); } catch { }
        }
        return def;
    }
    public static double D(Dictionary<string, object> d, string k, double def)
    {
        object v; if (d != null && d.TryGetValue(k, out v) && v != null)
        {
            try { return Convert.ToDouble(v); } catch { }
        }
        return def;
    }
    public static int[] IA(Dictionary<string, object> d, string k, int[] def)
    {
        object v; if (d == null || !d.TryGetValue(k, out v) || v == null) return def;
        var a = v as List<object>;
        if (a == null || a.Count == 0) return def;
        var r = new int[a.Count];
        for (int i = 0; i < a.Count; i++) { try { r[i] = (int)Math.Round(Convert.ToDouble(a[i])); } catch { r[i] = 0; } }
        return r;
    }
}

// ---------------- Win32 ----------------
[StructLayout(LayoutKind.Sequential)] struct POINT { public int x, y; }
[StructLayout(LayoutKind.Sequential)] struct SIZE { public int cx, cy; }
[StructLayout(LayoutKind.Sequential, Pack = 1)]
struct BLENDFUNCTION { public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat; }

[StructLayout(LayoutKind.Sequential)]
struct XINPUT_GAMEPAD
{
    public ushort wButtons;
    public byte bLeftTrigger, bRightTrigger;
    public short sThumbLX, sThumbLY, sThumbRX, sThumbRY;
}
[StructLayout(LayoutKind.Sequential)]
struct XINPUT_STATE
{
    public uint dwPacketNumber;
    public XINPUT_GAMEPAD Gamepad;
}

static class W
{
    public const int WS_EX_TOPMOST = 0x8;
    public const int WS_EX_LAYERED = 0x80000, WS_EX_TRANSPARENT = 0x20,
                     WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x8000000, GWL_EXSTYLE = -20;
    public const byte AC_SRC_OVER = 0, AC_SRC_ALPHA = 1;
    public static readonly IntPtr HWND_TOPMOST = new IntPtr(-1);
    public const uint SWP_NOMOVE = 0x2, SWP_NOSIZE = 0x1, SWP_NOACTIVATE = 0x10;

    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int vk);
    [DllImport("kernel32.dll")] public static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
    [DllImport("advapi32.dll", SetLastError = true)] public static extern bool OpenProcessToken(IntPtr proc, int access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)] public static extern bool GetTokenInformation(IntPtr token, int cls, ref int info, int len, out int ret);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
    [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
    [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr o);
    [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr o);
    [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
    [DllImport("user32.dll")] public static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst,
        ref POINT pptDst, ref SIZE psize, IntPtr hdcSrc, ref POINT pptSrc, int crKey, ref BLENDFUNCTION pblend, int flags);
    [DllImport("user32.dll")] public static extern int SetWindowLong(IntPtr hWnd, int nIndex, int v);
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();

    // 系统级按键表（游戏独占全屏/高权限时可能读不到，所以还要靠 Hook 兜底）
    public static bool DownRaw(int vk) { return vk != 0 && (GetAsyncKeyState(vk) & 0x8000) != 0; }
    public static bool Down(int vk) { return DownRaw(vk) || W.Hook.Down(vk); }

    [DllImport("xinput1_4.dll", EntryPoint = "XInputGetState")] static extern int XInputGetState14(int i, out XINPUT_STATE s);
    [DllImport("xinput1_3.dll", EntryPoint = "XInputGetState")] static extern int XInputGetState13(int i, out XINPUT_STATE s);

    // ---------- 全局低级键鼠钩子（能否读到按键就靠它） ----------
    public static class Hook
    {
        const int WH_KEYBOARD_LL = 13, WH_MOUSE_LL = 14;
        const int WM_KEYDOWN = 0x100, WM_KEYUP = 0x101, WM_SYSKEYDOWN = 0x104, WM_SYSKEYUP = 0x105;
        const int WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202;
        const int WM_RBUTTONDOWN = 0x204, WM_RBUTTONUP = 0x205;
        const int WM_MBUTTONDOWN = 0x207, WM_MBUTTONUP = 0x208;
        const int WM_XBUTTONDOWN = 0x20B, WM_XBUTTONUP = 0x20C;
        const int WM_MOUSEWHEEL = 0x20A;

        [StructLayout(LayoutKind.Sequential)]
        struct KBDLLHOOKSTRUCT { public int vkCode; public int scanCode; public int flags; public int time; public IntPtr dwExtraInfo; }
        [StructLayout(LayoutKind.Sequential)]
        struct MSLLHOOKSTRUCT { public int x; public int y; public int mouseData; public int flags; public int time; public IntPtr dwExtraInfo; }

        delegate IntPtr Proc(int code, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, Proc proc, IntPtr hMod, int threadId);
        [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr h);
        [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr wParam, IntPtr lParam);
        [DllImport("kernel32.dll", CharSet = CharSet.Auto)] static extern IntPtr GetModuleHandle(string name);

        static Proc kbProc = KbCallback, msProc = MsCallback;
        static IntPtr kbHook = IntPtr.Zero, msHook = IntPtr.Zero;
        static readonly object lk = new object();
        static readonly bool[] down = new bool[256];
        static readonly int[] hits = new int[256];
        // 按住时长：游戏放大招时会播放过场动画、把键盘独占掉，GetAsyncKeyState 那一刻读不到按下，
        // 但低级键盘钩子照样能收到 down / up 事件，用它自己算时长最准。
        // downAt = 这次按下的时刻（ms），lastHeld = 上一次按住的总时长，downSeq = 按下次数（用来分辨"这次按下"和"上一次")  
        // downAt / lastHeld 用 KBDLLHOOKSTRUCT.time（事件真实时间，GetTickCount 基准）而不是回调处理时刻：
        // 界面线程忙的时候回调会晚到几百毫秒，用处理时刻会把 120ms 的短按数成 300ms。
        static readonly int[] downAt = new int[256];
        static readonly int[] lastHeld = new int[256];
        static readonly int[] downSeq = new int[256];

        // 这次按住的毫秒数：还按着就是「到现在多久」，松了就是「上次一共按了多久」
        public static int HeldMs(int vk)
        {
            if (vk <= 0 || vk >= 256) return 0;
            lock (lk)
            {
                if (!down[vk]) return lastHeld[vk];
                int d = unchecked(Environment.TickCount - downAt[vk]);
                // 8 秒还没收到抬起 → 多半是按键抬起事件被游戏吞了，当成已松手，免得一直挂着
                if (d < 0 || d > 8000) { down[vk] = false; lastHeld[vk] = d < 0 ? 0 : d; return lastHeld[vk]; }
                return d;
            }
        }

        // 按下次数：用来判断「这次按下」是不是本步开始之后才发生的（防止上一步的残留时长直接算过关）
        public static int DownSeq(int vk)
        {
            if (vk <= 0 || vk >= 256) return 0;
            lock (lk) return downSeq[vk];
        }
        static int wheel;            // 累计滚轮格数（上滚 +1，下滚 -1）

        public static string Status = "not installed";
        public static bool Ready { get { return kbHook != IntPtr.Zero && msHook != IntPtr.Zero; } }

        public static void Install()
        {
            if (kbHook != IntPtr.Zero && msHook != IntPtr.Zero) return;
            IntPtr mod = GetModuleHandle(null);
            try { kbHook = SetWindowsHookEx(WH_KEYBOARD_LL, kbProc, mod, 0); } catch { }
            try { msHook = SetWindowsHookEx(WH_MOUSE_LL, msProc, mod, 0); } catch { }
            Status = "keyboard " + (kbHook != IntPtr.Zero ? "ok" : "FAIL")
                   + " / mouse " + (msHook != IntPtr.Zero ? "ok" : "FAIL");
        }

        public static bool Down(int vk)
        {
            if (vk <= 0 || vk >= 256) return false;
            lock (lk) return down[vk];
        }

        // 把当前累计的按下次数整帧搬走并清零：没被任何一步用到的旧点击不会一直攒着，
        // 否则在别的步上点的左键会在轮到普攻步时一次性炸出来（看起来像「自动过了几个普攻」）
        public static void Snapshot(int[] into)
        {
            if (into == null) return;
            lock (lk)
            {
                for (int i = 0; i < 256 && i < into.Length; i++) { into[i] = hits[i]; hits[i] = 0; }
            }
        }

        // 取走累计的滚轮格数（F7 交互模式下用来缩放）
        public static int TakeWheel()
        {
            lock (lk) { int n = wheel; wheel = 0; return n; }
        }

        public static int TakeHits(int vk)
        {
            if (vk <= 0 || vk >= 256) return 0;
            lock (lk) { int n = hits[vk]; hits[vk] = 0; return n; }
        }

        static void Mark(int vk, bool dn)
        {
            Mark(vk, dn, Environment.TickCount);
        }

        static void Mark(int vk, bool dn, int t)
        {
            if (vk <= 0 || vk >= 256) return;
            lock (lk)
            {
                if (dn && !down[vk])
                {
                    if (hits[vk] < 1000) hits[vk]++;
                    downAt[vk] = t;
                    if (downSeq[vk] < int.MaxValue) downSeq[vk]++;
                }
                else if (!dn && down[vk])
                {
                    int d = unchecked(t - downAt[vk]);
                    lastHeld[vk] = d < 0 ? 0 : d;
                }
                down[vk] = dn;
            }
        }

        static IntPtr KbCallback(int code, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (code >= 0)
                {
                    int w = (int)wParam;
                    if (w == WM_KEYDOWN || w == WM_SYSKEYDOWN)
                    {
                        KBDLLHOOKSTRUCT d = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                        Mark(d.vkCode, true, d.time);
                    }
                    else if (w == WM_KEYUP || w == WM_SYSKEYUP)
                    {
                        KBDLLHOOKSTRUCT d = (KBDLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(KBDLLHOOKSTRUCT));
                        Mark(d.vkCode, false, d.time);
                    }
                }
            }
            catch { }
            return CallNextHookEx(kbHook, code, wParam, lParam);
        }

        static IntPtr MsCallback(int code, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (code >= 0)
                {
                    int w = (int)wParam;
                    int vk = 0; bool dn = false, isBtn = false;
                    if (w == WM_LBUTTONDOWN) { vk = 0x01; dn = true; isBtn = true; }
                    else if (w == WM_LBUTTONUP) { vk = 0x01; isBtn = true; }
                    else if (w == WM_RBUTTONDOWN) { vk = 0x02; dn = true; isBtn = true; }
                    else if (w == WM_RBUTTONUP) { vk = 0x02; isBtn = true; }
                    else if (w == WM_MBUTTONDOWN) { vk = 0x04; dn = true; isBtn = true; }
                    else if (w == WM_MBUTTONUP) { vk = 0x04; isBtn = true; }
                    else if (w == WM_XBUTTONDOWN || w == WM_XBUTTONUP)
                    {
                        MSLLHOOKSTRUCT m = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                        int btn = (m.mouseData >> 16) & 0xFFFF;
                        vk = btn == 2 ? 0x06 : 0x05;
                        dn = (w == WM_XBUTTONDOWN);
                        isBtn = true;
                    }
                    if (isBtn) Mark(vk, dn);
                    else if (w == WM_MOUSEWHEEL)
                    {
                        MSLLHOOKSTRUCT m = (MSLLHOOKSTRUCT)Marshal.PtrToStructure(lParam, typeof(MSLLHOOKSTRUCT));
                        int delta = (short)((m.mouseData >> 16) & 0xFFFF);
                        if (delta != 0)
                        {
                            int notches = delta / 120;
                            if (notches == 0) notches = delta > 0 ? 1 : -1;
                            lock (lk) { wheel += notches; }
                        }
                    }
                }
            }
            catch { }
            return CallNextHookEx(msHook, code, wParam, lParam);
        }
    }

    static int padSource = -1;   // -1 未探测，0 无，1 = 1_4，2 = 1_3
    // XInput 第一次调用要等驱动初始化（实测能卡 1.5 秒），所以 HTTP 线程绝不能直接调它，
    // 一律读主循环每 100ms 刷新的缓存值。以前 GET 里直接调，导致「提示条刚起来时页面探测超时、
    // 连带两条实例互相看不见」。
    public static volatile int PadCache;

    public static int PadButtons()
    {
        try { return PadButtonsInner(); } catch { padSource = 0; return 0; }
    }

    static int PadButtonsInner()
    {
        if (padSource == 0) return 0;
        for (int i = 0; i < 4; i++)
        {
            XINPUT_STATE st;
            int r;
            if (padSource == 2) r = XInputGetState13(i, out st);
            else if (padSource == 1) r = XInputGetState14(i, out st);
            else
            {
                r = XInputGetState14(i, out st);
                if (r != 0) r = XInputGetState13(i, out st);
                if (r == 0) padSource = 1;
                else { padSource = 2; r = XInputGetState13(i, out st); }
                if (r != 0) { padSource = 0; return 0; }
            }
            if (r == 0)
            {
                if (padSource < 0) padSource = 1;
                return st.Gamepad.wButtons;
            }
        }
        return 0;
    }
}

// ---------------- 步骤 ----------------
class Step
{
    public string Kind = "battle";
    public int Slot;
    public string Icon = "";
    public string Badge = "";
    public Bitmap BadgeBmp;
    public string Note = "";
    public int Ms = 2000;          // 只有 wait 用
    public Bitmap Bmp;             // 解出来的图标
}

class Overlay : Form
{
    // ---- 设置 ----
    int barAlpha = 16, cardAlpha = 50, iconAlpha = 100;
    int heavyHoldMs = 3000, holdMinMs = 300;
    int normalGapMs = 0;                     // 普攻两次识别之间的最小间隔；0 = 每按一下都算一步
    // 后摇：这一步按下去之后，等技能动作走完再点亮下一步（毫秒）。0 = 立刻跳下一步（原来的行为）
    int delayBattle = 300, delayCombo = 250, delayUltimate = 600, delayNormal = 0;
    DateTime pendingAt = DateTime.MinValue;  // 进入后摇的时刻；非 MinValue 表示正在等后摇
    int pendingIdx = -1;                     // 后摇结束后要跳到哪一步
    bool pendingFinish;                      // 这次后摇结束时轴就结束了（末步）
    int autoSkipCombo, autoLoop = 1;
    int[] keySlots = new int[] { 0x31, 0x32, 0x33, 0x34 };
    int keyCombo = 0x45, keyAlt = 0x12, keyNormal = 0x01;
    // ---- 大招（ultimate）触发方式：两套键二选一 ----
    // ultMode = 0 → Alt + 号位键（keyAlt + keySlots）
    // ultMode = 1 → 长按号位键（和游戏一致：点一下是战技，按住 0.3 秒是终结技），默认
    // ultMode = 2 → 键盘不接管大招（页面上照常显示，到时自动跳过）
    // ultMode = 3 → 直接按 F1~F4（ultKeys[号位-1]），不需要修饰键
    // ultKeys 里某一格 = 0 表示那个号位禁用；用一套时另一套留着也不会生效。
    int ultMode = 1;
    int[] ultKeys = new int[] { 0x70, 0x71, 0x72, 0x73 };
    int[] padSlots = new int[] { 0x4000, 0x8000, 0x2000, 0x1000 };
    int padCombo = 0x0080, padMod = 0x0040, padUltMod = 0x0080;
    int padPrev;

    List<Step> steps = new List<Step>();
    int idx;
    bool finished;
    DateTime litAt = DateTime.Now, skipLitAt = DateTime.MinValue, holdStart = DateTime.MinValue;
    bool missingKeyWarned;
    // 诊断用：当前步在等哪个键、实际按下了哪些键（只记按下边沿，同一键 0.8 秒一次）
    readonly bool[] prevAny = new bool[256];
    readonly System.Collections.Generic.Dictionary<int, long> edgeLogAt
        = new System.Collections.Generic.Dictionary<int, long>();
    long waitLogAt;
    int waitIdx = -1;
    DateTime lastInputAt = DateTime.Now;
    DateTime startedAt = DateTime.Now;
    DateTime lastReqAt = DateTime.Now;
    // v1.25.3：页面卸载时发来的「我要走了」不立刻退，而是挂一个宽限期。
    // 原因是 pagehide 在浏览器把后台标签冻结/丢弃（Memory Saver）、进 bfcache 时也会触发，
    // 以前收到 close 就直接 Close，条会在「按重击那几秒」突然消失，把页面切回来才又出现。
    // 现在：bye 只开始倒计时，倒计时内任何请求（页面回来 / 刷新后重启 / 新实例转发）都会撤回它。
    DateTime byeAt = DateTime.MinValue;      // 到期时刻
    DateTime byeSetAt = DateTime.MinValue;   // 收到 bye 的时刻（撤回判断用它，不能用未来的 byeAt）
    int idleMs = 120000;                     // 这么久没有任何请求进来就自己退（页面关掉后不该留在屏幕上）
                                             // v1.25.2：900000 -> 120000。页面活着时每 700ms 就 GET 一次，
                                             // 后台/最小化最坏被浏览器节流到 60 秒一次，120 秒留了一倍余量；
                                             // 页面一关，2 分钟内条一定退场，不再赖在屏幕上 15 分钟。

    public void Touch()
    {

        lastReqAt = DateTime.Now;
        everReq = true;
        // 页面又回来了（刷新后重启、bfcache 恢复、切回标签）：撤销退场倒计时。
        // 400ms 内到达的请求不算 —— 那是 bye 发出时还在路上的 GET，不是「页面还活着」的证据。
        if (byeAt != DateTime.MinValue && ElapsedMs(byeSetAt) > 400)
        {
            byeAt = DateTime.MinValue; byeSetAt = DateTime.MinValue;
            Log("bye 撤回：页面又活过来了，继续待命");
        }
    }
    bool noInputWarned;
    DateTime lastNormalAt = DateTime.MinValue;   // 上一次被识别的普攻按键时间
    bool[] prevDown = new bool[256];
    int lastEdgeHits;
    // 长按号位键模式下，记着这一步第一次进来看见的状态：如果刚切到这一步时键已经按着
    // （上一步是按住的没松手），就得等松手重新按才算，不然会一按住连过两步
    int ultStepMark = -1;
    bool ultNeedRelease;
    int ultSeq0;                 // 进本步那一刻的按下次数快照：只有「本步开始之后的新按下」才认

    // ---- 命中计数（音游模式靠它提速）----
    // 页面在音游模式下每 60ms GET 一次根路径，读 hitCount / hitKind：
    // 数字变了就当玩家刚按中一下，按 kind 决定这次升几档（见 可视化排轴器.html 的 ymOnPress：
    // heavy +1 档、combo/battle +2 档、ultimate +4 档）。
    // 以前这两个字段根本不存在，页面读到的永远是 undefined —— 现场表现就是
    // 「音游模式下按技能，倍率一点不涨，只有调试用的 ymHit() 能动」。
    // 现在真实按键每被识别一次就 +1，先记数再走原来的推进逻辑，两者互不影响。
    int hitSeq;
    string hitKindNow = "";
    DateTime hitLogAt = DateTime.MinValue;

    public int HitCount { get { lock (sync) return hitSeq; } }
    public string HitKind { get { lock (sync) return hitKindNow; } }

    void MarkHit(string kind)
    {
        lock (sync) { hitSeq++; hitKindNow = kind ?? ""; }
        if (RhythmMode)
        {
            SetJudge(kind);                 // v1.28.0：命中就弹 HIT / COMBO / ULT / HEAVY
            comboCount++; comboAt = DateTime.Now; fxAt = comboAt;   // 连击航道 + 命中射线
            if (kind == "ultimate") ultAt = comboAt;                // 大招冲击波 + ULTIMATE 大字
        }
        // 一个技能连按几下时日志别刷屏：500ms 内只记第一行
        if (hitLogAt == DateTime.MinValue || ElapsedMs(hitLogAt) >= 500)
        {
            hitLogAt = DateTime.Now;
            Log("hit #" + hitSeq + " kind=" + (kind ?? ""));
        }
    }

    double scale = 1.0;
    double lastW = 200, lastH = 60;
    int posX = -1, posY = -1;
    bool interactive;          // 按住 F7
    bool dragging;
    POINT dragStart; int dragBaseX, dragBaseY;

    readonly string dir;
    readonly object sync = new object();

    const int CARD_W = 66, CARD_H = 86, GAP = 8, PAD = 10, FOOT = 0;

    public Overlay(string dataDir)
    {
        dir = dataDir;
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        // 真实尺寸/位置由 UpdateLayeredWindow 决定；还没数据时先缩到屏外 1x1，
        // 否则 Application.Run 会先把它按 10x10 画在左上角（就是那道「闪一下」）
        Bounds = new Rectangle(-4000, -4000, 1, 1);
        TopMost = true;
        Text = "排轴提示条";
        SetStyle(ControlStyles.Opaque, true);
        LoadScalePos();
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= W.WS_EX_LAYERED | W.WS_EX_TRANSPARENT | W.WS_EX_TOOLWINDOW | W.WS_EX_NOACTIVATE
                          | W.WS_EX_TOPMOST;
            return cp;
        }
    }

    protected override bool ShowWithoutActivation { get { return true; } }

    // ---------- 日志 ----------
    // 音游那条走独立日志文件，免得和排轴条的时间线搅在一起
    public static string LogFile = "overlay_pro.log";

    public static void Log(string s)
    {
        try
        {
            string d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AxisPlanner");
            Directory.CreateDirectory(d);
            File.AppendAllText(Path.Combine(d, LogFile),
                DateTime.Now.ToString("HH:mm:ss.fff") + "  " + s + Environment.NewLine, Encoding.UTF8);
        }
        catch { }
    }

    string PosFile { get { return Path.Combine(dir, "overlay_pro_pos.txt"); } }
    string ScaleFile { get { return Path.Combine(dir, "overlay_pro_scale.txt"); } }

    void LoadScalePos()
    {
        try
        {
            if (File.Exists(ScaleFile))
            {
                double v;
                if (double.TryParse(File.ReadAllText(ScaleFile).Trim(), System.Globalization.NumberStyles.Float,
                    System.Globalization.CultureInfo.InvariantCulture, out v) && v >= 0.5 && v <= 2.5) scale = v;
            }
            if (File.Exists(PosFile))
            {
                var p = File.ReadAllText(PosFile).Trim().Split(',');
                if (p.Length >= 2) { posX = int.Parse(p[0]); posY = int.Parse(p[1]); }
            }
        }
        catch { }
    }

    void SaveScalePos()
    {
        try { File.WriteAllText(ScaleFile, scale.ToString(System.Globalization.CultureInfo.InvariantCulture)); } catch { }
        try { File.WriteAllText(PosFile, posX + "," + posY); } catch { }
    }

    // ---------- 载荷 ----------
    public void ApplyJson(string text)
    {
        lock (sync)
        {
            try
            {
                var root = J.Obj(J.Parse(text));
                if (root == null) { Log("apply json fail: 不是对象"); return; }
                // v1.28.5：beat 是 15Hz 的高频心跳（页面 66ms 推一次）。
                // 以前每条请求都 dirty=true，exe 就每 66ms 整条 layered window 重画一次，
                // 游戏里表现为音乐发顿、点设置卡一下。纯 beat 请求交给下面的分支按需置 dirty。
                bool beatOnly = (root.Count == 1 && root.ContainsKey("beat"));
                if (!beatOnly) dirty = true;

                string cmd = J.S(root, "cmd", "");
                if (cmd == "bye")
                {
                    // 页面卸载（关标签/关窗口/刷新/被浏览器丢弃）时发来的软退出：先挂倒计时。
                    int grace = Math.Max(500, Math.Min(30000, J.I(root, "graceMs", 3000)));
                    byeSetAt = DateTime.Now;
                    byeAt = DateTime.Now.AddMilliseconds(grace);
                    Log("收到 bye：页面卸载了，" + grace + "ms 后退出（期间页面回来就撤销）");
                    return;
                }
                if (cmd == "close")
                {
                    Log("cmd close" + (root.ContainsKey("from") ? " from=" + J.S(root, "from", "") : ""));
                    // 接管期间新旧两条会重叠在同一位置，看起来「两个轴闪一下」。
                    // 旧条收到 close 立刻隐藏自己，视觉上只剩一条。
                    try { Hide(); } catch { }
                    // v1.25.4：先把监听端口和互斥体交出去，再走窗口收尾。
                    // 提权实例此刻正卡在「probe 端口直到 0」的循环里（最多 2 秒），
                    // 端口晚关多久，屏幕上就空白多久 —— 22:05:37 那次空了 2.2 秒就是这么来的。
                    try { Server.Stop(); } catch { }
                    try { Program.ReleaseLock(); } catch { }
                    if (IsHandleCreated) BeginInvoke((Action)(() => { try { Hide(); } catch { } try { Close(); } catch { } }));
                    else { try { Close(); } catch { } }
                    return;
                }
                if (cmd == "hide")
                {
                    // 只隐藏：进程、HTTP 端口、键盘钩子全部留着，再点是毫秒级回来的
                    Log("cmd hide：隐藏悬浮条（进程常驻，随时可再亮）");
                    manualHide = true;
                    try { Hide(); } catch { }
                    return;
                }
                if (cmd == "show")
                {
                    Log("cmd show：重新显示悬浮条");
                    manualHide = false;
                    dirty = true;
                    RenderNow();
                    return;
                }
                if (cmd == "clear")
                {
                    // 显式清空：只有这条命令能清掉正在显示的轴（steps:[] 不再有这个副作用）
                    Log("cmd clear：清空排轴");
                    steps = new List<Step>();
                    idx = 0; finished = false;
                    pendingAt = DateTime.MinValue; pendingIdx = -1; pendingFinish = false;
                    dirty = true;
                    try { if (Visible) Hide(); } catch { }
                    return;
                }
                if (cmd == "dump")
                {
                    dumpPath = J.S(root, "path", Path.Combine(Path.GetTempPath(), "pro_frame.png"));
                    Log("cmd dump -> " + dumpPath);
                    // 必须强制重画：Render() 在 dirty=false 时会直接 return，dump 就永远不出图
                    dirty = true;
                    RenderNow();
                    return;
                }

                // 设置
                if (root.ContainsKey("x")) posX = J.I(root, "x", posX);
                if (root.ContainsKey("y")) posY = J.I(root, "y", posY);
                if (root.ContainsKey("x") || root.ContainsKey("y")) { ClampPos(); SaveScalePos(); }
                if (root.ContainsKey("scale")) scale = Math.Max(0.5, Math.Min(2.5, J.D(root, "scale", scale)));

                if (root.ContainsKey("barAlpha")) barAlpha = J.I(root, "barAlpha", barAlpha);
                if (root.ContainsKey("cardAlpha")) cardAlpha = J.I(root, "cardAlpha", cardAlpha);
                if (root.ContainsKey("iconAlpha")) iconAlpha = J.I(root, "iconAlpha", iconAlpha);
                if (root.ContainsKey("heavyHoldMs")) heavyHoldMs = J.I(root, "heavyHoldMs", heavyHoldMs);
                if (root.ContainsKey("holdMinMs")) holdMinMs = J.I(root, "holdMinMs", holdMinMs);
                if (root.ContainsKey("autoSkipCombo")) autoSkipCombo = J.I(root, "autoSkipCombo", autoSkipCombo);
                if (root.ContainsKey("autoLoop")) autoLoop = J.I(root, "autoLoop", autoLoop);
                keySlots = J.IA(root, "keySlots", keySlots);
                keyCombo = J.I(root, "keyCombo", keyCombo);
                keyAlt = J.I(root, "keyAlt", keyAlt);
                keyNormal = J.I(root, "keyNormal", keyNormal);
                if (root.ContainsKey("ultMode")) ultMode = Math.Max(0, Math.Min(3, J.I(root, "ultMode", ultMode)));
                ultKeys = J.IA(root, "ultKeys", ultKeys);
                if (ultKeys == null || ultKeys.Length != 4) ultKeys = new int[] { 0x70, 0x71, 0x72, 0x73 };
                for (int ui = 0; ui < ultKeys.Length; ui++)
                    if (ultKeys[ui] < 0 || ultKeys[ui] > 255) ultKeys[ui] = 0;
                if (root.ContainsKey("normalGapMs")) normalGapMs = Math.Max(0, Math.Min(2000, J.I(root, "normalGapMs", normalGapMs)));
                if (root.ContainsKey("delayBattle")) delayBattle = Math.Max(0, Math.Min(5000, J.I(root, "delayBattle", delayBattle)));
                if (root.ContainsKey("delayCombo")) delayCombo = Math.Max(0, Math.Min(5000, J.I(root, "delayCombo", delayCombo)));
                if (root.ContainsKey("delayUltimate")) delayUltimate = Math.Max(0, Math.Min(5000, J.I(root, "delayUltimate", delayUltimate)));
                if (root.ContainsKey("delayNormal")) delayNormal = Math.Max(0, Math.Min(5000, J.I(root, "delayNormal", delayNormal)));
                if (root.ContainsKey("idleMs")) idleMs = Math.Max(0, Math.Min(3600000, J.I(root, "idleMs", idleMs)));
                padSlots = J.IA(root, "padSlots", padSlots);
                padCombo = J.I(root, "padCombo", padCombo);
                padMod = J.I(root, "padMod", padMod);
                padUltMod = J.I(root, "padUltMod", padUltMod);
                if (root.ContainsKey("beat"))
                {
                    // 只有能量真的跳了才记时间并重画；静止段落里这几百条请求就等于零开销
                    int nb = Math.Max(0, Math.Min(255, J.I(root, "beat", beatVal)));
                    if (beatAt == DateTime.MinValue || Math.Abs(nb - beatVal) >= 3)
                    {
                        beatVal = nb; beatAt = DateTime.Now; dirty = true;
                    }
                }

                var arr = J.Arr(root.ContainsKey("steps") ? root["steps"] : null);
                if (arr != null)
                {
                    var list = new List<Step>();
                    foreach (var o in arr)
                    {
                        var d = J.Obj(o);
                        if (d == null) continue;
                        var st = new Step();
                        st.Kind = J.S(d, "kind", "battle");
                        st.Slot = J.I(d, "slot", 0);
                        st.Icon = J.S(d, "icon", "");
                        st.Badge = J.S(d, "badge", "");
                        st.Note = J.S(d, "note", "");
                        st.Ms = J.I(d, "ms", 2000);
                        if (st.Ms < 100) st.Ms = 100;
                        if (st.Ms > 99000) st.Ms = 99000;
                        if (!Valid(st.Kind)) { Log("skip bad step: " + st.Kind); continue; }
                        st.Bmp = LoadIcon(st.Icon);
                        st.BadgeBmp = LoadIcon(st.Badge);
                        list.Add(st);
                    }
                    // 空 steps 绝对不能用来覆盖正在显示的轴。
                    // 启动包（协议 URL 装不下步骤，页面只发设置）和「已有实例在跑，把启动包转交给它」
                    // 都会带 steps:[]。以前这里照单全收 → steps 变空 → RenderNow 里 n==0 就 Hide()，
                    // 现场表现就是「条出现一两秒后消失，又冒出来，点个技能又消失」。
                    if (list.Count == 0 && steps.Count > 0)
                    {
                        Log("忽略空 steps（当前 " + steps.Count + " 步，保留不动；要清空请发 cmd=clear）");
                    }
                    else
                    {
                        bool keepPos = (idx > 0 && steps.Count > 0);
                        steps = list;
                        if (!keepPos) { idx = 0; finished = false; litAt = DateTime.Now; skipLitAt = DateTime.MinValue; }
                        if (steps.Count > 0 && idx >= steps.Count) idx = Math.Max(0, steps.Count - 1);
                        pendingAt = DateTime.MinValue;
                        pendingIdx = -1;
                        pendingFinish = false;
                    }
                    Log(string.Format("payload steps={0} scale={1:0.##} heavyHoldMs={2} autoSkipCombo={3} keyNormal=0x{4:X2} normalGapMs={5} ultMode={6} ultKeys={7:X2},{8:X2},{9:X2},{10:X2}",
                        steps.Count, scale, heavyHoldMs, autoSkipCombo, keyNormal, normalGapMs, ultMode, ultKeys[0], ultKeys[1], ultKeys[2], ultKeys[3]));
                    Log(string.Format("post-delay ms: battle={0} combo={1} ultimate={2} normal={3}", delayBattle, delayCombo, delayUltimate, delayNormal));
                }

                if (!root.ContainsKey("steps"))
                    Log(string.Format("settings keyNormal=0x{0:X2} keySlots0=0x{1:X2} keyCombo=0x{2:X2} heavyHoldMs={3} holdMinMs={4} autoSkipCombo={5} scale={6:0.##} normalGapMs={7} ultMode={8} ultKeys={9:X2},{10:X2},{11:X2},{12:X2}",
                        keyNormal, keySlots.Length > 0 ? keySlots[0] : 0, keyCombo, heavyHoldMs, holdMinMs, autoSkipCombo, scale, normalGapMs,
                        ultMode, ultKeys[0], ultKeys[1], ultKeys[2], ultKeys[3]));

                var live = J.Obj(root.ContainsKey("live") ? root["live"] : null);
                if (live != null) { /* 预留：实时覆盖 */ }

                Render();
            }
            catch (Exception e) { Log("apply json fail: " + e.Message); }
        }
    }

    static bool Valid(string k)
    {
        return k == "battle" || k == "combo" || k == "ultimate" || k == "heavy" || k == "normal" || k == "wait";
    }

    // ---------- 图标 ----------
    Dictionary<string, Bitmap> iconCache = new Dictionary<string, Bitmap>();

    Bitmap LoadIcon(string v)
    {
        if (string.IsNullOrEmpty(v)) return null;
        if (iconCache.ContainsKey(v)) return iconCache[v];
        Bitmap bmp = null;
        try
        {
            int comma = v.IndexOf("base64,");
            if (comma > 0)
            {
                byte[] raw = Convert.FromBase64String(v.Substring(comma + 7));
                using (var ms = new MemoryStream(raw)) { var t = new Bitmap(ms); bmp = new Bitmap(t); }
            }
            else
            {
                string p = Path.Combine(dir, "icons", v.EndsWith(".png") ? v : v + ".png");
                if (!File.Exists(p)) p = Path.Combine(dir, "icons", "chr_" + v + ".png");
                if (File.Exists(p)) using (var t = Image.FromFile(p)) bmp = new Bitmap(t);
            }
        }
        catch { bmp = null; }
        iconCache[v] = bmp;
        return bmp;
    }

    // ---------- 语义（与旧版一致 + normal/wait） ----------
    int KeyOf(Step s)
    {
        if (s.Kind == "combo") return keyCombo;
        if (s.Kind == "heavy") return 0;
        if (s.Kind == "wait") return 0;
        if (s.Kind == "normal") return keyNormal;
        if (s.Kind == "ultimate")
        {
            // ultMode 0 = Alt+号位；1 = 长按号位键（和战技同一个键，靠按住时长区分）；3 = F1~F4
            if (ultMode == 2 || s.Slot < 1) return 0;
            if (ultMode == 3) return (s.Slot <= ultKeys.Length) ? ultKeys[s.Slot - 1] : 0;
            return (s.Slot <= keySlots.Length) ? keySlots[s.Slot - 1] : 0;
        }
        if (s.Slot >= 1 && s.Slot <= keySlots.Length) return keySlots[s.Slot - 1];
        return 0;
    }

    int PadKeyOf(Step s)
    {
        if (s.Kind == "combo") return padCombo;
        if (s.Kind == "heavy" || s.Kind == "wait" || s.Kind == "normal") return 0;
        if (s.Slot >= 1 && s.Slot <= padSlots.Length) return padSlots[s.Slot - 1];
        return 0;
    }

    // 手柄需要的修饰：战技 = padMod + 号位，终结 = padUltMod + 号位
    int PadModOf(Step s)
    {
        if (s.Kind == "battle") return padMod;
        if (s.Kind == "ultimate") return padUltMod;
        return 0;
    }

    bool PadEdge(int mask)
    {
        bool now = mask != 0 && (W.PadButtons() & mask) == mask;
        return now;
    }

    string VkName(int vk)
    {
        if (vk == 0) return "";
        if (vk == 0x01) return "左键";
        if (vk == 0x02) return "右键";
        if (vk == 0x04) return "中键";
        if (vk >= 0x30 && vk <= 0x39) return ((char)vk).ToString();
        if (vk >= 0x41 && vk <= 0x5A) return ((char)vk).ToString();
        if (vk == 0x12) return "Alt";
        if (vk == 0x11) return "Ctrl";
        if (vk == 0x10) return "Shift";
        if (vk == 0x20) return "空格";
        if (vk == 0x09) return "Tab";
        if (vk == 0x0D) return "回车";
        if (vk == 0x1B) return "Esc";
        if (vk >= 0x70 && vk <= 0x87) return "F" + (vk - 0x6F);
        return "0x" + vk.ToString("X2");
    }

    string KeyLabel(Step s)
    {
        if (s.Kind == "combo") return VkName(keyCombo);
        if (s.Kind == "heavy") return "";
        if (s.Kind == "wait") return "";
        if (s.Kind == "normal") return VkName(keyNormal);
        if (s.Kind == "ultimate")
        {
            int uk = KeyOf(s);
            if (uk == 0) return "";
            // 长按号位键：卡上写「长按1」，不然和同一号位的战技长得一模一样
            if (ultMode == 1) return "长按" + VkName(uk);
            if (ultMode == 3) return VkName(uk);
            return VkName(keyAlt) + "+" + VkName(uk);
        }
        return KeyOf(s) == 0 ? "" : VkName(KeyOf(s));
    }

    readonly int[] frameHits = new int[256];

    bool Edge(int vk)
    {
        if (vk <= 0 || vk >= 256) return false;
        // 钩子抓到的按下次数最可靠（快连点、游戏独占输入都算），有就直接算一次新的按下
        int h = frameHits[vk];
        if (h > 0) { frameHits[vk] = 0; prevDown[vk] = true; lastEdgeHits = h; lastInputAt = DateTime.Now; return true; }
        lastEdgeHits = 0;
        bool now = W.DownRaw(vk);
        bool was = prevDown[vk];
        prevDown[vk] = now;
        return now && !was;
    }

    void RememberKeys()
    {
        // 只处理当前步和下一步：整条轴扫一遍的话，17 步就是每帧 30 多次 GetAsyncKeyState，
        // 白白吃掉 CPU（而且旧的按键状态对判断没有任何帮助）。
        for (int d = 0; d <= 1; d++)
        {
            int i2 = idx + d;
            if (i2 < 0 || i2 >= steps.Count) continue;
            var s = steps[i2];
            int k = KeyOf(s); if (k > 0 && k < 256) prevDown[k] = W.Down(k);
            if (s.Kind == "ultimate" && ultMode == 0 && keyAlt > 0 && keyAlt < 256) prevDown[keyAlt] = W.Down(keyAlt);
        }
    }

    // 把当前这套排轴原样导成 JSON：新实例（提权后接管端口的那个）拿到它就能无缝接着显示，
    // 不会出现「旧条关掉、新条还没数据」的空白空档
    public string StateJson()
    {
        lock (sync)
        {
            var sb = new StringBuilder();
            sb.Append("{\"steps\":[");
            for (int i = 0; i < steps.Count; i++)
            {
                var st = steps[i];
                if (i > 0) sb.Append(',');
                sb.Append("{\"kind\":\"").Append(J.Esc(st.Kind)).Append("\",\"slot\":").Append(st.Slot)
                  .Append(",\"icon\":\"").Append(J.Esc(st.Icon)).Append("\"")
                  .Append(",\"badge\":\"").Append(J.Esc(st.Badge)).Append("\"")
                  .Append(",\"note\":\"").Append(J.Esc(st.Note)).Append("\"")
                  .Append(",\"ms\":").Append(st.Ms).Append('}');
            }
            // 接管端口时把这些设置一起带过去，新实例不至于退回 Alt 模式再等页面重推
            sb.Append("],\"ultMode\":").Append(ultMode)
              .Append(",\"ultKeys\":[").Append(ultKeys[0]).Append(',').Append(ultKeys[1])
              .Append(',').Append(ultKeys[2]).Append(',').Append(ultKeys[3]).Append("]}");
            return sb.ToString();
        }
    }

    public string CurJson()
    {
        lock (sync)
        {
            if (steps.Count == 0) return "{}";
            Step st = steps[idx];
            return "{\"i\":" + idx + ",\"kind\":\"" + st.Kind + "\",\"slot\":" + st.Slot
                 + ",\"need\":" + KeyOf(st) + ",\"ms\":" + st.Ms
                 + ",\"pending\":" + PendingLeftMs() + ",\"pendingTo\":" + pendingIdx + "}";
        }
    }

    public int StepCount { get { lock (sync) return steps.Count; } }
    public int Index { get { lock (sync) return idx; } }
    public double ScaleFactor { get { return scale; } }
    public int PosX { get { return posX; } }
    public int PosY { get { return posY; } }
    public int BarW { get { return (int)lastW; } }
    public int BarH { get { return (int)lastH; } }

    // 每种步的后摇时长（毫秒）
    int DelayOf(string kind)
    {
        switch (kind)
        {
            case "battle": return Math.Max(0, Math.Min(5000, delayBattle));
            case "combo": return Math.Max(0, Math.Min(5000, delayCombo));
            case "ultimate": return Math.Max(0, Math.Min(5000, delayUltimate));
            case "normal": return Math.Max(0, Math.Min(5000, delayNormal));
            default: return 0;   // heavy / wait 自己就是计时器，不再叠后摇
        }
    }

    // 后摇剩余毫秒（0 = 不在后摇里）
    int PendingLeftMs()
    {
        if (pendingAt == DateTime.MinValue || steps.Count == 0) return 0;
        int d = DelayOf(steps[idx].Kind);
        return (int)Math.Max(0, d - ElapsedMs(pendingAt));
    }

    // 真正跳步（不含后摇判定）
    void DoAdvance(int to)
    {
        dirty = true;
        if (to < 0 || to >= steps.Count) return;
        int from = idx;
        idx = to;
        Log("advance idx " + from + " -> " + idx + " kind=" + steps[idx].Kind);
        holdStart = DateTime.MinValue;
        skipLitAt = DateTime.MinValue;
        litAt = DateTime.Now;
        missingKeyWarned = false;
        RememberKeys();
    }

    void Advance()
    {
        if (steps.Count == 0) return;
        if (idx < steps.Count - 1)
        {
            // 技能后摇：先把「按下去了」记下来，等动作走完才点亮下一步，
            // 免得手快的时候提示条抢在技能结束前就把下一步算掉了。
            int d = DelayOf(steps[idx].Kind);
            if (d > 0 && pendingAt == DateTime.MinValue)
            {
                pendingAt = DateTime.Now;
                pendingIdx = idx + 1;
                Log("post-delay idx " + idx + " -> " + pendingIdx + " wait=" + d + "ms kind=" + steps[idx].Kind);
                Render();
                return;
            }
            DoAdvance(idx + 1);
        }
        else
        {
            // 末步也等一个后摇，免得技能还在演、提示条已经「跑完了」
            int dlast = DelayOf(steps[idx].Kind);
            if (dlast > 0 && pendingAt == DateTime.MinValue)
            {
                pendingAt = DateTime.Now;
                pendingIdx = idx;
                pendingFinish = true;
                Log("post-delay finish idx=" + idx + " wait=" + dlast + "ms kind=" + steps[idx].Kind);
                Render();
                return;
            }
            FinishAxis();
        }
        Render();
    }

    void FinishAxis()
    {
        dirty = true;
        if (finished) { Render(); return; }
        finished = true;
        Log("axis finished");
        if (autoLoop == 0)
        {
            BeginInvoke((Action)(() =>
            {
                try { Close(); } catch { }
                Server.Stop();
                Application.Exit();
            }));
        }
        else
        {
            idx = 0; finished = false; litAt = DateTime.Now; skipLitAt = DateTime.MinValue;
            ultStepMark = -1;   // 回到第一步时重新初始化长按判定（第一步就是大招时也要等松手）
            Log("auto loop: restart from step 0");
        }
        Render();
    }

    long ElapsedMs(DateTime t) { return t == DateTime.MinValue ? 0 : (long)(DateTime.Now - t).TotalMilliseconds; }

    // ---------- 主循环 ----------
    System.Windows.Forms.Timer timer;

    // 钩子和主循环要尽可能早起来：OnLoad 早于第一次绘制，
    // 放在 OnShown 里会让「页面刚把轴推过来、玩家立刻按第一下」的第一下丢掉。
    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        W.Hook.Install();
        Log("input hooks: " + W.Hook.Status);
        timer = new System.Windows.Forms.Timer();
        timer.Interval = 30;
        timer.Tick += (s, ev) => {
            try { Poll(); }
            catch (Exception ex) {
                try {
                    string d = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AxisPlanner");
                    System.IO.Directory.CreateDirectory(d);
                    System.IO.File.AppendAllText(System.IO.Path.Combine(d, "poll_ex.txt"),
                        DateTime.Now.ToString("HH:mm:ss.fff") + "  " + ex + "\r\n");
                } catch { }
            }
        };
        timer.Start();
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (steps.Count == 0) Hide();   // 没数据不亮相
        Render();
    }

    DateTime lastHookAt = DateTime.MinValue;
    DateTime lastHookTry = DateTime.MinValue;
    DateTime lastTopAt = DateTime.MinValue;
    bool dirty = true;                       // 画面需要重画

    // ---- 提权挂起 ----
    // 页面是从浏览器（普通权限）拽起本进程的，收不到管理员游戏按键，必须先喊 UAC。
    // 喊的过程中**不许亮相**：老行为是普通条先显示 1~2 秒，被提权实例 close 掉，
    // 提权条再显示 —— 屏幕上就是「出现、消失、又出现」三连。
    // 现在：普通条挂起不显示 → 提权实例接管后它悄悄退出 → 提权条直接亮，中间没有一帧空窗。
    public static volatile bool SuppressShow;
    static DateTime suppressSince = DateTime.Now;
    bool everShown;                          // 真的显示过没有（空轴时决定能不能 Hide）
    public bool ShownOnce { get { return everShown; } }
    // v1.26.2：页面上的「关闭悬浮窗」不再杀进程，只让它消失。
    // 进程留着，「启动悬浮窗」才是毫秒级回来的；以前每次关闭后再开都要重新走协议唤起，
    // 而本程序是 requireAdministrator，唤起必然弹 UAC —— UAC 会把整个桌面切到安全桌面，
    // 游戏画面黑几秒、键鼠全失效，用户感知就是「开关悬浮窗时莫名卡顿几秒」。
    public static volatile bool manualHide;
    public bool HiddenNow { get { return manualHide; } }
    public static void HoldForElevation()
    {
        suppressSince = DateTime.Now;
        SuppressShow = true;
    }
    public static void ReleaseElevation()
    {
        SuppressShow = false;
    }
    bool suppressSeen;
    DateTime lastRenderAt = DateTime.MinValue;
    DateTime scanAt = DateTime.MinValue;     // 无按键时的低频补扫
    DateTime padAt = DateTime.MinValue;      // 手柄轮询节流
    volatile bool everReq;                   // 有没有任何进程连过（页面推过数据/轮询过）

    // 刚启动时窗口可能比别的窗口早建、z 序被压后面；不管有没有收到排轴，每 400ms 顶一次
    void KeepTopMost()
    {
        try
        {
            if (lastTopAt != DateTime.MinValue && ElapsedMs(lastTopAt) < 2000) return;
            lastTopAt = DateTime.Now;
            if (!Visible) return;
            W.SetWindowPos(Handle, W.HWND_TOPMOST, 0, 0, 0, 0, W.SWP_NOMOVE | W.SWP_NOSIZE | W.SWP_NOACTIVATE);
        }
        catch { }
    }

    void Poll()
    {
        lock (sync)
        {
            // 每帧先取走本帧内的按键；没被当前步用到的就在这帧丢弃
            W.Hook.Snapshot(frameHits);
            // 钩子偶尔会装不上（窗口还没显示时），每秒补一次
            if (!W.Hook.Ready && (lastHookTry == DateTime.MinValue || ElapsedMs(lastHookTry) > 250))
            { lastHookTry = DateTime.Now; try { W.Hook.Install(); } catch { } }
            // 提权挂起三个出口：提权实例接管（我们收到 close 静静退出）、UAC 被拒（ReleaseElevation 放开）、
            // 等满 8 秒兜底放开。放开后必须补一次重画，否则窗口建好了却一直不 Show。
            if (SuppressShow && ElapsedMs(suppressSince) > 8000)
            {
                SuppressShow = false;
                Log("提权等待超时，普通条先亮相");
            }
            if (SuppressShow) suppressSeen = true;
            else if (suppressSeen) { suppressSeen = false; dirty = true; }
            KeepTopMost();
            if (presentCnt > 0 && (presentStatAt == DateTime.MinValue || ElapsedMs(presentStatAt) >= 5000))
            {
                // 屏幕刷新次数：旧版本是 60 次/秒整条重画，这里应该只有个位数（倒计时步也才 10 次/秒）
                if (presentStatAt != DateTime.MinValue) Log("重绘 " + (presentCnt * 1000 / Math.Max(1, ElapsedMs(presentStatAt))) + " 次/秒");
                presentStatAt = DateTime.Now;
                presentCnt = 0;
            }

            // 页面关掉/不排轴了，提示条不该一直挂在屏幕上：
            // 页面连着时每 0.7 秒轮询一次，超过 idleMs 完全没请求就收摊。
            // 另外：从来没有人连过的空条（被页面重复唤起一次之类）25 秒就自己退，
            // 免得屏幕上一直挂一条「等待排轴数据」。
            // v1.25.1：只收拾「从没被连过、也从没亮过」的空条。亮过的条交给 idleMs 兜底，
            // 否则提权接管后的新实例会在页面还没轮询起来时被这条直接杀掉（21:13:43 就是这么没的）。
            // v1.25.5：从 25 秒放宽到 180 秒。现在支持「先起条、再开页面」的一键用法，
            // 页面冷启动 + 用户点几下就可能超过 25 秒，条会先自己退掉。
            if (!everReq && !everShown && ElapsedMs(startedAt) > 180000)
            {
                Log("3 分钟没有任何进程连过来，自动退出（多半是被页面重复唤起了一次）");
                BeginInvoke((Action)(() => { try { Hide(); } catch { } try { Close(); } catch { } Server.Stop(); Application.Exit(); }));
                return;
            }
            if (byeAt != DateTime.MinValue && DateTime.Now >= byeAt)
            {
                Log("bye 宽限期到，退场");
                BeginInvoke((Action)(() => { try { Hide(); } catch { } try { Close(); } catch { } Server.Stop(); Application.Exit(); }));
                return;
            }
            if (idleMs > 0 && ElapsedMs(startedAt) > 5000 && ElapsedMs(lastReqAt) > idleMs)
            {
                Log((idleMs / 1000) + " 秒没有任何请求，自动退出（页面关掉了，或这次排轴已经结束）");
                BeginInvoke((Action)(() => { try { Close(); } catch { } Server.Stop(); Application.Exit(); }));
                return;
            }
            // 全局热键：只剩 F7 交互模式（Esc 从 v1.26.3 起不再绑定任何动作）
            bool f7 = W.Down(0x76);
            if (f7 != interactive)
            {
                interactive = f7;
                int ex = W.GetWindowLong(Handle, W.GWL_EXSTYLE);
                int want = interactive
                    ? (ex & ~W.WS_EX_TRANSPARENT)
                    : (ex | W.WS_EX_TRANSPARENT);
                W.SetWindowLong(Handle, W.GWL_EXSTYLE, want);
                if (interactive) Log("interactive mode ON（可拖动；[ ] 缩放）");
                Render();
            }
            // v1.26.3：Esc 不再有任何动作。
            // v1.26.2 把它改成「隐藏」，但它是无条件响应的 —— 游戏里按 Esc 开菜单/暂停，
            // 提示条就跟着消失了，用户实际踩到的就是这一下。
            // 收起/隐藏现在只由页面按钮发 {cmd:'hide'} 触发，键盘不再参与。
            // 这里仍然调用一次 Edge(0x1B)，只为了把边沿和 frameHits 消费掉，保持按键状态干净。
            Edge(0x1B);

            if (interactive)
            {
                HandleInteractive();
                return;
            }

            int padNow = 0;
            if (padAt == DateTime.MinValue || ElapsedMs(padAt) >= 100)
            {
                padAt = DateTime.Now;
                padNow = W.PadButtons();
                W.PadCache = padNow;
            }
            int padAdded = padNow & ~padPrev;
            if (padNow != 0 || padAdded != 0) padPrev = padNow;

            if (steps.Count == 0) return;
            // 隐藏期间不推进：条都看不见了，还跟着按键记步只会让再打开时对不上
            if (manualHide) return;
            Step st = steps[idx];

            long nowMs = Environment.TickCount;
            // 以前这里每帧（16ms）用 GetAsyncKeyState 扫 0x08..0xFE 共 247 个键，
            // 也就是每秒一万五千多次系统调用，整台机器都被拖卡。
            // 诊断不需要这么勤：只在「3 秒完全没读到按键」时每秒补扫一次，
            // 用来自证钩子装上了、权限够（游戏内能读到时不会有这段日志）。
            if (ElapsedMs(lastInputAt) > 3000 && (scanAt == DateTime.MinValue || ElapsedMs(scanAt) > 1000))
            {
                scanAt = DateTime.Now;
                for (int vk = 0x08; vk < 0xFF; vk++)
                {
                    bool dn = W.DownRaw(vk);
                    if (dn && !prevAny[vk])
                    {
                        lastInputAt = DateTime.Now;
                        long last;
                        edgeLogAt.TryGetValue(vk, out last);
                        if (nowMs - last > 800)
                        {
                            edgeLogAt[vk] = nowMs;
                            Log("key edge vk=0x" + vk.ToString("X2") + " idx=" + idx
                                + " kind=" + st.Kind + " need=0x" + KeyOf(st).ToString("X2"));
                        }
                    }
                    prevAny[vk] = dn;
                }
            }
            if (!noInputWarned && steps.Count > 0 && ElapsedMs(lastInputAt) > 30000 && st.Kind != "heavy" && st.Kind != "wait")
            {
                noInputWarned = true;
                Log("30 秒没读到任何按键：当前 elevated=" + (Program.IsElevated() ? "1" : "0") + "。游戏是管理员运行时，提示条必须也是管理员（双击『以管理员运行提示条.bat』），不然收不到它的按键");
            }
            int needNow = KeyOf(st);
            if (needNow != 0 && (waitIdx != idx || nowMs - waitLogAt > 4000))
            {
                waitIdx = idx;
                waitLogAt = nowMs;
                Log("waiting idx=" + idx + " kind=" + st.Kind + " need=0x" + needNow.ToString("X2"));
            }

            // 后摇期间：不接受任何新按键（否则就是用户说的「提前识别」），到点才点亮下一步
            if (pendingAt != DateTime.MinValue)
            {
                if (ElapsedMs(pendingAt) >= DelayOf(st.Kind))
                {
                    int to = pendingIdx;
                    bool fin = pendingFinish;
                    pendingAt = DateTime.MinValue;
                    pendingIdx = -1;
                    pendingFinish = false;
                    pendingFinish = false;
                    if (fin) FinishAxis();
                    else DoAdvance(to);
                    RememberKeys();
                    Render();
                    return;
                }
                RememberKeys();
                Render();
                return;
            }

            if (padAdded != 0)
            {
                int need = PadKeyOf(st);
                int mod = PadModOf(st);
                bool hit = need != 0
                    && (padNow & need) == need
                    && (mod == 0 || (padNow & mod) == mod);
                if (hit) { Log("pad hit idx=" + idx + " vk=0x" + need.ToString("X2")); MarkHit(st.Kind); Advance(); return; }
            }

            switch (st.Kind)
            {
                case "heavy":
                    {
                        if (skipLitAt == DateTime.MinValue) { skipLitAt = DateTime.Now; litAt = DateTime.Now; }
                        else if (ElapsedMs(skipLitAt) >= heavyHoldMs) { skipLitAt = DateTime.MinValue; Advance(); return; }
                        break;
                    }
                case "wait":
                    {
                        if (skipLitAt == DateTime.MinValue) { skipLitAt = DateTime.Now; litAt = DateTime.Now; }
                        else if (ElapsedMs(skipLitAt) >= st.Ms) { skipLitAt = DateTime.MinValue; Advance(); return; }
                        break;
                    }
                case "combo":
                    {
                        if (autoSkipCombo != 0)
                        {
                            if (skipLitAt == DateTime.MinValue) { skipLitAt = DateTime.Now; litAt = DateTime.Now; }
                            else if (ElapsedMs(skipLitAt) >= 900) { skipLitAt = DateTime.MinValue; Advance(); return; }
                        }
                        else if (Edge(keyCombo)) { MarkHit("combo"); Advance(); return; }
                        break;
                    }
                case "ultimate":
                    {
                        int k = KeyOf(st);
                        // 长按不走点按计数：这里的按下不能留在 frameHits 里，否则下一步（同一个号位键）
                        // 一进来就被当成"新按下"直接放过。prevDown 也一起压成 true —— Edge 的第二条路
                        // 是 GetAsyncKeyState 的上升沿，手指还按着时会从 false 跳到 true 再把下一步秒过。
                        if (k > 0 && k < 256) { frameHits[k] = 0; prevDown[k] = true; }
                        if (ultStepMark != idx)
                        {
                            ultStepMark = idx;
                            holdStart = DateTime.MinValue;
                            ultNeedRelease = (k > 0 && (W.Down(k) || W.Hook.Down(k)));
                            ultSeq0 = W.Hook.DownSeq(k);
                        }
                        if (k == 0)
                        {
                            // 没键可用（ultMode=2、号位越界、或这一位被设空了）：
                            // 给 1.5 秒让人看清是哪一步，然后自动往下走，不然整条轴卡死在这里
                            if (skipLitAt == DateTime.MinValue)
                            {
                                skipLitAt = DateTime.Now; litAt = DateTime.Now;
                                Log("ult idx=" + idx + " slot=" + st.Slot + " 没有可用按键（ultMode=" + ultMode + "），1.5 秒后自动跳过");
                            }
                            else if (ElapsedMs(skipLitAt) >= 1500)
                            {
                                skipLitAt = DateTime.MinValue;
                                Log("ult auto-skip idx=" + idx);
                                Advance(); return;
                            }
                            break;
                        }
                        // alt 模式要同时按住修饰键；长按号位 / F 键模式直接按那一位
                        bool down = (ultMode == 0) ? (W.Down(keyAlt) && W.Down(k)) : W.Down(k);
                        if (ultNeedRelease)
                        {
                            // 跨步按住（上一步的大招还没松手）：等真的松开再开始数这一步。
                            // 判据同时看钩子，游戏把键盘独占、GetAsyncKeyState 读不到时也不会卡在「等松手」。
                            if (!down && !W.Hook.Down(k)) { ultNeedRelease = false; ultSeq0 = W.Hook.DownSeq(k); }
                            break;
                        }
                        // 主路径：用低级键盘钩子自己数的按住时长。
                        // 游戏放大招时会播过场动画把键盘独占掉，那两三秒里 GetAsyncKeyState 全是 0，
                        // 老写法 holdStart 被反复清零 → 按键明明按了却不算数。钩子照样能收到 down / up。
                        int held = W.Hook.HeldMs(k);
                        if (ultMode == 0) { int ha = W.Hook.HeldMs(keyAlt); if (ha < held) held = ha; }
                        if (W.Hook.DownSeq(k) > ultSeq0 && held >= holdMinMs)
                        {
                            holdStart = DateTime.MinValue;
                            Log("ult complete idx=" + idx + " held=" + held + "ms (hook)");
                            MarkHit("ultimate"); Advance(); return;
                        }
                        if (down)
                        {
                            // 兜底：钩子没装上（或游戏连钩子都吞了）时还是按老办法数连续按住
                            if (holdStart == DateTime.MinValue) holdStart = DateTime.Now;
                            if (ElapsedMs(holdStart) >= holdMinMs) { holdStart = DateTime.MinValue; Log("ult complete idx=" + idx + " (holdStart)"); MarkHit("ultimate"); Advance(); return; }
                        }
                        else
                        {
                            if (holdStart != DateTime.MinValue) Log("ult too short (" + ElapsedMs(holdStart) + "ms)");
                            holdStart = DateTime.MinValue;
                        }
                        break;
                    }
                default: // battle / normal
                    {
                        int k = KeyOf(st);
                        if (k == 0)
                        {
                            if (!missingKeyWarned)
                            {
                                missingKeyWarned = true;
                                Log("step idx=" + idx + " kind=" + st.Kind + " slot=" + st.Slot + " 没有可用按键（干员可能不在当前队伍）");
                            }
                        }
                        else if (Edge(k))
                        {
                            // 普攻：按左键的次数推进。手快的时候两次按下可能只隔几十毫秒，
                            // 游戏那边未必吃下两下，所以两次识别之间至少隔 normalGapMs。
                            if (st.Kind == "normal")
                            {
                                long gap = lastNormalAt == DateTime.MinValue ? -1 : ElapsedMs(lastNormalAt);
                                if (gap >= 0 && gap < normalGapMs)
                                {
                                    Log("normal cooldown skip idx=" + idx + " gap=" + gap + "ms < " + normalGapMs + "ms");
                                    break;
                                }
                                lastNormalAt = DateTime.Now;
                                Log("normal hit idx=" + idx + " gap=" + (gap < 0 ? "-" : gap + "ms")
                                    + " run=" + NormalRunInfo(idx) + " hits=" + lastEdgeHits
                                    + " hook=" + W.Hook.Status);
                            }
                            MarkHit(st.Kind);
                            Advance(); return;
                        }
                        break;
                    }
            }

            RememberKeys();
            Render();
        }
    }

    // 把位置夹在屏幕内，免得拖飞了找不回来
    void ClampPos()
    {
        Rectangle wa = Screen.FromPoint(new Point(posX < 0 ? 0 : posX, posY < 0 ? 0 : posY)).WorkingArea;
        int bw = Math.Max(60, (int)(lastW)), bh = Math.Max(30, (int)(lastH));
        posX = Math.Max(wa.X - bw + 40, Math.Min(wa.Right - 40, posX));
        posY = Math.Max(wa.Y, Math.Min(wa.Bottom - 40, posY));
    }

    void HandleInteractive()
    {
        bool lmb = W.Down(0x01);
        POINT p; W.GetCursorPos(out p);
        if (lmb && !dragging) { dragging = true; dragStart = p; dragBaseX = posX; dragBaseY = posY; }
        else if (!lmb && dragging) { dragging = false; SaveScalePos(); }
        else if (dragging)
        {
            posX = dragBaseX + (p.x - dragStart.x);
            posY = dragBaseY + (p.y - dragStart.y);
            Render();
        }
        int wh = W.Hook.TakeWheel();
        if (wh != 0)
        {
            scale = Math.Max(0.5, Math.Min(2.5, scale + 0.05 * wh));
            SaveScalePos(); Render();
            Log("interactive scale=" + scale.ToString("0.##") + " (wheel " + wh + ")");
        }
        if (Edge(0xDB)) { scale = Math.Min(2.5, scale + 0.05); SaveScalePos(); Render(); }
        if (Edge(0xDD)) { scale = Math.Max(0.5, scale - 0.05); SaveScalePos(); Render(); }
        ClampPos();
    }

    // ---------- 绘制 ----------
    // 连续普攻的连击信息：返回 "i/n"（第几下 / 共几下）；不在一串普攻里就返回空
    string NormalRunInfo(int si)
    {
        if (si < 0 || si >= steps.Count || steps[si].Kind != "normal") return "";
        int s = si, e = si;
        while (s - 1 >= 0 && steps[s - 1].Kind == "normal") s--;
        while (e + 1 < steps.Count && steps[e + 1].Kind == "normal") e++;
        int len = e - s + 1;
        return len <= 1 ? "" : (si - s + 1) + "/" + len;
    }

    // 卡片文字：一串普攻显示「普攻 3/5」，方便对着连击次数
    string NormalLabel(int si)
    {
        string run = NormalRunInfo(si);
        return run.Length == 0 ? "普攻" : "普攻 " + run;
    }

    // 重绘本钱很贵（分配位图 + 逐像素预乘 alpha + UpdateLayeredWindow），
    // 以前每 16ms 整条重画一次 = 60 次/秒，光是这个就能让整台机器卡。
    // 现在只在这些时候重画：内容是「脏」的、正在交互拖拽、或当前步有倒计时（最多 10 次/秒）。
    void Render()
    {
        if (!IsHandleCreated) return;
        bool anim = pendingAt != DateTime.MinValue;
        if (!anim && steps.Count > 0 && idx >= 0 && idx < steps.Count)
        {
            string k = steps[idx].Kind;
            anim = k == "wait" || k == "heavy" || (k == "ultimate" && holdStart != DateTime.MinValue);
        }
        // 判定弹字没走完就继续刷（音游模式 30fps，普通条还是 10fps）
        if (!anim && RhythmMode && (scrollAnimating
                || (judgeAt != DateTime.MinValue && ElapsedMs(judgeAt) < 720)
                || (comboCount > 0 && ElapsedMs(comboAt) < 800)
                || (fxAt != DateTime.MinValue && ElapsedMs(fxAt) < 340)
                || (ultAt != DateTime.MinValue && ElapsedMs(ultAt) < 920))) anim = true;
        if (!dirty && !interactive && !(anim && ElapsedMs(lastRenderAt) >= (RhythmMode ? 33 : 100))) return;
        dirty = false;
        lastRenderAt = DateTime.Now;
        RenderNow();
    }

    void RenderNow()
    {
        if (!IsHandleCreated) return;
        // v1.28.0：音游模式走原版 v2.6 那套跑道渲染（刻度尺 / 播放头 / 判定字 / 连击航道）
        if (RhythmMode) { RenderRhythm(); return; }
        int n = steps.Count;
        int visible = n == 0 ? 1 : Math.Min(n, 14);
        int first = 0;
        if (n > visible)
        {
            first = Math.Max(0, Math.Min(idx - visible / 2, n - visible));
        }

        int cw = (int)Math.Round(CARD_W * scale), ch = (int)Math.Round(CARD_H * scale);
        int gap = (int)Math.Round(GAP * scale), pad = (int)Math.Round(PAD * scale);
        int bw = n == 0 ? (int)(120 * scale) : pad * 2 + visible * cw + (visible - 1) * gap;
        int bh = ch + pad * 2;

        if (posX < 0 || posY < 0)
        {
            var wa = Screen.PrimaryScreen.WorkingArea;
            posX = wa.X + (wa.Width - bw) / 2;
            posY = wa.Y + (int)(wa.Height * 0.62);
        }

        using (var bmp = new Bitmap(bw, bh, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                // 背景条
                int bgA = Math.Max(0, Math.Min(255, barAlpha * 255 / 100));
                using (var b = new SolidBrush(Color.FromArgb(bgA, 12, 14, 18)))
                using (var path = Round(new Rectangle(0, 0, bw - 1, bh - 1), (int)(12 * scale)))
                    g.FillPath(b, path);

                if (n == 0)
                {
                    // 还没收到排轴数据：没亮过就不亮（免得启动瞬间闪一块空色块）。
                    // 但已经亮过的条不能因为一次空数据就 Hide —— 那是「点个技能条就没了」的元凶。
                    // 空轴时保持原样，等下一次有内容的推送（显式清空走 cmd=clear，那边直接 Hide）。
                    if (!everShown) { if (Visible) Hide(); return; }
                    if (Visible) return;
                }

                for (int i = 0; i < visible; i++)
                {
                    int si = first + i;
                    if (si >= n) break;
                    var st = steps[si];
                    int x = pad + i * (cw + gap);
                    var rect = new Rectangle(x, pad, cw, ch);
                    DrawCard(g, st, si, rect, cw, ch);
                }

                if (interactive)
                {
                    using (var f = new Font("Microsoft YaHei UI", 8f * (float)scale))
                    using (var b = new SolidBrush(Color.FromArgb(230, 255, 210, 120)))
                        g.DrawString("拖动移动 · [ ] 缩放", f, b, 6, bh - 14 * (float)scale);
                }
            }
            if (dumpPath != null) { try { bmp.Save(dumpPath, ImageFormat.Png); Log("dump ok " + bw + "x" + bh); } catch (Exception e) { Log("dump fail " + e.Message); } dumpPath = null; }
            Present(bmp, bw, bh);
            // 有内容了才亮相，且亮相的同一帧就抬到最前
            if (!W.Hook.Ready) W.Hook.Install();
            // 普通权限进程正在等 UAC 把提权实例拉起来：这段时间别亮相。
            // 老行为是「普通条亮 1~2 秒 → 提权条请它 close → 提权条再亮」，屏幕上看就是三段闪。
            // 只要这一帧画出了内容并贴到窗口上，就算「亮过」——不再看 Visible 的初值，
            // 分层窗口的 Visible 有时创建时就是 true，那样 everShown 永远为 false，
            // n==0 的 Hide 保护和「空条 25 秒自退」保护都会失效。
            if (!SuppressShow && !manualHide) { if (!Visible) Show(); everShown = true; }
            // v1.25.4：分层窗口创建时 Visible 往往已经是 true（Show() 之前就可见），
            // 光「不调 Show」根本压不住它 —— 普通条照样亮出来，几秒后被提权条顶上，
            // 屏幕上演成「出现 → 消失 → 再出现」。等提权这段时间必须真的 Hide。
            else if (Visible) Hide();
            W.SetWindowPos(Handle, W.HWND_TOPMOST, 0, 0, 0, 0,
                W.SWP_NOMOVE | W.SWP_NOSIZE | W.SWP_NOACTIVATE);
        }
    }

    static GraphicsPath Round(Rectangle r, int rad)
    {
        var p = new GraphicsPath();
        if (rad <= 0) { p.AddRectangle(r); return p; }
        int d = rad * 2;
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    // ===================== v1.28.0：音游模式渲染（照原版 v2.6 重画）=====================
    // 原版「音游悬浮条.exe」是 159744B 的独立程序，窗口宽 = slots*(CARD_W+GAP)+24、
    // 高 = CARD_H+24+16+Foot+ComboLane（scale=2.45、12 槽时实测 2148x442）。
    // 这里把它的尺寸、配色、顶部刻度尺、播放头、判定弹字搬过来；
    // 只在 rhythm 模式下走这条路，普通排轴条一行都不动。
    public static volatile bool RhythmMode;
    const int R_CARD_W = 62, R_CARD_H = 84, R_GAP = 10, R_MAR = 12, R_TOP = 24, R_LINE = 16, R_FOOT = 34, R_LANE = 46;

    // 跑道滚动（原版 UpdateCardX + SpringStep 的简化版）
    double scroll, scrollVel;
    bool scrollAnimating;
    int comboCount;
    DateTime comboAt = DateTime.MinValue;
    DateTime fxAt = DateTime.MinValue;
    DateTime ultAt = DateTime.MinValue;
    int beatVal;                       // 页面每 50ms 推一次的音乐低频能量 0~255
    DateTime beatAt = DateTime.MinValue;
    string judgeText = "";
    DateTime judgeAt = DateTime.MinValue;

    // 判定字：原版 PopJudgeText 的对应物（battle→HIT / combo→COMBO / ultimate→ULT / heavy→HEAVY）
    void SetJudge(string kind)
    {
        string t = kind == "battle" ? "HIT"
                 : kind == "combo" ? "COMBO"
                 : kind == "ultimate" ? "ULT"
                 : kind == "heavy" ? "HEAVY" : "";
        if (t.Length == 0) return;
        judgeText = t;
        judgeAt = DateTime.Now;
        dirty = true;
    }

    void RenderRhythm()
    {
        if (!IsHandleCreated) return;
        int n = steps.Count;

        int cw = (int)Math.Round(R_CARD_W * scale), ch = (int)Math.Round(R_CARD_H * scale);
        int gap = (int)Math.Round(R_GAP * scale);
        int foot = (int)Math.Round(R_FOOT * scale), lane = (int)Math.Round(R_LANE * scale);
        const int mar = R_MAR, top = R_TOP, line = R_LINE;

        int slots = n <= 0 ? 8 : Math.Min(12, Math.Max(4, n));
        int bw = slots * (cw + gap) + mar * 2;
        int bh = top + ch + line + foot + lane;

        if (posX < 0 || posY < 0)
        {
            var wa = Screen.PrimaryScreen.WorkingArea;
            posX = wa.X + (wa.Width - bw) / 2;
            posY = wa.Y + (int)(wa.Height * 0.62);
        }

        // 还没收到排轴数据：没亮过就不亮；亮过就保持，别让一次空推送把条吃掉。
        if (n == 0)
        {
            if (!everShown) { if (Visible) Hide(); return; }
            if (Visible) return;
        }

        // 内容总宽 + 滚动目标：把当前步滚到窗口正中（原版 CenterSlotPx）
        double contentW = mar * 2 + n * (cw + gap) - gap;
        double maxScroll = Math.Max(0, contentW - bw);
        double tgt;
        if (contentW <= bw) tgt = 0;
        else tgt = Math.Max(0, Math.Min(maxScroll, mar + idx * (cw + gap) + cw / 2.0 - bw / 2.0));

        // 弹簧：30fps 下 0.30/0.70 约 200ms 收敛，跟原版手感接近
        scrollVel += (tgt - scroll) * 0.30;
        scrollVel *= 0.70;
        scroll += scrollVel;
        scrollAnimating = Math.Abs(tgt - scroll) > 0.4 || Math.Abs(scrollVel) > 0.4;
        if (!scrollAnimating) { scroll = tgt; scrollVel = 0; }

        using (var bmp = new Bitmap(bw, bh, PixelFormat.Format32bppArgb))
        {
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                // 整条淡底（沿用 page 的 barAlpha，原版条也是半透明跑道）
                int bgA = Math.Max(70, Math.Min(255, barAlpha * 255 / 100));
                using (var b = new SolidBrush(Color.FromArgb(bgA, 14, 16, 22)))
                    g.FillRectangle(b, 0, 0, bw, bh);

                // 1) 顶部节拍刻度尺：一排黄色短线
                int beatLive = (beatAt != DateTime.MinValue && ElapsedMs(beatAt) < 400) ? beatVal : 0;
                int tickA = 140 + beatLive * 90 / 255;   // 130~230：跟着音乐低频亮
                using (var pen = new Pen(Color.FromArgb(tickA, 255, 245, 0), 1f))
                {
                    int stp = Math.Max(6, (int)Math.Round(20 * scale));
                    int hh = Math.Max(4, (int)Math.Round((7 + beatLive / 60.0) * scale));
                    for (int x = mar; x < bw - mar; x += stp)
                        g.DrawLine(pen, x, 3, x, 3 + hh);
                }

                // 2) 卡片
                for (int si = 0; si < n; si++)
                {
                    double fx = mar + si * (cw + gap) - scroll;
                    if (fx + cw < -2 || fx > bw + 2) continue;   // 屏外的卡不画
                    DrawCardRhythm(g, steps[si], si, new Rectangle((int)Math.Round(fx), top, cw, ch), cw, ch);
                }

                // 3) 轨道线（卡下方 16px 带里的一条白细线）
                using (var pen = new Pen(Color.FromArgb(60, 240, 242, 238), 1f))
                    g.DrawLine(pen, mar, top + ch + line / 2, bw - mar, top + ch + line / 2);

                // 4) 连击航道（原版 ComboLane：46*scale 高的圆角深条）
                var laneRect = new Rectangle(mar, top + ch + line + foot, bw - mar * 2, Math.Max(6, lane - 2));
                using (var lb = new SolidBrush(Color.FromArgb(90, 60, 66, 78)))
                using (var lp = Round(laneRect, Math.Max(2, (int)(8 * scale))))
                    g.FillPath(lb, lp);
                using (var pen = new Pen(Color.FromArgb(120, 88, 96, 112), 1f))
                using (var lp2 = Round(laneRect, Math.Max(2, (int)(8 * scale))))
                    g.DrawPath(pen, lp2);
                DrawComboLaneRhythm(g, laneRect);   // v1.28.0 P1：连击数 + 热度
                DrawWaveRhythm(g, laneRect);        // v1.28.0 P2：超载波形（beat 驱动）

                // 5) 脚注：当前步提示（原版 FootTop + 干员头像）
                DrawFootRhythm(g, bw, bh, foot, lane);

                // 6) 播放头竖线：压在当前卡正中，贯穿刻度到航道
                if (idx >= 0 && idx < n)
                {
                    int hx = (int)Math.Round(Math.Min(bw - mar, Math.Max(mar, mar + idx * (cw + gap) - scroll + cw / 2.0)));
                    using (var pen = new Pen(Color.FromArgb(215, 240, 244, 250), Math.Max(1f, (float)(1.6 * scale))))
                    {
                        g.DrawLine(pen, hx, 2, hx, top + ch + line);
                    }
                    using (var pen2 = new Pen(Color.FromArgb(150, 240, 244, 250), 1f))
                        g.DrawLine(pen2, hx - (int)(6 * scale), top + ch + line / 2, hx + (int)(6 * scale), top + ch + line / 2);
                }

                // 6.5) 命中射线 + 判定弹字：都以播放头为锚点
                if (idx >= 0 && idx < n)
                {
                    int hx2 = (int)Math.Round(Math.Min(bw - mar, Math.Max(mar, mar + idx * (cw + gap) - scroll + cw / 2.0)));
                    DrawHitFxRhythm(g, hx2, top + ch / 2);
                    DrawUltBlastRhythm(g, hx2, top + ch / 2, ch);   // v1.28.0 P2：大招冲击波
                    DrawJudgeRhythm(g, hx2, top, ch);
                }
                else DrawJudgeRhythm(g, bw / 2, top, ch);

                if (interactive)
                {
                    using (var f = new Font("Microsoft YaHei UI", 8f * (float)scale))
                    using (var b = new SolidBrush(Color.FromArgb(230, 255, 210, 120)))
                        g.DrawString("拖动移动 · [ ] 缩放", f, b, 6, bh - 14 * (float)scale);
                }
            }
            if (dumpPath != null) { try { bmp.Save(dumpPath, ImageFormat.Png); Log("dump ok " + bw + "x" + bh); } catch (Exception e) { Log("dump fail " + e.Message); } dumpPath = null; }
            Present(bmp, bw, bh);
            if (!W.Hook.Ready) W.Hook.Install();
            if (!SuppressShow && !manualHide) { if (!Visible) Show(); everShown = true; }
            else if (Visible) Hide();
            W.SetWindowPos(Handle, W.HWND_TOPMOST, 0, 0, 0, 0,
                W.SWP_NOMOVE | W.SWP_NOSIZE | W.SWP_NOACTIVATE);
        }
    }

    void DrawJudgeRhythm(Graphics g, int cx, int top, int ch)
    {
        if (judgeAt == DateTime.MinValue) return;
        long el = ElapsedMs(judgeAt);
        if (el >= 700) { judgeAt = DateTime.MinValue; return; }
        double p = el / 700.0;
        int a = Math.Max(0, (int)(255 * (1 - p * p)));
        int dy = -(int)(16 * scale * p);
        using (var f = new Font("Microsoft YaHei UI", (float)(15 * scale), FontStyle.Bold))
        using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
        {
            var rect = new RectangleF(cx - 180, top + ch * 0.30f + dy, 360, ch * 0.45f);
            using (var sb = new SolidBrush(Color.FromArgb(a / 3, 12, 20, 0)))
            using (var eb = new SolidBrush(Color.FromArgb(a * 9 / 10, 62, 44, 0)))
            using (var fb = new SolidBrush(Color.FromArgb(a, 255, 240, 0)))
            {
                var sh = rect; sh.Offset(0, Math.Max(1f, 2.2f * (float)scale));
                var ed = rect; ed.Offset(0, Math.Max(1f, 1.1f * (float)scale));
                g.DrawString(judgeText, f, sb, sh, sf);
                g.DrawString(judgeText, f, eb, ed, sf);
                g.DrawString(judgeText, f, fb, rect, sf);
            }
        }
        dirty = true;   // 动画还没走完，继续刷新
    }

    // v1.28.0 P1：连击航道内容（原版 DrawComboLane 的简化版：标题 + 数字 + 热度填充）
    void DrawComboLaneRhythm(Graphics g, Rectangle laneRect)
    {
        if (comboCount > 0 && ElapsedMs(comboAt) > 3000) comboCount = 0;   // 3 秒没命中就断连

        long age = comboAt == DateTime.MinValue ? 99999 : ElapsedMs(comboAt);
        double pulse = (comboCount > 0 && age < 800) ? 1.0 + 0.35 * (1 - age / 800.0) : 1.0;

        // 热度：<10 金黄，10~24 橙，>=25 红
        Color hot;
        if (comboCount >= 25) hot = Color.FromArgb(255, 232, 64, 74);
        else if (comboCount >= 10) hot = Color.FromArgb(255, 255, 138, 0);
        else hot = Color.FromArgb(255, 255, 240, 0);

        // 热度填充条：0~40 连击从空填满
        int maxW = laneRect.Width - (int)(8 * scale);
        int fill = (int)Math.Round(maxW * Math.Min(1.0, comboCount / 40.0));
        if (fill > 2)
        {
            using (var b = new SolidBrush(Color.FromArgb(70, hot.R, hot.G, hot.B)))
            using (var lp = Round(new Rectangle(laneRect.X + 3, laneRect.Y + 3, Math.Min(fill, maxW), laneRect.Height - 6), Math.Max(2, (int)(6 * scale))))
                g.FillPath(b, lp);
        }

        using (var sf = new StringFormat { Alignment = StringAlignment.Near, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
        {
            int pad = (int)(11 * scale);
            // 标题
            using (var f = new Font("Microsoft YaHei UI", (float)(7.5 * scale), FontStyle.Bold))
            using (var b = new SolidBrush(Color.FromArgb(215, 255, 240, 0)))
                g.DrawString("COMBO", f, b, new RectangleF(laneRect.X + pad, laneRect.Y, laneRect.Width, laneRect.Height), sf);

            // 数字（命中瞬间弹一下）
            using (var f = new Font("Consolas", (float)(15 * scale * pulse), FontStyle.Bold))
            using (var sd = new SolidBrush(Color.FromArgb(130, 12, 20, 0)))
            using (var b = new SolidBrush(comboCount > 0 ? hot : Color.FromArgb(120, 200, 204, 210)))
            {
                float nx = laneRect.X + pad + (float)(48 * scale);
                var rr = new RectangleF(nx, laneRect.Y, laneRect.Width - pad - 48 * (float)scale, laneRect.Height);
                var sh = rr; sh.Offset(Math.Max(1f, 1.6f * (float)scale), Math.Max(1f, 1.6f * (float)scale));
                g.DrawString(comboCount > 0 ? comboCount.ToString() : "-", f, sd, sh, sf);
                g.DrawString(comboCount > 0 ? comboCount.ToString() : "-", f, b, rr, sf);
            }
        }
    }

    // v1.28.0 P1：命中射线（原版 DrawHitFx 的简化版）
    void DrawHitFxRhythm(Graphics g, int hx, int cy)
    {
        if (fxAt == DateTime.MinValue) return;
        long el = ElapsedMs(fxAt);
        if (el >= 340) { fxAt = DateTime.MinValue; return; }
        double p = el / 340.0;
        int a = Math.Max(0, (int)(210 * (1 - p)));
        int r0 = (int)(11 * scale), r1 = (int)((26 + 42 * p) * scale);

        using (var pen = new Pen(Color.FromArgb(a, 255, 245, 0), Math.Max(1f, (float)(1.5 * scale))))
        {
            g.DrawLine(pen, hx - r1, cy, hx - r0, cy);
            g.DrawLine(pen, hx + r0, cy, hx + r1, cy);
        }
        using (var pen2 = new Pen(Color.FromArgb(Math.Max(0, a * 7 / 10), 240, 242, 238), 1f))
        {
            int d0 = (int)(r0 * 1.3), d1 = (int)(r1 * 1.5);
            g.DrawLine(pen2, hx - d1, cy - d1, hx - d0, cy - d0);
            g.DrawLine(pen2, hx + d0, cy - d0, hx + d1, cy - d1);
            g.DrawLine(pen2, hx - d1, cy + d1, hx - d0, cy + d0);
            g.DrawLine(pen2, hx + d0, cy + d0, hx + d1, cy + d1);
        }
    }

    // v1.28.0 P2：大招冲击波 + ULTIMATE 大字（原版 DrawUltBlast 的简化版）
    void DrawUltBlastRhythm(Graphics g, int hx, int cy, int ch)
    {
        if (ultAt == DateTime.MinValue) return;
        long el = ElapsedMs(ultAt);
        if (el >= 920) { ultAt = DateTime.MinValue; return; }
        double p = el / 920.0;

        // 三层冲击波圆环，错峰扩散
        for (int i = 0; i < 3; i++)
        {
            double q = p - i * 0.13;
            if (q <= 0 || q >= 1) continue;
            int rr = (int)(ch * 0.30 + ch * 1.15 * q);
            int a = (int)(210 * (1 - q) * (1 - q));
            if (a <= 4) continue;
            using (var pen = new Pen(Color.FromArgb(a, 255, 245, 0), Math.Max(1f, (float)((3.2 - 2.0 * q) * scale))))
                g.DrawEllipse(pen, hx - rr, cy - rr, rr * 2, rr * 2);
        }

        // U L T I M A T E
        double grow = Math.Min(1.0, p * 2.4);
        float sz = (float)((0.62 + 0.55 * grow) * 14 * scale);
        int ta = p < 0.62 ? 255 : Math.Max(0, (int)(255 * (1 - (p - 0.62) / 0.38)));
        if (ta <= 0) return;
        using (var f = new Font("Arial Black", sz, FontStyle.Bold, GraphicsUnit.Point))
        using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
        {
            var rect = new RectangleF(hx - ch * 1.6f, cy - ch * 0.24f, ch * 3.2f, ch * 0.48f);
            using (var sd = new SolidBrush(Color.FromArgb(ta / 3, 20, 0, 0)))
            using (var eb = new SolidBrush(Color.FromArgb(ta * 9 / 10, 120, 60, 0)))
            using (var fb = new SolidBrush(Color.FromArgb(ta, 255, 245, 0)))
            {
                var sh = rect; sh.Offset(0, Math.Max(1f, 2.4f * (float)scale));
                var ed = rect; ed.Offset(0, Math.Max(1f, 1.2f * (float)scale));
                g.DrawString("U L T I M A T E", f, sd, sh, sf);
                g.DrawString("U L T I M A T E", f, eb, ed, sf);
                g.DrawString("U L T I M A T E", f, fb, rect, sf);
            }
        }
    }

    // v1.28.0 P2：超载波形（沿航道中线的一条正弦，振幅跟 beat 走）
    void DrawWaveRhythm(Graphics g, Rectangle laneRect)
    {
        if (beatAt == DateTime.MinValue) return;
        if (ElapsedMs(beatAt) > 500) return;
        double amp = (laneRect.Height * 0.34) * (beatVal / 255.0);
        if (amp < 0.8) return;
        int step = 4;
        int cnt = laneRect.Width / step + 2;
        var pts = new PointF[cnt];
        double ph0 = Environment.TickCount * 0.006;
        double mid = laneRect.Y + laneRect.Height / 2.0;
        for (int i = 0; i < cnt; i++)
        {
            double x = laneRect.X + i * step;
            double ph = i * step * 0.06 + ph0;
            pts[i] = new PointF((float)x, (float)(mid + Math.Sin(ph) * amp * (1 - 0.35 * Math.Sin(ph * 0.37))));
        }
        int a = (int)(90 + beatVal * 90 / 255);
        using (var pen = new Pen(Color.FromArgb(a, 240, 244, 250), Math.Max(1f, (float)(1.3 * scale))))
            g.DrawLines(pen, pts);
    }

    void DrawFootRhythm(Graphics g, int bw, int bh, int foot, int lane)
    {
        int y = bh - lane - foot;
        if (foot < 10) return;
        // 左端一个小圆环（原版的刷新图标位）
        int rr = Math.Max(4, (int)(9 * scale));
        int cx = R_MAR + rr, cy = y + foot / 2;
        using (var pen = new Pen(Color.FromArgb(150, 235, 238, 242), Math.Max(1f, (float)(1.2 * scale))))
            g.DrawArc(pen, cx - rr, cy - rr, rr * 2, rr * 2, 40, 280);

        // 当前步提示
        string tip = "";
        if (idx >= 0 && idx < steps.Count)
        {
            var st = steps[idx];
            if (!string.IsNullOrEmpty(st.Note)) tip = st.Note;
            else if (st.Kind == "wait") tip = "等待 " + (st.Ms / 1000.0).ToString("0.0") + "s";
            else if (st.Kind == "heavy") tip = "重击";
            else if (st.Kind == "battle") tip = "战技";
            else if (st.Kind == "combo") tip = "连携";
            else if (st.Kind == "ultimate") tip = "终结技";
            else if (st.Kind == "normal") tip = "普攻";
        }
        if (tip.Length == 0) tip = "等待排轴数据";
        using (var f = new Font("Microsoft YaHei UI", (float)(10.5 * scale), FontStyle.Bold))
        using (var b = new SolidBrush(Color.FromArgb(238, 255, 245, 0)))
            g.DrawString(tip, f, b, cx + rr + (int)(6 * scale), cy - f.Height / 2f);
    }

    void DrawCardRhythm(Graphics g, Step st, int si, Rectangle r, int cw, int ch)
    {
        bool cur = si == idx;
        bool done = si < idx;
        int ca = Math.Max(0, Math.Min(255, cardAlpha * 255 / 100));
        int alpha = done ? Math.Max(40, ca / 2) : ca;

        // 原版卡底 (22,28,40) #161C28，完成态压暗
        Color fill = Color.FromArgb(alpha, 22, 28, 40);
        if (st.Kind == "wait") fill = Color.FromArgb(alpha, 26, 25, 18);
        if (st.Kind == "heavy") fill = Color.FromArgb(alpha, 28, 20, 20);
        if (st.Kind == "normal") fill = Color.FromArgb(alpha, 18, 24, 24);
        if (cur) fill = Color.FromArgb(Math.Min(255, alpha + 24), 46, 50, 58);   // 当前步另一种卡底

        int rad = Math.Max(3, (int)(9 * scale));
        using (var b = new SolidBrush(fill))
        using (var p = Round(r, rad))
            g.FillPath(b, p);

        Color edge;
        float ew;
        if (cur) { edge = Color.FromArgb(220, 255, 245, 0); ew = (float)(2 * scale); }            // 当前步金黄
        else if (done) { edge = Color.FromArgb(110, 110, 195, 135); ew = 1f; }                     // 完成绿
        else { edge = Color.FromArgb(150, 70, 76, 88); ew = 1f; }
        using (var pen = new Pen(edge, ew))
        using (var p = Round(r, rad))
            g.DrawPath(pen, p);

        // 干员头像 / kind 单字（卡片上部）
        int icoSize = (int)Math.Round(34 * scale);
        int icoX = r.X + (r.Width - icoSize) / 2;
        int icoY = r.Y + (int)(7 * scale);
        if (st.Bmp != null)
        {
            g.DrawImage(st.Bmp, new Rectangle(icoX, icoY, icoSize, icoSize));
        }
        else
        {
            string glyph = st.Kind == "wait" ? "等"
                : st.Kind == "heavy" ? "重"
                : st.Kind == "normal" ? "普"
                : st.Kind == "combo" ? "携"
                : st.Kind == "ultimate" ? "终"
                : "战";
            using (var f = new Font("Microsoft YaHei UI", (float)(11.5 * scale), FontStyle.Bold))
            using (var b = new SolidBrush(Color.FromArgb(cur ? 235 : 170, 205, 214, 228)))
                g.DrawString(glyph, f, b, new RectangleF(r.X, icoY, r.Width, icoSize),
                    new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center });
        }

        // 键名 chip（原版用 Consolas 白字）
        string key = KeyLabel(st);
        if (!string.IsNullOrEmpty(key) && key.Length <= 6)
        {
            using (var kf = new Font("Consolas", Math.Max(5f, (float)(10 * scale * (key.Length > 3 ? 0.72 : 1.0))), FontStyle.Regular))
            using (var kb = new SolidBrush(Color.FromArgb(cur ? 255 : 190, 255, 255, 255)))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
            {
                var kr = new RectangleF(r.X + 2, r.Y + ch * 0.52f, r.Width - 4, ch * 0.20f);
                g.DrawString(key, kf, kb, kr, sf);
            }
        }
        else if (!string.IsNullOrEmpty(key))
        {
            // 「重击」「左键」「等待」这类长标签：用小一号雅黑，别用 Consolas 硬塞
            using (var kf = new Font("Microsoft YaHei UI", Math.Max(5f, (float)(7.5 * scale)), FontStyle.Bold))
            using (var kb = new SolidBrush(Color.FromArgb(cur ? 255 : 190, 255, 255, 255)))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(key, kf, kb, new RectangleF(r.X + 2, r.Y + ch * 0.52f, r.Width - 4, ch * 0.20f), sf);
        }

        // 底部一行小字（备注 / 等待时长）
        string sub = st.Kind == "wait" ? ((st.Ms / 1000.0).ToString("0.0") + "s")
                   : st.Kind == "heavy" ? "重击"
                   : (st.Note ?? "");
        if (!string.IsNullOrEmpty(sub))
        {
            using (var f = new Font("Microsoft YaHei UI", Math.Max(5f, (float)(7 * scale)), FontStyle.Regular))
            using (var b = new SolidBrush(Color.FromArgb(cur ? 230 : 160, 226, 232, 244)))
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                g.DrawString(sub, f, b, new RectangleF(r.X + 2, r.Y + ch * 0.74f, r.Width - 4, ch * 0.16f), sf);
        }

        // 完成勾 ✓（原版 DrawCheck：右上角，绿）
        if (done)
        {
            using (var f = new Font("Segoe UI", Math.Max(5f, (float)(9 * scale)), FontStyle.Regular))
            using (var b = new SolidBrush(Color.FromArgb(210, 120, 215, 155)))
                g.DrawString("✓", f, b, r.Right - (int)(13 * scale), r.Y + (int)(1 * scale));
        }

        // 角标
        if (st.BadgeBmp != null)
        {
            int bs = (int)Math.Round(16 * scale);
            g.DrawImage(st.BadgeBmp, new Rectangle(r.Right - bs - (int)(2 * scale), r.Y + (int)(2 * scale), bs, bs));
        }
        else if (!string.IsNullOrEmpty(st.Badge) && st.Badge.Length <= 8)
        {
            using (var bf = new Font("Microsoft YaHei UI", Math.Max(5f, (float)(6.5 * scale)), FontStyle.Bold))
            using (var bb = new SolidBrush(Color.FromArgb(220, 255, 214, 120)))
                g.DrawString(st.Badge, bf, bb, r.X + 3 * (float)scale, r.Y + 1 * (float)scale);
        }
    }

    void DrawCard(Graphics g, Step st, int si, Rectangle r, int cw, int ch)
    {
        bool cur = si == idx;
        bool done = si < idx;
        int ca = Math.Max(0, Math.Min(255, cardAlpha * 255 / 100));
        int alpha = done ? ca / 2 : ca;

        Color fill = Color.FromArgb(alpha, 20, 22, 27);
        if (st.Kind == "wait") fill = Color.FromArgb(alpha, 26, 24, 18);
        if (st.Kind == "heavy") fill = Color.FromArgb(alpha, 28, 20, 20);
        if (st.Kind == "normal") fill = Color.FromArgb(alpha, 18, 24, 24);

        using (var b = new SolidBrush(fill))
        using (var p = Round(r, (int)(8 * scale)))
            g.FillPath(b, p);

        Color edge = cur ? Color.FromArgb(255, 110, 231, 255)
                    : Color.FromArgb(150, 70, 76, 88);
        if (st.Kind == "wait" && !cur) edge = Color.FromArgb(160, 150, 130, 60);
        if (st.Kind == "normal" && !cur) edge = Color.FromArgb(160, 70, 140, 120);
        using (var pen = new Pen(edge, cur ? (float)(2 * scale) : 1f))
        using (var p = Round(r, (int)(8 * scale)))
            g.DrawPath(pen, p);

        // 图标
        int icoSize = (int)Math.Round(38 * scale);
        int icoX = r.X + (r.Width - icoSize) / 2;
        int icoY = r.Y + (int)(6 * scale);
        if (st.Bmp != null)
        {
            g.DrawImage(st.Bmp, new Rectangle(icoX, icoY, icoSize, icoSize));
        }
        else
        {
            string glyph = st.Kind == "wait" ? "等"
                : st.Kind == "heavy" ? "重"
                : st.Kind == "normal" ? "普"
                : st.Kind == "combo" ? "携"
                : st.Kind == "ultimate" ? "终"
                : "战";   // 战技 / 未知 kind：至少让人看懂这是哪一类
            using (var f = new Font("Microsoft YaHei UI", 13f * (float)scale, FontStyle.Bold))
            using (var b = new SolidBrush(Color.FromArgb(200, 200, 210, 225)))
                g.DrawString(glyph, f, b, new RectangleF(r.X, icoY, r.Width, icoSize * 1.6f),
                    new StringFormat { Alignment = StringAlignment.Center });
        }

        // 键位
        string key = KeyLabel(st);
        if (!string.IsNullOrEmpty(key))
        {
            var kf = new Font("Microsoft YaHei UI", 9f * (float)scale, FontStyle.Bold);
            var kb = new SolidBrush(Color.FromArgb(240, 240, 245, 255));
            var sz = g.MeasureString(key, kf);
            float kx = r.X + (r.Width - sz.Width) / 2f;
            float ky = icoY + icoSize + 2 * (float)scale;
            using (var chip = new SolidBrush(Color.FromArgb(230, 26, 30, 38)))
            using (var cp = Round(new Rectangle((int)(kx - 4 * scale), (int)ky, (int)(sz.Width + 8 * scale), (int)(sz.Height + 1 * scale)), (int)(5 * scale)))
                g.FillPath(chip, cp);
            g.DrawString(key, kf, kb, kx, ky - 1 * (float)scale);
            kf.Dispose(); kb.Dispose();
        }

        // 角标（干员槽位/倍率）
        if (st.BadgeBmp != null)
        {
            int bs = (int)Math.Round(18 * scale);
            g.DrawImage(st.BadgeBmp, new Rectangle(r.Right - bs - (int)(2 * scale), r.Y + (int)(2 * scale), bs, bs));
        }
        else if (!string.IsNullOrEmpty(st.Badge) && st.Badge.Length <= 8)
        {
            var bf = new Font("Microsoft YaHei UI", 7f * (float)scale, FontStyle.Bold);
            var bb = new SolidBrush(Color.FromArgb(220, 255, 214, 120));
            g.DrawString(st.Badge, bf, bb, r.X + 4 * (float)scale, r.Y + 2 * (float)scale);
            bf.Dispose(); bb.Dispose();
        }

        // 名称 / 备注
        string label = st.Kind == "wait" ? ("等待 " + (st.Ms / 1000.0).ToString("0.0") + "s")
                     : st.Kind == "heavy" ? "重击" : st.Kind == "normal" ? NormalLabel(si) : (st.Note ?? "");
        if (st.Kind == "wait" || st.Kind == "heavy")
        {
            long el = ElapsedMs(skipLitAt);
            int need = st.Kind == "wait" ? st.Ms : heavyHoldMs;
            if (cur && skipLitAt != DateTime.MinValue)
                label = st.Kind == "wait"
                    ? (Math.Max(0, (need - el) / 1000.0)).ToString("0.0") + "s"
                    : "重击 " + (Math.Max(0, (need - el) / 1000.0)).ToString("0.0") + "s";
        }
        if (!string.IsNullOrEmpty(label))
        {
            // 底部压一条深色底，保证在亮背景上也能读
            using (var band = new SolidBrush(Color.FromArgb(cur ? 165 : 120, 6, 8, 12)))
            using (var bp = Round(new Rectangle(r.X + 2, r.Bottom - (int)(21 * scale),
                     r.Width - 4, (int)(19 * scale)), (int)(5 * scale)))
                g.FillPath(band, bp);

            var lf = new Font("Microsoft YaHei UI", 7.5f * (float)scale, FontStyle.Bold);
            var lb = new SolidBrush(Color.FromArgb(cur ? 250 : 190, 232, 238, 248));
            var lb2 = new SolidBrush(Color.FromArgb(160, 0, 0, 0));
            var rect = new RectangleF(r.X + 3 * (float)scale, r.Bottom - 20 * (float)scale, r.Width - 6 * (float)scale, 18 * (float)scale);
            var sf = new StringFormat
            {
                Alignment = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                Trimming = StringTrimming.EllipsisCharacter,
                FormatFlags = StringFormatFlags.NoWrap
            };
            var shadow = rect; shadow.Offset(0, 1.2f);
            g.DrawString(label, lf, lb2, shadow, sf);
            g.DrawString(label, lf, lb, rect, sf);
            lf.Dispose(); lb.Dispose(); lb2.Dispose();
        }

        // 后摇倒计时：这一步已经按下去了，还在等技能动作（下一步还没点亮）
        if (cur && PendingLeftMs() > 0)
        {
            int left = PendingLeftMs();
            using (var f2 = new Font(Font.FontFamily, Math.Max(7f, 7.5f * (float)scale), FontStyle.Bold, GraphicsUnit.Pixel))
            using (var bb = new SolidBrush(Color.FromArgb(235, 255, 214, 120)))
            {
                var sf2 = new StringFormat { Alignment = StringAlignment.Far, LineAlignment = StringAlignment.Near, FormatFlags = StringFormatFlags.NoWrap };
                g.DrawString("→" + (left / 1000.0).ToString("0.0") + "s", f2, bb, r, sf2);
            }
        }

        // 当前步进度条（wait / heavy / ultimate）
        if (cur && (st.Kind == "wait" || st.Kind == "heavy" || st.Kind == "ultimate"))
        {
            double prog = 0;
            if (st.Kind == "wait") prog = stickyProg(skipLitAt, st.Ms);
            else if (st.Kind == "heavy") prog = stickyProg(skipLitAt, heavyHoldMs);
            else prog = holdStart == DateTime.MinValue ? 0 : Math.Min(1.0, ElapsedMs(holdStart) / (double)Math.Max(1, holdMinMs));
            int w = (int)((r.Width - 8 * scale) * prog);
            using (var b = new SolidBrush(Color.FromArgb(230, 110, 231, 255)))
                g.FillRectangle(b, r.X + 4 * (float)scale, r.Bottom - (float)(4 * scale), w, (float)(2.5 * scale));
        }
    }

    double stickyProg(DateTime t, int need)
    {
        if (t == DateTime.MinValue || need <= 0) return 0;
        return Math.Min(1.0, ElapsedMs(t) / (double)need);
    }

    DateTime lastPresentFail = DateTime.MinValue, lastPresentOk = DateTime.MinValue;
    string dumpPath = null;
    DateTime lastTopMost = DateTime.MinValue;

    int presentCnt;
    DateTime presentStatAt = DateTime.MinValue;

    void Present(Bitmap bmp, int w, int h)
    {
        lastW = w; lastH = h;
        presentCnt++;
        // 预乘 alpha
        var data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
        try
        {
            int len = data.Stride * h;
            var buf = new byte[len];
            Marshal.Copy(data.Scan0, buf, 0, len);
            for (int y = 0; y < h; y++)
            {
                int row = y * data.Stride;
                for (int x = 0; x < w; x++)
                {
                    int o2 = row + x * 4;
                    int a = buf[o2 + 3];
                    if (a == 255 || a == 0) continue;
                    buf[o2] = (byte)(buf[o2] * a / 255);
                    buf[o2 + 1] = (byte)(buf[o2 + 1] * a / 255);
                    buf[o2 + 2] = (byte)(buf[o2 + 2] * a / 255);
                }
            }
            Marshal.Copy(buf, 0, data.Scan0, len);
        }
        finally { bmp.UnlockBits(data); }

        IntPtr screen = W.GetDC(IntPtr.Zero);
        IntPtr mem = W.CreateCompatibleDC(screen);
        IntPtr hb = bmp.GetHbitmap(Color.FromArgb(0));
        IntPtr old = W.SelectObject(mem, hb);
        try
        {
            var dst = new POINT { x = posX, y = posY };
            var size = new SIZE { cx = w, cy = h };
            var src = new POINT { x = 0, y = 0 };
            var blend = new BLENDFUNCTION
            {
                BlendOp = W.AC_SRC_OVER,
                BlendFlags = 0,
                SourceConstantAlpha = 255,
                AlphaFormat = W.AC_SRC_ALPHA
            };
            bool ok = W.UpdateLayeredWindow(Handle, screen, ref dst, ref size, mem, ref src, 0, ref blend, 2 /*ULW_ALPHA*/);
            if (!ok)
            {
                if ((DateTime.Now - lastPresentFail).TotalSeconds > 2)
                {
                    lastPresentFail = DateTime.Now;
                    Log("UpdateLayeredWindow FAIL err=" + Marshal.GetLastWin32Error() + " pos=" + dst.x + "," + dst.y + " size=" + size.cx + "x" + size.cy);
                }
            }
            else if ((DateTime.Now - lastPresentOk).TotalSeconds > 5)
            {
                lastPresentOk = DateTime.Now;
                Log("present ok pos=" + dst.x + "," + dst.y + " size=" + size.cx + "x" + size.cy + " steps=" + steps.Count);
            }
        }
        finally
        {
            W.SelectObject(mem, old);
            W.DeleteObject(hb);
            W.DeleteDC(mem);
            W.ReleaseDC(IntPtr.Zero, screen);
        }
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        SaveScalePos();
        base.OnFormClosed(e);
    }
}

// ---------------- HTTP ----------------
static class Server
{
    static volatile bool stopped;
    static TcpListener lis;

    public static void Stop()
    {
        stopped = true;
        try { if (lis != null) lis.Stop(); } catch { }
    }

    // 实际占到的端口：旧悬浮条可能已经占着 47861 且杀不掉，所以从首选端口往后顺延。
    public static volatile int Port;

    // 端口回写文件名（排轴条 / 音游条各写各的，别互相覆盖）
    public static string PortFileName = "overlay_pro_port.txt";

    // 绑定：先死磕首选端口，再顺延。绑定同步做完，调用方立刻能读 Port
    public static bool Bind(int port, Overlay ov)
    {
        TcpListener l = null;
        int bound = 0;
        for (int round = 0; round < 10 && l == null; round++)
        {
            try { l = new TcpListener(IPAddress.Loopback, port); l.Start(); bound = port; break; }
            catch { l = null; Thread.Sleep(120); }
        }
        if (l == null) Overlay.Log("listen fail " + port + "（重试 10 次仍被占）");
        for (int i = 1; i < 9 && l == null; i++)
        {
            int p2 = port + i;
            try { l = new TcpListener(IPAddress.Loopback, p2); l.Start(); bound = p2; break; }
            catch (Exception e) { Overlay.Log("listen fail " + p2 + ": " + e.Message); l = null; }
        }
        if (l == null) { Overlay.Log("no free port in " + port + ".." + (port + 8)); return false; }
        lis = l; Port = bound; stopped = false;
        Overlay.Log("http listening on 127.0.0.1:" + bound);
        try { File.WriteAllText(Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), PortFileName), bound.ToString()); } catch { }
        var t = new Thread(() =>
        {
            var me = l;
            while (!stopped && me == lis)
            {
                try
                {
                    var cc = me.AcceptTcpClient();
                    // 不用线程池：启动瞬间线程池还没爬起来，前几秒的请求会被压到线程池扩线程时才处理，
                    // 表现就是「刚启动的两三秒里连不上」（页面判定启动失败、并发实例互相看不见）。
                    var th2 = new Thread(() => Handle(cc, ov));
                    th2.IsBackground = true;
                    th2.Start();
                }
                catch { Thread.Sleep(20); }
            }
        });
        t.IsBackground = true; t.Start();
        return true;
    }

    public static void Start(int port, Overlay ov) { Bind(port, ov); }

    // 换成指定端口（把普通权限的旧条挤走后抢回 47861）
    public static bool Rebind(int port, Overlay ov)
    {
        try { stopped = true; if (lis != null) lis.Stop(); } catch { }
        Thread.Sleep(120);
        stopped = false;
        return Bind(port, ov);
    }

    static void Handle(TcpClient c, Overlay ov)
    {
        var tH = DateTime.Now;
        try
        {
            using (c)
            using (var ns = c.GetStream())
            {
                ns.ReadTimeout = 4000;
                var head = new StringBuilder();
                var one = new byte[1];
                while (true)
                {
                    int n = ns.Read(one, 0, 1);
                    if (n <= 0) break;
                    head.Append((char)one[0]);
                    if (head.Length >= 4 && head.ToString().EndsWith("\r\n\r\n")) break;
                    if (head.Length > 20000) break;
                }
                string h = head.ToString();
                int cl = 0;
                foreach (var line in h.Split('\n'))
                {
                    var t = line.Trim();
                    if (t.StartsWith("Content-Length:", StringComparison.OrdinalIgnoreCase))
                        int.TryParse(t.Substring(15).Trim(), out cl);
                }
                string body = "";
                if (cl > 0)
                {
                    var buf = new byte[cl];
                    int got = 0;
                    while (got < cl)
                    {
                        int n = ns.Read(buf, got, cl - got);
                        if (n <= 0) break;
                        got += n;
                    }
                    body = Encoding.UTF8.GetString(buf, 0, got);
                }
                // 浏览器跨域预检：file:// 页面用 Content-Type: application/json 推数据时会先发 OPTIONS，
                // 不答这个请求，页面那边看到的是 "Failed to fetch"。
                if (h.StartsWith("OPTIONS", StringComparison.OrdinalIgnoreCase))
                {
                    var pre = Encoding.ASCII.GetBytes(
                        "HTTP/1.1 204 No Content\r\n" +
                        "Access-Control-Allow-Origin: *\r\n" +
                        "Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n" +
                        "Access-Control-Allow-Headers: *\r\n" +
                        "Access-Control-Allow-Private-Network: true\r\n" +
                        "Access-Control-Max-Age: 600\r\n" +
                        "Content-Length: 0\r\n" +
                        "Connection: close\r\n\r\n");
                    ns.Write(pre, 0, pre.Length);
                    ns.Flush();
                    return;
                }
                bool isPost = h.StartsWith("POST", StringComparison.OrdinalIgnoreCase);
                string resp;
                if (isPost)
                {
                    ov.Touch();
                    if (ov.IsHandleCreated)
                        ov.BeginInvoke((Action)(() => { try { ov.ApplyJson(body); } catch { } }));
                    else
                    {
                        // 窗口还没建好（刚启动那一瞬间）也会有人推数据，直接应用，别把连接丢掉
                        try { ov.ApplyJson(body); } catch { }
                    }
                    resp = "{\"ok\":true}";
                }
                else if (h.IndexOf("/state", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    ov.Touch();
                    resp = ov.StateJson();
                }
                else
                {
                    ov.Touch();
                    resp = "{\"ok\":true,\"name\":\"axis-overlay-pro\",\"ver\":\"pro1\",\"steps\":" + ov.StepCount +
                           ",\"idx\":" + ov.Index + ",\"scale\":" + ov.ScaleFactor.ToString("0.###") +
                           ",\"elevated\":" + (Program.IsElevated() ? 1 : 0) + ",\"x\":" + ov.PosX + ",\"y\":" + ov.PosY + ",\"w\":" + ov.BarW + ",\"h\":" + ov.BarH + ",\"padButtons\":" + W.PadCache + ",\"hook\":\"" + W.Hook.Status.Replace("\"", "'") + "\",\"everShown\":" + (ov.ShownOnce ? 1 : 0) + ",\"hidden\":" + (ov.HiddenNow ? 1 : 0) + ",\"hitCount\":" + ov.HitCount + ",\"hitKind\":\"" + (ov.HitKind ?? "").Replace("\"", "'") + "\",\"cur\":" + ov.CurJson() + "}";
                }
                var bytes = Encoding.UTF8.GetBytes(resp);
                var sb = new StringBuilder();
                sb.Append("HTTP/1.1 200 OK\r\n");
                sb.Append("Content-Type: application/json; charset=utf-8\r\n");
                sb.Append("Access-Control-Allow-Origin: *\r\n");
                sb.Append("Access-Control-Allow-Methods: GET, POST, OPTIONS\r\n");
                sb.Append("Access-Control-Allow-Headers: *\r\n");
                sb.Append("Access-Control-Allow-Private-Network: true\r\n");
                sb.Append("Content-Length: " + bytes.Length + "\r\n");
                sb.Append("Connection: close\r\n\r\n");
                var hb = Encoding.ASCII.GetBytes(sb.ToString());
                ns.Write(hb, 0, hb.Length);
                ns.Write(bytes, 0, bytes.Length);
                ns.Flush();
                long msm = (long)(DateTime.Now - tH).TotalMilliseconds;
                if (msm > 200) Overlay.Log("http 慢请求 " + msm + "ms " + h.Substring(0, Math.Min(12, h.Length)).Replace("\r", " ").Replace("\n", " "));
            }
        }
        catch { }
    }
}

static class Program
{
    // 进程生命周期互斥体：拿不到就说明已有实例在跑，绝不并存
    static Mutex holdMutex;
    [STAThread]
    static void Main(string[] args)
    {
        try { W.SetProcessDPIAware(); } catch { }

        bool dbg = false;   // --debug-log：把主流程每一步打进日志，排查「第二实例静默退出」用
        foreach (var a in args) if (string.Equals(a, "--debug-log", StringComparison.OrdinalIgnoreCase)) dbg = true;
        if (dbg) Overlay.Log("=== Main 进入 pid=" + System.Diagnostics.Process.GetCurrentProcess().Id + " args=" + string.Join("|", args) + " ===");

        int port = 47861;
        bool portGiven = false;
        string boot = null;
        bool fromProtocol = false;   // 参数里带着 axis-overlay*:... 说明是页面按钮唤起的
        bool rhythm = false;         // 音游那条：独立互斥体 + 独立端口 + 独立日志
        string authorUrl = null;     // axis-author: → 只把作者主页打开，不起条
        bool noReg = false;          // --no-reg：不写注册表（自动化测试用，免得测试包把协议指到别处）

        foreach (var a in args)
        {
            string s = a ?? "";
            if (s.StartsWith("--port", StringComparison.OrdinalIgnoreCase))
            {
                var pp = s.Split(new[] { '=' }, 2);
                int v; if (pp.Length == 2 && int.TryParse(pp[1], out v)) { port = v; portGiven = true; }
                continue;
            }
            if (string.Equals(s, "--rhythm", StringComparison.OrdinalIgnoreCase)) { rhythm = true; continue; }
            if (string.Equals(s, "--no-reg", StringComparison.OrdinalIgnoreCase)) { noReg = true; continue; }
            // v1.26.0：五种协议全归本程序（axis-overlay / -pro / -super / -rhythm / axis-author）
            int ci = s.IndexOf(':');
            if (ci <= 0) continue;
            string head = s.Substring(0, ci).ToLowerInvariant();
            if (head == "axis-author")
            {
                try { authorUrl = Uri.UnescapeDataString(s.Substring(ci + 1)); } catch { }
                if (string.IsNullOrEmpty(authorUrl)) authorUrl = "https://space.bilibili.com/2084280564";
                continue;
            }
            if (head == "axis-overlay-rhythm") rhythm = true;
            if (head == "axis-overlay" || head == "axis-overlay-pro" || head == "axis-overlay-super" || head == "axis-overlay-rhythm")
            {
                fromProtocol = true;
                try { boot = Uri.UnescapeDataString(s.Substring(ci + 1)); } catch { }
            }
        }

        // 音游那条：换成自己的端口 / 日志文件（页面按 47871 找它）
        if (rhythm)
        {
            if (!portGiven) port = 47871;
            Overlay.LogFile = "overlay_rhythm.log";
            Server.PortFileName = "overlay_rhythm_port.txt";
        }

        // 协议自注册（HKCU，不需要管理员）：第一次跑就把 5 个协议全指到自己，
        // 这样「启用新提示条.bat / ovlaunch.vbs / 计划任务」整套都不需要了。
        if (!noReg) EnsureProtocols();

        // axis-author: 只开网页，不起提示条
        if (authorUrl != null)
        {
            Overlay.Log("打开作者主页：" + authorUrl);
            OpenUrl(authorUrl);
            return;
        }

        // 没有实例在跑、而且自己不是管理员 → 自己提权重启（页面从浏览器拽起的就是这种）
        bool forcedDown = false;
        bool noOpen = false;
        foreach (var a in args)
        {
            if (string.Equals(a, "--elevated", StringComparison.OrdinalIgnoreCase)) forcedDown = true;
            if (string.Equals(a, "--no-open", StringComparison.OrdinalIgnoreCase)) noOpen = true;
        }
        // 双击 exe 就等于「一键开始」：起提示条的同时把排轴器页面也打开。
        // 页面按钮唤起（参数里有 axis-overlay*:URL）时不打开页面，否则每点一次按钮多一个窗口。
        bool openPage = !fromProtocol && !noOpen;
        // 提权不再在这里喊，也不再在下面「拿到互斥体」那段再喊一次：
        // 以前两处都会触发，一次点击能弹两个 UAC、起两个提权实例互相接管
        // （日志里「接管前拿到旧实例的排轴 / 请已在运行的实例退出」成对出现两遍就是这个）。
        // 现在统一到互斥体判定之后，只喊一次（TryRelaunchOnce）。

        if (dbg) Overlay.Log("[dbg] 参数解析完成 port=" + port + " boot=" + (boot == null ? "null" : boot.Length + "B") + " fromProtocol=" + fromProtocol + " openPage=" + (!fromProtocol && !noOpen));
        string dir = Path.GetDirectoryName(Application.ExecutablePath);
        string carriedState = null;
        // 只看真实权限：--elevated 只表示「别再去喊提权」，不能当作「我是管理员那条」，
        // 否则两条普通权限的实例会各自认为自己是老大，互相把对方关掉再接管，表现为「两个轴在同一位置闪」。
        bool meElev = IsElevated();
        if (dbg) Overlay.Log("[dbg] IsElevated=" + meElev);

        // 唯一性改由「命名互斥体持有到进程结束」保证，不再靠「连端口问一句」判。
        // 原因：对方刚起来的前两三秒 accept 线程还没进循环，HTTP 答不上来，探测必然漏 →
        // 两条各绑一个端口并存（两个轴同位置闪），页面也会误判「没起来」（启动失败消失）。
        holdMutex = new Mutex(false, rhythm ? "AxisPlannerOverlayProRhythm" : "AxisPlannerOverlayPro");
        if (dbg) Overlay.Log("[dbg] 互斥体已创建，准备 WaitOne(0)");
        bool locked = false;
        try { locked = holdMutex.WaitOne(0); } catch (AbandonedMutexException) { locked = true; }
        if (dbg) Overlay.Log("[dbg] WaitOne 返回 locked=" + locked);

        if (!locked)
        {
            var aPorts = new System.Collections.Generic.List<int>();
            var aElevs = new System.Collections.Generic.List<bool>();
            ProbeAll(port, aPorts, aElevs);
            int aTarget = 0; bool aTargetElev = false;
            for (int i = 0; i < aPorts.Count; i++) if (aElevs[i]) { aTarget = aPorts[i]; aTargetElev = true; break; }
            if (aTarget == 0 && aPorts.Count > 0) { aTarget = aPorts[0]; aTargetElev = aElevs[0]; }

            if (dbg) Overlay.Log("[dbg] locked=" + locked + " 探到实例=" + aTarget + " 对方提权=" + aTargetElev + " 我提权=" + meElev);
            if (meElev && aTarget > 0 && !aTargetElev)
            {
                Overlay.Log("已有普通权限的实例在 " + aTarget + "，请它退出，我接管（elevated=1）");
                string carried = FetchState(aTarget);
                if (!string.IsNullOrEmpty(carried)) carriedState = carried;
                CloseOther(aTarget);
                // v1.25.4：旧实例收到 close 会立刻 Server.Stop + ReleaseLock（见 ApplyJson close 分支），
                // 这里原来死等 40×50ms 探端口、再等 6 秒互斥体，接管空窗能拖到 2 秒以上。
                // 现在最多探 10 次（端口该秒关）、互斥体等 3 秒 —— 正常几十毫秒就接上。
                for (int k = 0; k < 10; k++) { if (ProbeAny2(aTarget) == 0) break; Thread.Sleep(25); }
                try { locked = holdMutex.WaitOne(3000); } catch (AbandonedMutexException) { locked = true; }
            }

            if (!locked)
            {
                if (aTarget > 0)
                {
                    Overlay.Log("已有实例在 " + aTarget + "（elevated=" + (aTargetElev ? "1" : "0") + "），把启动包交给它后退出");
                    if (!string.IsNullOrEmpty(boot)) Forward(aTarget, boot); else Forward(aTarget, "{\"cmd\":\"ping\"}");
                }
                else Overlay.Log("互斥体被占着但探测不到端口，直接退出，避免叠条");
                // 双击 exe 时条已经在跑，用户想要的其实是页面 —— 顺手开出来
                if (dbg) Overlay.Log("[dbg] 已有实例分支 openPage=" + openPage + " dir=" + dir);
                if (openPage) LaunchPage(dir);
                return;
            }
            Overlay.Log("接管完成：旧实例已让出，我继续");
        }

        // v1.27.2：音游条正在跑时，双击 exe 不要再另起一条排轴条。
        // 两条用的是不同互斥体，能同时活着、还画在同一个位置；而页面在音游模式下只跟音游条说话，
        // 多起来的排轴条从头到尾没人连，120 秒后自退 —— 用户看到的就是「条闪一下又没了」。
        if (!rhythm && openPage && RhythmAlive())
        {
            Overlay.Log("音游提示条正在运行（双击启动）：只打开页面，不再另起一条排轴条");
            LaunchPage(dir);
            return;
        }

        // 我是唯一实例、又不是管理员 → 喊一次提权。
        // 喊之前先挂起显示：普通条不亮相，等提权实例接管后悄悄退出，屏幕上只留一条，没有空窗。
        if (locked && !meElev && !forcedDown)
        {
            Overlay.HoldForElevation();
            TryRelaunchOnce(args, dir, openPage);
        }

        Overlay.Log("=== 可视化排轴器 启动 port=" + port + " 模式=" + (rhythm ? "rhythm" : "pro") + " elevated=" + (IsElevated() ? "1" : "0") + " ===");
        Overlay.RhythmMode = rhythm;   // v1.28.0：决定这条走音游跑道渲染还是普通排轴条
        var ov = new Overlay(dir);
        bool haveSteps = false;
        // v1.25.1：接管来的状态优先于 UAC 带下来的启动包。
        // 启动包只有前 8 步（协议 URL 装不下全量），以前先应用 boot 就当成「已有步骤」，
        // 全量 17 步的 carriedState 被整段跳过 —— 屏幕上的表现就是「条先宽后窄、后面几张卡没了」。
        if (!string.IsNullOrEmpty(carriedState)) { try { ov.ApplyJson(carriedState); haveSteps = ov.StepCount > 0; } catch { } }
        if (!haveSteps && !string.IsNullOrEmpty(boot)) { try { ov.ApplyJson(boot); haveSteps = ov.StepCount > 0; } catch { } }
        Server.Start(port, ov);

        // v1.25.6：双击 exe 就等于「一键开始」——条已经在跑，顺手把页面开出来。
        // 走提权重启这条（!meElev && !forcedDown）不在这里开：提权实例会自己开，免得多一个窗口。
        if (openPage && (meElev || forcedDown))
        {
            try
            {
                var pg = new Thread(new ThreadStart(delegate { Thread.Sleep(300); LaunchPage(dir); }));
                pg.IsBackground = true;
                pg.Start();
            }
            catch { }
        }

        Application.Run(ov);
        Overlay.Log("=== 退出 ===");
    }

    // 音游条是否正持有它自己的互斥体。用互斥体而不是探端口：音游条遇到端口被占会往后顺延，
    // 而且刚起来时 accept 线程还没就绪，探端口必然漏。
    static bool RhythmAlive()
    {
        try
        {
            Mutex m;
            Mutex.TryOpenExisting("AxisPlannerOverlayProRhythm", out m);
            if (m != null) { m.Dispose(); return true; }
        }
        catch { }
        return false;
    }

    // 主动把「唯一实例」这把锁交出去：提权实例起来接管时会先等它（WaitOne），
    // 旧进程靠「退到进程结束」才释放，中间那 1~2 秒屏幕上就是空白。
    public static void ReleaseLock()
    {
        try
        {
            if (holdMutex != null) { holdMutex.ReleaseMutex(); holdMutex.Close(); holdMutex = null; }
        }
        catch { }
    }

    // 双击 exe = 一键开始：先起提示条，再把排轴器页面打开。
    // v1.26.0 起页面由本进程自己开（以前是去 start 另一个 可视化排轴器.exe，
    // 合并成一个文件后再这么干就是自己拉自己，会无限递归）。
    static void LaunchPage(string dir)
    {
        try
        {
            if (string.IsNullOrEmpty(dir)) dir = Path.GetDirectoryName(Application.ExecutablePath);
            string html = FindHtml(dir);
            if (html == null) { Overlay.Log("找不到排轴器页面（可视化排轴器.html / index.html / app.html / *.html），只起提示条"); return; }
            // #installed=1 告诉页面「协议已注册」（作者链接才会走 axis-author），
            // pid 是提示条自己的进程号，页面拿它判断主程序还在不在。
            // v1.26.1：路径必须转成百分号编码。中文原样塞进 --app= 时 Edge 解析失败，
            // 会退化成「新建标签页 - 个人 - Microsoft Edge」的普通浏览器窗口
            // （用户报的「打开是 edge 浏览器」就是这个，实测确认）。
            string url;
            try
            {
                url = new Uri(html).AbsoluteUri;
                if (!url.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) url = "file:///" + Uri.EscapeUriString(html.Replace('\\', '/'));
            }
            catch { url = "file:///" + Uri.EscapeUriString(html.Replace('\\', '/')); }
            if (url.IndexOf('#') < 0) url += "#installed=1&pid=" + Process.GetCurrentProcess().Id;
            string browser = FindBrowser();
            if (browser != null)
            {
                var psi = new ProcessStartInfo(browser);
                psi.Arguments = "--app=\"" + url + "\"" + OV_FLAGS;
                psi.UseShellExecute = false;
                psi.WorkingDirectory = dir;
                Process.Start(psi);
                Overlay.Log("打开排轴器：" + html + "（" + Path.GetFileName(browser) + " --app）");
                // 关于窗口标题栏：Edge 的 --app 窗口那条白色标题栏是 Chromium 自己画的，
                // 实测 DWM 的 DWMWA_CAPTION_COLOR / 暗色模式都改不动它，去 WS_CAPTION 之后
                // 它照样画。要真正去掉只能换成自建 WebView2 窗口（见 更新说明 v1.26.2 那段）。
                return;
            }
            var psi2 = new ProcessStartInfo(html);
            psi2.UseShellExecute = true;
            Process.Start(psi2);
            Overlay.Log("没找到 Edge / EdgeWebView2，交给系统默认浏览器：" + html);
        }
        catch (Exception e) { Overlay.Log("打开排轴器失败：" + e.Message); }
    }

    // Edge 启动参数：照抄原启动器那一串（关掉节流，否则后台窗口的动画/定时器会被降频）
    const string OV_FLAGS = " --no-first-run --no-default-browser-check"
        + " --disable-background-timer-throttling --disable-renderer-backgrounding"
        + " --disable-backgrounding-occluded-windows"
        + " --disable-features=Translate,CalculateNativeWinOcclusion --window-size=1500,950";

    static string FindHtml(string dir)
    {
        try
        {
            string[] fixedNames = { "可视化排轴器.html", "index.html", "app.html" };
            foreach (var n in fixedNames)
            {
                string p = Path.Combine(dir, n);
                if (File.Exists(p)) return p;
            }
            var any = Directory.GetFiles(dir, "*.html");
            if (any.Length > 0) { Array.Sort(any); return any[0]; }
        }
        catch { }
        return null;
    }

    // 找一个能开 --app 窗口的 Chromium：Edge 正式版优先，其次 EdgeWebView2 运行时
    static string FindBrowser()
    {
        string[] direct =
        {
            @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Microsoft\EdgeWebView\Application\msedgewebview2.exe",
            @"C:\Program Files (x86)\Microsoft\EdgeWebView\Application\msedgewebview2.exe",
        };
        foreach (var p in direct) { try { if (File.Exists(p)) return p; } catch { } }
        // 注册表兜底：Edge 的 App Paths / WebView2 运行时的安装目录
        string[] keys =
        {
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe",
            @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\App Paths\msedge.exe",
        };
        foreach (var k in keys)
        {
            try
            {
                using (var rk = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(k))
                {
                    if (rk != null)
                    {
                        var v = rk.GetValue("") as string;
                        if (!string.IsNullOrEmpty(v) && File.Exists(v)) return v;
                    }
                }
            }
            catch { }
        }
        try
        {
            using (var rk = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
                @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}"))
            {
                if (rk != null)
                {
                    var loc = rk.GetValue("location") as string;
                    if (!string.IsNullOrEmpty(loc))
                    {
                        string p = Path.Combine(loc, "msedgewebview2.exe");
                        if (File.Exists(p)) return p;
                    }
                }
            }
        }
        catch { }
        return null;
    }

    // axis-author: 只把作者主页打开
    static void OpenUrl(string url)
    {
        try
        {
            string browser = FindBrowser();
            if (browser != null)
            {
                var psi = new ProcessStartInfo(browser);
                psi.Arguments = "--new-window \"" + url + "\"";
                psi.UseShellExecute = false;
                Process.Start(psi);
                return;
            }
            var psi2 = new ProcessStartInfo(url);
            psi2.UseShellExecute = true;
            Process.Start(psi2);
        }
        catch (Exception e) { Overlay.Log("打开网页失败：" + e.Message); }
    }

    // 协议自注册：v1.26.0 起没有 启用新提示条.bat，第一次跑就把 5 个协议全指到自己。
    // 写 HKCU 不需要管理员；值没变就不写，避免每次启动都动注册表。
    static void EnsureProtocols()
    {
        try
        {
            string exe = Application.ExecutablePath;
            string cmd = "\"" + exe + "\" \"%1\"";
            string[] protos = { "axis-overlay", "axis-overlay-pro", "axis-overlay-super", "axis-overlay-rhythm", "axis-author" };
            string[] labels = { "URL:Axis Overlay", "URL:Axis Overlay", "URL:Axis Overlay", "URL:Axis Rhythm Overlay", "URL:Endfield Author" };
            int wrote = 0;
            for (int i = 0; i < protos.Length; i++)
            {
                using (var k = Microsoft.Win32.Registry.CurrentUser.CreateSubKey("Software\\Classes\\" + protos[i]))
                {
                    if (k == null) continue;
                    if (!Equals(k.GetValue(""), labels[i])) { k.SetValue("", labels[i]); wrote++; }
                    if (k.GetValue("URL Protocol") == null) { k.SetValue("URL Protocol", ""); wrote++; }
                    using (var c = k.CreateSubKey("shell\\open\\command"))
                    {
                        if (c != null && !Equals(c.GetValue(""), cmd)) { c.SetValue("", cmd); wrote++; }
                    }
                }
            }
            Overlay.Log("协议注册：" + (wrote > 0 ? "更新 " + wrote + " 项 → " + exe : "已是最新"));
        }
        catch (Exception e) { Overlay.Log("协议注册失败：" + e.Message); }
    }

    // 这个端口上还有没有活着的提示条（1=有，0=没有）
    static int ProbeAny2(int p)
    {
        try
        {
            using (var c = new TcpClient())
            {
                c.ReceiveTimeout = 1500;
                var ar = c.BeginConnect(IPAddress.Loopback, p, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(150)) return 0;
                c.EndConnect(ar);
                var ns = c.GetStream();
                var req = System.Text.Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
                ns.Write(req, 0, req.Length); ns.Flush();
                var buf = new byte[4096];
                int n = ns.Read(buf, 0, buf.Length);
                string txt = System.Text.Encoding.UTF8.GetString(buf, 0, Math.Max(n, 0));
                return txt.Contains("axis-overlay-pro") ? 1 : 0;
            }
        }
        catch { return 0; }
    }

    // 扫一遍端口，看有没有已经在跑的提示条（返回端口，没有则 0）
    // 扫一遍端口，收集所有 axis-overlay-pro 实例
    // v1.25.6：以前每个探测点只 Read 一次，服务器把 header+body 分两段发时
    // 正好截断在 "name\":\"axis-overlay-pro" 之前，探测就判「没有实例」——
    // 后果是提权实例不去接管旧条、重复双击也不转发启动包。这里老实读到连接关闭。
    static string ReadAllHttp(NetworkStream ns)
    {
        var ms2 = new MemoryStream();
        var buf = new byte[4096];
        try
        {
            while (ms2.Length < 262144)
            {
                int n = ns.Read(buf, 0, buf.Length);
                if (n <= 0) break;
                ms2.Write(buf, 0, n);
            }
        }
        catch { }
        return System.Text.Encoding.UTF8.GetString(ms2.ToArray());
    }

    static void ProbeAll(int startPort, System.Collections.Generic.List<int> ports, System.Collections.Generic.List<bool> elevs)
    {
        for (int i = 0; i <= 8; i++)
        {
            int p = startPort + i;
            try
            {
                using (var c = new TcpClient())
                {
                    c.ReceiveTimeout = 1500;
                    var ar = c.BeginConnect(IPAddress.Loopback, p, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(150)) continue;
                    c.EndConnect(ar);
                    var ns = c.GetStream();
                    var req = System.Text.Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
                    ns.Write(req, 0, req.Length); ns.Flush();
                    string txt = ReadAllHttp(ns);
                    if (txt.Contains("axis-overlay-pro")) { ports.Add(p); elevs.Add(txt.Contains("\"elevated\":1")); }
                }
            }
            catch { }
        }
    }

    // 扫一遍端口，返回第一条 axis-overlay-pro 实例的端口与权限级别
    static void ProbeAny(int startPort, out int foundPort, out bool elevated)
    {
        foundPort = 0; elevated = false;
        for (int i = 0; i <= 8; i++)
        {
            int p = startPort + i;
            try
            {
                using (var c = new TcpClient())
                {
                    c.ReceiveTimeout = 1500;
                    var ar = c.BeginConnect(IPAddress.Loopback, p, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(150)) continue;
                    c.EndConnect(ar);
                    var ns = c.GetStream();
                    var req = System.Text.Encoding.ASCII.GetBytes("GET / HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
                    ns.Write(req, 0, req.Length); ns.Flush();
                    string txt = ReadAllHttp(ns);
                    if (txt.Contains("axis-overlay-pro"))
                    {
                        foundPort = p;
                        elevated = txt.Contains("\"elevated\":1");
                        return;
                    }
                }
            }
            catch { }
        }
    }

    static int ProbePro(int startPort)
    {
        for (int i = 0; i <= 8; i++)
        {
            int p = startPort + i;
            if (i > 3) break;
            try
            {
                using (var c = new TcpClient())
                {
                    c.ReceiveTimeout = 150;
                    var ar = c.BeginConnect(IPAddress.Loopback, p, null, null);
                    if (!ar.AsyncWaitHandle.WaitOne(70)) continue;
                    c.EndConnect(ar);
                    var ns = c.GetStream();
                    var req = System.Text.Encoding.ASCII.GetBytes(
                        "GET / HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
                    ns.Write(req, 0, req.Length);
                    ns.Flush();
                    var buf = new byte[4096];
                    int n = ns.Read(buf, 0, buf.Length);
                    string txt = System.Text.Encoding.UTF8.GetString(buf, 0, Math.Max(n, 0));
                    if (txt.Contains("axis-overlay-pro")) return p;
                }
            }
            catch { }
        }
        return 0;
    }

    // 当前进程是否是管理员身份（游戏是管理员跑的，提示条必须同级才收得到它的按键）
    internal static bool IsElevated()
    {
        try
        {
            IntPtr tok;
            if (!W.OpenProcessToken(W.GetCurrentProcess(), 0x0008, out tok)) return false;
            try
            {
                int elev = 0, ret = 0;
                if (!W.GetTokenInformation(tok, 20, ref elev, 4, out ret)) return false;
                return elev != 0;
            }
            finally { W.CloseHandle(tok); }
        }
        catch { return false; }
    }

    // 提权只喊一次：以前两个入口先后都调 RelaunchElevated，一次点击弹两个 UAC、
    // 起两条提权进程互相接管，日志里就是「接管前拿到旧实例的排轴」连续两遍。
    static int relaunchGate;
    static void TryRelaunchOnce(string[] args, string dir, bool openPage)
    {
        if (Interlocked.CompareExchange(ref relaunchGate, 1, 0) != 0) return;
        var th = new Thread(() =>
        {
            Thread.Sleep(400);
            bool ok = false;
            try { ok = RelaunchElevated(args); } catch { }
            if (!ok)
            {
                // UAC 点「否」或被策略拦：立刻放开挂起，别让人干等 8 秒
                Overlay.ReleaseElevation();
                Overlay.Log("提权没成，普通条自己显示（游戏是管理员跑的话会读不到按键）");
                if (openPage) LaunchPage(dir);   // 提权没成，页面得自己开

            }
        });
        th.IsBackground = true;
        th.Start();
    }

    // 自己提权重启一次：页面是从浏览器（普通权限）拽起进程的，不提权就收不到游戏的按键。
    // UAC 里点「否」会抛异常，那就退回普通权限继续跑（桌面外还是能用）。
    static bool RelaunchElevated(string[] args)
    {
        try
        {
            var sb = new StringBuilder();
            foreach (var a in args)
            {
                string s = a ?? "";
                if (s.Equals("--elevated", StringComparison.OrdinalIgnoreCase)) continue;
                if (sb.Length > 0) sb.Append(' ');
                sb.Append(s.IndexOf(' ') >= 0 ? "\"" + s + "\"" : s);
            }
            sb.Append(" --elevated");
            var psi = new ProcessStartInfo(Application.ExecutablePath, sb.ToString());
            psi.UseShellExecute = true;
            psi.Verb = "runas";
            Process.Start(psi);
            return true;
        }
        catch (Exception e) { Overlay.Log("提权失败（用户取消或策略限制）：" + e.Message); return false; }
    }

    // 让已运行的那条自己退掉（用来接管一条普通权限的旧实例：它收不到游戏的按键）
    // 取旧实例当前显示的排轴（GET /state），接管端口时用它续上画面
    static string FetchState(int port)
    {
        try
        {
            using (var c = new TcpClient())
            {
                c.ReceiveTimeout = 1500;
                c.Connect(IPAddress.Loopback, port);
                var ns = c.GetStream();
                var req = Encoding.ASCII.GetBytes("GET /state HTTP/1.1\r\nHost: 127.0.0.1\r\nConnection: close\r\n\r\n");
                ns.Write(req, 0, req.Length); ns.Flush();
                var ms = new MemoryStream();
                var buf = new byte[8192];
                while (true)
                {
                    int n = ns.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    ms.Write(buf, 0, n);
                    if (ms.Length > 4 * 1024 * 1024) break;
                }
                string all = Encoding.UTF8.GetString(ms.ToArray());
                int at = all.IndexOf("\r\n\r\n", StringComparison.Ordinal);
                string body = at >= 0 ? all.Substring(at + 4) : "";
                if (body.Contains("\"steps\"")) { Overlay.Log("接管前拿到旧实例的排轴 " + body.Length + " 字节"); return body; }
            }
        }
        catch (Exception e) { Overlay.Log("fetch state fail: " + e.Message); }
        return null;
    }

    static void CloseOther(int port)
    {
        try
        {
            using (var c2 = new TcpClient())
            {
                c2.Connect(IPAddress.Loopback, port);
                var ns = c2.GetStream();
                var payload = Encoding.UTF8.GetBytes("{\"cmd\":\"close\"}");
                var head = "POST / HTTP/1.1\r\nHost: 127.0.0.1\r\nContent-Type: application/json\r\nContent-Length: "
                         + payload.Length + "\r\nConnection: close\r\n\r\n";
                var hb = Encoding.ASCII.GetBytes(head);
                ns.Write(hb, 0, hb.Length); ns.Write(payload, 0, payload.Length); ns.Flush();
            }
            Overlay.Log("请已在运行的实例退出（端口 " + port + "），接管端口");
        }
        catch (Exception e) { Overlay.Log("close other fail: " + e.Message); }
    }

    // 把启动包 POST 给已在运行的实例
    static void Forward(int port, string body)
    {
        try
        {
            using (var c = new TcpClient())
            {
                c.Connect(IPAddress.Loopback, port);
                var ns = c.GetStream();
                var payload = Encoding.UTF8.GetBytes(body);
                var head = "POST / HTTP/1.1\r\nHost: 127.0.0.1\r\nContent-Type: application/json\r\nContent-Length: "
                         + payload.Length + "\r\nConnection: close\r\n\r\n";
                var hb = Encoding.ASCII.GetBytes(head);
                ns.Write(hb, 0, hb.Length);
                ns.Write(payload, 0, payload.Length);
                ns.Flush();
            }
            Overlay.Log("forwarded boot payload to running instance");
        }
        catch (Exception e) { Overlay.Log("forward fail: " + e.Message); }
    }
}
