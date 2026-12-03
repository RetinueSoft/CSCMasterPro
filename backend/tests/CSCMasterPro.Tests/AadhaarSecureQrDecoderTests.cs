using System.IO.Compression;
using System.Numerics;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using CSCMasterPro.Domain.Common;
using CSCMasterPro.Infrastructure.Documents;

namespace CSCMasterPro.Tests;

public class AadhaarSecureQrDecoderTests
{
    // Made-up person; the photo deliberately contains byte 255 to prove only text fields are split.
    private static readonly byte[] Photo = [0x00, 0x00, 0x00, 0x0C, 0x6A, 0x50, 0xFF, 0x20, 0xFF, 0x01];

    private static string[] TextFields(bool v2, string indicator) =>
    [
        .. v2 ? new[] { "V2" } : [],
        indicator, "123420191017123456789", "Test Kumar", "01-01-1990", "M", "S/O Test Father",
        "Salem", "Near Temple", "12", "Main Road Area", "636001", "Salem HO", "Tamil Nadu",
        "Gandhi Street", "Salem", "Salem",
        .. v2 ? new[] { "9876" } : [],
    ];

    internal static (string qr, RSA key) BuildQr(bool v2, string indicator)
    {
        var body = new MemoryStream();
        foreach (var f in TextFields(v2, indicator))
        {
            body.Write(Encoding.Latin1.GetBytes(f));
            body.WriteByte(255);
        }
        body.Write(Photo);
        var hashes = indicator switch { "3" => 2, "1" or "2" => 1, _ => 0 };
        for (var h = 0; h < hashes; h++) body.Write(new byte[32]);

        var key = RSA.Create(2048);
        var signed = body.ToArray();
        body.Write(key.SignData(signed, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1));

        var gz = new MemoryStream();
        using (var z = new GZipStream(gz, CompressionLevel.Optimal, leaveOpen: true)) z.Write(body.ToArray());
        return (new BigInteger(gz.ToArray(), isUnsigned: true, isBigEndian: true).ToString(), key);
    }

    [Theory]
    [InlineData(true, "3")]
    [InlineData(true, "0")]
    [InlineData(false, "2")]
    public void Decodes_fields_and_photo(bool v2, string indicator)
    {
        var (qr, _) = BuildQr(v2, indicator);

        var result = new AadhaarSecureQrDecoder().Decode(qr);

        Assert.Equal(ResultStatus.Success, result.Status);
        var d = result.Value!;
        Assert.Equal(v2 ? "V2" : "V1", d.Version);
        Assert.Equal("1234", d.AadhaarLast4);
        Assert.Equal("Test Kumar", d.Name);
        Assert.Equal("01-01-1990", d.DateOfBirth);
        Assert.Equal("S/O Test Father", d.CareOf);
        Assert.Equal("636001", d.Pincode);
        Assert.Equal("Tamil Nadu", d.State);
        Assert.Equal(v2 ? "9876" : null, d.MobileLast4);
        Assert.Equal(Photo, d.Photo);
        Assert.Null(d.SignatureValid);
    }

    [Fact]
    public void Checks_signature_when_certificate_given()
    {
        var (qr, key) = BuildQr(v2: true, indicator: "1");
        var request = new CertificateRequest("CN=Test UIDAI", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = request.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        using var otherCert = new CertificateRequest("CN=Other", RSA.Create(2048), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1)
            .CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));

        Assert.True(new AadhaarSecureQrDecoder(cert).Decode(qr).Value!.SignatureValid);
        Assert.False(new AadhaarSecureQrDecoder(otherCert).Decode(qr).Value!.SignatureValid);
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("<PrintLetterBarcodeData uid=\"123\"/>")]
    public void Rejects_non_secure_qr(string text) =>
        Assert.Equal(ResultStatus.ValidationFailed, new AadhaarSecureQrDecoder().Decode(text).Status);
}
