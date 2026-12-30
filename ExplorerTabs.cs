// ExplorerTabs - turns new File Explorer windows into tabs (Windows 11 22H2+).
// Written in C# 5 so the compiler that ships with Windows can build it (see build.bat).
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class Native
{
    public const uint WM_COMMAND = 0x0111, WM_CLOSE = 0x0010;
    // Undocumented Explorer command: "new tab". The one thing a Windows update could break.
    public const int CMD_NEW_TAB = 0xA21B;

    [StructLayout(LayoutKind.Sequential)] public struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int L, T, R, B; }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    public static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);
    [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("user32.dll")] public static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] public static extern bool GetCursorPos(out POINT p);
    [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flags);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("dwmapi.dll")]
    public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    public static extern int SHParseDisplayName(string name, IntPtr ctx, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);
    [DllImport("shell32.dll")] public static extern uint ILGetSize(IntPtr pidl);

    public static bool KeyDown(int vk) { return (GetAsyncKeyState(vk) & 0x8000) != 0; }

    // Hidden by Windows, e.g. sitting on another virtual desktop.
    public static bool Cloaked(IntPtr h)
    {
        int v;
        return DwmGetWindowAttribute(h, 14, out v, 4) == 0 && v != 0;
    }

    // Children come back in z-order, so the first one is the frontmost.
    public static List<IntPtr> Find(IntPtr parent, string cls)
    {
        var list = new List<IntPtr>();
        IntPtr h = IntPtr.Zero;
        while (list.Count < 500 && (h = FindWindowEx(parent, h, cls, null)) != IntPtr.Zero)
        {
            if (list.Contains(h)) break;
            list.Add(h);
        }
        return list;
    }
}

[ComImport, Guid("6D5140C1-7436-11CE-8034-00AA006009FA"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IOleServiceProvider
{
    [PreserveSig]
    int QueryService(ref Guid service, ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object obj);
}

[ComImport, Guid("000214E2-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
interface IShellBrowser
{
    [PreserveSig] int GetWindow(out IntPtr hwnd); // only the first method is needed
}

static class Log
{
    public static readonly string Dir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ExplorerTabs");
    public static readonly string FilePath = Path.Combine(Dir, "log.txt");
    static readonly object Gate = new object();

    public static void Write(string text)
    {
        lock (Gate)
        {
            try
            {
                Directory.CreateDirectory(Dir);
                var f = new FileInfo(FilePath);
                if (f.Exists && f.Length > 500000) f.Delete();
                File.AppendAllText(FilePath, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss.fff  ") + text + Environment.NewLine);
            }
            catch (Exception) { }
        }
    }
}

class Watcher
{
    const string WindowClass = "CabinetWClass", TabClass = "ShellTabWindowClass";
    public volatile bool Paused;
    volatile bool stop;
    Thread thread;
    dynamic shell;
    HashSet<IntPtr> seen = new HashSet<IntPtr>();
    HashSet<IntPtr> knownTabs = new HashSet<IntPtr>();

    // Tracks a drag that began on an Explorer tab strip (pulling a tab out on purpose).
    bool mouseWasDown, dragOnTabs;
    Native.POINT dragStart;
    DateTime tabDragUntil = DateTime.MinValue;

    public void Start()
    {
        thread = new Thread(Run);
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
    }

    public void Stop() { stop = true; thread.Join(1000); }

    void Run()
    {
        Log.Write("Started on " + Environment.OSVersion.VersionString);
        Remember(Native.Find(IntPtr.Zero, WindowClass));
        while (!stop)
        {
            try { Tick(); }
            catch (Exception e) { Log.Write("Error: " + e.Message); }
            Thread.Sleep(100);
        }
    }

    void Tick()
    {
        TrackDrag();
        List<IntPtr> windows = Native.Find(IntPtr.Zero, WindowClass);
        foreach (IntPtr w in windows)
        {
            if (seen.Contains(w) || !Native.IsWindowVisible(w)) continue;
            seen.Add(w);
            if (Paused) continue;
            if (Native.KeyDown(0x10)) { Log.Write("Shift held, left as a window"); continue; }
            if (DateTime.UtcNow < tabDragUntil) { Log.Write("Tab dragged out, left as a window"); continue; }
            try { Merge(w); }
            catch (Exception e) { Log.Write("Left as a window: " + e.Message); }
        }
        Remember(Native.Find(IntPtr.Zero, WindowClass));
    }

    void Remember(List<IntPtr> windows)
    {
        // Hidden windows are still being created, so they are not marked as seen yet.
        var nowSeen = new HashSet<IntPtr>();
        var tabs = new HashSet<IntPtr>();
        foreach (IntPtr w in windows)
        {
            if (thread != null && !seen.Contains(w) && shellStarted) continue;
            nowSeen.Add(w);
            foreach (IntPtr t in Native.Find(w, TabClass)) tabs.Add(t);
        }
        seen = nowSeen;
        knownTabs = tabs;
        shellStarted = true;
    }
    bool shellStarted;

    void TrackDrag()
    {
        bool down = Native.KeyDown(0x01);
        Native.POINT p;
        Native.GetCursorPos(out p);
        if (down && !mouseWasDown)
        {
            dragStart = p;
            dragOnTabs = false;
            IntPtr root = Native.GetAncestor(Native.WindowFromPoint(p), 2);
            Native.RECT r;
            if (seen.Contains(root) && Native.GetWindowRect(root, out r)) dragOnTabs = p.Y - r.T < 80;
        }
        if ((down || mouseWasDown) && dragOnTabs &&
            Math.Abs(p.X - dragStart.X) + Math.Abs(p.Y - dragStart.Y) > 40)
            tabDragUntil = DateTime.UtcNow.AddMilliseconds(1500);
        mouseWasDown = down;
    }

    void Merge(IntPtr source)
    {
        IntPtr target = IntPtr.Zero;
        foreach (IntPtr w in Native.Find(IntPtr.Zero, WindowClass))
            if (w != source && seen.Contains(w) && Native.IsWindowVisible(w) && !Native.Cloaked(w)) { target = w; break; }
        if (target == IntPtr.Zero) { Log.Write("First window, nothing to merge into"); return; }

        if (!WaitFor(3000, delegate { return Native.Find(source, TabClass).Count > 0; }))
            throw new Exception("window has no tab (older Windows 11 build?)");
        List<IntPtr> sourceTabs = Native.Find(source, TabClass);
        if (sourceTabs.Count != 1) throw new Exception("window already has several tabs");
        if (knownTabs.Contains(sourceTabs[0])) { Log.Write("Existing tab moved out, left as a window"); return; }

        // Where is the new window pointing?
        dynamic sourceView = null;
        string path = null;
        if (!WaitFor(4000, delegate
        {
            if (sourceView == null) sourceView = BrowserFor(sourceTabs[0]);
            path = PathOf(sourceView);
            return !string.IsNullOrEmpty(path);
        })) throw new Exception("not a normal folder (Control Panel, for example)");

        // "Show in folder" highlights a file a moment after the window appears.
        var selected = new List<string>();
        WaitFor(300, delegate { selected = SelectionOf(sourceView); return selected.Count > 0; });
        path = PathOf(sourceView) ?? path;

        // Open an empty tab in the existing window.
        List<IntPtr> before = Native.Find(target, TabClass);
        if (before.Count == 0) throw new Exception("existing window has no tabs");
        if (Native.IsIconic(target)) Native.ShowWindow(target, 9);
        Native.PostMessage(before[0], Native.WM_COMMAND, (IntPtr)Native.CMD_NEW_TAB, IntPtr.Zero);
        IntPtr newTab = IntPtr.Zero;
        if (!WaitFor(3000, delegate
        {
            foreach (IntPtr t in Native.Find(target, TabClass))
                if (!before.Contains(t)) { newTab = t; return true; }
            return false;
        })) throw new Exception("Explorer did not open a new tab");

        dynamic view = null;
        if (!WaitFor(3000, delegate { view = BrowserFor(newTab); return view != null; }))
            throw new Exception("could not connect to the new tab");
        // Let the tab finish loading its default page, or it can override our navigation.
        WaitFor(1500, delegate { return !string.IsNullOrEmpty(PathOf(view)); });

        // The original only closes once the tab is confirmed to show the right folder.
        if (!SamePath(PathOf(view), path))
        {
            Navigate(view, path);
            if (!WaitFor(5000, delegate { return SamePath(PathOf(view), path); }))
                throw new Exception("new tab did not reach " + path);
        }
        if (selected.Count > 0) Select(view, selected);

        BringToFront(target);
        Native.PostMessage(source, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        Log.Write("Opened as a tab: " + path);
    }

    bool WaitFor(int ms, Func<bool> test)
    {
        DateTime end = DateTime.UtcNow.AddMilliseconds(ms);
        while (!stop)
        {
            try { if (test()) return true; }
            catch (Exception) { } // Explorer is briefly busy while loading
            if (DateTime.UtcNow > end) return false;
            Thread.Sleep(25);
        }
        return false;
    }

    // Finds the scripting object that belongs to one specific tab.
    object BrowserFor(IntPtr tab)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                if (shell == null) shell = Activator.CreateInstance(Type.GetTypeFromProgID("Shell.Application"));
                dynamic all = shell.Windows();
                int count = all.Count;
                for (int i = 0; i < count; i++)
                {
                    object item = all.Item(i);
                    if (item != null && TabHandle(item) == tab) return item;
                }
                return null;
            }
            catch (Exception) { shell = null; } // Explorer restarted; reconnect once
        }
        return null;
    }

    static IntPtr TabHandle(object item)
    {
        try
        {
            var sp = item as IOleServiceProvider;
            if (sp == null) return IntPtr.Zero;
            var sid = new Guid("4C96BE40-915C-11CF-99D3-00AA004AE837");
            var iid = new Guid("000214E2-0000-0000-C000-000000000046");
            object o;
            if (sp.QueryService(ref sid, ref iid, out o) != 0) return IntPtr.Zero;
            IntPtr h;
            return ((IShellBrowser)o).GetWindow(out h) == 0 ? h : IntPtr.Zero;
        }
        catch (Exception) { return IntPtr.Zero; }
    }

    static string PathOf(dynamic view)
    {
        try { return view == null ? null : (string)view.Document.Folder.Self.Path; }
        catch (Exception) { return null; }
    }

    static List<string> SelectionOf(dynamic view)
    {
        var list = new List<string>();
        dynamic items = view.Document.SelectedItems();
        int n = Math.Min((int)items.Count, 50);
        for (int i = 0; i < n; i++) list.Add((string)items.Item(i).Path);
        return list;
    }

    static bool SamePath(string a, string b)
    {
        return a != null && b != null &&
            string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
    }

    static void Navigate(dynamic view, string path)
    {
        // A binary shell ID copes with names containing # or %, which a plain string may not.
        IntPtr pidl;
        uint attrs;
        if (Native.SHParseDisplayName(path, IntPtr.Zero, out pidl, 0, out attrs) == 0 && pidl != IntPtr.Zero)
        {
            try
            {
                var bytes = new byte[Native.ILGetSize(pidl)];
                Marshal.Copy(pidl, bytes, 0, bytes.Length);
                view.Navigate2(bytes);
                return;
            }
            catch (Exception e) { Log.Write("Shell ID navigation failed, using text: " + e.Message); }
            finally { Marshal.FreeCoTaskMem(pidl); }
        }
        view.Navigate2(path.StartsWith("::") ? "shell:" + path : path);
    }

    void Select(dynamic view, List<string> paths)
    {
        try
        {
            dynamic folder = view.Document.Folder;
            bool first = true;
            foreach (string p in paths)
            {
                dynamic item = folder.ParseName(Path.GetFileName(p.TrimEnd('\\')));
                if (item == null) continue;
                view.Document.SelectItem(item, first ? 1 | 4 | 8 | 16 : 1);
                first = false;
            }
        }
        catch (Exception e) { Log.Write("Could not restore the selection: " + e.Message); }
    }

    static void BringToFront(IntPtr h)
    {
        uint me = Native.GetCurrentThreadId();
        uint front = Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), IntPtr.Zero);
        bool attached = front != 0 && front != me && Native.AttachThreadInput(me, front, true);
        try { Native.BringWindowToTop(h); Native.SetForegroundWindow(h); }
        finally { if (attached) Native.AttachThreadInput(me, front, false); }
    }
}

static class Program
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", AppName = "ExplorerTabs";

    [STAThread]
    static void Main()
    {
        bool first;
        using (var mutex = new Mutex(true, "ExplorerTabs.SingleInstance", out first))
        {
            if (!first) return;
            Native.SetProcessDPIAware();
            Application.EnableVisualStyles();

            var watcher = new Watcher();
            var tray = new NotifyIcon();
            tray.Icon = MakeIcon();
            tray.Text = "Explorer Tabs";

            var pause = new ToolStripMenuItem("Pause");
            pause.CheckOnClick = true;
            pause.CheckedChanged += delegate
            {
                watcher.Paused = pause.Checked;
                tray.Text = pause.Checked ? "Explorer Tabs (paused)" : "Explorer Tabs";
            };
            var startup = new ToolStripMenuItem("Start with Windows");
            startup.Checked = StartsWithWindows();
            startup.Click += delegate
            {
                try { SetStartup(!startup.Checked); startup.Checked = StartsWithWindows(); }
                catch (Exception e) { MessageBox.Show(e.Message, "Explorer Tabs"); }
            };
            var log = new ToolStripMenuItem("Open log");
            log.Click += delegate
            {
                try { System.Diagnostics.Process.Start("notepad.exe", "\"" + Log.FilePath + "\""); }
                catch (Exception e) { MessageBox.Show(e.Message, "Explorer Tabs"); }
            };
            var exit = new ToolStripMenuItem("Exit");
            exit.Click += delegate { Application.Exit(); };

            tray.ContextMenuStrip = new ContextMenuStrip();
            tray.ContextMenuStrip.Items.AddRange(new ToolStripItem[] { pause, startup, log, new ToolStripSeparator(), exit });
            tray.Visible = true;
            watcher.Start();
            tray.ShowBalloonTip(3000, "Explorer Tabs is running", "Hold Shift when opening a folder to keep it as a separate window.", ToolTipIcon.None);

            Application.Run();
            tray.Visible = false;
            watcher.Stop();
        }
    }

    static bool StartsWithWindows()
    {
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
            return k != null && string.Equals(k.GetValue(AppName) as string, Command(), StringComparison.OrdinalIgnoreCase);
    }

    static void SetStartup(bool on)
    {
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
        {
            if (on) k.SetValue(AppName, Command());
            else k.DeleteValue(AppName, false);
        }
    }

    static string Command() { return "\"" + Application.ExecutablePath + "\""; }

    static Icon MakeIcon()
    {
        using (var b = new Bitmap(32, 32))
        {
            using (Graphics g = Graphics.FromImage(b))
            using (var back = new SolidBrush(Color.FromArgb(255, 185, 40)))
            using (var front = new SolidBrush(Color.FromArgb(255, 220, 110)))
            {
                g.FillRectangle(back, 2, 5, 12, 8);
                g.FillRectangle(front, 16, 5, 12, 6);
                g.FillRectangle(back, 2, 12, 28, 16);
            }
            return Icon.FromHandle(b.GetHicon());
        }
    }
}
