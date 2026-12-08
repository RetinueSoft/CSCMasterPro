using System.Text;
using CSCMasterPro.Domain.Dtos;

namespace CSCMasterPro.Infrastructure.Services;

/// The one set of rules for a service's questions and documents, used when the admin
/// saves them and by the unit test that checks the starting drafts.
///  - a question is asked only if its answer changes which REQUIRED documents to upload;
///  - every document says whose it is;
///  - "only when" conditions point at a real question and real answers.
/// Empty keys / option values are filled from the text, so the editor can leave them blank.
public static class ServiceContentRules
{
    public record Result(
        IReadOnlyList<ServiceQuestion> Questions,
        IReadOnlyList<DocumentRequirement> Documents,
        Dictionary<string, string> Errors);

    public static Result Normalize(IReadOnlyList<ServiceQuestion> questions, IReadOnlyList<DocumentRequirement> documents)
    {
        var errors = new Dictionary<string, string>();
        var qKeys = new HashSet<string>();
        var qs = new List<ServiceQuestion>();

        for (var i = 0; i < questions.Count; i++)
        {
            var q = questions[i];
            var text = q.Text?.Trim() ?? "";
            if (text.Length == 0) { errors[$"questions.{i}"] = "Question text is required."; }
            var key = Unique(string.IsNullOrWhiteSpace(q.Key) ? Slug(text) : q.Key.Trim(), qKeys);

            var values = new HashSet<string>();
            var options = new List<AnswerOption>();
            foreach (var o in q.Options ?? [])
            {
                var label = o.Label?.Trim() ?? "";
                if (label.Length == 0) continue;
                options.Add(new AnswerOption(Unique(string.IsNullOrWhiteSpace(o.Value) ? Slug(label) : o.Value.Trim(), values), label));
            }
            if (options.Count < 2) errors.TryAdd($"questions.{i}", "Give at least two answers.");
            qs.Add(new ServiceQuestion(key, text, options));
        }

        var dKeys = new HashSet<string>();
        var ds = new List<DocumentRequirement>();
        var badCondition = new HashSet<int>();   // documents whose "only when" is broken
        for (var i = 0; i < documents.Count; i++)
        {
            var d = documents[i];
            var name = d.Name?.Trim() ?? "";
            if (name.Length == 0) errors[$"documents.{i}"] = "Document name is required.";
            var whose = string.IsNullOrWhiteSpace(d.Whose) ? DocumentOwners.Applicant : d.Whose;
            if (!DocumentOwners.Labels.ContainsKey(whose)) errors[$"documents.{i}"] = "Pick whose document it is.";

            var stage = string.IsNullOrWhiteSpace(d.Stage) ? DocumentStages.Start : d.Stage;
            if (!DocumentStages.Labels.ContainsKey(stage)) errors[$"documents.{i}"] = "Pick when the document is uploaded.";

            var key = Unique(string.IsNullOrWhiteSpace(d.Key) ? Slug(whose == DocumentOwners.Applicant ? name : $"{whose} {name}") : d.Key.Trim(), dKeys);

            string? when = string.IsNullOrWhiteSpace(d.WhenQuestion) ? null : d.WhenQuestion.Trim();
            var answers = (d.WhenAnswers ?? []).Where(a => !string.IsNullOrWhiteSpace(a)).Distinct().ToList();
            if (when is not null)
            {
                var q = qs.FirstOrDefault(x => x.Key == when);
                string? problem =
                    q is null ? "The question it depends on no longer exists."
                    : answers.Count == 0 ? "Pick the answer(s) that need this document."
                    : answers.Any(a => q.Options.All(o => o.Value != a)) ? "An answer it depends on no longer exists."
                    : null;
                if (problem is not null)
                {
                    errors[$"documents.{i}"] = problem;
                    badCondition.Add(i);
                }
            }
            else answers = [];

            ds.Add(new DocumentRequirement(key, name, string.IsNullOrWhiteSpace(d.Note) ? null : d.Note.Trim(),
                d.Optional, when, when is null ? null : answers, whose, d.FrontAndBack, stage, d.Reads));
        }

        for (var i = 0; i < qs.Count; i++)
            if (!ds.Where((d, j) => !badCondition.Contains(j)).Any(d => d.WhenQuestion == qs[i].Key && !d.Optional))
                errors.TryAdd($"questions.{i}",
                    "This question does not change any required document. Add a document that depends on it, or remove the question.");

        return new Result(qs, ds, errors);
    }

    /// "Applicant's occupation?" -> "applicants_occupation"
    public static string Slug(string text)
    {
        var sb = new StringBuilder();
        foreach (var c in text.ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(c)) sb.Append(c);
            else if (sb.Length > 0 && sb[^1] != '_') sb.Append('_');
            if (sb.Length >= 50) break;
        }
        var s = sb.ToString().Trim('_');
        return s.Length == 0 ? "item" : s;
    }

    private static string Unique(string key, HashSet<string> used)
    {
        var k = key;
        for (var n = 2; !used.Add(k); n++) k = $"{key}_{n}";
        return k;
    }
}
