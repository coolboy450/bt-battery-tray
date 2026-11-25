// Bluetooth battery in the Windows tray. Reads the battery level Windows already stores for each paired
// Bluetooth device (the same number Settings > Bluetooth & devices shows). Nothing is sent anywhere.
// Builds with the C# compiler that ships with Windows (.NET Framework 4, C# 5): see build.cmd.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace BtBatteryTray
{
    // ---------- what Windows knows about a paired device
    class Dev
    {
        public string Id, Name;
        public bool Connected;
        public int Battery = -1;          // 0..100, -1 = this device does not report one
    }

    static class Cm
    {
        [StructLayout(LayoutKind.Sequential)]
        struct DEVPROPKEY { public Guid fmtid; public uint pid; }
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_List_SizeW(out uint len, string filter, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_ListW(string filter, char[] buffer, uint len, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint dn, string id, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_DevNode_PropertyW(uint dn, ref DEVPROPKEY key, out uint type, byte[] buf, ref uint size, uint flags);

        const uint FILTER_ENUMERATOR = 0x1, FILTER_PRESENT = 0x100;
        static readonly Guid BatteryGuid = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5");   // DEVPKEY_Bluetooth_Battery (pid 2)
        static readonly Guid NameGuid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0");      // DEVPKEY_Device_FriendlyName (14) / DeviceDesc (2)
        static readonly Guid ConnGuid = new Guid("83DA6326-97A6-4088-9453-A1923F573B29");      // DEVPKEY_Bluetooth_IsConnected (pid 15)

        static byte[] Prop(uint dn, Guid g, uint pid)
        {
            DEVPROPKEY k; k.fmtid = g; k.pid = pid;
            byte[] buf = new byte[1024]; uint size = (uint)buf.Length, type;
            if (CM_Get_DevNode_PropertyW(dn, ref k, out type, buf, ref size, 0) != 0 || size == 0) return null;
            byte[] r = new byte[size]; Array.Copy(buf, r, size); return r;
        }
        static string Str(byte[] b) { return b == null ? null : Encoding.Unicode.GetString(b).TrimEnd('\0'); }

        static List<string> Ids(string enumerator)
        {
            List<string> list = new List<string>();
            uint len;
            if (CM_Get_Device_ID_List_SizeW(out len, enumerator, FILTER_ENUMERATOR | FILTER_PRESENT) != 0 || len < 2) return list;
            char[] buf = new char[len];
            if (CM_Get_Device_ID_ListW(enumerator, buf, len, FILTER_ENUMERATOR | FILTER_PRESENT) != 0) return list;
            foreach (string s in new string(buf).Split('\0')) if (s.Length > 0) list.Add(s);
            return list;
        }
        // Windows names one device through several nodes (the device itself, hands-free, HID, battery service...). They share the
        // device's 12-digit address, so that is how the battery found on a service node is matched to the device it belongs to.
        static readonly System.Text.RegularExpressions.Regex Mac = new System.Text.RegularExpressions.Regex("(?<![0-9A-Fa-f])[0-9A-Fa-f]{12}(?![0-9A-Fa-f])");
        static string MacOf(string id)
        {
            System.Text.RegularExpressions.MatchCollection m = Mac.Matches(id);
            return m.Count == 0 ? null : m[m.Count - 1].Value.ToUpperInvariant();
        }

        /// Every paired Bluetooth device, with its battery when Windows has one.
        public static List<Dev> Devices()
        {
            Dictionary<string, Dev> map = new Dictionary<string, Dev>();
            Dictionary<string, int> bats = new Dictionary<string, int>();
            foreach (string en in new string[] { "BTHENUM", "BTHLE", "BTHLEDEVICE" })
                foreach (string id in Ids(en))
                {
                    string mac = MacOf(id); if (mac == null) continue;
                    uint dn;
                    if (CM_Locate_DevNodeW(out dn, id, 0) != 0) continue;
                    byte[] bat = Prop(dn, BatteryGuid, 2);
                    if (bat != null && bat.Length > 0 && bat[0] <= 100)
                    {
                        int old; bats.TryGetValue(mac, out old);
                        bats[mac] = bats.ContainsKey(mac) ? Math.Max(old, (int)bat[0]) : bat[0];
                    }
                    bool isDev = id.IndexOf("\\DEV_", StringComparison.OrdinalIgnoreCase) >= 0;   // the device's own node
                    if (!isDev || map.ContainsKey(mac)) continue;
                    Dev d = new Dev(); d.Id = mac;
                    d.Name = Str(Prop(dn, NameGuid, 14)) ?? Str(Prop(dn, NameGuid, 2)) ?? mac;
                    byte[] c = Prop(dn, ConnGuid, 15);
                    d.Connected = c != null && c[0] != 0;
                    map[mac] = d;
                }
            List<Dev> res = new List<Dev>();
            foreach (KeyValuePair<string, Dev> kv in map)
            {
                Dev d = kv.Value; int v;
                if (bats.TryGetValue(kv.Key, out v)) { d.Battery = v; d.Connected = true; }
                res.Add(d);
            }
            res.Sort(delegate (Dev a, Dev b)
            {
                int ra = a.Battery >= 0 ? 0 : a.Connected ? 1 : 2, rb = b.Battery >= 0 ? 0 : b.Connected ? 1 : 2;
                return ra != rb ? ra.CompareTo(rb) : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            });
            return res;
        }
    }

    // ---------- text, in the language Windows is set to
    static class T
    {
        public static bool Th = CultureInfo.CurrentUICulture.Name.StartsWith("th", StringComparison.OrdinalIgnoreCase);
        public static string Pick(string th, string en) { return Th ? th : en; }
        public static string NotConnected { get { return Pick("ไม่ได้เชื่อมต่อ", "not connected"); } }
        public static string NoBattery { get { return Pick("เชื่อมต่ออยู่ ไม่รายงานแบต", "connected, no battery reported"); } }
        public static string Nothing { get { return Pick("ไม่พบอุปกรณ์บลูทูธ", "No Bluetooth devices found"); } }
        public static string Refresh { get { return Pick("รีเฟรชตอนนี้", "Refresh now"); } }
        public static string Startup { get { return Pick("เปิดตอนเริ่ม Windows", "Start with Windows"); } }
        public static string Quit { get { return Pick("ออก", "Quit"); } }
        public static string Low(string name, int pct) { return Pick(name + " แบตเหลือ " + pct + "%", name + " battery is at " + pct + "%"); }
    }

    // ---------- the tray icon
    class App : ApplicationContext
    {
        readonly NotifyIcon tray = new NotifyIcon();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly Dictionary<string, bool> alerted = new Dictionary<string, bool>();
        readonly int alertAt;
        List<Dev> devs = new List<Dev>();
        Icon current;

        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

        public App(int alertAt)
        {
            this.alertAt = alertAt;
            tray.ContextMenuStrip = menu;
            menu.Opening += delegate { Poll(false); BuildMenu(); };
            tray.MouseClick += delegate (object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) { Poll(false); BuildMenu(); ShowMenu(); } };
            timer.Interval = 30000; timer.Tick += delegate { Poll(true); }; timer.Start();
            tray.Visible = true;
            Poll(true);
        }

        void ShowMenu()
        {
            // the left click opens the same menu as the right click
            System.Reflection.MethodInfo mi = typeof(NotifyIcon).GetMethod("ShowContextMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            if (mi != null) mi.Invoke(tray, null);
        }

        void Poll(bool notify)
        {
            try { devs = Cm.Devices(); } catch (Exception) { devs = new List<Dev>(); }
            int lowest = -1;
            foreach (Dev d in devs)
            {
                if (d.Battery >= 0 && (lowest < 0 || d.Battery < lowest)) lowest = d.Battery;
                bool was; alerted.TryGetValue(d.Id, out was);
                if (d.Battery >= 0 && d.Battery <= alertAt)
                {
                    if (!was && notify) { tray.ShowBalloonTip(8000, "Bluetooth", T.Low(d.Name, d.Battery), ToolTipIcon.Warning); alerted[d.Id] = true; }
                }
                else if (!d.Connected || d.Battery > alertAt + 5) alerted[d.Id] = false;   // charged, or gone: arm the next warning
            }
            SetIcon(lowest);
            tray.Text = Tip();
        }

        string Tip()
        {
            List<string> parts = new List<string>();
            foreach (Dev d in devs) if (d.Battery >= 0) parts.Add(d.Name + " " + d.Battery + "%");
            string s = parts.Count == 0 ? T.Pick("ไม่มีอุปกรณ์ที่รายงานแบต", "No device reports a battery") : string.Join(" · ", parts.ToArray());
            return s.Length > 63 ? s.Substring(0, 62) + "…" : s;
        }

        void BuildMenu()
        {
            menu.Items.Clear();
            if (devs.Count == 0) menu.Items.Add(new ToolStripMenuItem(T.Nothing) { Enabled = false });
            foreach (Dev d in devs)
            {
                string right = d.Battery >= 0 ? d.Battery + "%" : d.Connected ? T.NoBattery : T.NotConnected;
                menu.Items.Add(new ToolStripMenuItem(d.Name + "   " + right) { Enabled = false });
            }
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(T.Refresh, null, delegate { Poll(false); });
            ToolStripMenuItem st = new ToolStripMenuItem(T.Startup) { Checked = StartupOn(), CheckOnClick = false };
            st.Click += delegate { SetStartup(!StartupOn()); };
            menu.Items.Add(st);
            menu.Items.Add(T.Quit, null, delegate { tray.Visible = false; ExitThread(); });
        }

        // ---------- start with Windows: one value in the user's own Run key, only when the user ticks it
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "BtBatteryTray";
        static bool StartupOn() { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) return k != null && k.GetValue(RunName) != null; }
        static void SetStartup(bool on)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue(RunName, "\"" + Application.ExecutablePath + "\""); else k.DeleteValue(RunName, false);
            }
        }

        // ---------- the icon: the lowest battery as a number on a coloured tile
        void SetIcon(int pct)
        {
            Icon next = Render(pct);
            tray.Icon = next;
            if (current != null) { DestroyIcon(current.Handle); current.Dispose(); }
            current = next;
        }

        public static Bitmap Tile(int pct, int size)
        {
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                Color bg = pct < 0 ? Color.FromArgb(94, 101, 112) : pct <= 20 ? Color.FromArgb(185, 28, 28) : pct <= 40 ? Color.FromArgb(180, 83, 9) : Color.FromArgb(21, 128, 61);
                using (GraphicsPath p = Round(new RectangleF(0, 0, size, size), size * 0.22f))
                using (SolidBrush b = new SolidBrush(bg)) g.FillPath(b, p);
                string t = pct < 0 ? "–" : pct >= 100 ? "100" : pct.ToString();
                float fs = pct >= 100 ? size * 0.42f : size * 0.62f;
                using (Font f = new Font("Segoe UI", fs, FontStyle.Bold, GraphicsUnit.Pixel))
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(t, f, Brushes.White, new RectangleF(0, size * 0.02f, size, size), sf);
            }
            return bmp;
        }
        static GraphicsPath Round(RectangleF r, float rad)
        {
            GraphicsPath p = new GraphicsPath(); float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }
        static Icon Render(int pct)
        {
            using (Bitmap b = Tile(pct, 32)) return Icon.FromHandle(b.GetHicon());
        }
    }

    static class Program
    {
        [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);

        [STAThread]
        static int Main(string[] args)
        {
            // --list            print the devices and their batteries, then exit (for checking, no tray)
            // --icon N file.png write the tray tile for N percent to a PNG (N = -1 for "no reading")
            // --alert N         warn when a battery falls to N percent (default 40)
            if (args.Length > 0 && args[0] == "--list")
            {
                AttachConsole(-1);
                List<Dev> l = Cm.Devices();
                if (l.Count == 0) Console.WriteLine("(no Bluetooth devices)");
                foreach (Dev d in l)
                    Console.WriteLine("{0,-34} {1}", d.Name, d.Battery >= 0 ? d.Battery + "%" : d.Connected ? "connected, no battery reported" : "not connected");
                return 0;
            }
            if (args.Length > 2 && args[0] == "--icon")
            {
                using (Bitmap b = App.Tile(int.Parse(args[1]), 128)) b.Save(args[2], ImageFormat.Png);
                return 0;
            }
            int alert = 40;
            for (int i = 0; i + 1 < args.Length; i++) if (args[i] == "--alert") int.TryParse(args[i + 1], out alert);

            bool first;
            using (Mutex m = new Mutex(true, @"Local\BtBatteryTray", out first))
            {
                if (!first) return 0;                         // already running
                Application.EnableVisualStyles();
                Application.Run(new App(alert));
            }
            return 0;
        }
    }
}
