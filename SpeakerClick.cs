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
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

static class SpeakerClick
{
    // How the speaker button's name starts. Change this if Windows is not in English.
    const string SpeakerName = "Volume";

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

    static readonly object gate = new object();
    static IntPtr taskbar;
    static RECT speaker;        // Relative to the taskbar window.
    static bool speakerKnown;

    // Only touched on the main thread. Holding on to it also keeps Windows from
    // giving its process number to another program.
    static Process mixer;

    [MTAThread]
    static void Main()
    {
        bool first;
        using (new Mutex(true, "Local\\SpeakerClick", out first))
        {
            if (!first) return;
            SetProcessDpiAwarenessContext(new IntPtr(-4));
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
        IntPtr bar; RECT button;
        lock (gate)
        {
            if (!speakerKnown) return false;
            bar = taskbar;
            button = speaker;
        }
        RECT area;
        // The last check fails when something else covers the taskbar at this spot.
        return GetWindowRect(bar, out area)
            && point.X >= area.Left + button.Left && point.X < area.Left + button.Right
            && point.Y >= area.Top + button.Top && point.Y < area.Top + button.Bottom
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
            IntPtr bar; RECT size, area, button;
            lock (gate) { bar = taskbar; button = speaker; }
            var info = new MONITORINFO();
            info.Size = Marshal.SizeOf(typeof(MONITORINFO));
            if (window == IntPtr.Zero && settled > 0) return;   // Closed again already.
            if (window != IntPtr.Zero && GetWindowRect(window, out size) && GetWindowRect(bar, out area)
                && GetMonitorInfo(MonitorFromWindow(bar, 2), ref info))
            {
                RECT screen = info.Monitor;
                int width = size.Right - size.Left, height = size.Bottom - size.Top;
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

    // Follows the speaker button, which moves when the clock or other icons change width.
    static void TrackSpeaker()
    {
        var automation = (IUIAutomation)new CUIAutomation();
        IntPtr isButton;
        automation.CreatePropertyCondition(UIA_ControlType, UIA_Button, out isButton);
        IUIAutomationElement button = null;
        while (true)
        {
            bool found = false;
            try
            {
                IntPtr bar = FindWindow("Shell_TrayWnd", null);
                if (button != null && (bar != taskbar || !IsSpeaker(button))) Release(ref button);
                if (button == null && bar != IntPtr.Zero) button = FindSpeaker(automation, isButton, bar);
                RECT area;
                if (button != null && GetWindowRect(bar, out area))
                {
                    object bounds;
                    button.GetCurrentPropertyValue(UIA_BoundingRectangle, out bounds);
                    var box = (double[])bounds;   // Left, top, width, height.
                    if (box[2] > 0 && box[3] > 0)
                    {
                        lock (gate)
                        {
                            taskbar = bar;
                            speaker.Left = (int)box[0] - area.Left;
                            speaker.Top = (int)box[1] - area.Top;
                            speaker.Right = (int)(box[0] + box[2]) - area.Left;
                            speaker.Bottom = (int)(box[1] + box[3]) - area.Top;
                            speakerKnown = true;
                        }
                        found = true;
                    }
                }
            }
            catch (Exception) { Release(ref button); }   // Explorer restarted or the button was rebuilt.
            if (!found) lock (gate) speakerKnown = false;
            Thread.Sleep(found ? 1000 : 3000);
        }
    }

    static void Release(ref IUIAutomationElement element)
    {
        if (element != null) Marshal.ReleaseComObject(element);
        element = null;
    }

    static bool IsSpeaker(IUIAutomationElement element)
    {
        object type, name;
        element.GetCurrentPropertyValue(UIA_ClassName, out type);
        if (!((string)type).StartsWith("SystemTray.", StringComparison.Ordinal)) return false;
        element.GetCurrentPropertyValue(UIA_Name, out name);
        return ((string)name).StartsWith(SpeakerName, StringComparison.OrdinalIgnoreCase);
    }

    static IUIAutomationElement FindSpeaker(IUIAutomation automation, IntPtr isButton, IntPtr bar)
    {
        IUIAutomationElement root = null;
        IUIAutomationElementArray buttons = null;
        try
        {
            automation.ElementFromHandle(bar, out root);
            root.FindAll(TreeScope_Descendants, isButton, out buttons);
            int count;
            buttons.GetLength(out count);
            for (int i = 0; i < count; i++)
            {
                IUIAutomationElement button;
                buttons.GetElement(i, out button);
                if (IsSpeaker(button)) return button;
                Marshal.ReleaseComObject(button);
            }
            return null;
        }
        finally
        {
            if (buttons != null) Marshal.ReleaseComObject(buttons);
            if (root != null) Marshal.ReleaseComObject(root);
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
