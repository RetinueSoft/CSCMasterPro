using CSCMasterPro.Domain.Entities;
using CSCMasterPro.Domain.Dtos;
using CSCMasterPro.Infrastructure.Documents;
using CSCMasterPro.Infrastructure.Documents.Parsers;

namespace CSCMasterPro.Tests;

/// Shapes taken from real OCR of an Aadhaar back and a TN ration card (noise, invisible
/// characters, garbled dates), with made-up names and places.
public class AddressAndRationTests
{
    private static Dictionary<string, string> Fields(ParsedDocument d) => d.Fields.ToDictionary(f => f.Key, f => f.Value);

    [Fact]
    public void Splits_an_english_aadhaar_address_into_door_street_city_district_state_pincode()
    {
        var a = AddressSplitter.Split("S/O: Murugan, 12, GANDHI STREET, KEELAPALAYAM, Keelapalayam - II, Thanjavur, Tamil Nadu - 613001");
        Assert.Equal(("S", "Murugan"), (a.Relation, a.RelatedName));
        Assert.Equal(("12", "GANDHI STREET, KEELAPALAYAM"), (a.Door, a.Street));
        Assert.Equal("Keelapalayam II", a.City);   // stray "-" dropped
        Assert.Equal(("Thanjavur", "Tamil Nadu", "613001"), (a.District, a.State, a.Pincode));
    }

    [Fact]
    public void Door_number_in_front_of_the_street_is_split_off()
    {
        var a = AddressSplitter.Split("1/45 NEHRU STREET, Kumbakonam, Thanjavur, Tamil Nadu 612001");
        Assert.Equal(("1/45", "NEHRU STREET", "Kumbakonam", "Thanjavur"), (a.Door, a.Street, a.City, a.District));
    }

    [Fact]
    public void Only_a_district_is_also_the_city()
    {
        var a = AddressSplitter.Split("Chennai, Tamil Nadu - 600001");
        Assert.Equal(("Chennai", "Chennai", "600001"), (a.City, a.District, a.Pincode));
    }

    [Fact]
    public void Aadhaar_back_with_ocr_noise_gives_english_address_and_father()
    {
        // Stray characters before labels, as real OCR produced.
        const string text = """
            இந்திய தனிப்பட்ட அடையாள ஆணைய அமைப்பு
            க Unique Identification Authority of India ZN
            உ Address:
            5 S/O: Murugan, 12, GANDHI STREET,
            KEELAPALAYAM, Keelapalayam - II,
            Thanjavur
            Tamil Nadu - 613001
            """;
        var f = Fields(new AadhaarTextParser().Parse(text, 0.8f));
        Assert.Equal("12", f["address.door"]);
        Assert.Equal("GANDHI STREET, KEELAPALAYAM", f["address.street"]);
        Assert.Equal("Keelapalayam II", f["address.city"]);
        Assert.Equal("Thanjavur", f["address.district"]);
        Assert.Equal("Tamil Nadu", f["address.state"]);
        Assert.Equal("613001", f["address.pincode"]);
        Assert.Equal("Murugan", f["father.name.en"]);
        Assert.Equal("Murugan", f["father_or_husband.name.en"]);
    }

    [Fact]
    public void Ration_card_front_reads_name_father_or_husband_dob_address_and_number()
    {
        // Real OCR shape: zero-width characters after Tamil words, "யெயர்" for "பெயர்",
        // "1005/1993" for 10/05/1993, noise before the address.
        const string z = "‌";
        var text = $"""
            தமிழ்நாடு அரசு
            GOVERNMENT OF TAMILNADU :
            = CIVIL SUPPLIES AND CONSUMER PROTECTION DEPARTMENT
            குடும்ப அட்டை / FAMILY CARD
            குடும்பத்{z} தலைவரின்{z} யெயர்{z}: கவிதா முருகன்{z}
            தந்தை கணவரின்{z} பெயர்{z}. : முருகன்{z} செல்வம்{z}
            பிறந்த தேதி /£ \1005/1993
            முகவரி | | . Yt. காந்தி{z} தெரு,
            ட $ $கீழப்பாளையம்,
            F "கீழப்பாளையம்
            ட _,ஒரத்தநாடு(வ), தஞ்சாவூர்{z} -
            613001
            333412345678
            """;
        var d = DocumentParsers.Parse(text, 0.8f);
        Assert.Equal(DocumentType.RationCard, d.Type);
        var f = Fields(d);
        Assert.Equal("கவிதா முருகன்", f["name.ta"]);
        Assert.Equal("முருகன் செல்வம்", f["father_or_husband.name.ta"]);
        Assert.Equal("1993-05-10", f["dob"]);
        Assert.Equal("காந்தி தெரு, கீழப்பாளையம்", f["address.ta.street"]);
        Assert.Equal("ஒரத்தநாடு(வ)", f["address.ta.city"]);
        Assert.Equal("தஞ்சாவூர்", f["address.ta.district"]);
        Assert.Equal("613001", f["address.ta.pincode"]);
        Assert.Equal("333412345678", f["ration.card_no"]);
    }

    [Fact]
    public void Ration_card_back_reads_member_names_and_total()
    {
        // Real OCR shape: the e-services menu printed beside the names lands on the same
        // lines, the department banner is garbled, icons read as single letters.
        const string text = """
            பொது விநியோகத் திட்ட இ-சேவைகள்
            குடும்ப உறுப்பினர்கள்
            ற அலை i ருள் வழங்கள் EPA PROB) OF TRASLIADU (VIL BUPFUES AND CONSUMER FROTICTION
            6 முருகன் செல்வம் ஷ் க பெயர் சேர்த்தல் / நீக்கல்
            கவிதா முருகன் க விற்பனை விவரங்கள்
            6 புகார் / கருத்து பதிவு
            க பிற தகவல்கள்
            குறிப்பு:
            | இந்த அட்டை காணாமல் போனால்,
            மொத்த எண்ணிக்கை - 3
            """;
        var d = new RationCardParser().Parse(text, 0.8f);
        var f = Fields(d);
        Assert.Equal("3", f["ration.family_count"]);
        Assert.Equal("முருகன் செல்வம்", f["ration.member1"]);
        Assert.Equal("கவிதா முருகன்", f["ration.member2"]);
        Assert.False(f.ContainsKey("ration.member3"));
    }

    [Fact]
    public void Ration_card_type_is_read()
    {
        var f = Fields(new RationCardParser().Parse("குடும்ப அட்டை / FAMILY CARD\nNPHH\n333412345678", 0.8f));
        Assert.Equal("NPHH", f["ration.card_type"]);
    }

    [Fact]
    public void Each_card_side_keeps_only_its_details()
    {
        ExtractedField F(string k, string v) => new(k, v, FieldSource.Ocr, 0.8f);
        var read = new[]
        {
            F("name.ta", "கவிதா"), F("ration.card_no", "333412345678"), F("father.name.en", "X"),
            F("address.ta.street", "காந்தி தெரு"), F("address.pincode", "613001"), F("ration.member1", "கவிதா"),
        };
        Assert.Equal(["ration.card_no", "name.ta", "address.ta.street", "address.ta.pincode"],
            CardFields.Keep(DocumentType.RationCard, read, DocumentSide.Front).Select(f => f.Key));
        Assert.Equal(["ration.member1"], CardFields.Keep(DocumentType.RationCard, read, DocumentSide.Back).Select(f => f.Key));
        Assert.Equal(["name.ta"], CardFields.Keep(DocumentType.AadhaarCard, read, DocumentSide.Front).Select(f => f.Key));
        Assert.Equal(6, CardFields.Keep(DocumentType.PanCard, read).Count);   // other cards unchanged
    }
}
