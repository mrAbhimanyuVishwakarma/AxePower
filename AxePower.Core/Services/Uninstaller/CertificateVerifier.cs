using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security;
using AxePower.Core.Models.Uninstaller;

namespace AxePower.Core.Services.Uninstaller;

/// <summary>
/// Verifies Authenticode signatures via Windows WinVerifyTrust, following BCUninstaller's
/// candidate order (primary executable in InstallLocation, then UninstallerPath) with caching.
/// </summary>
public static class CertificateVerifier
{
    private static readonly ConcurrentDictionary<string, CertificateStatus> Cache =
        new(StringComparer.OrdinalIgnoreCase);

    private static readonly Guid WintrustActionGenericVerifyV2 =
        new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    private const uint WtdUiNone = 2;
    private const uint WtdRevokeNone = 0;
    private const uint WtdChoiceFile = 1;
    private const uint WtdStateActionVerify = 1;
    private const uint WtdStateActionClose = 2;
    private const uint WtdCacheOnlyUrlRetrieval = 0x00000004;
    private const int TrustENoSignature = unchecked((int)0x800B0100);

    public static CertificateStatus VerifyApplication(InstalledApplication app)
    {
        if (app.IsBrokenEntry)
            return CertificateStatus.NotFound;

        var candidate = FindCandidateBinary(app);
        if (string.IsNullOrEmpty(candidate))
            return CertificateStatus.NotFound;

        return VerifyFile(candidate);
    }

    public static CertificateStatus VerifyFile(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
            return CertificateStatus.NotFound;

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(filePath);
        }
        catch (ArgumentException)
        {
            return CertificateStatus.NotFound;
        }
        catch (NotSupportedException)
        {
            return CertificateStatus.NotFound;
        }
        catch (PathTooLongException)
        {
            return CertificateStatus.NotFound;
        }

        return Cache.GetOrAdd(fullPath, VerifyFileUncached);
    }

    private static string? FindCandidateBinary(InstalledApplication app)
    {
        if (!string.IsNullOrEmpty(app.InstallLocation) && Directory.Exists(app.InstallLocation))
        {
            try
            {
                var exe = Directory.EnumerateFiles(app.InstallLocation, "*.exe", SearchOption.TopDirectoryOnly)
                    .FirstOrDefault(f => !Path.GetFileName(f).StartsWith("unins", StringComparison.OrdinalIgnoreCase));
                if (exe is not null)
                    return exe;
            }
            catch (UnauthorizedAccessException ex)
            {
                Trace.TraceWarning($"CertificateVerifier: skipped inaccessible directory '{app.InstallLocation}': {ex.Message}");
            }
            catch (IOException ex)
            {
                Trace.TraceWarning($"CertificateVerifier: I/O error scanning '{app.InstallLocation}': {ex.Message}");
            }
            catch (SecurityException ex)
            {
                Trace.TraceWarning($"CertificateVerifier: security error scanning '{app.InstallLocation}': {ex.Message}");
            }
        }

        if (!string.IsNullOrEmpty(app.UninstallerPath) && File.Exists(app.UninstallerPath))
            return app.UninstallerPath;

        return null;
    }

    private static CertificateStatus VerifyFileUncached(string fullPath)
    {
        var fileInfo = new WINTRUST_FILE_INFO
        {
            cbStruct = (uint)Marshal.SizeOf<WINTRUST_FILE_INFO>(),
            pcwszFilePath = Marshal.StringToCoTaskMemUni(fullPath),
        };

        var fileInfoPtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WINTRUST_FILE_INFO>());
        try
        {
            Marshal.StructureToPtr(fileInfo, fileInfoPtr, false);

            var data = new WINTRUST_DATA
            {
                cbStruct = (uint)Marshal.SizeOf<WINTRUST_DATA>(),
                dwUIChoice = WtdUiNone,
                fdwRevocationChecks = WtdRevokeNone,
                dwUnionChoice = WtdChoiceFile,
                pFile = fileInfoPtr,
                dwStateAction = WtdStateActionVerify,
                dwProvFlags = WtdCacheOnlyUrlRetrieval,
            };

            var action = WintrustActionGenericVerifyV2;
            int status = WinVerifyTrust(IntPtr.Zero, ref action, ref data);

            data.dwStateAction = WtdStateActionClose;
            _ = WinVerifyTrust(IntPtr.Zero, ref action, ref data);

            if (status == 0)
                return CertificateStatus.Verified;
            if (status == TrustENoSignature)
                return CertificateStatus.NotFound;
            return CertificateStatus.Unverified;
        }
        catch (ExternalException ex)
        {
            Trace.TraceWarning($"CertificateVerifier: WinVerifyTrust failed for '{fullPath}': {ex.Message}");
            return CertificateStatus.NotFound;
        }
        finally
        {
            if (fileInfo.pcwszFilePath != IntPtr.Zero)
                Marshal.FreeCoTaskMem(fileInfo.pcwszFilePath);
            Marshal.FreeCoTaskMem(fileInfoPtr);
        }
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WINTRUST_DATA pWVTData);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_FILE_INFO
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WINTRUST_DATA
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }
}
