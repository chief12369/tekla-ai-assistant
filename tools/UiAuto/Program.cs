using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Forms;

namespace UiAuto
{
    internal static class Program
    {
        [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
        [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
        [DllImport("user32.dll")] private static extern bool SetCursorPos(int X, int Y);
        [DllImport("user32.dll")] private static extern void mouse_event(uint dwFlags, uint dx, uint dy, uint dwData, UIntPtr dwExtraInfo);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);
        [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }

        private static void Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;
            try
            {
                if (args.Length == 0) { Console.WriteLine("usage: list | tree <pid> | click <pid> <nameSubstr> | clickxy <pid> <x> <y> | keys <pid> <text> | shot <path>"); return; }
                var cmd = args[0].ToLowerInvariant();
                switch (cmd)
                {
                    case "list": ListWindows(); break;
                    case "tree": Tree(int.Parse(args[1]), args.Length > 2 && args[2] == "all"); break;
                    case "click": Click(int.Parse(args[1]), args[2]); break;
                    case "clickxy": ClickXy(int.Parse(args[1]), int.Parse(args[2]), int.Parse(args[3])); break;
                    case "keys": Keys(int.Parse(args[1]), args[2]); break;
                    case "shot": Shot(args[1]); break;
                    case "focus": Focus(int.Parse(args[1])); break;
                    case "vals": Vals(int.Parse(args[1])); break;
                    case "top": Top(int.Parse(args[1]), args.Length > 2 && args[2] == "normal"); break;
                    case "invoke": Invoke(int.Parse(args[1]), args[2]); break;
                    case "capture": Capture(int.Parse(args[1]), args[2], args.Length > 3 ? args[3] : ""); break;
                }
            }
            catch (Exception ex) { Console.WriteLine("ERR " + ex); }
        }

        private static void Vals(int pid)
        {
            var cond = new PropertyCondition(AutomationElement.ProcessIdProperty, pid);
            var wins = AutomationElement.RootElement.FindAll(TreeScope.Children, cond);
            foreach (AutomationElement w in wins)
            {
                var all = w.FindAll(TreeScope.Descendants, Condition.TrueCondition);
                foreach (AutomationElement e in all)
                {
                    try
                    {
                        var id = e.Current.AutomationId;
                        if (string.IsNullOrEmpty(id)) continue;
                        object vp;
                        if (e.TryGetCurrentPattern(ValuePattern.Pattern, out vp))
                        {
                            Console.WriteLine(id + " = [" + ((ValuePattern)vp).Current.Value + "]");
                        }
                    }
                    catch { }
                }
            }
        }

        [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

        private static IntPtr FindWindowHandle(int pid, string nameSubstr)
        {
            try
            {
                var p = System.Diagnostics.Process.GetProcessById(pid);
                if (string.IsNullOrEmpty(nameSubstr)) return p.MainWindowHandle;
                var cond = new PropertyCondition(AutomationElement.ProcessIdProperty, pid);
                var wins = AutomationElement.RootElement.FindAll(TreeScope.Children, cond);
                foreach (AutomationElement w in wins)
                {
                    var all = w.FindAll(TreeScope.Descendants, Condition.TrueCondition);
                    foreach (AutomationElement e in all)
                    {
                        try
                        {
                            if (e.Current.ControlType != ControlType.Window) continue;
                            var n = e.Current.Name ?? "";
                            if (n.IndexOf(nameSubstr, StringComparison.OrdinalIgnoreCase) >= 0 && e.Current.NativeWindowHandle != 0)
                                return new IntPtr(e.Current.NativeWindowHandle);
                        }
                        catch { }
                    }
                }
                return p.MainWindowHandle;
            }
            catch { return IntPtr.Zero; }
        }

        private static void Invoke(int pid, string nameSubstr)
        {
            var cond = new PropertyCondition(AutomationElement.ProcessIdProperty, pid);
            var wins = AutomationElement.RootElement.FindAll(TreeScope.Children, cond);
            foreach (AutomationElement w in wins)
            {
                var all = w.FindAll(TreeScope.Descendants, Condition.TrueCondition);
                foreach (AutomationElement e in all)
                {
                    try
                    {
                        var n = e.Current.Name ?? "";
                        if (n.IndexOf(nameSubstr, StringComparison.OrdinalIgnoreCase) < 0) continue;
                        object ip;
                        if (e.TryGetCurrentPattern(InvokePattern.Pattern, out ip))
                        {
                            ((InvokePattern)ip).Invoke();
                            Console.WriteLine("invoked '" + n + "'");
                            return;
                        }
                    }
                    catch { }
                }
            }
            Console.WriteLine("NOT FOUND/INVOKABLE: " + nameSubstr);
        }

        private static void Capture(int pid, string outPath, string nameSubstr)
        {
            IntPtr hwnd = FindWindowHandle(pid, nameSubstr);
            if (hwnd == IntPtr.Zero) { Console.WriteLine("no window"); return; }
            RECT rc; GetWindowRect(hwnd, out rc);
            int w = rc.Right - rc.Left, h = rc.Bottom - rc.Top;
            if (w <= 0 || h <= 0) { Console.WriteLine("bad rect"); return; }
            using (var bmp = new Bitmap(w, h))
            using (var g = Graphics.FromImage(bmp))
            {
                IntPtr hdc = g.GetHdc();
                bool ok = PrintWindow(hwnd, hdc, 2);
                g.ReleaseHdc(hdc);
                if (!ok) { PrintWindow(hwnd, hdc, 2); }
                bmp.Save(outPath, ImageFormat.Png);
                Console.WriteLine("capture ok=" + ok + " " + w + "x" + h + " -> " + outPath);
            }
        }

        private static void Top(int pid, bool normal)
        {
            var p = System.Diagnostics.Process.GetProcessById(pid);
            IntPtr after = normal ? new IntPtr(-2) : new IntPtr(-1);
            SetWindowPos(p.MainWindowHandle, after, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0040);
            Console.WriteLine("top " + (normal ? "normal" : "most") + " " + p.MainWindowTitle);
        }

        private static void Focus(int pid)
        {
            var p = System.Diagnostics.Process.GetProcessById(pid);
            ShowWindow(p.MainWindowHandle, 9);
            SetForegroundWindow(p.MainWindowHandle);
            Console.WriteLine("focused " + p.MainWindowTitle);
        }

        private static void ListWindows()
        {
            var wins = AutomationElement.RootElement.FindAll(TreeScope.Children, Condition.TrueCondition);
            foreach (AutomationElement w in wins)
            {
                try
                {
                    var r = w.Current.BoundingRectangle;
                    if (r.IsEmpty || r.Width < 1) continue;
                    Console.WriteLine($"pid={w.Current.ProcessId} | name={w.Current.Name} | class={w.Current.ClassName} | rect={(int)r.Left},{(int)r.Top},{(int)r.Width}x{(int)r.Height}");
                }
                catch { }
            }
        }

        private static void Tree(int pid, bool all)
        {
            var cond = new PropertyCondition(AutomationElement.ProcessIdProperty, pid);
            var wins = AutomationElement.RootElement.FindAll(TreeScope.Children, cond);
            foreach (AutomationElement w in wins)
            {
                Console.WriteLine("== WINDOW: " + w.Current.Name + " | " + w.Current.ClassName);
                Dump(w, 0, all);
            }
        }

        private static int _count;
        private static void Dump(AutomationElement e, int depth, bool all)
        {
            if (_count > 400) return;
            AutomationElementCollection kids;
            try { kids = e.FindAll(TreeScope.Children, Condition.TrueCondition); } catch { return; }
            foreach (AutomationElement c in kids)
            {
                try
                {
                    var n = c.Current.Name;
                    var t = c.Current.ControlType.ProgrammaticName.Replace("ControlType.", "");
                    if (all || !string.IsNullOrEmpty(n) || t == "Button" || t == "Edit" || t == "Hyperlink" || t == "Document")
                    {
                        _count++;
                        var r = c.Current.BoundingRectangle;
                        Console.WriteLine(new string(' ', Math.Min(depth, 20) * 2) + $"{t} | {n} | id={c.Current.AutomationId} | rect={(int)r.Left},{(int)r.Top},{(int)r.Width}x{(int)r.Height}");
                    }
                    if (depth < 25) Dump(c, depth + 1, all);
                }
                catch { }
            }
        }

        private static void Click(int pid, string nameSubstr)
        {
            var cond = new PropertyCondition(AutomationElement.ProcessIdProperty, pid);
            var wins = AutomationElement.RootElement.FindAll(TreeScope.Children, cond);
            foreach (AutomationElement w in wins)
            {
                var all = w.FindAll(TreeScope.Descendants, Condition.TrueCondition);
                foreach (AutomationElement e in all)
                {
                    try
                    {
                        var n = e.Current.Name ?? "";
                        if (n.IndexOf(nameSubstr, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            var r = e.Current.BoundingRectangle;
                            if (r.IsEmpty || r.Width < 1) continue;
                            int x = (int)(r.Left + r.Width / 2), y = (int)(r.Top + r.Height / 2);
                            if (!r.IsEmpty) { ClickAt(x, y); Console.WriteLine($"clicked '{n}' at {x},{y}"); return; }
                        }
                    }
                    catch { }
                }
            }
            Console.WriteLine("NOT FOUND: " + nameSubstr);
        }

        private static void ClickXy(int pid, int x, int y)
        {
            var p = System.Diagnostics.Process.GetProcessById(pid);
            RECT rc; GetWindowRect(p.MainWindowHandle, out rc);
            ShowWindow(p.MainWindowHandle, 9);
            SetForegroundWindow(p.MainWindowHandle);
            System.Threading.Thread.Sleep(300);
            ClickAt(rc.Left + x, rc.Top + y);
            Console.WriteLine($"clicked at {rc.Left + x},{rc.Top + y} (window origin {rc.Left},{rc.Top})");
        }

        private static void ClickAt(int x, int y)
        {
            SetCursorPos(x, y);
            System.Threading.Thread.Sleep(120);
            mouse_event(0x0002, 0, 0, 0, UIntPtr.Zero);
            System.Threading.Thread.Sleep(60);
            mouse_event(0x0004, 0, 0, 0, UIntPtr.Zero);
        }

        private static void Keys(int pid, string text)
        {
            var p = System.Diagnostics.Process.GetProcessById(pid);
            ShowWindow(p.MainWindowHandle, 9);
            SetForegroundWindow(p.MainWindowHandle);
            System.Threading.Thread.Sleep(300);
            SendKeys.SendWait(text);
            Console.WriteLine("sent");
        }

        private static void Shot(string path)
        {
            var bounds = SystemInformation.VirtualScreen;
            using (var bmp = new Bitmap(bounds.Width, bounds.Height))
            using (var g = Graphics.FromImage(bmp))
            {
                g.CopyFromScreen(bounds.Left, bounds.Top, 0, 0, bmp.Size);
                bmp.Save(path, ImageFormat.Png);
            }
            Console.WriteLine("saved " + path + " " + bounds.Width + "x" + bounds.Height);
        }
    }
}
