namespace CSCMasterPro.Domain.Entities;

/// A question asked before upload for one service. Asked only because its answer
/// changes which documents are needed (rule checked on save).
public class ServiceQuestionRow
{
    public Guid Id { get; set; }
    public string ServiceKey { get; set; } = "";
    public string Key { get; set; } = "";              // stable, referenced by documents
    public string Text { get; set; } = "";
    public int SortOrder { get; set; }
    public List<QuestionOptionRow> Options { get; set; } = [];
}

public class QuestionOptionRow
{
    public Guid Id { get; set; }
    public Guid QuestionId { get; set; }
    public string Value { get; set; } = "";            // stable, referenced by documents
    public string Label { get; set; } = "";
    public int SortOrder { get; set; }
}

/// A document a service needs, and whose it is. With WhenQuestionKey set it is needed
/// only when that question's answer is one of WhenAnswers.
public class ServiceDocumentRow
{
    public Guid Id { get; set; }
    public string ServiceKey { get; set; } = "";
    public string Key { get; set; } = "";              // stable: upload slots refer to it
    public string Name { get; set; } = "";
    public string? Note { get; set; }
    public string Whose { get; set; } = "applicant";   // DocumentOwners key
    public bool Optional { get; set; }

    /// Both sides are needed (e.g. Aadhaar, smart ration card): two upload slots.
    public bool FrontAndBack { get; set; }
    /// Read (Aadhaar QR / OCR) when uploaded; off: kept as a picture only.
    public bool Ocr { get; set; }

    /// When it is uploaded: DocumentStages.Start (before the portal is filled) or
    /// DocumentStages.BeforePayment (e.g. the self declaration, signed after filling).
    public string Stage { get; set; } = "start";
    public string? WhenQuestionKey { get; set; }
    public List<string> WhenAnswers { get; set; } = [];
    public int SortOrder { get; set; }
}
