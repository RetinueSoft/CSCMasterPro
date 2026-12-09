import 'dart:typed_data';
import 'dart:ui' as ui;

import 'package:cscpro_app/foundation/print_layout.dart';
import 'package:flutter_test/flutter_test.dart';

Future<Uint8List> _png(int w, int h, int color) async {
  final recorder = ui.PictureRecorder();
  final canvas = ui.Canvas(recorder);
  canvas.drawRect(ui.Rect.fromLTWH(0, 0, w.toDouble(), h.toDouble()), ui.Paint()..color = ui.Color(color));
  final image = await recorder.endRecording().toImage(w, h);
  return (await image.toByteData(format: ui.ImageByteFormat.png))!.buffer.asUint8List();
}

void main() {
  test('a page with a card pair, photos and a document packs them on A4 sheets', () async {
    final card = await _png(400, 252, 0xFF336699);
    final photo = await _png(350, 450, 0xFF993333);
    final doc = await _png(1000, 1400, 0xFF339933);

    final sheets = await PrintLayout.page(
      [PageEntry.card(1, card, card), PageEntry.photo(photo), PageEntry.document(doc)],
      'A4',
      photoSize: photoSizes.values.first,
      photoCopies: 6,
      documentSize: 'Quarter page',
      documentCopies: 1,
    );

    expect(sheets, isNotEmpty);
    expect(sheets.first.sublist(1, 4), [0x50, 0x4E, 0x47]); // PNG
  });

  test('many photos spill onto more sheets and a document can be full page', () async {
    final photo = await _png(350, 450, 0xFF993333);
    final doc = await _png(1000, 1400, 0xFF339933);

    final many = await PrintLayout.page([PageEntry.photo(photo)], 'A4', photoSize: (35.0, 45.0), photoCopies: 60);
    final full = await PrintLayout.page([PageEntry.document(doc)], 'A4', documentCopies: 2);

    expect(many.length, 3); // 4 across x 5 down = 20 photos a sheet
    expect(full.length, 2); // two full-page copies = two sheets
  });

  test('an empty page is refused', () async {
    expect(PrintLayout.page([], 'A4'), throwsArgumentError);
  });
}
