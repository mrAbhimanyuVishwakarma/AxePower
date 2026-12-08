namespace AxePower.Core.Models.Uninstaller;

/// <summary>Authenticode digital signature status for an installed application binary.</summary>
public enum CertificateStatus
{
    NotFound = 0,
    Verified = 1,
    Unverified = 2,
}
