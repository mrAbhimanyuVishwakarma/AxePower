using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace AxePower.Core.Services;

public enum ControllerNavigationState
{
    Running,
    Stopped,
    Failed
}

public enum ConnectedGamepadType
{
    None,
    Xbox,
    PlayStation5
}

/// <summary>
/// Authentic Gopher360 Engine directly ported into C# for AxePower.
/// Provides native offline 150 FPS sub-pixel smoothed controller-to-mouse and keyboard navigation
/// for XInput (Xbox) and Sony HID (DualSense / DualSense Edge / DualShock 4) controllers.
/// </summary>
public class ControllerNavigationService
{
    [StructLayout(LayoutKind.Sequential)]
    private struct RAWINPUTDEVICELIST
    {
        public IntPtr hDevice;
        public uint dwType;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint GetRawInputDeviceList(IntPtr pRawInputDeviceList, ref uint puiNumDevices, uint cbSize);

    [DllImport("user32.dll", SetLastError = true, CharSet = CharSet.Auto)]
    private static extern uint GetRawInputDeviceInfo(IntPtr hDevice, uint uiCommand, IntPtr pData, ref uint pcbSize);

    private const uint RIDI_DEVICENAME = 0x20000007;
    private const uint RIM_TYPEHID = 2;

    private readonly LogService _logService;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private readonly object _sonyStateLock = new();
    private CancellationTokenSource? _cts;
    private Task? _pollingTask;
    private Task? _sonyHidTask;
    private volatile bool _isRunning;
    private volatile bool _isPaused;
    private volatile bool _sonyDeviceConnected;
    private bool _hasSonyState;
    private XINPUT_STATE _latestSonyState;

    /// <summary>Raised whenever the service starts or stops running.</summary>
    public event EventHandler<bool>? StateChanged;

    /// <summary>Raised whenever Back+Start (or Share/Create+Options) pauses or resumes desktop input.</summary>
    public event EventHandler<bool>? PausedChanged;

    /// <summary>True when running and temporarily paused via the Back+Start / Share+Options controller chord.</summary>
    public bool IsPaused => _isPaused;

    // --- Win32 Native Structs & P/Invoke ---

    [StructLayout(LayoutKind.Sequential)]
    public struct XINPUT_GAMEPAD
    {
        public ushort wButtons;
        public byte bLeftTrigger;
        public byte bRightTrigger;
        public short sThumbLX;
        public short sThumbLY;
        public short sThumbRX;
        public short sThumbRY;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XINPUT_STATE
    {
        public uint dwPacketNumber;
        public XINPUT_GAMEPAD Gamepad;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct XINPUT_VIBRATION
    {
        public ushort wLeftMotorSpeed;
        public ushort wRightMotorSpeed;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public UIntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Explicit)]
    public struct INPUT_UNION
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT
    {
        public uint type;
        public INPUT_UNION u;
    }

    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;

    // Mouse flags
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint MOUSEEVENTF_RIGHTDOWN = 0x0008;
    private const uint MOUSEEVENTF_RIGHTUP = 0x0010;
    private const uint MOUSEEVENTF_MIDDLEDOWN = 0x0020;
    private const uint MOUSEEVENTF_MIDDLEUP = 0x0040;
    private const uint MOUSEEVENTF_WHEEL = 0x0800;
    private const uint MOUSEEVENTF_HWHEEL = 0x1000;

    // Keyboard flags
    private const uint KEYEVENTF_KEYUP = 0x0002;

    // XInput Button Constants
    internal const ushort XINPUT_GAMEPAD_DPAD_UP = 0x0001;
    internal const ushort XINPUT_GAMEPAD_DPAD_DOWN = 0x0002;
    internal const ushort XINPUT_GAMEPAD_DPAD_LEFT = 0x0004;
    internal const ushort XINPUT_GAMEPAD_DPAD_RIGHT = 0x0008;
    internal const ushort XINPUT_GAMEPAD_START = 0x0010;
    internal const ushort XINPUT_GAMEPAD_BACK = 0x0020;
    internal const ushort XINPUT_GAMEPAD_LEFT_THUMB = 0x0040;
    internal const ushort XINPUT_GAMEPAD_RIGHT_THUMB = 0x0080;
    internal const ushort XINPUT_GAMEPAD_LEFT_SHOULDER = 0x0100;
    internal const ushort XINPUT_GAMEPAD_RIGHT_SHOULDER = 0x0200;
    internal const ushort XINPUT_GAMEPAD_A = 0x1000;
    internal const ushort XINPUT_GAMEPAD_B = 0x2000;
    internal const ushort XINPUT_GAMEPAD_X = 0x4000;
    internal const ushort XINPUT_GAMEPAD_Y = 0x8000;

    // Virtual Keys
    private const ushort VK_RETURN = 0x0D;
    private const ushort VK_SPACE = 0x20;
    private const ushort VK_BACK = 0x08;
    private const ushort VK_LEFT = 0x25;
    private const ushort VK_UP = 0x26;
    private const ushort VK_RIGHT = 0x27;
    private const ushort VK_DOWN = 0x28;
    private const ushort VK_LWIN = 0x5B;
    private const ushort VK_BROWSER_BACK = 0xA6;
    private const ushort VK_BROWSER_FORWARD = 0xA7;

    // Sony VID & Supported Controller PIDs
    internal const ushort SONY_VID = 0x054C;
    internal const ushort PID_DUALSHOCK4_V1 = 0x05C4;
    internal const ushort PID_DUALSHOCK4_V2 = 0x09CC;
    internal const ushort PID_DUALSENSE = 0x0CE6;
    internal const ushort PID_DUALSENSE_EDGE = 0x0DF2;

    // Gopher360 Smooth Cursor & Scroll Math Constants
    internal const int DEAD_ZONE = 7500;
    internal const int SCROLL_DEAD_ZONE = 8500;
    internal const int TRIGGER_DEAD_ZONE = 40;
    private const int FPS = 150;
    private const int SLEEP_AMOUNT = 1000 / FPS; // ~6.6 ms

    internal const float SPEED_LOW = 5.0f;   // ~750 px/s max
    internal const float SPEED_MED = 9.5f;   // ~1425 px/s max
    internal const float SPEED_HIGH = 16.0f; // ~2400 px/s max

    // SetupAPI & HID constants
    private const uint DIGCF_PRESENT = 0x00000002;
    private const uint DIGCF_DEVICEINTERFACE = 0x00000010;
    private const uint GENERIC_READ = 0x80000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;
    private const uint FILE_FLAG_OVERLAPPED = 0x40000000;

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDD_ATTRIBUTES
    {
        public int Size;
        public ushort VendorID;
        public ushort ProductID;
        public ushort VersionNumber;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDP_CAPS
    {
        public ushort Usage;
        public ushort UsagePage;
        public ushort InputReportByteLength;
        public ushort OutputReportByteLength;
        public ushort FeatureReportByteLength;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 17)]
        public ushort[] Reserved;
        public ushort NumberLinkCollectionNodes;
        public ushort NumberInputButtonCaps;
        public ushort NumberInputValueCaps;
        public ushort NumberInputDataIndices;
        public ushort NumberOutputButtonCaps;
        public ushort NumberOutputValueCaps;
        public ushort NumberOutputDataIndices;
        public ushort NumberFeatureButtonCaps;
        public ushort NumberFeatureValueCaps;
        public ushort NumberFeatureDataIndices;
    }

    [DllImport("hid.dll", SetLastError = true)]
    private static extern void HidD_GetHidGuid(out Guid hidGuid);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetAttributes(SafeFileHandle hidDeviceObject, ref HIDD_ATTRIBUTES attributes);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetFeature(SafeFileHandle hidDeviceObject, byte[] reportBuffer, int reportBufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_SetNumInputBuffers(SafeFileHandle hidDeviceObject, uint numberBuffers);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet,
        IntPtr deviceInfoData,
        ref Guid interfaceClassGuid,
        uint memberIndex,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(
        IntPtr deviceInfoSet,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData,
        IntPtr deviceInterfaceDetailData,
        uint deviceInterfaceDetailDataSize,
        out uint requiredSize,
        IntPtr deviceInfoData);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName,
        uint dwDesiredAccess,
        uint dwShareMode,
        IntPtr lpSecurityAttributes,
        uint dwCreationDisposition,
        uint dwFlagsAndAttributes,
        IntPtr hTemplateFile);

    [DllImport("user32.dll")]
    private static extern bool SetCursorPos(int X, int Y);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi)]
    private static extern IntPtr LoadLibrary(string lpFileName);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Ansi)]
    private static extern IntPtr GetProcAddress(IntPtr hModule, string lpProcName);

    private delegate int XInputGetStateDelegate(int dwUserIndex, ref XINPUT_STATE pState);
    private delegate int XInputSetStateDelegate(int dwUserIndex, ref XINPUT_VIBRATION pVibration);

    private XInputGetStateDelegate? _xinputGetState;
    private XInputSetStateDelegate? _xinputSetState;

    public ControllerNavigationService(LogService logService)
    {
        _logService = logService;
        InitializeXInput();
    }

    private void InitializeXInput()
    {
        string[] dlls = { "xinput1_4.dll", "xinput1_3.dll", "xinput9_1_0.dll" };
        foreach (var dll in dlls)
        {
            var hModule = LoadLibrary(dll);
            if (hModule != IntPtr.Zero)
            {
                var getProc = GetProcAddress(hModule, "XInputGetState");
                var setProc = GetProcAddress(hModule, "XInputSetState");
                if (getProc != IntPtr.Zero)
                {
                    _xinputGetState = Marshal.GetDelegateForFunctionPointer<XInputGetStateDelegate>(getProc);
                    if (setProc != IntPtr.Zero)
                    {
                        _xinputSetState = Marshal.GetDelegateForFunctionPointer<XInputSetStateDelegate>(setProc);
                    }
                    _logService.LogInfo($"[ControllerNavigation] Gopher360 Engine initialized with {dll}");
                    return;
                }
            }
        }
        _logService.LogWarning("[ControllerNavigation] XInput library not found.");
    }

    public bool IsRunning() => _isRunning;

    public async Task<ControllerNavigationState> StartAsync(CancellationToken ct = default)
    {
        await _lifecycleLock.WaitAsync(ct);
        try
        {
            if (_isRunning) return ControllerNavigationState.Running;

            if (_xinputGetState == null)
            {
                InitializeXInput();
            }

            _isPaused = false;
            _sonyDeviceConnected = false;
            lock (_sonyStateLock)
            {
                _latestSonyState = default;
                _hasSonyState = false;
            }

            _cts = new CancellationTokenSource();
            _isRunning = true;
            var token = _cts.Token;
            _sonyHidTask = Task.Run(() => SonyHidReaderLoop(token), token);
            _pollingTask = Task.Run(() => PollingLoop(token), token);

            _logService.LogInfo("[ControllerNavigation] Gopher360 native navigation engine active (XInput + Sony HID).");
        }
        finally
        {
            _lifecycleLock.Release();
        }

        RaiseStateChanged(true);
        return ControllerNavigationState.Running;
    }

    public async Task<ControllerNavigationState> StopAsync()
    {
        bool wasRunning;
        await _lifecycleLock.WaitAsync();
        try
        {
            wasRunning = _isRunning;
            _isRunning = false;
            _isPaused = false;

            var cts = _cts;
            if (cts != null)
            {
                try { cts.Cancel(); } catch { /* Already disposed by an earlier stop. */ }
            }

            if (_pollingTask != null)
            {
                try { await _pollingTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { /* Loop ends by cancellation or timeout. */ }
                _pollingTask = null;
            }

            if (_sonyHidTask != null)
            {
                try { await _sonyHidTask.WaitAsync(TimeSpan.FromSeconds(2)); } catch { /* HID reader ends by cancellation or timeout. */ }
                _sonyHidTask = null;
            }

            if (cts != null)
            {
                try { cts.Dispose(); } catch { /* Already disposed by an earlier stop. */ }
                _cts = null;
            }

            _logService.LogInfo("[ControllerNavigation] Gopher360 navigation stopped.");
        }
        finally
        {
            _lifecycleLock.Release();
        }

        if (wasRunning)
        {
            RaiseStateChanged(false);
        }

        return ControllerNavigationState.Stopped;
    }

    public async Task<ControllerNavigationState> ToggleAsync(CancellationToken ct = default)
    {
        if (_isRunning)
        {
            return await StopAsync();
        }

        return await StartAsync(ct);
    }

    private void RaiseStateChanged(bool running)
    {
        try
        {
            StateChanged?.Invoke(this, running);
        }
        catch (Exception ex)
        {
            _logService.LogError("[ControllerNavigation] StateChanged listener error", ex);
        }
    }

    private void RaisePausedChanged(bool paused)
    {
        try
        {
            PausedChanged?.Invoke(this, paused);
        }
        catch (Exception ex)
        {
            _logService.LogError("[ControllerNavigation] PausedChanged listener error", ex);
        }
    }

    public bool CheckXInputConnected()
    {
        if (_xinputGetState == null)
        {
            InitializeXInput();
        }

        if (_xinputGetState == null) return false;

        for (int i = 0; i < 4; i++)
        {
            var state = new XINPUT_STATE();
            if (_xinputGetState(i, ref state) == 0) // ERROR_SUCCESS == 0
                return true;
        }

        return false;
    }

    public ConnectedGamepadType DetectConnectedGamepad()
    {
        // 1. Check for Sony PlayStation DualSense / DualShock devices via RawInput
        try
        {
            uint deviceCount = 0;
            uint structSize = (uint)Marshal.SizeOf<RAWINPUTDEVICELIST>();
            if (GetRawInputDeviceList(IntPtr.Zero, ref deviceCount, structSize) == 0 && deviceCount > 0)
            {
                IntPtr pList = Marshal.AllocHGlobal((int)(structSize * deviceCount));
                try
                {
                    if (GetRawInputDeviceList(pList, ref deviceCount, structSize) != uint.MaxValue)
                    {
                        for (int i = 0; i < deviceCount; i++)
                        {
                            var item = Marshal.PtrToStructure<RAWINPUTDEVICELIST>(pList + (int)(i * structSize));
                            if (item.dwType == RIM_TYPEHID)
                            {
                                uint nameLen = 0;
                                GetRawInputDeviceInfo(item.hDevice, RIDI_DEVICENAME, IntPtr.Zero, ref nameLen);
                                if (nameLen > 0)
                                {
                                    IntPtr pName = Marshal.AllocHGlobal((int)nameLen * 2);
                                    try
                                    {
                                        if (GetRawInputDeviceInfo(item.hDevice, RIDI_DEVICENAME, pName, ref nameLen) != uint.MaxValue)
                                        {
                                            string? devName = Marshal.PtrToStringAuto(pName);
                                            if (!string.IsNullOrEmpty(devName))
                                            {
                                                string upper = devName.ToUpperInvariant();
                                                if (upper.Contains("VID_054C") || upper.Contains("VID&0002054C") || upper.Contains("DUALSENSE") || upper.Contains("PLAYSTATION"))
                                                {
                                                    return ConnectedGamepadType.PlayStation5;
                                                }
                                            }
                                        }
                                    }
                                    finally
                                    {
                                        Marshal.FreeHGlobal(pName);
                                    }
                                }
                            }
                        }
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(pList);
                }
            }
        }
        catch { /* Raw-input device names are cosmetic; an unreadable list leaves the generic name. */ }

        // 2. Check for XInput / Xbox compatible controller
        if (CheckXInputConnected())
        {
            return ConnectedGamepadType.Xbox;
        }

        return ConnectedGamepadType.None;
    }

    private void PollingLoop(CancellationToken token)
    {
        float speed = SPEED_MED;
        float xRest = 0.0f;
        float yRest = 0.0f;
        float scrollXAccum = 0.0f;
        float scrollYAccum = 0.0f;

        bool lTriggerPrevious = false;
        bool rTriggerPrevious = false;
        bool wasComboDown = false;
        bool startTapArmed = false;

        var lastIteration = new Dictionary<ushort, bool>();
        var isDown = new Dictionary<ushort, bool>();
        var isUp = new Dictionary<ushort, bool>();

        void SetButtonState(ushort buttonMask, ushort currentButtons)
        {
            bool down = (currentButtons & buttonMask) != 0;
            if (!lastIteration.TryGetValue(buttonMask, out bool prev))
            {
                prev = false;
            }

            isDown[buttonMask] = down && !prev;
            isUp[buttonMask] = !down && prev;
            lastIteration[buttonMask] = down;
        }

        void ReleaseAllActiveInputs()
        {
            ReleaseIfHeld(XINPUT_GAMEPAD_A, () => SendMouseEvent(MOUSEEVENTF_LEFTUP));
            ReleaseIfHeld(XINPUT_GAMEPAD_X, () => SendMouseEvent(MOUSEEVENTF_RIGHTUP));
            ReleaseIfHeld(XINPUT_GAMEPAD_LEFT_THUMB, () => SendMouseEvent(MOUSEEVENTF_MIDDLEUP));
            ReleaseIfHeld(XINPUT_GAMEPAD_B, () => SendKeyboardEvent(VK_RETURN, KEYEVENTF_KEYUP));
            ReleaseIfHeld(XINPUT_GAMEPAD_LEFT_SHOULDER, () => SendKeyboardEvent(VK_BROWSER_BACK, KEYEVENTF_KEYUP));
            ReleaseIfHeld(XINPUT_GAMEPAD_RIGHT_SHOULDER, () => SendKeyboardEvent(VK_BROWSER_FORWARD, KEYEVENTF_KEYUP));
            ReleaseIfHeld(XINPUT_GAMEPAD_DPAD_UP, () => SendKeyboardEvent(VK_UP, KEYEVENTF_KEYUP));
            ReleaseIfHeld(XINPUT_GAMEPAD_DPAD_DOWN, () => SendKeyboardEvent(VK_DOWN, KEYEVENTF_KEYUP));
            ReleaseIfHeld(XINPUT_GAMEPAD_DPAD_LEFT, () => SendKeyboardEvent(VK_LEFT, KEYEVENTF_KEYUP));
            ReleaseIfHeld(XINPUT_GAMEPAD_DPAD_RIGHT, () => SendKeyboardEvent(VK_RIGHT, KEYEVENTF_KEYUP));

            if (lTriggerPrevious)
            {
                lTriggerPrevious = false;
                SendKeyboardEvent(VK_SPACE, KEYEVENTF_KEYUP);
            }
            if (rTriggerPrevious)
            {
                rTriggerPrevious = false;
                SendKeyboardEvent(VK_BACK, KEYEVENTF_KEYUP);
            }

            lastIteration.Clear();
            isDown.Clear();
            isUp.Clear();
            startTapArmed = false;
            xRest = 0.0f;
            yRest = 0.0f;
            scrollXAccum = 0.0f;
            scrollYAccum = 0.0f;
        }

        void ReleaseIfHeld(ushort mask, Action releaseAction)
        {
            if (lastIteration.TryGetValue(mask, out bool held) && held)
            {
                releaseAction();
            }
        }

        bool TryPollActiveState(out XINPUT_STATE state, out int xinputSlot)
        {
            if (_xinputGetState != null)
            {
                for (int i = 0; i < 4; i++)
                {
                    var candidate = new XINPUT_STATE();
                    if (_xinputGetState(i, ref candidate) == 0)
                    {
                        state = candidate;
                        xinputSlot = i;
                        return true;
                    }
                }
            }

            lock (_sonyStateLock)
            {
                if (_sonyDeviceConnected && _hasSonyState)
                {
                    state = _latestSonyState;
                    xinputSlot = -1;
                    return true;
                }
            }

            state = default;
            xinputSlot = -1;
            return false;
        }

        bool unexpectedExit = false;
        try
        {
            while (!token.IsCancellationRequested && _isRunning)
            {
                bool controllerFound = TryPollActiveState(out var state, out int xinputSlot);
                if (controllerFound)
                {
                    var gp = state.Gamepad;
                    ushort buttons = gp.wButtons;

                    if (ShouldTogglePauseCombo(buttons, ref wasComboDown))
                    {
                        startTapArmed = false;
                        bool nextPaused = !_isPaused;
                        _isPaused = nextPaused;
                        if (nextPaused)
                        {
                            ReleaseAllActiveInputs();
                        }
                        if (xinputSlot >= 0)
                        {
                            Vibrate(xinputSlot, nextPaused ? (ushort)16000 : (ushort)28000, 120);
                        }
                        RaisePausedChanged(nextPaused);
                    }
                    else if (!_isPaused)
                    {
                        // 1. Mouse Movement (Left Thumbstick)
                        short tx = gp.sThumbLX;
                        short ty = gp.sThumbLY;

                        if (Math.Abs((int)tx) > DEAD_ZONE || Math.Abs((int)ty) > DEAD_ZONE)
                        {
                            if (GetCursorPos(out POINT cursor))
                            {
                                float x = cursor.X + xRest;
                                float y = cursor.Y + yRest;

                                float dx = GetDelta(tx, speed);
                                float dy = GetDelta(ty, speed);

                                x += dx;
                                y -= dy; // Invert Y axis for natural mouse feel

                                int finalX = (int)MathF.Round(x);
                                int finalY = (int)MathF.Round(y);

                                xRest = Math.Clamp(x - finalX, -1.0f, 1.0f);
                                yRest = Math.Clamp(y - finalY, -1.0f, 1.0f);

                                SetCursorPos(finalX, finalY);
                            }
                        }
                        else
                        {
                            xRest = 0.0f;
                            yRest = 0.0f;
                        }

                        // 2. Smooth Mouse Wheel Scroll (Right Thumbstick vertical & horizontal)
                        float scrollRateY = GetScrollRate(gp.sThumbRY);
                        if (scrollRateY == 0.0f)
                        {
                            scrollYAccum = 0.0f;
                        }
                        else
                        {
                            scrollYAccum += scrollRateY;
                            if (MathF.Abs(scrollYAccum) >= 30.0f)
                            {
                                int step = (int)scrollYAccum;
                                scrollYAccum -= step;
                                SendMouseEvent(MOUSEEVENTF_WHEEL, unchecked((uint)step));
                            }
                        }

                        float scrollRateX = GetScrollRate(gp.sThumbRX);
                        if (scrollRateX == 0.0f)
                        {
                            scrollXAccum = 0.0f;
                        }
                        else
                        {
                            scrollXAccum += scrollRateX;
                            if (MathF.Abs(scrollXAccum) >= 30.0f)
                            {
                                int step = (int)scrollXAccum;
                                scrollXAccum -= step;
                                SendMouseEvent(MOUSEEVENTF_HWHEEL, unchecked((uint)step));
                            }
                        }

                        // 3. Update Button Edge Detection
                        SetButtonState(XINPUT_GAMEPAD_A, buttons);
                        SetButtonState(XINPUT_GAMEPAD_X, buttons);
                        SetButtonState(XINPUT_GAMEPAD_B, buttons);
                        SetButtonState(XINPUT_GAMEPAD_Y, buttons);
                        SetButtonState(XINPUT_GAMEPAD_LEFT_THUMB, buttons);
                        SetButtonState(XINPUT_GAMEPAD_RIGHT_THUMB, buttons);
                        SetButtonState(XINPUT_GAMEPAD_LEFT_SHOULDER, buttons);
                        SetButtonState(XINPUT_GAMEPAD_RIGHT_SHOULDER, buttons);
                        SetButtonState(XINPUT_GAMEPAD_DPAD_UP, buttons);
                        SetButtonState(XINPUT_GAMEPAD_DPAD_DOWN, buttons);
                        SetButtonState(XINPUT_GAMEPAD_DPAD_LEFT, buttons);
                        SetButtonState(XINPUT_GAMEPAD_DPAD_RIGHT, buttons);
                        SetButtonState(XINPUT_GAMEPAD_START, buttons);
                        SetButtonState(XINPUT_GAMEPAD_BACK, buttons);

                        // 4. Mouse Button Actions
                        // A / Cross -> Left Mouse Click
                        if (isDown[XINPUT_GAMEPAD_A]) SendMouseEvent(MOUSEEVENTF_LEFTDOWN);
                        if (isUp[XINPUT_GAMEPAD_A]) SendMouseEvent(MOUSEEVENTF_LEFTUP);

                        // X / Square -> Right Mouse Click
                        if (isDown[XINPUT_GAMEPAD_X]) SendMouseEvent(MOUSEEVENTF_RIGHTDOWN);
                        if (isUp[XINPUT_GAMEPAD_X]) SendMouseEvent(MOUSEEVENTF_RIGHTUP);

                        // Left Stick Click / L3 -> Middle Mouse Click
                        if (isDown[XINPUT_GAMEPAD_LEFT_THUMB]) SendMouseEvent(MOUSEEVENTF_MIDDLEDOWN);
                        if (isUp[XINPUT_GAMEPAD_LEFT_THUMB]) SendMouseEvent(MOUSEEVENTF_MIDDLEUP);

                        // 5. Keyboard Navigation Mappings
                        // B / Circle -> Enter
                        if (isDown[XINPUT_GAMEPAD_B]) SendKeyboardEvent(VK_RETURN, 0);
                        if (isUp[XINPUT_GAMEPAD_B]) SendKeyboardEvent(VK_RETURN, KEYEVENTF_KEYUP);

                        // Y / Triangle -> Open On-Screen Keyboard
                        if (isDown[XINPUT_GAMEPAD_Y]) OpenOnScreenKeyboard();

                        // Start / Options tap -> Windows Key (suppressed if Back/Share held for toggle chord)
                        if (isDown[XINPUT_GAMEPAD_START] && (buttons & XINPUT_GAMEPAD_BACK) == 0)
                        {
                            startTapArmed = true;
                        }
                        if ((buttons & XINPUT_GAMEPAD_BACK) != 0)
                        {
                            startTapArmed = false;
                        }
                        if (isUp[XINPUT_GAMEPAD_START])
                        {
                            if (startTapArmed)
                            {
                                SendKeyboardEvent(VK_LWIN, 0);
                                SendKeyboardEvent(VK_LWIN, KEYEVENTF_KEYUP);
                            }
                            startTapArmed = false;
                        }

                        // Shoulders -> Browser Back / Forward
                        if (isDown[XINPUT_GAMEPAD_LEFT_SHOULDER]) SendKeyboardEvent(VK_BROWSER_BACK, 0);
                        if (isUp[XINPUT_GAMEPAD_LEFT_SHOULDER]) SendKeyboardEvent(VK_BROWSER_BACK, KEYEVENTF_KEYUP);
                        if (isDown[XINPUT_GAMEPAD_RIGHT_SHOULDER]) SendKeyboardEvent(VK_BROWSER_FORWARD, 0);
                        if (isUp[XINPUT_GAMEPAD_RIGHT_SHOULDER]) SendKeyboardEvent(VK_BROWSER_FORWARD, KEYEVENTF_KEYUP);

                        // Triggers: Left Trigger = Space, Right Trigger = Backspace
                        bool lTrigger = gp.bLeftTrigger > TRIGGER_DEAD_ZONE;
                        if (lTrigger != lTriggerPrevious)
                        {
                            lTriggerPrevious = lTrigger;
                            SendKeyboardEvent(VK_SPACE, lTrigger ? 0 : KEYEVENTF_KEYUP);
                        }

                        bool rTrigger = gp.bRightTrigger > TRIGGER_DEAD_ZONE;
                        if (rTrigger != rTriggerPrevious)
                        {
                            rTriggerPrevious = rTrigger;
                            SendKeyboardEvent(VK_BACK, rTrigger ? 0 : KEYEVENTF_KEYUP);
                        }

                        // D-Pad -> Arrow Keys
                        if (isDown[XINPUT_GAMEPAD_DPAD_UP]) SendKeyboardEvent(VK_UP, 0);
                        if (isUp[XINPUT_GAMEPAD_DPAD_UP]) SendKeyboardEvent(VK_UP, KEYEVENTF_KEYUP);

                        if (isDown[XINPUT_GAMEPAD_DPAD_DOWN]) SendKeyboardEvent(VK_DOWN, 0);
                        if (isUp[XINPUT_GAMEPAD_DPAD_DOWN]) SendKeyboardEvent(VK_DOWN, KEYEVENTF_KEYUP);

                        if (isDown[XINPUT_GAMEPAD_DPAD_LEFT]) SendKeyboardEvent(VK_LEFT, 0);
                        if (isUp[XINPUT_GAMEPAD_DPAD_LEFT]) SendKeyboardEvent(VK_LEFT, KEYEVENTF_KEYUP);

                        if (isDown[XINPUT_GAMEPAD_DPAD_RIGHT]) SendKeyboardEvent(VK_RIGHT, 0);
                        if (isUp[XINPUT_GAMEPAD_DPAD_RIGHT]) SendKeyboardEvent(VK_RIGHT, KEYEVENTF_KEYUP);

                        // Speed cycle on Right Thumb Click / R3
                        if (isDown[XINPUT_GAMEPAD_RIGHT_THUMB])
                        {
                            if (MathF.Abs(speed - SPEED_LOW) < 0.01f) speed = SPEED_MED;
                            else if (MathF.Abs(speed - SPEED_MED) < 0.01f) speed = SPEED_HIGH;
                            else speed = SPEED_LOW;

                            if (xinputSlot >= 0)
                            {
                                Vibrate(xinputSlot, 20000, 150);
                            }
                        }
                    }
                }
                else
                {
                    wasComboDown = false;
                }

                if (token.WaitHandle.WaitOne(controllerFound ? SLEEP_AMOUNT : 50))
                {
                    break;
                }
            }
        }
        catch (OperationCanceledException) { /* Stopped. */ }
        catch (ObjectDisposedException) { /* Stopped while a poll was in flight. */ }
        catch (Exception ex)
        {
            unexpectedExit = true;
            _logService.LogError("[ControllerNavigation] PollingLoop exception", ex);
        }
        finally
        {
            try { ReleaseAllActiveInputs(); } catch { /* Best-effort release during teardown. */ }
            if (unexpectedExit && _isRunning)
            {
                _isRunning = false;
                _isPaused = false;
                RaiseStateChanged(false);
            }
        }
    }

    private async Task SonyHidReaderLoop(CancellationToken token)
    {
        while (!token.IsCancellationRequested && _isRunning)
        {
            SonyHidHandle? device = null;
            try
            {
                device = OpenFirstSonyHidGamepad();
                if (device == null)
                {
                    await Task.Delay(450, token);
                    continue;
                }

                _sonyDeviceConnected = true;
                using var stream = new FileStream(device.Handle, FileAccess.Read, device.InputReportByteLength, isAsync: true);
                byte[] buffer = new byte[device.InputReportByteLength];

                while (!token.IsCancellationRequested && _isRunning)
                {
                    int read = await stream.ReadAsync(buffer.AsMemory(0, buffer.Length), token);
                    if (read <= 0)
                    {
                        break;
                    }

                    if (TryParseSonyHidReport(buffer.AsSpan(0, read), device.ProductId, device.IsBluetooth, out var parsed))
                    {
                        lock (_sonyStateLock)
                        {
                            _latestSonyState = parsed;
                            _hasSonyState = true;
                        }
                    }
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (ObjectDisposedException)
            {
                break;
            }
            catch (IOException)
            {
                // Controller disconnected or Bluetooth asleep; clear stale state and retry.
            }
            catch (Exception ex)
            {
                _logService.LogWarning($"[ControllerNavigation] Sony HID read interrupted: {ex.Message}");
            }
            finally
            {
                _sonyDeviceConnected = false;
                lock (_sonyStateLock)
                {
                    _hasSonyState = false;
                    _latestSonyState = default;
                }
                device?.Dispose();
            }

            try
            {
                await Task.Delay(450, token);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private sealed class SonyHidHandle : IDisposable
    {
        public SonyHidHandle(SafeFileHandle handle, ushort productId, bool isBluetooth, int inputReportByteLength)
        {
            Handle = handle;
            ProductId = productId;
            IsBluetooth = isBluetooth;
            InputReportByteLength = inputReportByteLength;
        }

        public SafeFileHandle Handle { get; }
        public ushort ProductId { get; }
        public bool IsBluetooth { get; }
        public int InputReportByteLength { get; }

        public void Dispose() => Handle.Dispose();
    }

    private static bool IsSupportedSonyPid(ushort pid) =>
        pid is PID_DUALSENSE or PID_DUALSENSE_EDGE or PID_DUALSHOCK4_V1 or PID_DUALSHOCK4_V2;

    private static SonyHidHandle? OpenFirstSonyHidGamepad()
    {
        HidD_GetHidGuid(out Guid hidGuid);
        IntPtr deviceInfoSet = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (deviceInfoSet == IntPtr.Zero || deviceInfoSet == new IntPtr(-1))
        {
            return null;
        }

        try
        {
            var interfaceData = new SP_DEVICE_INTERFACE_DATA
            {
                cbSize = (uint)Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>()
            };

            for (uint index = 0; SetupDiEnumDeviceInterfaces(deviceInfoSet, IntPtr.Zero, ref hidGuid, index, ref interfaceData); index++)
            {
                SetupDiGetDeviceInterfaceDetail(deviceInfoSet, ref interfaceData, IntPtr.Zero, 0, out uint requiredSize, IntPtr.Zero);
                if (requiredSize < 8)
                {
                    continue;
                }

                IntPtr detailBuf = Marshal.AllocHGlobal((int)requiredSize);
                try
                {
                    Marshal.WriteInt32(detailBuf, IntPtr.Size == 8 ? 8 : 6);
                    if (!SetupDiGetDeviceInterfaceDetail(deviceInfoSet, ref interfaceData, detailBuf, requiredSize, out _, IntPtr.Zero))
                    {
                        continue;
                    }

                    string? devPath = Marshal.PtrToStringUni(detailBuf + 4);
                    if (string.IsNullOrEmpty(devPath))
                    {
                        continue;
                    }

                    // Quick path check avoids opening unrelated HID keyboards/mice/touchpads
                    if (!devPath.Contains("054C", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var handle = CreateFile(
                        devPath,
                        GENERIC_READ,
                        FILE_SHARE_READ | FILE_SHARE_WRITE,
                        IntPtr.Zero,
                        OPEN_EXISTING,
                        FILE_FLAG_OVERLAPPED,
                        IntPtr.Zero);

                    if (handle.IsInvalid)
                    {
                        handle.Dispose();
                        continue;
                    }

                    try
                    {
                        var attrs = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf<HIDD_ATTRIBUTES>() };
                        if (!HidD_GetAttributes(handle, ref attrs) || attrs.VendorID != SONY_VID || !IsSupportedSonyPid(attrs.ProductID))
                        {
                            handle.Dispose();
                            continue;
                        }

                        if (!HidD_GetPreparsedData(handle, out IntPtr preparsed) || preparsed == IntPtr.Zero)
                        {
                            handle.Dispose();
                            continue;
                        }

                        HIDP_CAPS caps;
                        bool capsOk;
                        try
                        {
                            capsOk = HidP_GetCaps(preparsed, out caps) >= 0;
                        }
                        finally
                        {
                            HidD_FreePreparsedData(preparsed);
                        }

                        // Only open the Generic Desktop Gamepad (5) or Joystick (4) collection
                        if (!capsOk || caps.UsagePage != 0x0001 || (caps.Usage != 0x0005 && caps.Usage != 0x0004) || caps.InputReportByteLength < 10)
                        {
                            handle.Dispose();
                            continue;
                        }

                        bool isBluetooth =
                            devPath.Contains("00001124-0000-1000-8000-00805F9B34FB", StringComparison.OrdinalIgnoreCase) ||
                            devPath.Contains("BTHENUM", StringComparison.OrdinalIgnoreCase) ||
                            devPath.Contains("BTHLEDEVICE", StringComparison.OrdinalIgnoreCase) ||
                            caps.InputReportByteLength >= 78;

                        // Keep input queue shallow for low cursor latency
                        try { HidD_SetNumInputBuffers(handle, 4); } catch { /* Optional HID hint. */ }

                        // Best-effort calibration read on DualSense BT so firmware can stream full 0x31 reports
                        if (isBluetooth && (attrs.ProductID == PID_DUALSENSE || attrs.ProductID == PID_DUALSENSE_EDGE) && caps.FeatureReportByteLength >= 41)
                        {
                            try
                            {
                                var featureBuf = new byte[caps.FeatureReportByteLength];
                                featureBuf[0] = 0x05;
                                HidD_GetFeature(handle, featureBuf, featureBuf.Length);
                            }
                            catch { /* Simple 0x01 BT reports are also supported below if feature read fails. */ }
                        }

                        return new SonyHidHandle(handle, attrs.ProductID, isBluetooth, caps.InputReportByteLength);
                    }
                    catch
                    {
                        handle.Dispose();
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(detailBuf);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(deviceInfoSet);
        }

        return null;
    }

    internal static bool TryParseSonyHidReport(ReadOnlySpan<byte> report, ushort productId, bool isBluetooth, out XINPUT_STATE state)
    {
        state = default;
        if (report.IsEmpty || !IsSupportedSonyPid(productId))
        {
            return false;
        }

        byte reportId = report[0];
        bool isDualSense = productId is PID_DUALSENSE or PID_DUALSENSE_EDGE;

        byte lx, ly, rx, ry, l2, r2, b0, b1;

        if (isDualSense)
        {
            if (reportId == 0x31 && report.Length >= 12)
            {
                // DualSense Bluetooth extended report (struct dualsense_input_report starts at byte 2)
                lx = report[2];
                ly = report[3];
                rx = report[4];
                ry = report[5];
                l2 = report[6];
                r2 = report[7];
                b0 = report[9];
                b1 = report[10];
            }
            else if (reportId == 0x01 && !isBluetooth && report.Length >= 64)
            {
                // DualSense USB report (struct dualsense_input_report starts at byte 1)
                lx = report[1];
                ly = report[2];
                rx = report[3];
                ry = report[4];
                l2 = report[5];
                r2 = report[6];
                b0 = report[8];
                b1 = report[9];
            }
            else if (reportId == 0x01 && report.Length >= 10)
            {
                // DualSense Bluetooth basic/simple 0x01 report
                lx = report[1];
                ly = report[2];
                rx = report[3];
                ry = report[4];
                b0 = report[5];
                b1 = report[6];
                l2 = report[8];
                r2 = report[9];
            }
            else
            {
                return false;
            }
        }
        else
        {
            // DualShock 4 v1 / v2
            if (reportId == 0x11 && report.Length >= 12)
            {
                // DualShock 4 Bluetooth extended report (struct dualshock4_input_report_common starts at byte 3)
                lx = report[3];
                ly = report[4];
                rx = report[5];
                ry = report[6];
                b0 = report[7];
                b1 = report[8];
                l2 = report[10];
                r2 = report[11];
            }
            else if (reportId == 0x01 && report.Length >= 10)
            {
                // DualShock 4 USB or Bluetooth basic 0x01 report
                lx = report[1];
                ly = report[2];
                rx = report[3];
                ry = report[4];
                b0 = report[5];
                b1 = report[6];
                l2 = report[8];
                r2 = report[9];
            }
            else
            {
                return false;
            }
        }

        ushort buttons = 0;

        // Low nibble: 8-way D-Pad hat switch
        switch (b0 & 0x0F)
        {
            case 0: buttons |= XINPUT_GAMEPAD_DPAD_UP; break;
            case 1: buttons |= XINPUT_GAMEPAD_DPAD_UP | XINPUT_GAMEPAD_DPAD_RIGHT; break;
            case 2: buttons |= XINPUT_GAMEPAD_DPAD_RIGHT; break;
            case 3: buttons |= XINPUT_GAMEPAD_DPAD_DOWN | XINPUT_GAMEPAD_DPAD_RIGHT; break;
            case 4: buttons |= XINPUT_GAMEPAD_DPAD_DOWN; break;
            case 5: buttons |= XINPUT_GAMEPAD_DPAD_DOWN | XINPUT_GAMEPAD_DPAD_LEFT; break;
            case 6: buttons |= XINPUT_GAMEPAD_DPAD_LEFT; break;
            case 7: buttons |= XINPUT_GAMEPAD_DPAD_UP | XINPUT_GAMEPAD_DPAD_LEFT; break;
        }

        // Face buttons (Square->X, Cross->A, Circle->B, Triangle->Y)
        if ((b0 & 0x10) != 0) buttons |= XINPUT_GAMEPAD_X;
        if ((b0 & 0x20) != 0) buttons |= XINPUT_GAMEPAD_A;
        if ((b0 & 0x40) != 0) buttons |= XINPUT_GAMEPAD_B;
        if ((b0 & 0x80) != 0) buttons |= XINPUT_GAMEPAD_Y;

        // Bumpers, menu, and stick clicks
        if ((b1 & 0x01) != 0) buttons |= XINPUT_GAMEPAD_LEFT_SHOULDER;
        if ((b1 & 0x02) != 0) buttons |= XINPUT_GAMEPAD_RIGHT_SHOULDER;
        if ((b1 & 0x10) != 0) buttons |= XINPUT_GAMEPAD_BACK;
        if ((b1 & 0x20) != 0) buttons |= XINPUT_GAMEPAD_START;
        if ((b1 & 0x40) != 0) buttons |= XINPUT_GAMEPAD_LEFT_THUMB;
        if ((b1 & 0x80) != 0) buttons |= XINPUT_GAMEPAD_RIGHT_THUMB;

        // Honor digital L2/R2 switch bits if analog pressure stays zero
        if (l2 == 0 && (b1 & 0x04) != 0) l2 = 255;
        if (r2 == 0 && (b1 & 0x08) != 0) r2 = 255;

        state = new XINPUT_STATE
        {
            dwPacketNumber = 1,
            Gamepad = new XINPUT_GAMEPAD
            {
                wButtons = buttons,
                bLeftTrigger = l2,
                bRightTrigger = r2,
                sThumbLX = HidByteToThumbAxis(lx, invert: false),
                sThumbLY = HidByteToThumbAxis(ly, invert: true),
                sThumbRX = HidByteToThumbAxis(rx, invert: false),
                sThumbRY = HidByteToThumbAxis(ry, invert: true)
            }
        };

        return true;
    }

    private static short HidByteToThumbAxis(byte raw, bool invert)
    {
        int centered = raw - 128; // -128 .. +127
        if (invert)
        {
            return centered <= 0
                ? (short)Math.Clamp((int)Math.Round(-centered * 32767.0 / 128.0), 0, 32767)
                : (short)Math.Clamp((int)Math.Round(-centered * 32768.0 / 127.0), -32768, 0);
        }

        return centered < 0
            ? (short)Math.Clamp((int)Math.Round(centered * 32768.0 / 128.0), -32768, 0)
            : (short)Math.Clamp((int)Math.Round(centered * 32767.0 / 127.0), 0, 32767);
    }

    internal static bool ShouldTogglePauseCombo(ushort buttons, ref bool wasComboDown)
    {
        const ushort comboMask = XINPUT_GAMEPAD_BACK | XINPUT_GAMEPAD_START;
        bool comboDown = (buttons & comboMask) == comboMask;
        bool toggled = comboDown && !wasComboDown;
        wasComboDown = comboDown;
        return toggled;
    }

    internal static float GetDelta(short t, float speed)
    {
        int value = t; // Promote to int before Math.Abs so -32768 does not overflow Int16
        int abs = Math.Abs(value);
        if (abs <= DEAD_ZONE) return 0.0f;

        float normalized = (abs - DEAD_ZONE) / (32767.0f - DEAD_ZONE);
        normalized = Math.Clamp(normalized, 0.0f, 1.0f);
        float curved = MathF.Pow(normalized, 1.55f);
        return (value > 0 ? 1 : -1) * speed * curved;
    }

    internal static float GetScrollRate(short t)
    {
        int value = t;
        int abs = Math.Abs(value);
        if (abs <= SCROLL_DEAD_ZONE) return 0.0f;

        float normalized = (abs - SCROLL_DEAD_ZONE) / (32767.0f - SCROLL_DEAD_ZONE);
        normalized = Math.Clamp(normalized, 0.0f, 1.0f);
        float rate = 2.0f + MathF.Pow(normalized, 1.4f) * 10.8f;
        return (value > 0 ? 1 : -1) * rate;
    }

    private static void SendMouseEvent(uint dwFlags, uint mouseData = 0)
    {
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            u = new INPUT_UNION
            {
                mi = new MOUSEINPUT
                {
                    dwFlags = dwFlags,
                    mouseData = mouseData,
                    time = 0,
                    dwExtraInfo = UIntPtr.Zero
                }
            }
        };
        SendInput(1, new[] { input }, Marshal.SizeOf(typeof(INPUT)));
    }

    private static void SendKeyboardEvent(ushort wVk, uint dwFlags)
    {
        var input = new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new INPUT_UNION
            {
                ki = new KEYBDINPUT
                {
                    wVk = wVk,
                    dwFlags = dwFlags,
                    time = 0,
                    dwExtraInfo = UIntPtr.Zero
                }
            }
        };
        SendInput(1, new[] { input }, Marshal.SizeOf(typeof(INPUT)));
    }

    private void Vibrate(int userIndex, ushort motorSpeed, int durationMs)
    {
        if (_xinputSetState == null) return;
        Task.Run(() =>
        {
            try
            {
                var vib = new XINPUT_VIBRATION { wLeftMotorSpeed = motorSpeed, wRightMotorSpeed = motorSpeed };
                _xinputSetState(userIndex, ref vib);
                Thread.Sleep(durationMs);
                vib = new XINPUT_VIBRATION { wLeftMotorSpeed = 0, wRightMotorSpeed = 0 };
                _xinputSetState(userIndex, ref vib);
            }
            catch { /* Best-effort rumble; a controller without motors just does not vibrate. */ }
        });
    }

    private static void OpenOnScreenKeyboard()
    {
        try
        {
            var tabTip = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), "microsoft shared", "ink", "TabTip.exe");
            if (File.Exists(tabTip))
            {
                Process.Start(new ProcessStartInfo { FileName = tabTip, UseShellExecute = true });
                return;
            }

            Process.Start(new ProcessStartInfo { FileName = "osk.exe", UseShellExecute = true });
        }
        catch (Exception caught) when (ExpectedFailures.Process(caught)) { /* No on-screen keyboard available; the controller keeps working without it. */ }
    }
}
