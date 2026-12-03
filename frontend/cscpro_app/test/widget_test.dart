import 'package:cscpro_app/business_service/review_merge.dart';
import 'package:cscpro_app/core_engine/models.dart';
import 'package:flutter_test/flutter_test.dart';

final _catalog = [
  FieldInfo('name.en', 'Name', 'Person'),
  FieldInfo('dob', 'DOB', 'Person'),
  FieldInfo('pan', 'PAN', 'IDs'),
];

ScanResult _scan(String file, String id, List<ExtractedField> fields) => ScanResult(
      fileName: file,
      scanId: id,
      documentType: 'Unknown',
      qrFound: false,
      qrSignatureValid: null,
      aadhaarMasked: null,
      fullAadhaarRead: false,
      fields: fields,
      warnings: const [],
      ocrText: null,
    );

void main() {
  test('Aadhaar QR value wins over OCR, and OCR value shows as alternative', () {
    final m = ReviewMerge(_catalog)
      ..addScan(_scan('pan.jpg', 's1', [ExtractedField('name.en', 'RAJA KUMAR', FieldSource.ocr, 0.7)]))
      ..addScan(_scan('aadhaar.jpg', 's2', [ExtractedField('name.en', 'Raja Kumar M', FieldSource.aadhaarQr, 1)]));

    final row = m.rows['name.en']!;
    expect(row.value, 'Raja Kumar M');
    expect(row.source, FieldSource.aadhaarQr);
    expect(row.documentId, 's2');
    expect(row.alternatives.map((a) => a.value), ['RAJA KUMAR']);
  });

  test('typed value is never replaced by a later scan', () {
    final m = ReviewMerge(_catalog);
    m.rows['pan']!.typed('ABCPK1234F');
    m.addScan(_scan('pan.jpg', 's1', [ExtractedField('pan', 'ABCPK1234E', FieldSource.ocr, 0.95)]));
    expect(m.rows['pan']!.value, 'ABCPK1234F');
    expect(m.rows['pan']!.source, FieldSource.operator);
  });

  test('saved value stays; cleared saved field is sent empty; untouched empty is not sent', () {
    final existing = Customer('c1', 'Raja', null, '1992-08-15', null, false,
        [CustomerField('dob', '1992-08-15', FieldSource.operator, null, null), CustomerField('pan', 'ABCPK1234F', FieldSource.ocr, null, 0.9)], []);
    final m = ReviewMerge(_catalog, existing: existing)
      ..addScan(_scan('pan.jpg', 's1', [ExtractedField('dob', '1992-08-16', FieldSource.ocr, 0.9)]));

    expect(m.rows['dob']!.value, '1992-08-15');
    expect(m.rows['dob']!.alternatives.single.value, '1992-08-16');

    m.rows['pan']!.typed('');
    final sent = {for (final f in m.toSave()) f.key: f.value};
    expect(sent, {'dob': '1992-08-15', 'pan': ''});
  });

  test('low-confidence OCR needs a check', () {
    final m = ReviewMerge(_catalog)
      ..addScan(_scan('x.jpg', 's1', [ExtractedField('name.en', 'RAJ4', FieldSource.ocr, 0.5)]));
    expect(m.rows['name.en']!.needsCheck, isTrue);
  });
}
