namespace CSCMasterPro.Domain.Dtos;

/// Fields read from the UIDAI secure QR code (printed on Aadhaar letters, PVC cards
/// and e-Aadhaar). Only the last 4 digits of the Aadhaar number are in the QR.
public record AadhaarQrData(
    string Version,              // "V1" (no marker) or "V2", "V3" ...
    string AadhaarLast4,
    string ReferenceId,
    string Name,
    string DateOfBirth,          // dd-MM-yyyy as printed in the QR
    string Gender,               // M / F / T
    string CareOf,
    string House,
    string Street,
    string Landmark,
    string Location,
    string VillageTownCity,
    string PostOffice,
    string SubDistrict,
    string District,
    string State,
    string Pincode,
    string? MobileLast4,         // V2 and later
    bool HasEmailHash,
    bool HasMobileHash,
    byte[] Photo,                // JPEG 2000
    bool? SignatureValid);       // null when no UIDAI certificate was given
