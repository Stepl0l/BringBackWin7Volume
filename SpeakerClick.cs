// Left-clicking the taskbar speaker opens the classic Volume Mixer (sndvol.exe)
// next to it. Clicking the speaker again, or anywhere else, closes the mixer.
// Right-click and every other taskbar button work as usual.
//
// It watches mouse clicks to notice the ones on the speaker. Nothing is recorded or
// sent. It stops watching while a full-screen app is running.
// Build it with build.bat.

using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

static class SpeakerClick
{
    // How the speaker button's name starts. Change this if Windows is not in English.
    const string SpeakerName = "Volume";
    const int LookupSeconds = 30, RetrySeconds = 3;

    [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MSG { public IntPtr Window; public uint Message; public IntPtr W, L; public uint Time; public POINT Point; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int Size; public RECT Monitor, Work; public uint Flags; }
    delegate IntPtr HookProc(int code, IntPtr message, IntPtr data);
    delegate bool EnumProc(IntPtr window, IntPtr data);

    [DllImport("user32.dll")] static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr module, uint thread);
    [DllImport("user32.dll")] static extern bool UnhookWindowsHookEx(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr CallNextHookEx(IntPtr hook, int code, IntPtr message, IntPtr data);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern int GetMessage(out MSG message, IntPtr window, uint first, uint last);
    [DllImport("user32.dll")] static extern bool PostThreadMessage(uint thread, uint message, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern IntPtr SetTimer(IntPtr window, IntPtr id, uint interval, IntPtr proc);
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
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfo(IntPtr monitor, ref MONITORINFO info);
    [DllImport("user32.dll")] static extern bool SetProcessDpiAwarenessContext(IntPtr context);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);

    const int WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_RBUTTONDOWN = 0x204, WM_MBUTTONDOWN = 0x207;
    const uint WM_CLOSE = 0x10, WM_TIMER = 0x113, ToggleMessage = 0x8001, CloseMessage = 0x8002;
    const uint SWP_NOSIZE = 1, SWP_NOACTIVATE = 0x10;
    const int RehookSeconds = 60;
    static readonly IntPtr Topmost = new IntPtr(-1);

    static HookProc hookProc;   // Kept here so it is never garbage collected.
    static IntPtr hook = IntPtr.Zero;
    static uint mainThread;
    static bool pressed;
    static int ticks;

    // The speaker's edges, measured from the right end of the taskbar. The last known
    // position is kept when a lookup finds nothing.
    class Span { public int Left, Right; }
    static volatile Span speaker;

    // Only touched on the main thread. Holding on to it also keeps Windows from
    // giving its process number to another program.
    static Process mixer;

    [MTAThread]
    static void Main(string[] arguments)
    {
        SetProcessDpiAwarenessContext(new IntPtr(-4));
        if (arguments.Length > 0 && arguments[0] == "--find") { PrintSpeaker(); return; }
        bool first;
        using (new Mutex(true, "Local\\SpeakerClick", out first))
        {
            if (!first) return;
            mainThread = GetCurrentThreadId();
            hookProc = OnMouse;
            StartThread(TrackSpeaker);
            UpdateHook();
            SetTimer(IntPtr.Zero, IntPtr.Zero, 1000, IntPtr.Zero);
            MSG message;
            while (GetMessage(out message, IntPtr.Zero, 0, 0) > 0)
            {
                if (message.Message == WM_TIMER) UpdateHook();
                else if (message.Message == ToggleMessage) ToggleMixer();
                else if (message.Message == CloseMessage) CloseMixer();
            }
        }
    }

    static void StartThread(ThreadStart work)
    {
        var thread = new Thread(work, 256 * 1024);
        thread.IsBackground = true;
        thread.Start();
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
        if (fullScreen) CloseMixer();
        else if (hook == IntPtr.Zero) hook = SetWindowsHookEx(14, hookProc, GetModuleHandle(null), 0);
    }

    // Must return quickly, because every mouse event passes through here.
    static IntPtr OnMouse(int code, IntPtr message, IntPtr data)
    {
        int m = message.ToInt32();
        if (code >= 0 && (m == WM_LBUTTONDOWN || m == WM_LBUTTONUP || m == WM_RBUTTONDOWN || m == WM_MBUTTONDOWN))
        {
            // The event data starts with the pointer position.
            POINT point;
            point.X = Marshal.ReadInt32(data, 0);
            point.Y = Marshal.ReadInt32(data, 4);
            if (m == WM_LBUTTONUP)
            {
                if (pressed)
                {
                    pressed = false;
                    if (OverSpeaker(point)) PostThreadMessage(mainThread, ToggleMessage, IntPtr.Zero, IntPtr.Zero);
                    return new IntPtr(1);
                }
            }
            else if (m == WM_LBUTTONDOWN && OverSpeaker(point))
            {
                pressed = true;
                return new IntPtr(1);
            }
            else if (MixerRunning())
            {
                uint process;
                GetWindowThreadProcessId(WindowFromPoint(point), out process);
                if (process != mixer.Id) PostThreadMessage(mainThread, CloseMessage, IntPtr.Zero, IntPtr.Zero);
            }
        }
        return CallNextHookEx(hook, code, message, data);
    }

    static bool OverSpeaker(POINT point)
    {
        Span button = speaker;
        IntPtr bar = FindWindow("Shell_TrayWnd", null);
        RECT area;
        // The last check fails when something else covers the taskbar at this spot.
        return button != null && GetWindowRect(bar, out area)
            && point.X >= area.Right - button.Left && point.X < area.Right - button.Right
            && point.Y >= area.Top && point.Y < area.Bottom
            && GetAncestor(WindowFromPoint(point), 2) == bar;
    }

    static bool MixerRunning()
    {
        if (mixer == null) return false;
        if (!mixer.HasExited) return true;
        mixer.Dispose();
        mixer = null;
        return false;
    }

    static void ToggleMixer()
    {
        if (MixerRunning()) { CloseMixer(); return; }
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "SndVol.exe"));
        start.UseShellExecute = false;
        mixer = Process.Start(start);
        int id = mixer.Id;
        StartThread(delegate { PlaceMixer(id); });
    }

    static void CloseMixer()
    {
        if (!MixerRunning()) return;
        IntPtr window = MixerWindow(mixer.Id);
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
        while (clock.ElapsedMilliseconds < 3000 && settled < 10)
        {
            IntPtr window = MixerWindow(id);
            IntPtr bar = FindWindow("Shell_TrayWnd", null);
            Span button = speaker;
            RECT size, area;
            var info = new MONITORINFO();
            info.Size = Marshal.SizeOf(typeof(MONITORINFO));
            if (window == IntPtr.Zero && settled > 0) return;   // Closed again already.
            if (window != IntPtr.Zero && GetWindowRect(window, out size) && GetWindowRect(bar, out area)
                && GetMonitorInfo(MonitorFromWindow(bar, 2), ref info))
            {
                RECT screen = info.Monitor;
                int width = size.Right - size.Left, height = size.Bottom - size.Top;
                int center = area.Right - (button.Left + button.Right) / 2;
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

    // The speaker moves a little when the clock gets wider or narrower.
    static void TrackSpeaker()
    {
        while (true)
        {
            bool found = false;
            try
            {
                string[] part = AskFinder().Trim().Split(' ');
                if (part.Length == 2)
                {
                    speaker = new Span { Left = int.Parse(part[0]), Right = int.Parse(part[1]) };
                    found = true;
                }
            }
            catch (Exception) { }   // Try again shortly.
            Thread.Sleep((found ? LookupSeconds : RetrySeconds) * 1000);
        }
    }

    // Asking where a taskbar button is happens in a separate copy of this program that exits
    // right after. Windows sometimes reports an empty taskbar to programs that stay connected
    // to it, and this also keeps the memory use down.
    static string AskFinder()
    {
        var start = new ProcessStartInfo(Assembly.GetExecutingAssembly().Location, "--find");
        start.UseShellExecute = false;
        start.RedirectStandardOutput = true;
        using (Process finder = Process.Start(start))
        {
            var answer = finder.StandardOutput.ReadToEndAsync();
            if (finder.WaitForExit(10000)) return answer.Result;
            finder.Kill();
            return "";
        }
    }

    static bool IsSpeaker(IUIAutomationElement element)
    {
        object type, name;
        element.GetCurrentPropertyValue(UIA_ClassName, out type);
        if (!((string)type).StartsWith("SystemTray.", StringComparison.Ordinal)) return false;
        element.GetCurrentPropertyValue(UIA_Name, out name);
        return ((string)name).StartsWith(SpeakerName, StringComparison.OrdinalIgnoreCase);
    }

    // Runs in the short-lived copy: prints the speaker button's edges.
    static void PrintSpeaker()
    {
        IntPtr bar = FindWindow("Shell_TrayWnd", null);
        RECT area;
        if (!GetWindowRect(bar, out area)) return;
        var automation = (IUIAutomation)new CUIAutomation();
        IntPtr isButton;
        IUIAutomationElement root;
        IUIAutomationElementArray buttons;
        automation.CreatePropertyCondition(UIA_ControlType, UIA_Button, out isButton);
        automation.ElementFromHandle(bar, out root);
        root.FindAll(TreeScope_Descendants, isButton, out buttons);
        int count;
        buttons.GetLength(out count);
        for (int i = 0; i < count; i++)
        {
            IUIAutomationElement button;
            buttons.GetElement(i, out button);
            if (!IsSpeaker(button)) continue;
            object bounds;
            button.GetCurrentPropertyValue(UIA_BoundingRectangle, out bounds);
            var box = (double[])bounds;   // Left, top, width, height.
            if (box[2] > 0) Console.WriteLine("{0} {1}", area.Right - (int)box[0], area.Right - (int)(box[0] + box[2]));
            return;
        }
    }

    // Windows' own UI Automation, declared by hand because the .NET wrapper uses far more
    // memory. Methods must stay in this order; the unused ones only hold their place.
    const int UIA_BoundingRectangle = 30001, UIA_ControlType = 30003, UIA_Name = 30005, UIA_ClassName = 30012;
    const int UIA_Button = 50000;
    const int TreeScope_Descendants = 4;

    [ComImport, Guid("ff48dba4-60ef-4201-aa87-54103eef594e")] class CUIAutomation { }

    [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomation
    {
        void CompareElements(); void CompareRuntimeIds(); void GetRootElement();
        void ElementFromHandle(IntPtr window, out IUIAutomationElement element);
        void ElementFromPoint(); void GetFocusedElement(); void GetRootElementBuildCache();
        void ElementFromHandleBuildCache(); void ElementFromPointBuildCache(); void GetFocusedElementBuildCache();
        void CreateTreeWalker(); void GetControlViewWalker(); void GetContentViewWalker(); void GetRawViewWalker();
        void GetRawViewCondition(); void GetControlViewCondition(); void GetContentViewCondition();
        void CreateCacheRequest(); void CreateTrueCondition(); void CreateFalseCondition();
        void CreatePropertyCondition(int property, [MarshalAs(UnmanagedType.Struct)] object value, out IntPtr condition);
    }

    [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomationElement
    {
        void SetFocus(); void GetRuntimeId(); void FindFirst();
        void FindAll(int scope, IntPtr condition, out IUIAutomationElementArray found);
        void FindFirstBuildCache(); void FindAllBuildCache(); void BuildUpdatedCache();
        void GetCurrentPropertyValue(int property, [MarshalAs(UnmanagedType.Struct)] out object value);
    }

    [ComImport, Guid("14314595-b4bc-4055-95f2-58f2e42c9855"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IUIAutomationElementArray
    {
        void GetLength(out int length);
        void GetElement(int index, out IUIAutomationElement element);
    }
}
