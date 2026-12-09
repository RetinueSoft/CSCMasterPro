using CSCMasterPro.Domain.Common;
using CSCMasterPro.Domain.Dtos;
using O = CSCMasterPro.Domain.Dtos.DocumentOwners;

namespace CSCMasterPro.Infrastructure.Services;

/// The services the shop offers, IN THE SHOP'S PRIORITY ORDER (the order they are
/// built and shown). Codes and charges are from the public e-Sevai list
/// (docs/esevai-service-list.md).
///
/// The questions and documents below are only the STARTING DRAFTS: they are copied
/// once into the ServiceQuestions / QuestionOptions / ServiceDocuments tables
/// (ServiceContentService.SeedAsync). After that the tables are the source and the
/// admin edits them in Config > Services; changing a draft here does not change a
/// service that was already copied.
///
/// Rules (checked by <see cref="Problems"/> in a unit test):
///  - a question is asked only if its answer changes which required documents to upload;
///  - every document says whose it is (<see cref="DocumentOwners"/>).
public static class ServiceCatalog
{
    public const string Certificates = "Revenue certificates";
    public const string Pensions = "Pension schemes";
    public const string Education = "Education";
    public const string BirthDeath = "Birth & death";
    public const string Printing = "Printing";
    /// Services done on this PC only (no portal): the print services.
    public const string NoPortal = "none";

    public static readonly IReadOnlyList<string> Categories = [Certificates, Pensions, Education, BirthDeath, Printing];

    private static readonly IReadOnlyList<AnswerOption> YesNo = [new("yes", "Yes"), new("no", "No")];

    // Documents used by many services (the applicant's unless stated).
    private static DocumentRequirement Aadhaar => new("aadhaar", "Aadhaar card", "Or the e-Aadhaar print", FrontAndBack: true);
    private static DocumentRequirement RationCard => new("ration_card", "Family / ration card (smart card)", Whose: O.Family, FrontAndBack: true);
    private static DocumentRequirement Photo => new("photo", "Photo", "Passport size, recent");
    private static DocumentRequirement Signature => new("signature", "Signature", "On white paper");
    // Signed after the form is filled: asked for just before payment.
    private static DocumentRequirement SelfDeclaration(string what, string whose = O.Applicant) =>
        new("self_declaration", $"Self declaration - {what}", "Signed", Whose: whose, Stage: DocumentStages.BeforePayment);
    private static DocumentRequirement AgeProof => new("age_proof", "Age proof", "Birth certificate, school TC or 10th mark sheet");
    private static DocumentRequirement BankPassbook => new("bank_passbook", "Bank passbook (first page)", "For the pension amount");
    private static DocumentRequirement IncomeDeclaration => new("income_declaration", "Income declaration / income certificate", Whose: O.Family);

    /// The print service: pictures are scanned or picked in the app, cropped and turned, and laid out on
    /// sheets (A4 / A3) to print. No questions or documents: the pictures are not kept.
    private static ServiceDefinition Print(string code, string name, string description) =>
        new(code, code, name, Printing, NoPortal, description, null, 0, null, [], [], Verified: true);

    private static ServiceDefinition Rev(
        string code, string name, string category, decimal serviceCharge, string description,
        IReadOnlyList<ServiceQuestion> questions, IReadOnlyList<DocumentRequirement> documents) =>
        new(code, code, name, category, "tn.esevai", description, 0, serviceCharge, null, questions, documents, Verified: false);

    public static readonly IReadOnlyList<ServiceDefinition> All =
    [
        // 1
        Rev("REV-101", "Community Certificate", Certificates, 60,
            "Community (caste) certificate - BC / MBC / SC / ST etc.",
            [new("parent_has_certificate", "Does a parent or brother/sister already have a community certificate?", YesNo)],
            [
                Aadhaar, RationCard, Photo,
                new("parent_community_certificate", "Community certificate",
                    WhenQuestion: "parent_has_certificate", WhenAnswers: ["yes"], Whose: O.ParentOrSibling),
                new("school_record", "School TC or record showing the community",
                    WhenQuestion: "parent_has_certificate", WhenAnswers: ["no"]),
                SelfDeclaration("community", O.Parents),
            ]),

        // 2
        Rev("REV-102", "Nativity Certificate", Certificates, 60,
            "Certificate that the applicant is a native of Tamil Nadu.",
            [new("born_in_tn", "Was the applicant born in Tamil Nadu?", YesNo)],
            [
                Aadhaar, RationCard, Photo,
                new("birth_certificate", "Birth certificate", WhenQuestion: "born_in_tn", WhenAnswers: ["yes"]),
                new("school_tc", "School TC (studied in Tamil Nadu)"),
                new("residence_proof", "Proof of long residence in Tamil Nadu", "e.g. old ration card, property tax receipt",
                    WhenQuestion: "born_in_tn", WhenAnswers: ["no"], Whose: O.Family),
            ]),

        // 3
        Rev("REV-103", "Income Certificate", Certificates, 60,
            "Annual family income certificate. Issued in the earning member's name (e.g. the parent, "
            + "even when it is needed for a child); the child is added in the family details.",
            [
                new("occupation", "Applicant's occupation?",
                [
                    new("salaried", "Salaried (government / private)"),
                    new("business", "Business / self-employed"),
                    new("agriculture", "Agriculture"),
                    new("labour", "Daily wage / labour"),
                    new("none", "No regular income"),
                ]),
            ],
            [
                Aadhaar,
                new("ration_card", "Family / ration card (smart card)",
                    "Family details, including the child the certificate is for, are taken from this", Whose: O.Family,
                    FrontAndBack: true),
                Photo,
                new("salary_certificate", "Salary certificate / Form 16", "Latest, from the employer",
                    WhenQuestion: "occupation", WhenAnswers: ["salaried"]),
                new("business_proof", "Business income proof", "IT return or trade licence, if any", Optional: true,
                    WhenQuestion: "occupation", WhenAnswers: ["business"]),
                new("land_records", "Land records (patta / chitta)",
                    WhenQuestion: "occupation", WhenAnswers: ["agriculture"]),
                SelfDeclaration("income"),
            ]),

        // 4
        Rev("REV-104", "First Graduate Certificate", Certificates, 60,
            "Certificate that no one in the family has a degree, for fee concession.",
            [new("has_siblings", "Does the applicant have elder brothers/sisters?", YesNo)],
            [
                Aadhaar, RationCard, Photo,
                new("applicant_tc", "12th TC"),
                new("parents_education_proof", "Education proof / declaration", "TC or declaration that they are not graduates", Whose: O.Parents),
                new("siblings_education_proof", "Education proof", "TC showing they are not graduates",
                    WhenQuestion: "has_siblings", WhenAnswers: ["yes"], Whose: O.Siblings),
                SelfDeclaration("first graduate", O.Parents),
            ]),

        // 5
        Rev("REV-105", "Deserted Woman Certificate", Certificates, 60,
            "Certificate for a woman deserted by her husband.",
            [],
            [
                Aadhaar, RationCard, Photo,
                new("marriage_proof", "Marriage proof", "Marriage certificate or invitation / photo", Whose: O.Couple),
                new("husband_details", "Husband's Aadhaar or address details", Optional: true, Whose: O.Husband),
                new("desertion_proof", "Proof of desertion", "Police complaint / court papers, if any", Optional: true),
                SelfDeclaration("desertion"),
            ]),

        // 6
        Rev("REV-108", "Unemployment Certificate", Certificates, 60,
            "Certificate that the applicant is not employed.",
            [],
            [
                Aadhaar, RationCard, Photo,
                new("education_certificates", "Highest education certificate"),
                new("employment_registration", "Employment exchange registration card", Optional: true),
                SelfDeclaration("unemployment"),
            ]),

        // 7
        Rev("REV-109", "Widow Certificate", Certificates, 60,
            "Certificate for a widow.",
            [],
            [
                Aadhaar, Photo,
                new("husband_death_certificate", "Death certificate", Whose: O.Husband),
                new("marriage_proof", "Marriage proof", "Marriage registration certificate or any other document proving the marriage", Whose: O.Couple),
                // e-Sevai's "Other Documents" (optional).
                new("ration_card", "Family / ration card (smart card)", Optional: true, Whose: O.Family, FrontAndBack: true),
                SelfDeclaration("not remarried"),
            ]),

        // 8
        Rev("REV-115", "Other Backward Class (OBC) Certificate", Certificates, 60,
            "OBC certificate for central government purposes (non-creamy layer). Income is the parents'.",
            [new("parents_salaried", "Are the parents salaried employees?", YesNo)],
            [
                Aadhaar, RationCard, Photo,
                new("community_certificate", "Community certificate (state)"),
                new("parents_income_proof", "Salary certificate / Form 16", "Last 3 years",
                    WhenQuestion: "parents_salaried", WhenAnswers: ["yes"], Whose: O.Parents),
                new("parents_income_certificate", "Income certificate",
                    WhenQuestion: "parents_salaried", WhenAnswers: ["no"], Whose: O.Parents),
                SelfDeclaration("non-creamy layer", O.Parents),
            ]),

        // 9
        Rev("REV-114", "Legal Heir Certificate", Certificates, 60,
            "Certificate listing the legal heirs of a deceased person. The applicant is one of the heirs.",
            [new("heir_is_minor", "Is any legal heir under 18?", YesNo)],
            [
                new("death_certificate", "Death certificate", Whose: O.Deceased),
                new("deceased_aadhaar", "Aadhaar card / ration card", Whose: O.Deceased),
                Aadhaar, Photo,
                new("heirs_aadhaar", "Aadhaar card", Whose: O.EachHeir),
                new("heirs_list", "List of legal heirs with relationship", "Signed declaration"),
                new("guardian_aadhaar", "Aadhaar card", WhenQuestion: "heir_is_minor", WhenAnswers: ["yes"], Whose: O.Guardian),
            ]),

        // 10
        Rev("REV-116", "Residence Certificate", Certificates, 60,
            "Certificate of residence at the current address.",
            [new("house", "Is the house own or rented?", [new("own", "Own house"), new("rented", "Rented")])],
            [
                Aadhaar, RationCard, Photo,
                new("property_tax_receipt", "Property tax receipt / EB bill", WhenQuestion: "house", WhenAnswers: ["own"], Whose: O.Family),
                new("rental_agreement", "Rental agreement", WhenQuestion: "house", WhenAnswers: ["rented"]),
                new("owner_noc", "Letter / NOC", Optional: true, WhenQuestion: "house", WhenAnswers: ["rented"], Whose: O.HouseOwner),
            ]),

        // 11
        Rev("REV-120", "Unmarried Certificate", Certificates, 60,
            "Certificate that the applicant is not married.",
            [],
            [Aadhaar, RationCard, Photo, AgeProof, SelfDeclaration("unmarried")]),

        // 12
        Rev("REV-201", "Old Age Pension (IGNOPS)", Pensions, 10,
            "Indira Gandhi National Old Age Pension Scheme - 60 years and above.",
            [],
            [Aadhaar, RationCard, Photo, AgeProof, BankPassbook, IncomeDeclaration]),

        // 13
        new("TNE-501", "TNE-501", "Engineering Admission (TNEA) Registration", Education, "tn.esevai",
            "Tamil Nadu Engineering Admission B.E. / B.Tech online registration (the student applies).",
            null, 60, "Department fee: General Rs.500, OBC/SC/ST Rs.250",
            [
                new("first_graduate", "Claiming first graduate concession?", YesNo),
                new("studied_outside_tn", "Did the student study 8th-12th outside Tamil Nadu?", YesNo),
            ],
            [
                Aadhaar, Photo, Signature,
                new("marksheet_10", "10th mark sheet"), new("marksheet_12", "12th mark sheet"),
                new("community_certificate", "Community certificate"),
                new("first_graduate_certificate", "First graduate certificate", WhenQuestion: "first_graduate", WhenAnswers: ["yes"]),
                new("nativity_certificate", "Nativity certificate", WhenQuestion: "studied_outside_tn", WhenAnswers: ["yes"]),
            ], Verified: false),

        // 14
        new("COC-101", "COC-101", "Printing of Birth Certificate", BirthDeath, "tn.esevai",
            "Print a registered birth certificate (Corporation of Chennai). The applicant is the person asking for it.",
            0, 30, null,
            [],
            [
                Aadhaar,
                new("birth_details", "Birth details or registration number", "Hospital slip / old copy, if available",
                    Optional: true, Whose: O.PersonBorn),
            ], Verified: false),

        // 15
        new("COC-102", "COC-102", "Printing of Death Certificate", BirthDeath, "tn.esevai",
            "Print a registered death certificate (Corporation of Chennai). The applicant is the person asking for it.",
            0, 30, null,
            [],
            [
                Aadhaar,
                new("death_details", "Death details or registration number", "Hospital slip / old copy, if available",
                    Optional: true, Whose: O.Deceased),
            ], Verified: false),

        // 16
        Rev("REV-202", "Destitute Widow Pension (DWPS)", Pensions, 10,
            "Pension for destitute widows.",
            [],
            [
                Aadhaar, RationCard, Photo, AgeProof, BankPassbook,
                new("husband_death_certificate", "Death certificate", Whose: O.Husband),
                IncomeDeclaration,
            ]),

        // 17
        Rev("REV-203", "Destitute Deserted Woman Pension (DDWPS)", Pensions, 10,
            "Pension for destitute deserted women.",
            [],
            [
                Aadhaar, RationCard, Photo, AgeProof, BankPassbook,
                new("deserted_certificate", "Deserted woman certificate (REV-105)"),
                IncomeDeclaration,
            ]),

        // 18
        Rev("REV-204", "Unmarried Women Pension (UWPS)", Pensions, 10,
            "Pension for unmarried women.",
            [],
            [
                Aadhaar, RationCard, Photo, AgeProof, BankPassbook,
                new("unmarried_certificate", "Unmarried certificate (REV-120)"),
                IncomeDeclaration,
            ]),

        // 19
        Rev("REV-111", "Loss of Educational Records (Natural Disaster)", Certificates, 60,
            "Certificate for educational records lost in a natural disaster.",
            [],
            [
                Aadhaar, RationCard, Photo,
                new("records_details", "Details / copies of the lost records", "Any photocopy, school name, year", Optional: true),
                new("loss_proof", "Proof of loss in the disaster", "e.g. relief register, VAO letter", Optional: true, Whose: O.Family),
                SelfDeclaration("loss of records"),
            ]),

        // 20
        Rev("REV-113", "Inter-caste Marriage Certificate", Certificates, 60,
            "Certificate for couples of different communities.",
            [],
            [
                new("marriage_certificate", "Marriage registration certificate", Whose: O.Couple),
                new("husband_community_certificate", "Community certificate", Whose: O.Husband),
                new("wife_community_certificate", "Community certificate", Whose: O.Wife),
                new("husband_aadhaar", "Aadhaar card", Whose: O.Husband),
                new("wife_aadhaar", "Aadhaar card", Whose: O.Wife),
                new("couple_photo", "Photo together", Whose: O.Couple),
                RationCard,
            ]),

        // 21
        Rev("REV-117", "Small / Marginal Farmer Certificate", Certificates, 60,
            "Certificate of small or marginal farmer status.",
            [],
            [
                Aadhaar, RationCard, Photo,
                new("land_records", "Land records (patta / chitta / adangal)"),
                SelfDeclaration("total land held"),
            ]),

        // 22
        Rev("REV-118", "Solvency Certificate", Certificates, 60,
            "Certificate of the value of property held, for sureties and contracts.",
            [],
            [
                Aadhaar, RationCard, Photo,
                new("property_documents", "Property documents (sale deed / patta)"),
                new("encumbrance_certificate", "Encumbrance certificate (EC) of the property"),
                new("valuation", "Property valuation / guideline value", Optional: true),
            ]),

        // 23
        Rev("REV-119", "No Male Child Certificate", Certificates, 60,
            "Certificate that the family has no male child. The applicant is the parent.",
            [],
            [
                Aadhaar, RationCard, Photo,
                new("children_birth_certificates", "Birth certificates", Whose: O.Children),
                SelfDeclaration("no male child", O.Parents),
            ]),

        // Printing (this PC only)
        Print("PRT", "Print",
            "Print cards, photos and documents from a scan or picture on A4 or A3 sheets. Each card's front and back "
            + "(same card number) are merged side by side at real size; photos and documents are printed separately."),
    ];

    public static ServiceDefinition? Find(string key) => All.FirstOrDefault(s => s.Key == key);

    /// Checks the catalogue and its starting drafts with the same rules the editor uses.
    /// Run by a unit test so a bad edit fails the build.
    public static IEnumerable<string> Problems()
    {
        foreach (var s in All)
        {
            if (s.PortalKey != NoPortal && !PortalCatalog.IsKnown(s.PortalKey)) yield return $"{s.Key}: unknown portal {s.PortalKey}";
            if (!Categories.Contains(s.Category)) yield return $"{s.Key}: unknown category";
            var rules = ServiceContentRules.Normalize(s.Questions, s.Documents);
            foreach (var (where, error) in rules.Errors) yield return $"{s.Key} {where}: {error}";
            // Drafts must already have their final keys (nothing generated).
            if (!rules.Questions.Select(q => q.Key).SequenceEqual(s.Questions.Select(q => q.Key)) ||
                !rules.Documents.Select(d => d.Key).SequenceEqual(s.Documents.Select(d => d.Key)))
                yield return $"{s.Key}: duplicate question or document key";
        }
        if (All.GroupBy(s => s.Key).Any(g => g.Count() > 1)) yield return "duplicate service key";
    }
}
