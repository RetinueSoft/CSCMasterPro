using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;

namespace CSCMasterPro.Infrastructure.Documents;

/// Decodes the UIDAI "secure QR" text (a long decimal number) into Aadhaar details.
///
/// Format: decimal -> big-endian bytes -> GZip -> fields separated by byte 255.
///  - V1: indicator, referenceId, name, dob, gender, careOf, district, landmark,
///        house, location, pincode, postOffice, state, street, subDistrict, vtc
///  - V2+: "V2", then the same 16 fields, then the last 4 digits of the mobile.
/// Then the JPEG 2000 photo, then the email/mobile SHA-256 hashes (32 bytes each,
/// present per the indicator), then a 256-byte RSA-SHA256 signature over everything
/// before it. The photo can contain byte 255, so only the text fields are split.
public class AadhaarSecureQrDecoder(X509Certificate2? uidaiCertificate = null)
{
    private const byte Separator = 255;
    private const int SignatureLength = 256;
    private const int HashLength = 32;

    public OperationResult<AadhaarQrData> Decode(string qrText)
    {
        var digits = qrText.Trim();
        if (digits.Length < 100 || !digits.All(char.IsAsciiDigit))
            return OperationResult<AadhaarQrData>.Invalid(
                "This is not an Aadhaar secure QR (expected a long number). Old Aadhaar letters with an XML QR are not supported.");

        byte[] data;
        try
        {
            var compressed = BigInteger.Parse(digits).ToByteArray(isUnsigned: true, isBigEndian: true);
            using var input = new GZipStream(new MemoryStream(compressed), CompressionMode.Decompress);
            using var output = new MemoryStream();
            input.CopyTo(output);
            data = output.ToArray();
        }
        catch (InvalidDataException)
        {
            return OperationResult<AadhaarQrData>.Invalid("The QR number could not be decompressed. Scan the QR again.");
        }

        var firstField = ReadFields(data, 0, 1, out _)[0];
        var versioned = firstField.Length >= 2 && firstField[0] == 'V' && char.IsAsciiDigit(firstField[1]);
        var textFieldCount = versioned ? 18 : 16;
        var fields = ReadFields(data, 0, textFieldCount, out var photoStart);
        if (fields.Count < textFieldCount)
            return OperationResult<AadhaarQrData>.Invalid("The QR data is incomplete. Scan the QR again.");

        var i = versioned ? 1 : 0;
        string Next() => fields[i++];

        var indicator = Next();
        var referenceId = Next();
        var name = Next();
        var dob = Next();
        var gender = Next();
        var careOf = Next();
        var district = Next();
        var landmark = Next();
        var house = Next();
        var location = Next();
        var pincode = Next();
        var postOffice = Next();
        var state = Next();
        var street = Next();
        var subDistrict = Next();
        var vtc = Next();
        var mobileLast4 = versioned ? Next() : null;

        var hasEmail = indicator is "1" or "3";
        var hasMobile = indicator is "2" or "3";
        var tailLength = SignatureLength + (hasEmail ? HashLength : 0) + (hasMobile ? HashLength : 0);
        var photoEnd = data.Length - tailLength;
        if (photoEnd < photoStart)
            return OperationResult<AadhaarQrData>.Invalid("The QR data is shorter than expected. Scan the QR again.");

        return OperationResult<AadhaarQrData>.Success(new AadhaarQrData(
            Version: versioned ? firstField : "V1",
            AadhaarLast4: referenceId.Length >= 4 ? referenceId[..4] : "",
            ReferenceId: referenceId,
            Name: name, DateOfBirth: dob, Gender: gender, CareOf: careOf,
            House: house, Street: street, Landmark: landmark, Location: location,
            VillageTownCity: vtc, PostOffice: postOffice, SubDistrict: subDistrict,
            District: district, State: state, Pincode: pincode,
            MobileLast4: string.IsNullOrEmpty(mobileLast4) ? null : mobileLast4,
            HasEmailHash: hasEmail, HasMobileHash: hasMobile,
            Photo: data[photoStart..photoEnd],
            SignatureValid: VerifySignature(data)));
    }

    private bool? VerifySignature(byte[] data)
    {
        if (uidaiCertificate is null || data.Length <= SignatureLength) return null;
        using var rsa = uidaiCertificate.GetRSAPublicKey();
        if (rsa is null) return null;
        var signed = data.AsSpan(0, data.Length - SignatureLength);
        var signature = data.AsSpan(data.Length - SignatureLength);
        return rsa.VerifyData(signed, signature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
    }

    private static List<string> ReadFields(byte[] data, int start, int count, out int nextIndex)
    {
        var fields = new List<string>(count);
        var pos = start;
        while (fields.Count < count && pos < data.Length)
        {
            var end = Array.IndexOf(data, Separator, pos);
            if (end < 0) break;
            fields.Add(Encoding.Latin1.GetString(data, pos, end - pos));
            pos = end + 1;
        }
        nextIndex = pos;
        return fields;
    }
}
