using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

namespace AxePower.Core.Services;

public enum DualSenseTriggerProfile
{
    Off,
    SoftResistance,
    Rigid,
    WeaponClick,
    BowTension
}

public sealed record DualSenseDeviceInfo(
    bool IsConnected,
    string DeviceName,
    string ConnectionType,
    string? DevicePath,
    ushort OutputReportByteLength = 48);

/// <summary>
/// Detects Sony DualSense / DualSense Edge controllers over USB or Bluetooth HID and sends
/// haptic rumble, lightbar, and adaptive trigger (L2/R2) resistance profiles.
/// </summary>
public sealed class DualSenseService
{
    private const ushort SonyVendorId = 0x054C;
    private const ushort DualSenseProductId = 0x0CE6;
    private const ushort DualSenseEdgeProductId = 0x0DF2;

    private readonly LogService? _log;
    private int _btOutputSeq;
    private DualSenseDeviceInfo _currentDevice = new(false, "No DualSense detected", string.Empty, null);

    public DualSenseService(LogService? log = null) => _log = log;

    public DualSenseDeviceInfo CurrentDevice => _currentDevice;

    public DualSenseDeviceInfo Detect()
    {
        try
        {
            HidD_GetHidGuid(out Guid hidGuid);
            IntPtr deviceInfoSet = SetupDiGetClassDevs(ref hidGuid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
            if (deviceInfoSet == IntPtr.Zero || deviceInfoSet == new IntPtr(-1))
            {
                _currentDevice = new(false, "No DualSense detected", string.Empty, null);
                return _currentDevice;
            }

            try
            {
                var interfaceData = new SP_DEVICE_INTERFACE_DATA
                {
                    cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>()
                };

                for (uint index = 0; SetupDiEnumDeviceInterfaces(deviceInfoSet, IntPtr.Zero, ref hidGuid, index, ref interfaceData); index++)
                {
                    string? path = GetDevicePath(deviceInfoSet, ref interfaceData);
                    if (string.IsNullOrWhiteSpace(path)) continue;

                    // Quick filter avoids opening non-Sony HID keyboards/mice during periodic scans
                    if (!path.Contains("054C", StringComparison.OrdinalIgnoreCase)) continue;

                    using var handle = OpenHidDevice(path, writeAccess: false);
                    if (handle.IsInvalid) continue;

                    var attrs = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf<HIDD_ATTRIBUTES>() };
                    if (!HidD_GetAttributes(handle, ref attrs)) continue;
                    if (attrs.VendorID != SonyVendorId ||
                        (attrs.ProductID != DualSenseProductId && attrs.ProductID != DualSenseEdgeProductId))
                        continue;

                    if (!TryGetGamepadOutputCaps(handle, out ushort outputReportLen))
                        continue;

                    string name = attrs.ProductID == DualSenseEdgeProductId ? "DualSense Edge" : "DualSense";
                    var sb = new StringBuilder(128);
                    if (HidD_GetProductString(handle, sb, sb.Capacity * 2) && sb.Length > 0)
                        name = sb.ToString().Trim();

                    bool isBluetooth =
                        path.Contains("{00001124-0000-1000-8000-00805f9b34fb}", StringComparison.OrdinalIgnoreCase) ||
                        path.Contains("BTHENUM", StringComparison.OrdinalIgnoreCase) ||
                        path.Contains("BTHLEDEVICE", StringComparison.OrdinalIgnoreCase) ||
                        outputReportLen >= 78;

                    ushort effectiveOutLen = isBluetooth
                        ? Math.Max((ushort)78, outputReportLen)
                        : Math.Max((ushort)48, outputReportLen);

                    _currentDevice = new(true, name, isBluetooth ? "Bluetooth" : "USB", path, effectiveOutLen);
                    return _currentDevice;
                }
            }
            finally
            {
                SetupDiDestroyDeviceInfoList(deviceInfoSet);
            }
        }
        catch (Exception ex)
        {
            _log?.LogWarning($"[DualSense] HID enumeration failed: {ex.Message}");
        }

        _currentDevice = new(false, "No DualSense detected", string.Empty, null);
        return _currentDevice;
    }

    public bool ApplyProfile(
        DualSenseTriggerProfile l2,
        DualSenseTriggerProfile r2,
        byte leftRumble = 0,
        byte rightRumble = 0,
        (byte R, byte G, byte B)? lightbar = null)
    {
        var dev = Detect();
        if (!dev.IsConnected || string.IsNullOrWhiteSpace(dev.DevicePath))
            return false;

        try
        {
            using var handle = OpenHidDevice(dev.DevicePath, writeAccess: true);
            if (handle.IsInvalid) return false;

            byte[] report = dev.ConnectionType == "Bluetooth"
                ? BuildBluetoothReport(l2, r2, leftRumble, rightRumble, lightbar, NextBluetoothSequence())
                : BuildUsbReport(l2, r2, leftRumble, rightRumble, lightbar, dev.OutputReportByteLength);

            try
            {
                using var stream = new FileStream(handle, FileAccess.Write, report.Length, isAsync: false);
                stream.Write(report, 0, report.Length);
                stream.Flush();
                return true;
            }
            catch (Exception writeEx)
            {
                // Some Bluetooth HID minidrivers prefer HidD_SetOutputReport over WriteFile.
                if (HidD_SetOutputReport(handle, report, report.Length))
                {
                    return true;
                }

                _log?.LogWarning($"[DualSense] Output report write failed ({dev.ConnectionType}): {writeEx.Message}");
                return false;
            }
        }
        catch (Exception ex)
        {
            _log?.LogWarning($"[DualSense] Failed to send HID report ({dev.ConnectionType}): {ex.Message}");
            return false;
        }
    }

    public bool Reset(DualSenseTriggerProfile keepProfile = DualSenseTriggerProfile.Off) =>
        ApplyProfile(keepProfile, keepProfile, 0, 0, (0, 120, 255));

    public async Task<bool> TestHapticPulseAsync(DualSenseTriggerProfile activeProfile)
    {
        if (!ApplyProfile(activeProfile, activeProfile, leftRumble: 90, rightRumble: 130, lightbar: (0, 229, 160)))
            return false;

        await Task.Delay(180);
        return ApplyProfile(activeProfile, activeProfile, leftRumble: 0, rightRumble: 0, lightbar: (0, 229, 160));
    }

    private byte NextBluetoothSequence()
    {
        int next = Interlocked.Increment(ref _btOutputSeq);
        return (byte)(next & 0x0F);
    }

    internal static byte[] BuildUsbReport(
        DualSenseTriggerProfile l2,
        DualSenseTriggerProfile r2,
        byte leftRumble,
        byte rightRumble,
        (byte R, byte G, byte B)? lightbar,
        int reportLength = 48)
    {
        var report = new byte[Math.Max(48, reportLength)];
        report[0] = 0x02; // USB output report ID
        WriteCommonPayload(report, offset: 1, l2, r2, leftRumble, rightRumble, lightbar);
        return report;
    }

    internal static byte[] BuildBluetoothReport(
        DualSenseTriggerProfile l2,
        DualSenseTriggerProfile r2,
        byte leftRumble,
        byte rightRumble,
        (byte R, byte G, byte B)? lightbar,
        byte sequence = 0)
    {
        var report = new byte[78];
        report[0] = 0x31; // Bluetooth output report ID
        report[1] = (byte)((sequence & 0x0F) << 4); // seq_tag
        report[2] = 0x10; // DS_OUTPUT_TAG
        WriteCommonPayload(report, offset: 3, l2, r2, leftRumble, rightRumble, lightbar);

        // DualSense BT CRC-32 over [0xA2] + report[0..73]
        uint crc = ComputeDualSenseBluetoothCrc32(report, 74);
        report[74] = (byte)(crc & 0xFF);
        report[75] = (byte)((crc >> 8) & 0xFF);
        report[76] = (byte)((crc >> 16) & 0xFF);
        report[77] = (byte)((crc >> 24) & 0xFF);
        return report;
    }

    private static bool TryGetGamepadOutputCaps(SafeFileHandle handle, out ushort outputReportByteLength)
    {
        outputReportByteLength = 0;
        if (!HidD_GetPreparsedData(handle, out IntPtr preparsed) || preparsed == IntPtr.Zero)
            return false;

        try
        {
            if (HidP_GetCaps(preparsed, out HIDP_CAPS caps) < 0)
                return false;

            // DualSense exposes multiple HID interfaces on Windows; only the Generic Desktop
            // Gamepad (5) or Joystick (4) collection accepts output reports.
            if (caps.UsagePage != 0x0001 || (caps.Usage != 0x0005 && caps.Usage != 0x0004) || caps.OutputReportByteLength < 48)
                return false;

            outputReportByteLength = caps.OutputReportByteLength;
            return true;
        }
        finally
        {
            HidD_FreePreparsedData(preparsed);
        }
    }

    private static void WriteCommonPayload(
        byte[] report,
        int offset,
        DualSenseTriggerProfile l2,
        DualSenseTriggerProfile r2,
        byte leftRumble,
        byte rightRumble,
        (byte R, byte G, byte B)? lightbar)
    {
        // ValidFlag0: bit 0 = compatible vibration, bit 1 = haptics, bit 2 = R2 trigger, bit 3 = L2 trigger
        report[offset + 0] = 0x0F;
        // ValidFlag1: bit 2 = lightbar color
        report[offset + 1] = lightbar.HasValue ? (byte)0x04 : (byte)0x00;

        report[offset + 2] = rightRumble;
        report[offset + 3] = leftRumble;

        WriteTriggerEffect(report, offset + 10, r2);
        WriteTriggerEffect(report, offset + 21, l2);

        if (lightbar.HasValue)
        {
            report[offset + 44] = lightbar.Value.R;
            report[offset + 45] = lightbar.Value.G;
            report[offset + 46] = lightbar.Value.B;
        }
    }

    private static void WriteTriggerEffect(byte[] report, int index, DualSenseTriggerProfile profile)
    {
        switch (profile)
        {
            case DualSenseTriggerProfile.SoftResistance:
                report[index] = 0x01; // Continuous resistance
                report[index + 1] = 0x20; // start position
                report[index + 2] = 0x70; // medium force
                break;
            case DualSenseTriggerProfile.Rigid:
                report[index] = 0x01; // Continuous resistance
                report[index + 1] = 0x00;
                report[index + 2] = 0xFF; // max resistance
                break;
            case DualSenseTriggerProfile.WeaponClick:
                report[index] = 0x02; // Section resistance (snap/click)
                report[index + 1] = 0x28; // start
                report[index + 2] = 0x60; // end
                report[index + 3] = 0xE0; // snap force
                break;
            case DualSenseTriggerProfile.BowTension:
                report[index] = 0x22; // Bow-like resistance + vibration
                report[index + 1] = 0x18;
                report[index + 2] = 0x80;
                report[index + 3] = 0xB0;
                break;
            default:
                report[index] = 0x05; // Off
                break;
        }
    }

    private static uint ComputeDualSenseBluetoothCrc32(byte[] data, int length)
    {
        const uint poly = 0xEDB88320u;
        uint crc = 0xFFFFFFFFu;

        // Seed byte 0xA2 for HID output report CRC
        crc ^= 0xA2u;
        for (int b = 0; b < 8; b++)
            crc = (crc & 1) != 0 ? (crc >> 1) ^ poly : crc >> 1;

        for (int i = 0; i < length; i++)
        {
            crc ^= data[i];
            for (int b = 0; b < 8; b++)
                crc = (crc & 1) != 0 ? (crc >> 1) ^ poly : crc >> 1;
        }
        return ~crc;
    }

    private static SafeFileHandle OpenHidDevice(string devicePath, bool writeAccess)
    {
        uint access = writeAccess ? (GENERIC_READ | GENERIC_WRITE) : 0u;
        return CreateFile(
            devicePath,
            access,
            FILE_SHARE_READ | FILE_SHARE_WRITE,
            IntPtr.Zero,
            OPEN_EXISTING,
            0,
            IntPtr.Zero);
    }

    private static string? GetDevicePath(IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA interfaceData)
    {
        SetupDiGetDeviceInterfaceDetail(deviceInfoSet, ref interfaceData, IntPtr.Zero, 0, out uint requiredSize, IntPtr.Zero);
        if (requiredSize == 0) return null;

        IntPtr detailBuffer = Marshal.AllocHGlobal((int)requiredSize);
        try
        {
            Marshal.WriteInt32(detailBuffer, IntPtr.Size == 8 ? 8 : 6);
            if (!SetupDiGetDeviceInterfaceDetail(deviceInfoSet, ref interfaceData, detailBuffer, requiredSize, out _, IntPtr.Zero))
                return null;

            return Marshal.PtrToStringUni(IntPtr.Add(detailBuffer, 4));
        }
        finally
        {
            Marshal.FreeHGlobal(detailBuffer);
        }
    }

    private const uint DIGCF_PRESENT = 0x02;
    private const uint DIGCF_DEVICEINTERFACE = 0x10;
    private const uint GENERIC_READ = 0x80000000;
    private const uint GENERIC_WRITE = 0x40000000;
    private const uint FILE_SHARE_READ = 0x00000001;
    private const uint FILE_SHARE_WRITE = 0x00000002;
    private const uint OPEN_EXISTING = 3;

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HIDD_ATTRIBUTES
    {
        public int Size;
        public ushort VendorID;
        public ushort ProductID;
        public short VersionNumber;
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

    [DllImport("hid.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool HidD_GetProductString(SafeFileHandle hidDeviceObject, StringBuilder buffer, int bufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle hidDeviceObject, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern int HidP_GetCaps(IntPtr preparsedData, out HIDP_CAPS capabilities);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_SetOutputReport(SafeFileHandle hidDeviceObject, byte[] reportBuffer, int reportBufferLength);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(
        IntPtr deviceInfoSet, IntPtr deviceInfoData, ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(
        IntPtr deviceInfoSet, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData,
        uint deviceInterfaceDetailDataSize, out uint requiredSize, IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFile(
        string lpFileName, uint dwDesiredAccess, uint dwShareMode, IntPtr lpSecurityAttributes,
        uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);
}
