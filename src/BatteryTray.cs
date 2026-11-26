// Bluetooth battery in the Windows tray. Reads the battery level Windows already stores for each paired
// Bluetooth device (the same number Settings > Bluetooth & devices shows). Nothing is sent anywhere.
// Builds with the C# compiler that ships with Windows (.NET Framework 4, C# 5): see build.cmd.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace BtBatteryTray
{
    enum Kind { Headphones, Earbuds, Speaker, Mouse, Keyboard, Other }

    // ---------- what Windows knows about a device
    class Dev
    {
        public string Id, Name;
        public bool Connected, Usb;
        public int Battery = -1;          // 0..100, -1 = this device does not report one
        public Kind Kind = Kind.Other;
    }

    static class Cm
    {
        [StructLayout(LayoutKind.Sequential)]
        struct DEVPROPKEY { public Guid fmtid; public uint pid; }
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_List_SizeW(out uint len, string filter, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_ID_ListW(string filter, char[] buffer, uint len, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Locate_DevNodeW(out uint dn, string id, uint flags);
        [DllImport("cfgmgr32.dll")] static extern int CM_Get_Parent(out uint parent, uint dn, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_Device_IDW(uint dn, char[] buffer, uint len, uint flags);
        [DllImport("cfgmgr32.dll", CharSet = CharSet.Unicode)] static extern int CM_Get_DevNode_PropertyW(uint dn, ref DEVPROPKEY key, out uint type, byte[] buf, ref uint size, uint flags);

        const uint FILTER_ENUMERATOR = 0x1, FILTER_PRESENT = 0x100;
        static readonly Guid BatteryGuid = new Guid("104EA319-6EE2-4701-BD47-8DDBF425BBE5");   // DEVPKEY_Bluetooth_Battery (pid 2)
        static readonly Guid NameGuid = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0");      // FriendlyName (14), DeviceDesc (2), Class (9)
        static readonly Guid ConnGuid = new Guid("83DA6326-97A6-4088-9453-A1923F573B29");      // DEVPKEY_Bluetooth_IsConnected (pid 15)
        static readonly Guid BtGuid = new Guid("2BD67D8B-8BEB-48D5-87E0-6CDA3428040A");        // Bluetooth: class of device (pid 4)
        static readonly Guid ContainerGuid = new Guid("8C7ED206-3F8A-4827-B3AB-AE9E1FAEFC6C"); // DEVPKEY_Device_ContainerId (pid 2)

        static byte[] Prop(uint dn, Guid g, uint pid)
        {
            DEVPROPKEY k; k.fmtid = g; k.pid = pid;
            byte[] buf = new byte[1024]; uint size = (uint)buf.Length, type;
            if (CM_Get_DevNode_PropertyW(dn, ref k, out type, buf, ref size, 0) != 0 || size == 0) return null;
            byte[] r = new byte[size]; Array.Copy(buf, r, size); return r;
        }
        static string Str(byte[] b) { return b == null ? null : Encoding.Unicode.GetString(b).TrimEnd('\0'); }

        static string ParentId(uint dn)
        {
            uint p; char[] buf = new char[400];
            if (CM_Get_Parent(out p, dn, 0) != 0 || CM_Get_Device_IDW(p, buf, (uint)buf.Length, 0) != 0) return "";
            return new string(buf).TrimEnd('\0');
        }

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
        static readonly Regex Mac = new Regex("(?<![0-9A-Fa-f])[0-9A-Fa-f]{12}(?![0-9A-Fa-f])");
        static string MacOf(string id)
        {
            MatchCollection m = Mac.Matches(id);
            return m.Count == 0 ? null : m[m.Count - 1].Value.ToUpperInvariant();
        }

        // Bluetooth "class of device": bits 8-12 are the major class, bits 2-7 the minor class.
        static Kind KindOf(uint cod, string name)
        {
            uint major = (cod >> 8) & 0x1F, minor = (cod >> 2) & 0x3F;
            string n = (name ?? "").ToLowerInvariant();
            bool buds = n.Contains("tws") || n.Contains("bud") || n.Contains("pod") || n.Contains("earphone") || n.Contains("earbud");
            if (major == 4)                                    // audio / video
            {
                if (minor == 5 || minor == 7 || minor == 8 || minor == 0xC) return Kind.Speaker;   // loudspeaker, portable audio, car audio, hi-fi
                return buds ? Kind.Earbuds : Kind.Headphones;                                      // headset, hands-free, headphones
            }
            if (major == 5)                                    // peripheral
            {
                if ((cod & 0x80) != 0) return Kind.Mouse;
                if ((cod & 0x40) != 0) return Kind.Keyboard;
            }
            if (n.Contains("mouse")) return Kind.Mouse;
            return buds ? Kind.Earbuds : Kind.Other;
        }

        /// Every paired Bluetooth device, with its battery when Windows has one, plus the USB mice it can see.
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
                    byte[] cod = Prop(dn, BtGuid, 4);
                    d.Kind = KindOf(cod != null && cod.Length >= 4 ? BitConverter.ToUInt32(cod, 0) : 0, d.Name);
                    map[mac] = d;
                }
            List<Dev> res = new List<Dev>();
            foreach (KeyValuePair<string, Dev> kv in map)
            {
                Dev d = kv.Value; int v;
                if (bats.TryGetValue(kv.Key, out v)) { d.Battery = v; d.Connected = true; }
                res.Add(d);
            }
            // mice on a vendor's USB dongle: Windows can see them but not their battery
            HashSet<string> seen = new HashSet<string>();
            foreach (string id in Ids("HID"))
            {
                uint dn;
                if (CM_Locate_DevNodeW(out dn, id, 0) != 0) continue;
                if (Str(Prop(dn, NameGuid, 9)) != "Mouse") continue;
                if (!ParentId(dn).StartsWith("USB\\", StringComparison.OrdinalIgnoreCase)) continue;   // a laptop touchpad is not a mouse you carry
                string mac = MacOf(id);
                if (id.IndexOf("BTH", StringComparison.OrdinalIgnoreCase) >= 0 || (mac != null && map.ContainsKey(mac))) continue;   // a Bluetooth mouse is already listed
                byte[] cid = Prop(dn, ContainerGuid, 2);
                string key = cid != null && cid.Length == 16 ? new Guid(cid).ToString() : id;
                if (!seen.Add(key)) continue;
                Dev m = new Dev(); m.Id = "mouse-" + key; m.Name = T.Mouse; m.Kind = Kind.Mouse; m.Connected = true; m.Usb = true;
                res.Add(m);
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
        public static string Font { get { return Th ? "Leelawadee UI" : "Segoe UI"; } }
        public static string Title { get { return Pick("แบตเตอรี่อุปกรณ์", "Device batteries"); } }
        public static string Connected { get { return Pick("เชื่อมต่ออยู่", "Connected"); } }
        public static string LowBattery { get { return Pick("แบตต่ำ", "Low battery"); } }
        public static string NotConnected { get { return Pick("ไม่ได้เชื่อมต่อ", "Not connected"); } }
        public static string NoBattery { get { return Pick("เชื่อมต่ออยู่ · ไม่รายงานแบต", "Connected · no battery reported"); } }
        public static string UsbMouse { get { return Pick("ตัวรับ USB · อ่านแบตไม่ได้", "USB receiver · battery can't be read"); } }
        public static string Mouse { get { return Pick("เมาส์", "Mouse"); } }
        public static string Nothing { get { return Pick("ไม่พบอุปกรณ์บลูทูธ", "No Bluetooth devices found"); } }
        public static string Refresh { get { return Pick("รีเฟรชตอนนี้", "Refresh now"); } }
        public static string Startup { get { return Pick("เปิดตอนเริ่ม Windows", "Start with Windows"); } }
        public static string Quit { get { return Pick("ออก", "Quit"); } }
        public static string Low(string name, int pct) { return Pick(name + " แบตเหลือ " + pct + "%", name + " battery is at " + pct + "%"); }
    }

    // ---------- drawings of the devices (vector, drawn in code: no image files)
    static class Art
    {
        static Color A(Color c, float a) { return Color.FromArgb((int)(c.A * a), c.R, c.G, c.B); }
        static GraphicsPath Round(RectangleF r, float rad)
        {
            GraphicsPath p = new GraphicsPath(); float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }
        static void Fill(Graphics g, GraphicsPath p, RectangleF r, Color top, Color bottom, float a)
        {
            using (LinearGradientBrush b = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2), A(top, a), A(bottom, a), 90f)) g.FillPath(b, p);
        }

        public static void Draw(Graphics g, Kind k, Rectangle box, float a)
        {
            SmoothingMode old = g.SmoothingMode; g.SmoothingMode = SmoothingMode.AntiAlias;
            RectangleF b = box;
            switch (k)
            {
                case Kind.Headphones: Headphones(g, b, a); break;
                case Kind.Earbuds: Earbuds(g, b, a); break;
                case Kind.Speaker: Speaker(g, b, a); break;
                case Kind.Mouse: Mouse(g, b, a); break;
                case Kind.Keyboard: Keyboard(g, b, a); break;
                default: Other(g, b, a); break;
            }
            g.SmoothingMode = old;
        }

        static readonly Color Dark = Color.FromArgb(58, 64, 76), Darker = Color.FromArgb(30, 34, 42), Light = Color.FromArgb(214, 219, 227), Accent = Color.FromArgb(132, 204, 22);

        static void Headphones(Graphics g, RectangleF b, float a)
        {
            float w = b.Width, h = b.Height;
            // headband: a thick arc over the top, lit from above
            RectangleF band = new RectangleF(b.X + w * 0.17f, b.Y + h * 0.07f, w * 0.66f, h * 0.72f);
            using (Pen p = new Pen(A(Dark, a), w * 0.1f)) { p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; g.DrawArc(p, band, 180, 180); }
            using (Pen p = new Pen(A(Color.FromArgb(120, 128, 142), a), w * 0.022f)) { p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; g.DrawArc(p, new RectangleF(band.X + w * 0.015f, band.Y + w * 0.012f, band.Width - w * 0.03f, band.Height), 196, 148); }
            // ear cups
            for (int side = 0; side < 2; side++)
            {
                float x = side == 0 ? b.X + w * 0.07f : b.X + w * 0.67f;
                RectangleF cup = new RectangleF(x, b.Y + h * 0.44f, w * 0.26f, h * 0.45f);
                using (GraphicsPath p = Round(cup, w * 0.1f)) { Fill(g, p, cup, Color.FromArgb(78, 86, 100), Darker, a); using (Pen pen = new Pen(A(Darker, a), 1f)) g.DrawPath(pen, p); }
                RectangleF pad = side == 0 ? new RectangleF(cup.Right - w * 0.07f, cup.Y + h * 0.05f, w * 0.1f, cup.Height - h * 0.1f) : new RectangleF(cup.X - w * 0.03f, cup.Y + h * 0.05f, w * 0.1f, cup.Height - h * 0.1f);
                using (GraphicsPath p = Round(pad, w * 0.04f)) using (SolidBrush br = new SolidBrush(A(Light, a))) g.FillPath(br, p);
                using (SolidBrush br = new SolidBrush(A(Accent, a))) g.FillEllipse(br, cup.X + cup.Width * 0.3f, cup.Y + cup.Height * 0.36f, cup.Width * 0.3f, cup.Width * 0.3f);
            }
        }

        static void Earbuds(Graphics g, RectangleF b, float a)
        {
            float w = b.Width, h = b.Height;
            for (int side = 0; side < 2; side++)
            {
                float dir = side == 0 ? 1 : -1;
                float cx = b.X + w * (side == 0 ? 0.32f : 0.68f);
                GraphicsState st = g.Save();
                g.TranslateTransform(cx, b.Y + h * 0.5f); g.RotateTransform(dir * 14f); g.TranslateTransform(-cx, -(b.Y + h * 0.5f));
                RectangleF stem = new RectangleF(cx - w * 0.055f + dir * w * 0.06f, b.Y + h * 0.42f, w * 0.11f, h * 0.46f);
                using (GraphicsPath p = Round(stem, w * 0.05f)) Fill(g, p, stem, Color.FromArgb(235, 238, 243), Color.FromArgb(170, 177, 189), a);
                RectangleF head = new RectangleF(cx - w * 0.17f, b.Y + h * 0.13f, w * 0.34f, h * 0.4f);
                using (GraphicsPath p = new GraphicsPath()) { p.AddEllipse(head); Fill(g, p, head, Color.FromArgb(250, 251, 253), Color.FromArgb(178, 185, 197), a); using (Pen pen = new Pen(A(Color.FromArgb(150, 158, 172), a), 1f)) g.DrawPath(pen, p); }
                using (SolidBrush br = new SolidBrush(A(Accent, a))) g.FillEllipse(br, cx - w * 0.04f, b.Y + h * 0.27f, w * 0.08f, w * 0.08f);
                g.Restore(st);
            }
        }

        static void Speaker(Graphics g, RectangleF b, float a)
        {
            float w = b.Width, h = b.Height;
            RectangleF body = new RectangleF(b.X + w * 0.06f, b.Y + h * 0.26f, w * 0.88f, h * 0.6f);
            using (GraphicsPath p = Round(body, w * 0.14f)) { Fill(g, p, body, Color.FromArgb(78, 86, 100), Darker, a); using (Pen pen = new Pen(A(Darker, a), 1f)) g.DrawPath(pen, p); }
            // grille: a field of small dots
            using (SolidBrush br = new SolidBrush(A(Color.FromArgb(150, 158, 172), a)))
                for (int ix = 0; ix < 7; ix++)
                    for (int iy = 0; iy < 3; iy++)
                        g.FillEllipse(br, body.X + w * 0.12f + ix * w * 0.105f, body.Y + h * 0.13f + iy * h * 0.12f, w * 0.045f, w * 0.045f);
            using (SolidBrush br = new SolidBrush(A(Accent, a))) g.FillEllipse(br, body.X + body.Width * 0.46f, body.Bottom - h * 0.12f, w * 0.07f, w * 0.07f);
            // carry loop
            using (Pen p = new Pen(A(Dark, a), w * 0.05f)) { p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; g.DrawArc(p, new RectangleF(b.X + w * 0.3f, b.Y + h * 0.1f, w * 0.4f, h * 0.3f), 180, 180); }
        }

        static void Mouse(Graphics g, RectangleF b, float a)
        {
            float w = b.Width, h = b.Height;
            RectangleF body = new RectangleF(b.X + w * 0.26f, b.Y + h * 0.05f, w * 0.48f, h * 0.9f);
            using (GraphicsPath p = new GraphicsPath())
            {
                float r = body.Width / 2f, rb = body.Width * 0.42f;
                p.AddArc(body.X, body.Y, r * 2, r * 2, 180, 90); p.AddArc(body.Right - r * 2, body.Y, r * 2, r * 2, 270, 90);
                p.AddArc(body.Right - rb * 2, body.Bottom - rb * 2, rb * 2, rb * 2, 0, 90); p.AddArc(body.X, body.Bottom - rb * 2, rb * 2, rb * 2, 90, 90);
                p.CloseFigure();
                using (LinearGradientBrush br = new LinearGradientBrush(body, A(Color.FromArgb(92, 100, 116), a), A(Darker, a), LinearGradientMode.ForwardDiagonal)) g.FillPath(br, p);
                using (Pen pen = new Pen(A(Darker, a), 1f)) g.DrawPath(pen, p);
            }
            Color seam = A(Color.FromArgb(18, 20, 26), a);
            using (Pen pen = new Pen(seam, 1.4f)) { g.DrawLine(pen, body.X + body.Width / 2f, body.Y + 1, body.X + body.Width / 2f, body.Y + h * 0.4f); g.DrawArc(pen, body.X + 1, body.Y + h * 0.2f, body.Width - 2, h * 0.3f, 0, 180); }
            RectangleF wheel = new RectangleF(body.X + body.Width * 0.43f, body.Y + h * 0.13f, body.Width * 0.14f, h * 0.2f);
            using (GraphicsPath p = Round(wheel, wheel.Width / 2f)) { using (SolidBrush br = new SolidBrush(A(Accent, a))) g.FillPath(br, p); using (Pen pen = new Pen(A(Darker, a), 1f)) g.DrawPath(pen, p); }
            using (Pen pen = new Pen(A(Color.FromArgb(150, 158, 172), a), 1f)) g.DrawArc(pen, body.X + body.Width * 0.12f, body.Y + body.Height * 0.06f, body.Width * 0.76f, body.Height * 0.5f, 200, 60);
        }

        static void Keyboard(Graphics g, RectangleF b, float a)
        {
            float w = b.Width, h = b.Height;
            RectangleF body = new RectangleF(b.X + w * 0.04f, b.Y + h * 0.28f, w * 0.92f, h * 0.46f);
            using (GraphicsPath p = Round(body, w * 0.06f)) { Fill(g, p, body, Color.FromArgb(78, 86, 100), Darker, a); }
            using (SolidBrush br = new SolidBrush(A(Light, a)))
                for (int iy = 0; iy < 3; iy++)
                    for (int ix = 0; ix < 8; ix++)
                        if (iy < 2 || (ix > 1 && ix < 6)) g.FillRectangle(br, body.X + w * 0.07f + ix * w * 0.105f, body.Y + h * 0.06f + iy * h * 0.12f, w * 0.08f, h * 0.08f);
        }

        static void Other(Graphics g, RectangleF b, float a)
        {
            RectangleF c = new RectangleF(b.X + b.Width * 0.12f, b.Y + b.Height * 0.12f, b.Width * 0.76f, b.Height * 0.76f);
            using (GraphicsPath p = new GraphicsPath()) { p.AddEllipse(c); Fill(g, p, c, Color.FromArgb(78, 86, 100), Darker, a); }
            using (Pen pen = new Pen(A(Color.White, a), b.Width * 0.05f))
            {
                pen.LineJoin = LineJoin.Round; pen.StartCap = LineCap.Round; pen.EndCap = LineCap.Round;
                float x = b.X + b.Width * 0.5f, y = b.Y + b.Height * 0.5f, s = b.Width * 0.17f;
                g.DrawLines(pen, new PointF[] { new PointF(x - s, y - s * 0.9f), new PointF(x + s, y + s * 0.9f), new PointF(x, y + s * 1.7f), new PointF(x, y - s * 1.7f), new PointF(x + s, y - s * 0.9f), new PointF(x - s, y + s * 0.9f) });
            }
        }
    }

    // ---------- the popup that opens from the tray icon
    class Popup : Form
    {
        const int Wd = 360, Pad = 12, CardH = 84, Gap = 8, HeadH = 44;
        List<Dev> devs = new List<Dev>();
        int alertAt = 40;
        readonly bool dark;
        readonly float sc;
        public long HiddenAt;

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int val, int size);

        int S(int v) { return (int)Math.Round(v * sc); }

        public Popup()
        {
            using (Graphics g = Graphics.FromHwnd(IntPtr.Zero)) sc = g.DpiX / 96f;
            object light = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1);
            dark = light is int && (int)light == 0;
            FormBorderStyle = FormBorderStyle.None; ShowInTaskbar = false; TopMost = true; StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true; KeyPreview = true;
            BackColor = dark ? Color.FromArgb(32, 32, 32) : Color.FromArgb(243, 243, 243);
            Deactivate += delegate { if (Visible) { HiddenAt = Environment.TickCount; Hide(); } };
            KeyDown += delegate (object s, KeyEventArgs e) { if (e.KeyCode == Keys.Escape) Hide(); };
            ClientSize = new Size(S(Wd), S(HeadH + 60));
        }

        protected override CreateParams CreateParams
        {
            get { CreateParams cp = base.CreateParams; cp.ClassStyle |= 0x20000; cp.ExStyle |= 0x80; return cp; }   // drop shadow, no Alt-Tab entry
        }
        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int round = 2; DwmSetWindowAttribute(Handle, 33, ref round, 4);   // rounded corners on Windows 11 (ignored on older)
        }

        public void SetDevices(List<Dev> list, int alert)
        {
            devs = list; alertAt = alert;
            int n = Math.Max(1, devs.Count);
            ClientSize = new Size(S(Wd), S(HeadH + n * (CardH + Gap) + Pad - Gap + 4));
            Invalidate();
        }

        public void ShowNearTray()
        {
            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - S(12), wa.Bottom - Height - S(12));
            Show(); Activate();
        }

        static Color Level(int pct) { return pct <= 20 ? Color.FromArgb(220, 38, 38) : pct <= 40 ? Color.FromArgb(217, 119, 6) : Color.FromArgb(22, 163, 74); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            Color fg = dark ? Color.White : Color.FromArgb(26, 26, 26), muted = dark ? Color.FromArgb(166, 166, 166) : Color.FromArgb(96, 96, 96);
            Color card = dark ? Color.FromArgb(43, 43, 43) : Color.White, line = dark ? Color.FromArgb(62, 62, 62) : Color.FromArgb(226, 226, 226), track = dark ? Color.FromArgb(70, 70, 70) : Color.FromArgb(222, 222, 222);
            TextFormatFlags tf = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;
            using (Font head = new Font(T.Font, 11.5f, FontStyle.Bold), name = new Font(T.Font, 10.5f, FontStyle.Bold), small = new Font(T.Font, 9f), big = new Font(T.Font, 16f, FontStyle.Bold))
            {
                TextRenderer.DrawText(g, T.Title, head, new Rectangle(S(Pad + 4), S(8), S(Wd - 2 * Pad), S(30)), fg, tf);
                int y = S(HeadH);
                if (devs.Count == 0) TextRenderer.DrawText(g, T.Nothing, small, new Rectangle(S(Pad + 4), y, S(Wd - 2 * Pad), S(40)), muted, tf);
                foreach (Dev d in devs)
                {
                    Rectangle r = new Rectangle(S(Pad), y, ClientSize.Width - S(2 * Pad), S(CardH));
                    using (GraphicsPath p = RoundPath(r, S(10))) { using (SolidBrush b = new SolidBrush(card)) g.FillPath(b, p); using (Pen pen = new Pen(line, 1f)) g.DrawPath(pen, p); }
                    bool live = d.Connected || d.Battery >= 0;
                    Art.Draw(g, d.Kind, new Rectangle(r.X + S(12), r.Y + S(12), S(60), S(60)), live ? 1f : 0.4f);
                    int tx = r.X + S(84), tw = r.Width - S(84) - S(76);
                    TextRenderer.DrawText(g, d.Name, name, new Rectangle(tx, r.Y + S(10), tw, S(24)), live ? fg : muted, tf);
                    string status = d.Battery >= 0 ? (d.Battery <= alertAt ? T.LowBattery : T.Connected) : d.Usb ? T.UsbMouse : d.Connected ? T.NoBattery : T.NotConnected;
                    TextRenderer.DrawText(g, status, small, new Rectangle(tx, r.Y + S(34), r.Width - S(84) - S(12), S(20)), d.Battery >= 0 && d.Battery <= alertAt ? Level(d.Battery) : muted, tf);
                    if (d.Battery >= 0)
                    {
                        TextRenderer.DrawText(g, d.Battery + "%", big, new Rectangle(r.Right - S(80), r.Y + S(6), S(68), S(30)), fg, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                        Rectangle bar = new Rectangle(tx, r.Bottom - S(22), r.Width - S(84) - S(16), S(8));
                        using (GraphicsPath p = RoundPath(bar, S(4))) using (SolidBrush b = new SolidBrush(track)) g.FillPath(b, p);
                        int fw = Math.Max(S(8), bar.Width * d.Battery / 100);
                        using (GraphicsPath p = RoundPath(new Rectangle(bar.X, bar.Y, fw, bar.Height), S(4))) using (SolidBrush b = new SolidBrush(Level(d.Battery))) g.FillPath(b, p);
                    }
                    y += S(CardH + Gap);
                }
            }
        }

        static GraphicsPath RoundPath(Rectangle r, int rad)
        {
            GraphicsPath p = new GraphicsPath(); int d = Math.Max(1, Math.Min(rad * 2, Math.Min(r.Width, r.Height)));
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }

        public Bitmap Snapshot()
        {
            IntPtr h = Handle;
            Bitmap bmp = new Bitmap(Width, Height);
            DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
            return bmp;
        }
    }

    // ---------- the tray icon
    class App : ApplicationContext
    {
        readonly NotifyIcon tray = new NotifyIcon();
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
        readonly ContextMenuStrip menu = new ContextMenuStrip();
        readonly Dictionary<string, bool> alerted = new Dictionary<string, bool>();
        readonly Popup popup = new Popup();
        readonly int alertAt;
        List<Dev> devs = new List<Dev>();
        Icon current;

        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);

        public App(int alertAt)
        {
            this.alertAt = alertAt;
            tray.ContextMenuStrip = menu;
            menu.Opening += delegate { Poll(false); BuildMenu(); };
            tray.MouseClick += delegate (object s, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                if (popup.Visible) { popup.Hide(); return; }
                if (Environment.TickCount - popup.HiddenAt < 300) return;     // the click that just closed it
                Poll(false); popup.SetDevices(devs, alertAt); popup.ShowNearTray();
            };
            timer.Interval = 30000; timer.Tick += delegate { Poll(true); }; timer.Start();
            tray.Visible = true;
            Poll(true);
            // Windows 11 tucks a new tray icon behind the ^ arrow. Put this one next to the clock, once. If you hide it again, it stays hidden.
            System.Windows.Forms.Timer once = new System.Windows.Forms.Timer(); once.Interval = 1500;
            once.Tick += delegate { once.Stop(); once.Dispose(); PromoteIcon(); }; once.Start();
        }

        static void PromoteIcon()
        {
            try
            {
                using (RegistryKey root = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings"))
                {
                    if (root == null) return;                              // Windows 10 has no such list
                    foreach (string name in root.GetSubKeyNames())
                        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Control Panel\NotifyIconSettings\" + name, true))
                        {
                            string path = k == null ? null : k.GetValue("ExecutablePath") as string;
                            if (path != null && string.Equals(path, Application.ExecutablePath, StringComparison.OrdinalIgnoreCase) && k.GetValue("IsPromoted") == null)
                                k.SetValue("IsPromoted", 1, RegistryValueKind.DWord);
                        }
                }
            }
            catch (Exception) { }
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
            if (popup.Visible) popup.SetDevices(devs, alertAt);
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
            menu.Items.Add(T.Refresh, null, delegate { Poll(false); });
            ToolStripMenuItem st = new ToolStripMenuItem(T.Startup) { Checked = StartupOn() };
            st.Click += delegate { SetStartup(!StartupOn()); };
            menu.Items.Add(st);
            menu.Items.Add(T.Quit, null, delegate { tray.Visible = false; popup.Dispose(); ExitThread(); });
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
                g.SmoothingMode = SmoothingMode.AntiAlias; g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                Color bg = pct < 0 ? Color.FromArgb(94, 101, 112) : pct <= 20 ? Color.FromArgb(185, 28, 28) : pct <= 40 ? Color.FromArgb(180, 83, 9) : Color.FromArgb(21, 128, 61);
                using (GraphicsPath p = Rounded(new RectangleF(0, 0, size, size), size * 0.22f))
                using (SolidBrush b = new SolidBrush(bg)) g.FillPath(b, p);
                string t = pct < 0 ? "–" : pct >= 100 ? "100" : pct.ToString();
                float fs = pct >= 100 ? size * 0.46f : size * 0.64f;
                using (Font f = new Font("Segoe UI", fs, FontStyle.Bold, GraphicsUnit.Pixel))
                using (StringFormat sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(t, f, Brushes.White, new RectangleF(0, size * 0.02f, size, size), sf);
            }
            return bmp;
        }
        static GraphicsPath Rounded(RectangleF r, float rad)
        {
            GraphicsPath p = new GraphicsPath(); float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }
        static Icon Render(int pct)
        {
            int size = Math.Max(16, SystemInformation.SmallIconSize.Width);   // exact size for this screen's scaling, so it stays sharp
            using (Bitmap b = Tile(pct, size)) return Icon.FromHandle(b.GetHicon());
        }
    }

    static class Program
    {
        [DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);
        [DllImport("user32.dll")] static extern bool SetProcessDPIAware();

        [STAThread]
        static int Main(string[] args)
        {
            // --list               print the devices and their batteries, then exit (for checking, no tray)
            // --icon N file.png    write the tray tile for N percent to a PNG (N = -1 for "no reading")
            // --popup file.png     write the popup, as it would open now, to a PNG; add --demo for sample devices
            // --alert N            warn when a battery falls to N percent (default 40)
            SetProcessDPIAware();
            int li = Array.IndexOf(args, "--lang"); if (li >= 0 && li + 1 < args.Length) T.Th = args[li + 1] == "th";   // force a language, for screenshots
            if (args.Length > 0 && args[0] == "--list")
            {
                AttachConsole(-1);
                List<Dev> l = Cm.Devices();
                if (l.Count == 0) Console.WriteLine("(no devices)");
                foreach (Dev d in l)
                    Console.WriteLine("{0,-30} {1,-11} {2}", d.Name, d.Kind, d.Battery >= 0 ? d.Battery + "%" : d.Usb ? "USB receiver, battery not readable" : d.Connected ? "connected, no battery reported" : "not connected");
                return 0;
            }
            if (args.Length > 2 && args[0] == "--icon")
            {
                using (Bitmap b = App.Tile(int.Parse(args[1]), 128)) b.Save(args[2], ImageFormat.Png);
                return 0;
            }
            if (args.Length > 1 && args[0] == "--popup")
            {
                Application.EnableVisualStyles();
                List<Dev> list = Array.IndexOf(args, "--demo") >= 0 ? Demo() : Cm.Devices();
                using (Popup p = new Popup()) { p.SetDevices(list, 40); using (Bitmap b = p.Snapshot()) b.Save(args[1], ImageFormat.Png); }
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

        static List<Dev> Demo()
        {
            List<Dev> l = new List<Dev>();
            l.Add(new Dev { Id = "1", Name = "Sleep headphones", Kind = Kind.Headphones, Connected = true, Battery = 100 });
            l.Add(new Dev { Id = "2", Name = "TWS earbuds", Kind = Kind.Earbuds, Connected = true, Battery = 35 });
            l.Add(new Dev { Id = "3", Name = "Portable speaker", Kind = Kind.Speaker, Connected = false });
            l.Add(new Dev { Id = "4", Name = T.Mouse, Kind = Kind.Mouse, Connected = true, Usb = true });
            return l;
        }
    }
}
