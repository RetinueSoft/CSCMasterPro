using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Infrastructure.Documents;
using CSCMasterPro.Infrastructure.Documents.Parsers;

namespace CSCMasterPro.Tests;

public class ParserTests
{
    private static string? Value(ParsedDocument d, string key) => d.Fields.FirstOrDefault(f => f.Key == key)?.Value;

    [Fact]
    public void Verhoeff_accepts_valid_and_rejects_changed_digit()
    {
        var number = TestHost.MakeAadhaar("23456789012");
        Assert.True(Verhoeff.IsValidAadhaar(number));
        var changed = number[..5] + (char)('0' + (number[5] - '0' + 1) % 10) + number[6..];
        Assert.False(Verhoeff.IsValidAadhaar(changed));
        Assert.False(Verhoeff.IsValidAadhaar("1" + number[1..]));   // cannot start with 0/1
    }

    [Fact]
    public void Pan_card_new_layout()
    {
        const string text = """
            आयकर विभाग INCOME TAX DEPARTMENT
            भारत सरकार GOVT. OF INDIA
            Permanent Account Number Card
            ABCPK1234F
            नाम / Name
            RAJA KUMAR
            पिता का नाम / Father's Name
            MURUGAN SELVAM
            जन्म की तारीख / Date of Birth
            15/08/1992
            """;
        var d = DocumentParsers.Parse(text, 0.9f);
        Assert.Equal(DocumentType.PanCard, d.Type);
        Assert.Equal("ABCPK1234F", Value(d, "pan"));
        Assert.Equal("RAJA KUMAR", Value(d, "name.en"));
        Assert.Equal("MURUGAN SELVAM", Value(d, "father.name.en"));
        Assert.Equal("1992-08-15", Value(d, "dob"));
    }

    [Fact]
    public void Pan_card_old_layout_and_ocr_swaps()
    {
        const string text = """
            INCOME TAX DEPARTMENT GOVT. OF INDIA
            LAKSHMI DEVI
            KANNAN
            03/01/1985
            Permanent Account Number
            8CDPL12O4K
            """;
        var d = DocumentParsers.Parse(text, 0.9f);
        Assert.Equal("BCDPL1204K", Value(d, "pan"));   // 8->B in letters, O->0 in digits
        Assert.Equal("LAKSHMI DEVI", Value(d, "name.en"));
        Assert.Equal("KANNAN", Value(d, "father.name.en"));
    }

    [Fact]
    public void Aadhaar_front_keeps_full_number_out_of_fields()
    {
        var number = TestHost.MakeAadhaar("34567890123");
        var text = $"""
            இந்திய அரசாங்கம் Government of India
            ராஜா குமார்
            Raja Kumar
            பிறந்த நாள்/DOB: 15/08/1992
            ஆண் / MALE
            {number[..4]} {number[4..8]} {number[8..]}
            ஆதார் - சாதாரண மனிதனின் அதிகாரம்
            """;
        var d = DocumentParsers.Parse(text, 0.9f);
        Assert.Equal(DocumentType.AadhaarCard, d.Type);
        Assert.Equal(number, d.AadhaarNumber);
        Assert.Equal(number[^4..], Value(d, "aadhaar.last4"));
        Assert.DoesNotContain(d.Fields, f => f.Value.Replace(" ", "").Contains(number));
        Assert.Equal("Raja Kumar", Value(d, "name.en"));
        Assert.Equal("ராஜா குமார்", Value(d, "name.ta"));
        Assert.Equal("1992-08-15", Value(d, "dob"));
        Assert.Equal("M", Value(d, "gender"));
    }

    [Fact]
    public void Aadhaar_number_not_taken_from_16_digit_vid()
    {
        Assert.Null(AadhaarTextParser.FindNumber("VID : 9134 5678 9012 3456"));
    }

    [Fact]
    public void Aadhaar_back_address()
    {
        const string text = """
            Unique Identification Authority of India
            Address: S/O Murugan, 12, Gandhi Street,
            Near Temple, Salem, Tamil Nadu - 636001
            """;
        var d = DocumentParsers.Parse(text, 0.9f);
        Assert.Equal("Murugan", Value(d, "father.name.en"));
        Assert.Equal("636001", Value(d, "address.pincode"));
        Assert.StartsWith("12, Gandhi Street", Value(d, "address.full"));
    }

    [Fact]
    public void Voter_id()
    {
        const string text = """
            ELECTION COMMISSION OF INDIA
            IDENTITY CARD
            TNA1234567
            Elector's Name : SELVI R
            Husband's Name : RAMESH K
            Sex : Female
            Date of Birth : 01/06/1990
            """;
        var d = DocumentParsers.Parse(text, 0.9f);
        Assert.Equal(DocumentType.VoterId, d.Type);
        Assert.Equal("TNA1234567", Value(d, "epic"));
        Assert.Equal("SELVI R", Value(d, "name.en"));
        Assert.Equal("RAMESH K", Value(d, "spouse.name.en"));
        Assert.Equal("F", Value(d, "gender"));
        Assert.Equal("1990-06-01", Value(d, "dob"));
    }

    [Fact]
    public void Unknown_text_gives_no_fields()
    {
        var d = DocumentParsers.Parse("hello world", 0.9f);
        Assert.Equal(DocumentType.Unknown, d.Type);
        Assert.Empty(d.Fields);
    }

    [Fact]
    public void Ocr_text_masks_aadhaar_numbers()
    {
        var number = TestHost.MakeAadhaar("45678901234");
        var masked = DocumentIntakeService.MaskAadhaarNumbers($"No: {number[..4]} {number[4..8]} {number[8..]} PIN 636001");
        Assert.Equal($"No: XXXX XXXX {number[^4..]} PIN 636001", masked);
    }
}
