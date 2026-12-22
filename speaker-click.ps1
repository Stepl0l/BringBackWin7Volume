# Left-clicking the taskbar speaker opens the classic Volume Mixer (sndvol.exe)
# next to it. Clicking the speaker again, or anywhere else, closes the mixer.
# Right-click and every other taskbar button work as usual.
#
# It watches mouse clicks to notice the ones on the speaker. Nothing is recorded or
# sent. It stops watching while a full-screen app is running.
# To stop it: end the powershell.exe process that is running this file.

# How the speaker button's name starts. Change this if Windows is not in English.
$speakerName = 'Volume'

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, WindowsBase, System.Windows.Forms, System.Drawing
Add-Type -ReferencedAssemblies UIAutomationClient, UIAutomationTypes, WindowsBase, System.Windows.Forms, System.Drawing -TypeDefinition @'
using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Automation;
using System.Windows.Forms;

public static class SpeakerClick
{
    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
    delegate bool EnumProc(IntPtr window, IntPtr data);

    [DllImport("user32.dll", SetLastError = true)] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(POINT point);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindow(string className, string title);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out RECT rect);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc proc, IntPtr data);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, StringBuilder name, int size);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr window, uint message, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);

    const int WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_RBUTTONDOWN = 0x204, WM_MBUTTONDOWN = 0x207;
    const uint WM_CLOSE = 0x10;
    const uint SWP_NOSIZE = 1, SWP_NOACTIVATE = 0x10;
    const int RehookSeconds = 60;
    static readonly IntPtr Topmost = new IntPtr(-1);

    static string speakerName;
    static HookProc hookProc;   // Kept here so it is never garbage collected.
    static IntPtr hook = IntPtr.Zero;
    static Control ui;
    static bool pressed;
    static int ticks;

    static readonly object gate = new object();
    static IntPtr taskbar;
    static RECT speaker;        // Relative to the taskbar window.
    static bool speakerKnown;

    static volatile Process mixer;
    static volatile int mixerId;

    public static void Run(string name)
    {
        bool first;
        using (new Mutex(true, "Local\\SpeakerClick", out first))
        {
            if (!first) return;
            speakerName = name;
            SetProcessDpiAwarenessContext(new IntPtr(-4));
            ui = new Control();
            ui.CreateControl();
            IntPtr handle = ui.Handle;
            hookProc = OnMouse;
            var finder = new Thread(TrackSpeaker);
            finder.IsBackground = true;
            finder.SetApartmentState(ApartmentState.MTA);
            finder.Start();
            var timer = new System.Windows.Forms.Timer();
            timer.Interval = 1000;
            timer.Tick += delegate { UpdateHook(); };
            UpdateHook();
            timer.Start();
            Application.Run();
        }
    }

    static void UpdateHook()
    {
        int state;
        SHQueryUserNotificationState(out state);
        bool fullScreen = state >= 2 && state <= 4;
        ticks++;
        // Windows can silently drop a hook, so it is renewed now and then.
        if (hook != IntPtr.Zero && (fullScreen || (ticks % RehookSeconds == 0 && !pressed)))
        {
            UnhookWindowsHookEx(hook);
            hook = IntPtr.Zero;
            pressed = false;
        }
        if (fullScreen) { if (mixerId != 0) CloseMixer(); }
        else if (hook == IntPtr.Zero) hook = SetWindowsHookEx(14, hookProc, GetModuleHandle(null), 0);
    }

    // Must return quickly, because every mouse event passes through here.
    static IntPtr OnMouse(int code, IntPtr message, IntPtr data)
    {
        int m = message.ToInt32();
        if (code >= 0 && (m == WM_LBUTTONDOWN || m == WM_LBUTTONUP || m == WM_RBUTTONDOWN || m == WM_MBUTTONDOWN))
        {
            var point = (POINT)Marshal.PtrToStructure(data, typeof(POINT));
            if (m == WM_LBUTTONUP)
            {
                if (pressed)
                {
                    pressed = false;
                    if (OverSpeaker(point)) ui.BeginInvoke((MethodInvoker)ToggleMixer);
                    return new IntPtr(1);
                }
            }
            else if (m == WM_LBUTTONDOWN && OverSpeaker(point))
            {
                pressed = true;
                return new IntPtr(1);
            }
            else if (mixerId != 0)
            {
                uint process;
                GetWindowThreadProcessId(WindowFromPoint(point), out process);
                if (process != mixerId) ui.BeginInvoke((MethodInvoker)CloseMixer);
            }
        }
        return CallNextHookEx(hook, code, message, data);
    }

    static bool OverSpeaker(POINT point)
    {
        IntPtr bar; RECT button;
        lock (gate)
        {
            if (!speakerKnown) return false;
            bar = taskbar;
            button = speaker;
        }
        RECT area;
        // The second check fails when something else covers the taskbar at this spot.
        return GetWindowRect(bar, out area)
            && point.X >= area.Left + button.Left && point.X < area.Left + button.Right
            && point.Y >= area.Top + button.Top && point.Y < area.Top + button.Bottom
            && GetAncestor(WindowFromPoint(point), 2) == bar;
    }

    // Follows the speaker button, which moves when the clock or other icons change width.
    static void TrackSpeaker()
    {
        AutomationElement button = null;
        while (true)
        {
            bool found = false;
            try
            {
                IntPtr bar = FindWindow("Shell_TrayWnd", null);
                if (button == null || bar != taskbar || !IsSpeaker(button)) button = FindSpeaker(bar);
                RECT area;
                if (button != null && GetWindowRect(bar, out area))
                {
                    var bounds = button.Current.BoundingRectangle;
                    if (!bounds.IsEmpty)
                    {
                        lock (gate)
                        {
                            taskbar = bar;
                            speaker.Left = (int)bounds.Left - area.Left;
                            speaker.Right = (int)bounds.Right - area.Left;
                            speaker.Top = (int)bounds.Top - area.Top;
                            speaker.Bottom = (int)bounds.Bottom - area.Top;
                            speakerKnown = true;
                        }
                        found = true;
                    }
                }
            }
            catch (Exception) { button = null; }   // Explorer restarted or the button was rebuilt.
            if (!found) lock (gate) speakerKnown = false;
            Thread.Sleep(found ? 1000 : 3000);
        }
    }

    static bool IsSpeaker(AutomationElement element)
    {
        return element.Current.Name.StartsWith(speakerName, StringComparison.CurrentCultureIgnoreCase);
    }

    static AutomationElement FindSpeaker(IntPtr bar)
    {
        if (bar == IntPtr.Zero) return null;
        var isTrayIcon = new PropertyCondition(AutomationElement.AutomationIdProperty, "SystemTrayIcon");
        foreach (AutomationElement element in AutomationElement.FromHandle(bar).FindAll(TreeScope.Descendants, isTrayIcon))
            if (IsSpeaker(element)) return element;
        return null;
    }

    static void ToggleMixer()
    {
        if (mixerId != 0) { CloseMixer(); return; }
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "SndVol.exe"));
        start.UseShellExecute = false;
        Process started = Process.Start(start);
        mixer = started;
        mixerId = started.Id;
        started.EnableRaisingEvents = true;
        started.Exited += delegate { if (mixer == started) { mixerId = 0; mixer = null; } };
        ThreadPool.QueueUserWorkItem(delegate { PlaceMixer(started.Id); });
    }

    static void CloseMixer()
    {
        int id = mixerId;
        IntPtr window = id == 0 ? IntPtr.Zero : MixerWindow(id);
        if (window != IntPtr.Zero) PostMessage(window, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
    }

    static IntPtr MixerWindow(int id)
    {
        IntPtr result = IntPtr.Zero;
        EnumWindows(delegate(IntPtr window, IntPtr data)
        {
            uint process;
            GetWindowThreadProcessId(window, out process);
            if (process != id) return true;
            var name = new StringBuilder(64);
            GetClassName(window, name, name.Capacity);
            if (name.ToString() != "#32770") return true;
            result = window;
            return false;
        }, IntPtr.Zero);
        return result;
    }

    // Moves the mixer as soon as its window exists, so it does not flash in the corner.
    static void PlaceMixer(int id)
    {
        var clock = Stopwatch.StartNew();
        int settled = 0;
        while (clock.ElapsedMilliseconds < 3000 && settled < 10 && mixerId == id)
        {
            IntPtr window = MixerWindow(id);
            RECT size, area, button;
            lock (gate) button = speaker;
            if (window != IntPtr.Zero && GetWindowRect(window, out size) && GetWindowRect(taskbar, out area))
            {
                int width = size.Right - size.Left, height = size.Bottom - size.Top;
                var screen = Screen.FromHandle(taskbar).Bounds;
                int center = area.Left + (button.Left + button.Right) / 2;
                int x = Math.Max(screen.Left, Math.Min(center - width / 2, screen.Right - width));
                bool barOnTop = area.Top + area.Bottom < screen.Top + screen.Bottom;
                int y = barOnTop ? area.Bottom : area.Top - height;
                if (size.Left != x || size.Top != y) SetWindowPos(window, Topmost, x, y, 0, 0, SWP_NOSIZE | SWP_NOACTIVATE);
                if (IsWindowVisible(window) && settled++ == 0)
                {
                    SetWindowPos(window, Topmost, x, y, 0, 0, SWP_NOSIZE);
                    SetForegroundWindow(window);
                }
            }
            Thread.Sleep(10);
        }
    }
}
'@

[SpeakerClick]::Run($speakerName)
