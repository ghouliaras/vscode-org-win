using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

static class Program
{
    // Cells are chosen to be close to this width/height ratio, slightly wide rather than tall strips.
    const double CellAspect = 1.2;

    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string AppName = "VscodeOrganizer";
    const string SettingsKey = @"Software\VscodeOrganizer";

    const uint EVENT_SYSTEM_FOREGROUND = 0x0003, EVENT_SYSTEM_MOVESIZEEND = 0x000B, EVENT_SYSTEM_MINIMIZESTART = 0x0016, EVENT_SYSTEM_MINIMIZEEND = 0x0017;
    const uint EVENT_OBJECT_DESTROY = 0x8001, EVENT_OBJECT_SHOW = 0x8002, EVENT_OBJECT_HIDE = 0x8003;
    const uint EVENT_OBJECT_CLOAKED = 0x8017, EVENT_OBJECT_UNCLOAKED = 0x8018;
    const int WM_HOTKEY = 0x0312, HotkeyId = 1, GWL_STYLE = -16, WS_THICKFRAME = 0x40000;

    static readonly List<IntPtr> order = new List<IntPtr>();
    static readonly System.Windows.Forms.Timer debounce = new System.Windows.Forms.Timer { Interval = 300 };
    static readonly WinEventProc onWinEvent = OnWinEvent;
    static bool auto = true;
    static int maxMain = 8;
    static string savedOrder = "";
    static readonly List<IntPtr> minimizedTogether = new List<IntPtr>();
    static uint lastMinimize;
    static bool codeInFront;
    static IntPtr dragged;
    static Point dropPoint;

    [STAThread]
    static int Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--test") return Test();

        bool first;
        using (new Mutex(true, AppName, out first))
        {
            if (!first) return 0;
            SetProcessDpiAwarenessContext((IntPtr)(-4));
            Application.EnableVisualStyles();
            Run();
        }
        return 0;
    }

    static void Run()
    {
        var menu = new ContextMenuStrip();
        var organise = new ToolStripMenuItem("Organise VS Code windows") { ShortcutKeyDisplayString = "Ctrl+Alt+G" };
        organise.Font = new Font(organise.Font, FontStyle.Bold);
        organise.Click += delegate { Tile(true); };
        var autoItem = new ToolStripMenuItem("Auto-organise on open/close/drag") { Checked = true, CheckOnClick = true };
        autoItem.CheckedChanged += delegate { auto = autoItem.Checked; if (auto) Tile(false); };
        var startItem = new ToolStripMenuItem("Start with Windows") { CheckOnClick = true };
        using (var key = Registry.CurrentUser.OpenSubKey(RunKey))
            startItem.Checked = key != null && key.GetValue(AppName) != null;
        startItem.CheckedChanged += delegate
        {
            using (var key = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (startItem.Checked) key.SetValue(AppName, "\"" + Application.ExecutablePath + "\"");
                else key.DeleteValue(AppName, false);
            }
        };
        using (var key = Registry.CurrentUser.OpenSubKey(SettingsKey))
        {
            if (key != null)
            {
                maxMain = (int)key.GetValue("MaxMain", maxMain);
                savedOrder = (string)key.GetValue("Order", "");
                order.AddRange(savedOrder.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(v => new IntPtr(long.Parse(v))).Where(IsCodeWindow));
            }
        }
        var maxItem = new ToolStripMenuItem("Windows on main screen before using the next");
        foreach (int choice in new[] { 4, 6, 8, 12 })
        {
            int value = choice;
            var item = new ToolStripMenuItem(value.ToString()) { Checked = value == maxMain };
            item.Click += delegate
            {
                maxMain = value;
                foreach (ToolStripMenuItem other in maxItem.DropDownItems) other.Checked = other == item;
                using (var key = Registry.CurrentUser.CreateSubKey(SettingsKey)) key.SetValue("MaxMain", value);
                Tile(true);
            };
            maxItem.DropDownItems.Add(item);
        }
        var exit = new ToolStripMenuItem("Exit");
        exit.Click += delegate { Application.Exit(); };
        menu.Items.AddRange(new ToolStripItem[] { organise, autoItem, maxItem, startItem, new ToolStripSeparator(), exit });

        using (var tray = new NotifyIcon { Icon = TrayIcon(), Text = "VS Code Organizer", ContextMenuStrip = menu, Visible = true })
        {
            tray.MouseClick += delegate(object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) Tile(true); };

            var hotkeys = new HotkeyWindow();
            hotkeys.Pressed = delegate { Tile(true); };
            const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_NOREPEAT = 0x4000;
            if (!RegisterHotKey(hotkeys.Handle, HotkeyId, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (uint)Keys.G))
                tray.ShowBalloonTip(5000, "VS Code Organizer", "Ctrl+Alt+G is taken by another program. Use the tray menu instead.", ToolTipIcon.Warning);

            debounce.Tick += delegate { debounce.Stop(); Tile(false); };
            var hooks = new[]
            {
                Hook(EVENT_SYSTEM_FOREGROUND, EVENT_SYSTEM_FOREGROUND),
                Hook(EVENT_SYSTEM_MOVESIZEEND, EVENT_SYSTEM_MOVESIZEEND),
                Hook(EVENT_SYSTEM_MINIMIZESTART, EVENT_SYSTEM_MINIMIZEEND),
                Hook(EVENT_OBJECT_DESTROY, EVENT_OBJECT_HIDE),
                Hook(EVENT_OBJECT_CLOAKED, EVENT_OBJECT_UNCLOAKED),
            };

            Tile(false);
            Application.Run();

            foreach (var hook in hooks) UnhookWinEvent(hook);
            UnregisterHotKey(hotkeys.Handle, HotkeyId);
            hotkeys.DestroyHandle();
        }
    }

    static IntPtr Hook(uint min, uint max)
    {
        return SetWinEventHook(min, max, IntPtr.Zero, onWinEvent, 0, 0, 0);
    }

    static void OnWinEvent(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
    {
        if (!auto || hwnd == IntPtr.Zero || idObject != 0 || idChild != 0) return;
        if (ev == EVENT_SYSTEM_FOREGROUND)
        {
            // Like a snap group: coming back to one VS Code window from another app brings the rest up behind it.
            bool wasInFront = codeInFront;
            codeInFront = order.Contains(hwnd);
            if (codeInFront && !wasInFront)
                foreach (IntPtr other in order)
                    if (other != hwnd && !IsIconic(other)) SetWindowPos(other, hwnd, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
            return;
        }
        bool appeared = (ev == EVENT_OBJECT_SHOW || ev == EVENT_OBJECT_UNCLOAKED || ev == EVENT_SYSTEM_MINIMIZEEND) && IsCodeWindow(hwnd);
        if (!appeared && !order.Contains(hwnd)) return;
        // Show Desktop minimizes everything at once; bringing one window back brings the group back.
        if (ev == EVENT_SYSTEM_MINIMIZESTART)
        {
            // Event time, not arrival time: under load the callbacks can arrive late and spread out.
            if (time - lastMinimize > 3000) minimizedTogether.Clear();
            minimizedTogether.Add(hwnd);
            lastMinimize = time;
        }
        if (ev == EVENT_SYSTEM_MINIMIZEEND && minimizedTogether.Contains(hwnd))
        {
            var group = minimizedTogether.ToArray();
            minimizedTogether.Clear();
            foreach (IntPtr other in group)
                if (IsIconic(other)) ShowWindow(other, 4);
        }
        if (ev == EVENT_SYSTEM_MOVESIZEEND)
        {
            dragged = hwnd;
            dropPoint = Cursor.Position;
        }
        debounce.Stop();
        debounce.Start();
    }

    static void Tile(bool manual)
    {
        var screens = Screen.AllScreens
            .Where(s => s.Primary || s.Bounds.Width >= s.Bounds.Height)
            .OrderBy(s => s.Primary ? 0 : 1)
            .ThenByDescending(s => s.Bounds.Width * s.Bounds.Height)
            .ToArray();
        var windows = CodeWindows();

        order.RemoveAll(h => !IsWindow(h));
        order.AddRange(windows.Where(h => !order.Contains(h)).OrderBy(h => CurrentSlot(h, screens)).ToList());

        var active = order.Where(windows.Contains).ToList();
        IntPtr moved = dragged;
        dragged = IntPtr.Zero;
        if (active.Count == 0 || (!manual && active.Count < 2)) return;

        var cells = Plan(screens.Select(s => s.WorkingArea).ToArray(), active.Count);

        // A resize keeps the opposite edge where it was; only a real move swaps cells.
        int from = active.IndexOf(moved);
        if (from >= 0 && WasMoved(moved, cells[from]))
        {
            int to = NearestCell(cells, dropPoint);
            int a = order.IndexOf(active[from]), b = order.IndexOf(active[to]);
            order[a] = active[to];
            order[b] = active[from];
            active[from] = order[a];
            active[to] = order[b];
        }

        // Window handles outlive this process, so the saved order survives a restart of the tool.
        string current = string.Join(",", order.Select(h => h.ToInt64()));
        if (current != savedOrder)
        {
            savedOrder = current;
            using (var key = Registry.CurrentUser.CreateSubKey(SettingsKey)) key.SetValue("Order", current);
        }

        for (int i = 0; i < active.Count; i++)
        {
            // A minimized window keeps its cell, so nothing else jumps while it is away.
            if (IsIconic(active[i])) continue;
            // Full screen (F11, Zen mode) drops the sizing frame; resizing it would break it.
            if ((GetWindowLongPtr(active[i], GWL_STYLE).ToInt64() & WS_THICKFRAME) == 0) continue;
            if (IsZoomed(active[i])) ShowWindow(active[i], 9);
            Place(active[i], cells[i]);
            // Bring the grid in front of whatever covers it, without taking focus.
            if (manual) SetWindowPos(active[i], IntPtr.Zero, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
        }
    }

    // ponytail: rows are guessed from thirds of the screen height, enough to keep an existing grid of up to 3 rows in place
    static Tuple<int, int, int> CurrentSlot(IntPtr hwnd, Screen[] screens)
    {
        RECT r;
        GetWindowRect(hwnd, out r);
        Screen screen = Screen.FromHandle(hwnd);
        Rectangle area = screen.WorkingArea;
        int row = Math.Max(0, Math.Min(2, ((r.Top + r.Bottom) / 2 - area.Top) * 3 / area.Height));
        int index = Array.FindIndex(screens, s => s.DeviceName == screen.DeviceName);
        return Tuple.Create(index < 0 ? int.MaxValue : index, row, r.Left);
    }

    static Rectangle[] Plan(Rectangle[] areas, int n)
    {
        var counts = new int[areas.Length];
        int left = n;
        for (int i = 0; i < areas.Length; i++)
        {
            double share = (double)areas[i].Width * areas[i].Height / ((double)areas[0].Width * areas[0].Height);
            counts[i] = Math.Min(left, Math.Max(1, (int)Math.Round(maxMain * share)));
            left -= counts[i];
        }
        counts[0] += left;
        return areas.SelectMany((a, i) => Grid(a, counts[i])).ToArray();
    }

    static IEnumerable<Rectangle> Grid(Rectangle area, int n)
    {
        if (n == 0) yield break;
        int rows = Enumerable.Range(1, n).OrderBy(r =>
            Math.Abs(Math.Log((double)area.Width / ((n + r - 1) / r) / ((double)area.Height / r) / CellAspect))).First();
        for (int r = 0; r < rows; r++)
        {
            int count = n / rows + (r < n % rows ? 1 : 0);
            int top = area.Top + area.Height * r / rows, bottom = area.Top + area.Height * (r + 1) / rows;
            for (int c = 0; c < count; c++)
                yield return Rectangle.FromLTRB(area.Left + area.Width * c / count, top, area.Left + area.Width * (c + 1) / count, bottom);
        }
    }

    static int NearestCell(Rectangle[] cells, Point p)
    {
        int inside = Array.FindIndex(cells, c => c.Contains(p));
        if (inside >= 0) return inside;
        return Enumerable.Range(0, cells.Length).OrderBy(i =>
        {
            long dx = cells[i].Left + cells[i].Width / 2 - p.X, dy = cells[i].Top + cells[i].Height / 2 - p.Y;
            return dx * dx + dy * dy;
        }).First();
    }

    // The window rect includes invisible resize borders, so the target is corrected by the
    // difference to the visible frame. Second pass: crossing to a screen with another DPI
    // makes the window resize itself after the first move.
    // ponytail: synchronous SetWindowPos, a hung VS Code window stalls this until it answers
    static void Place(IntPtr hwnd, Rectangle cell)
    {
        for (int pass = 0; pass < 2; pass++)
        {
            RECT r, f;
            GetWindowRect(hwnd, out r);
            f = Frame(hwnd);
            if (f.Left == cell.Left && f.Top == cell.Top && f.Right == cell.Right && f.Bottom == cell.Bottom) return;
            int l = f.Left - r.Left, t = f.Top - r.Top;
            SetWindowPos(hwnd, IntPtr.Zero, cell.Left - l, cell.Top - t,
                cell.Width + l + r.Right - f.Right, cell.Height + t + r.Bottom - f.Bottom, 0x0004 | 0x0010);
        }
    }

    static RECT Frame(IntPtr hwnd)
    {
        RECT f;
        if (DwmGetWindowAttribute(hwnd, 9, out f, Marshal.SizeOf(typeof(RECT))) != 0) GetWindowRect(hwnd, out f);
        return f;
    }

    static bool WasMoved(IntPtr hwnd, Rectangle cell)
    {
        RECT f = Frame(hwnd);
        return (f.Left != cell.Left && f.Right != cell.Right) || (f.Top != cell.Top && f.Bottom != cell.Bottom);
    }

    static List<IntPtr> CodeWindows()
    {
        var found = new List<IntPtr>();
        EnumWindows(delegate(IntPtr hwnd, IntPtr l)
        {
            int cloaked;
            if (IsWindowVisible(hwnd) && IsCodeWindow(hwnd)
                && (DwmGetWindowAttribute(hwnd, 14, out cloaked, sizeof(int)) != 0 || cloaked == 0))
                found.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        return found;
    }

    static bool IsCodeWindow(IntPtr hwnd)
    {
        const int GW_OWNER = 4, GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80;
        var cls = new StringBuilder(64);
        GetClassName(hwnd, cls, cls.Capacity);
        if (cls.ToString() != "Chrome_WidgetWin_1") return false;
        if (GetWindow(hwnd, GW_OWNER) != IntPtr.Zero) return false;
        if ((GetWindowLongPtr(hwnd, GWL_EXSTYLE).ToInt64() & WS_EX_TOOLWINDOW) != 0) return false;

        uint pid;
        GetWindowThreadProcessId(hwnd, out pid);
        IntPtr process = OpenProcess(0x1000, false, pid);
        if (process == IntPtr.Zero) return false;
        var path = new StringBuilder(1024);
        int size = path.Capacity;
        bool ok = QueryFullProcessImageName(process, 0, path, ref size);
        CloseHandle(process);
        if (!ok) return false;
        string exe = Path.GetFileName(path.ToString());
        return exe.Equals("Code.exe", StringComparison.OrdinalIgnoreCase)
            || exe.Equals("Code - Insiders.exe", StringComparison.OrdinalIgnoreCase);
    }

    static Icon TrayIcon()
    {
        using (var bmp = new Bitmap(32, 32))
        {
            using (var g = Graphics.FromImage(bmp))
            using (var brush = new SolidBrush(Color.FromArgb(0, 122, 204)))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                foreach (int x in new[] { 2, 18 })
                    foreach (int y in new[] { 2, 18 })
                        g.FillRectangle(brush, x, y, 12, 12);
            }
            return Icon.FromHandle(bmp.GetHicon());
        }
    }

    static int Test()
    {
        var areas = new[] { new Rectangle(0, 0, 2560, 1392), new Rectangle(2560, 232, 1920, 1032) };
        maxMain = 8;
        var two = Plan(areas, 2);
        var three = Plan(areas, 3);
        var four = Plan(areas, 4);
        var seven = Plan(areas, 7);
        var nine = Plan(areas, 9);
        var fourteen = Plan(areas, 14);
        bool ok = two[1] == new Rectangle(1280, 0, 1280, 1392)
            && three[2] == new Rectangle(0, 696, 2560, 696)
            && four.Length == 4 && four[0] == new Rectangle(0, 0, 1280, 696) && four[3] == new Rectangle(1280, 696, 1280, 696)
            && seven.Count(areas[0].Contains) == 7 && seven[0] == new Rectangle(0, 0, 640, 696)
            && nine[8] == areas[1]
            && fourteen.Length == 14 && fourteen.Count(areas[0].Contains) == 10 && fourteen.Count(areas[1].Contains) == 4
            && NearestCell(four, new Point(2000, 1000)) == 3 && NearestCell(four, new Point(3000, 300)) == 1;
        return ok ? 0 : 1;
    }

    class HotkeyWindow : NativeWindow
    {
        public Action Pressed;

        public HotkeyWindow()
        {
            CreateHandle(new CreateParams());
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY && Pressed != null) Pressed();
            base.WndProc(ref m);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    delegate void WinEventProc(IntPtr hook, uint ev, IntPtr hwnd, int idObject, int idChild, uint thread, uint time);
    delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint min, uint max, IntPtr module, WinEventProc proc, uint pid, uint thread, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] static extern bool RegisterHotKey(IntPtr hwnd, int id, uint modifiers, uint key);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hwnd, int id);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc proc, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, int command);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr hwnd, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out RECT value, int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attribute, out int value, int size);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder path, ref int size);
}
