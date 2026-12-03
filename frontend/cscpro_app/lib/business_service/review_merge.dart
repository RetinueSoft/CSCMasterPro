import '../core_engine/models.dart';

/// One value found for a field, and where it came from.
class Candidate {
  Candidate(this.value, this.source, this.confidence, this.documentId, this.fileName);
  final String value;
  final FieldSource source;
  final double confidence;
  final String? documentId;
  final String fileName;

  /// Aadhaar QR beats OCR; between OCR reads the clearer one wins.
  double get rank => switch (source) {
        FieldSource.operator => 3,
        FieldSource.aadhaarQr => 2 + confidence,
        _ => confidence,
      };
}

/// The review state of one profile field.
class ReviewRow {
  ReviewRow(this.key);

  final String key;
  String value = '';
  FieldSource source = FieldSource.operator;
  String? documentId;
  double? confidence;

  /// Value saved on the customer before this review (edit mode).
  String? savedValue;

  /// The operator typed or picked this value: scans never change it again.
  bool locked = false;
  final List<Candidate> candidates = [];

  /// Other values seen that differ from the current one (shown as "also read").
  List<Candidate> get alternatives {
    final seen = <String>{value.trim().toUpperCase()};
    return [for (final c in candidates) if (seen.add(c.value.trim().toUpperCase())) c];
  }

  bool get needsCheck => source == FieldSource.ocr && (confidence ?? 0) < 0.8;
  bool get changed => value.trim() != (savedValue ?? '').trim();

  void set(Candidate c) {
    value = c.value;
    source = c.source;
    confidence = c.confidence;
    documentId = c.documentId;
  }

  void typed(String text) {
    value = text;
    source = FieldSource.operator;
    confidence = null;
    documentId = null;
    locked = true;
  }
}

/// Merges scans into the review rows (see [ReviewRow]).
class ReviewMerge {
  ReviewMerge(List<FieldInfo> catalog, {Customer? existing}) {
    for (final f in catalog) {
      rows[f.key] = ReviewRow(f.key);
    }
    if (existing != null) {
      for (final f in existing.fields) {
        final row = rows[f.key];
        if (row == null) continue;
        row
          ..value = f.value
          ..savedValue = f.value
          ..source = f.source
          ..confidence = f.confidence
          ..documentId = f.sourceDocumentId;
      }
    }
  }

  final Map<String, ReviewRow> rows = {};

  void addScan(ScanResult scan) {
    for (final f in scan.fields) {
      final row = rows[f.key];
      if (row == null) continue;
      final candidate = Candidate(f.value, f.source, f.confidence, scan.scanId, scan.fileName);
      row.candidates.add(candidate);
      if (row.locked) continue;
      // A value already saved on the customer is not replaced silently: the new
      // reading shows as an alternative for the operator to pick.
      if (row.savedValue != null && row.savedValue!.isNotEmpty) continue;
      final best = row.candidates.reduce((a, b) => b.rank > a.rank ? b : a);
      row.set(best);
    }
  }

  /// Fields to send: every non-empty value, plus an empty value for a saved field
  /// the operator cleared (the server then removes it).
  List<FieldValue> toSave() => [
        for (final r in rows.values)
          if (r.value.trim().isNotEmpty || (r.savedValue?.isNotEmpty ?? false))
            FieldValue(r.key, r.value.trim(), r.source, r.documentId, r.confidence),
      ];
}
