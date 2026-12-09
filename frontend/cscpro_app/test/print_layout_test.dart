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
  test('a page with a card pair and a document packs them on A4 sheets', () async {
    final card = await _png(400, 252, 0xFF336699);
    final doc = await _png(1000, 1400, 0xFF339933);

    final sheets = await PrintLayout.page(
      [PageEntry.card(1, card, card), PageEntry.document(doc)],
      'A4',
      documentSize: 'Quarter page',
      documentCopies: 1,
    );

    expect(sheets, isNotEmpty);
    expect(sheets.first.sublist(1, 4), [0x50, 0x4E, 0x47]); // PNG
  });

  test('a document can be full page and copies take more sheets', () async {
    final doc = await _png(1000, 1400, 0xFF339933);
    final full = await PrintLayout.page([PageEntry.document(doc)], 'A4', documentCopies: 2);
    expect(full.length, 2);
  });

  test('a photo sheet is 4 x 6 inch: one photo 4 or 8, two photos 4 + 4, and more than 8 is refused', () async {
    final photo = await _png(350, 450, 0xFF993333);
    final other = await _png(350, 450, 0xFF339933);
    final eight = await PrintLayout.photoSheet([(photo, 8)]);
    final four = await PrintLayout.photoSheet([(photo, 4)]);
    final two = await PrintLayout.photoSheet([(photo, 4), (other, 4)]);
    for (final sheet in [eight, four, two]) {
      expect(sheet.sublist(1, 4), [0x50, 0x4E, 0x47]);
    }
    expect(PrintLayout.photoSheet([(photo, 5), (other, 4)]), throwsArgumentError); // 9 do not fit
  });

  test('each photo on a photo sheet has a pure black 1 px border, not grey', () async {
    final white = await _png(350, 450, 0xFFFFFFFF);
    final sheet = await PrintLayout.photoSheet([(white, 4)]);
    final image = await decode(sheet);
    final data = (await image.toByteData(format: ui.ImageByteFormat.rawRgba))!;
    var black = 0, other = 0;
    for (var i = 0; i < image.width * image.height; i++) {
      final r = data.getUint8(i * 4), g = data.getUint8(i * 4 + 1), b = data.getUint8(i * 4 + 2);
      if (r == 0 && g == 0 && b == 0) {
        black++;
      } else if (r < 250 || g < 250 || b < 250) {
        other++; // grey or smoothed edge
      }
    }
    expect(black, greaterThan(1000)); // 4 photos, each a rectangle of a few hundred pixels per side
    expect(other, 0);
  });

  test('an empty page is refused', () async {
    expect(PrintLayout.page([], 'A4'), throwsArgumentError);
  });
}
