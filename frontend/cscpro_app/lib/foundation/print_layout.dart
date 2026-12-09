import 'dart:math' as math;
import 'dart:typed_data';
import 'dart:ui' as ui;

/// Paper sizes in millimetres (portrait).
const paperSizes = {'A4': (210.0, 297.0), 'A3': (297.0, 420.0)};

/// Photo paper: 4 × 6 inch ("6x4"), portrait. Photos print on it, not on A4 / A3.
const photoPaper = '6×4';
const photoPaperSize = (101.6, 152.4);

/// The CSS page size for printing a sheet of this paper.
/// The sheet's size in millimetres (portrait): width, height.
(double, double) paperMm(String paper) => paper == photoPaper ? photoPaperSize : paperSizes[paper]!;

String paperCss(String paper) => paper == photoPaper ? '4in 6in' : '$paper portrait';

/// The passport photo: 35 × 45 mm (the only size).
const photoWidthMm = 35.0;
const photoHeightMm = 45.0;

/// A real ID card (CR80): 85.6 × 54 mm.
const cardWidthMm = 85.6;
const cardHeightMm = 54.0;

const _dpi = 300.0;
double _px(double mm) => mm / 25.4 * _dpi;

/// One placed picture on a sheet: the picture, where (mm from the top left of the paper) and how it fits.
class _Placed {
  _Placed(this.image, this.x, this.y, this.w, this.h, {this.cover = false, this.outline = false, this.turned = false, this.black = false});
  final ui.Image image;
  final double x, y, w, h;
  final bool cover; // fill the box, cutting what overflows (photos); false: the whole picture, centred
  final bool outline; // a thin cut line round it
  final bool black; // the cut line is pure black, 1 px (photos); false: thin grey
  final bool turned; // the picture is turned a quarter clockwise inside the box (a portrait photo in a landscape cell)
}

/// A decoded picture to place.
Future<ui.Image> decode(Uint8List bytes) async => (await ui.instantiateImageCodec(bytes)).getNextFrame().then((f) => f.image);

/// Document sizes on a sheet: a fraction of the printable area.
const documentSizes = ['Full page', 'Half page', 'Quarter page'];

/// A piece of a print page: what it is and its picture.
class PageEntry {
  PageEntry.card(this.number, this.front, this.back)
      : kind = 'card',
        bytes = null;
  PageEntry.document(this.bytes)
      : kind = 'document',
        number = 0,
        front = null,
        back = null;
  final String kind; // card / document
  final int number; // card number
  final Uint8List? front, back; // card sides
  final Uint8List? bytes; // document
}

/// A rectangle block to place: one or two pictures laid inside it.
class _Block {
  _Block(this.w, this.h, this.parts);
  final double w, h;
  final List<_Placed> parts; // positions relative to the block
}

/// Lays out [pictures] on sheets of [paper] and returns each sheet as a PNG (300 dpi).
/// Throws [ArgumentError] when nothing can be placed.
class PrintLayout {
  /// One print page: the cards (front and back of a number merged side by side at real size) and the documents ([documentCopies] of each at [documentSize]),
  /// packed in rows on [paper]. Takes as many sheets as it needs.
  static Future<List<Uint8List>> page(
    List<PageEntry> entries,
    String paper, {
    String documentSize = 'Full page',
    int documentCopies = 1,
  }) async {
    final (pw, ph) = paperSizes[paper]!;
    const margin = 10.0, gap = 4.0;
    final blocks = <_Block>[];
    for (final e in entries) {
      switch (e.kind) {
        case 'card':
          final both = e.front != null && e.back != null;
          final parts = <_Placed>[];
          if (e.front != null) parts.add(_Placed(await decode(e.front!), 0, 0, cardWidthMm, cardHeightMm));
          if (e.back != null) parts.add(_Placed(await decode(e.back!), both ? cardWidthMm + gap : 0, 0, cardWidthMm, cardHeightMm));
          blocks.add(_Block(both ? cardWidthMm * 2 + gap : cardWidthMm, cardHeightMm, parts));
        default:
          final img = await decode(e.bytes!);
          final fullW = pw - 2 * margin, fullH = ph - 2 * margin;
          final (cw, ch) = switch (documentSize) {
            'Half page' => (fullW, (fullH - gap) / 2),
            'Quarter page' => ((fullW - gap) / 2, (fullH - gap) / 2),
            _ => (fullW, fullH),
          };
          final scale = _min(cw / img.width, ch / img.height);
          final w = img.width * scale, h = img.height * scale;
          for (var i = 0; i < documentCopies; i++) {
            blocks.add(_Block(cw, ch, [_Placed(img, (cw - w) / 2, (ch - h) / 2, w, h)]));
          }
      }
    }
    if (blocks.isEmpty) throw ArgumentError('Nothing to print on this page.');
    for (final b in blocks) {
      if (b.w > pw - 2 * margin || b.h > ph - 2 * margin) throw ArgumentError('A piece does not fit on this paper.');
    }

    // Rows left to right, then sheets top to bottom; each row is centred.
    final sheets = <List<_Placed>>[[]];
    var y = margin;
    var row = <_Block>[];
    var rowW = 0.0, rowH = 0.0;
    void flush() {
      if (row.isEmpty) return;
      if (y + rowH > ph - margin && sheets.last.isNotEmpty) {
        sheets.add([]);
        y = margin;
      }
      var x = (pw - rowW) / 2;
      for (final b in row) {
        for (final p in b.parts) {
          sheets.last.add(_Placed(p.image, x + p.x, y + p.y, p.w, p.h, cover: p.cover, outline: p.outline));
        }
        x += b.w + gap;
      }
      y += rowH + gap;
      row = [];
      rowW = 0;
      rowH = 0;
    }

    for (final b in blocks) {
      final next = row.isEmpty ? b.w : rowW + gap + b.w;
      if (row.isNotEmpty && next > pw - 2 * margin) flush();
      rowW = row.isEmpty ? b.w : rowW + gap + b.w;
      row.add(b);
      if (b.h > rowH) rowH = b.h;
    }
    flush();
    return _render(sheets, pw, ph);
  }

  /// One card as one picture, without a page: the front and back side by side at real size (300 dpi), no border and
  /// no paper around them. Either side may be missing.
  static Future<Uint8List> cardImage(Uint8List? front, Uint8List? back) async {
    final w = _px(cardWidthMm).round(), h = _px(cardHeightMm).round(), gap = _px(4).round();
    final both = front != null && back != null;
    final width = both ? w * 2 + gap : w;
    final recorder = ui.PictureRecorder();
    final canvas = ui.Canvas(recorder, ui.Rect.fromLTWH(0, 0, width.toDouble(), h.toDouble()));
    canvas.drawRect(ui.Rect.fromLTWH(0, 0, width.toDouble(), h.toDouble()), ui.Paint()..color = const ui.Color(0xFFFFFFFF));
    final paint = ui.Paint()..filterQuality = ui.FilterQuality.high;
    var x = 0.0;
    for (final side in [front, back]) {
      if (side == null) continue;
      final image = await decode(side);
      canvas.drawImageRect(image, ui.Rect.fromLTWH(0, 0, image.width.toDouble(), image.height.toDouble()),
          ui.Rect.fromLTWH(x, 0, w.toDouble(), h.toDouble()), paint);
      x += w + gap;
    }
    final out = await recorder.endRecording().toImage(width, h);
    final data = await out.toByteData(format: ui.ImageByteFormat.png);
    out.dispose();
    return data!.buffer.asUint8List();
  }

  /// Most photos on one 4 x 6 inch sheet (2 across, 4 down).
  static const photosPerSheet = 8;

  /// One 4 x 6 inch sheet of one or more photos: each photo [qty] copies, turned a quarter so the portrait photo
  /// fills a landscape cell. 2 across and up to 4 down, filled from the top left photo after photo (4 + 4 copies =
  /// the first photo in the top two rows, the second in the next two). Throws when more than 8 are asked.
  static Future<Uint8List> photoSheet(List<(Uint8List, int)> photos) async {
    final (pw, ph) = photoPaperSize;
    const cellW = photoHeightMm, cellH = photoWidthMm; // the photo is turned: its height runs across
    const colGap = 4.0, rowGap = 2.5;
    const margin = 2.4;
    final cols = ((pw - 2 * 3.0 + colGap) / (cellW + colGap) + 1e-6).floor();
    final rows = ((ph - 2 * margin + rowGap) / (cellH + rowGap) + 1e-6).floor();
    if (cols < 1 || rows < 1) throw ArgumentError('The photo does not fit on 4 x 6 inch paper.');
    final total = photos.fold<int>(0, (sum, p) => sum + p.$2);
    if (total > cols * rows) throw ArgumentError('Only ${cols * rows} photos fit on one 4 x 6 inch sheet: lower the copies.');
    if (total < 1) throw ArgumentError('Nothing to print on this sheet.');
    final gridW = cols * cellW + (cols - 1) * colGap;
    final left = (pw - gridW) / 2;
    final placed = <_Placed>[];
    var n = 0;
    for (final (bytes, qty) in photos) {
      final image = await decode(bytes);
      for (var c = 0; c < qty; c++, n++) {
        placed.add(_Placed(image, left + (n % cols) * (cellW + colGap), margin + (n ~/ cols) * (cellH + rowGap), cellW, cellH,
            cover: true, outline: true, turned: true, black: true));
      }
    }
    return (await _render([placed], pw, ph)).single;
  }

  static double _min(double a, double b) => a < b ? a : b;

  static Future<List<Uint8List>> _render(List<List<_Placed>> pages, double pw, double ph) async {
    if (pages.isEmpty) throw ArgumentError('Nothing to print.');
    final out = <Uint8List>[];
    final width = _px(pw).round(), height = _px(ph).round();
    for (final page in pages) {
      final recorder = ui.PictureRecorder();
      final canvas = ui.Canvas(recorder, ui.Rect.fromLTWH(0, 0, width.toDouble(), height.toDouble()));
      canvas.drawRect(ui.Rect.fromLTWH(0, 0, width.toDouble(), height.toDouble()), ui.Paint()..color = const ui.Color(0xFFFFFFFF));
      final paint = ui.Paint()..filterQuality = ui.FilterQuality.high;
      for (final p in page) {
        final dst = ui.Rect.fromLTWH(_px(p.x), _px(p.y), _px(p.w), _px(p.h));
        var src = ui.Rect.fromLTWH(0, 0, p.image.width.toDouble(), p.image.height.toDouble());
        // A turned picture is drawn in a frame turned a quarter clockwise: its width runs along the box height.
        final frameW = p.turned ? p.h : p.w, frameH = p.turned ? p.w : p.h;
        if (p.cover) {
          // Keep the picture's proportions: cut the overflow equally from both sides.
          final boxRatio = frameW / frameH, imgRatio = src.width / src.height;
          if (imgRatio > boxRatio) {
            final cut = src.width - src.height * boxRatio;
            src = ui.Rect.fromLTWH(cut / 2, 0, src.width - cut, src.height);
          } else {
            final cut = src.height - src.width / boxRatio;
            src = ui.Rect.fromLTWH(0, cut / 2, src.width, src.height - cut);
          }
        }
        if (p.turned) {
          canvas.save();
          canvas.translate(dst.center.dx, dst.center.dy);
          canvas.rotate(math.pi / 2);
          canvas.drawImageRect(p.image, src, ui.Rect.fromCenter(center: ui.Offset.zero, width: dst.height, height: dst.width), paint);
          canvas.restore();
        } else {
          canvas.drawImageRect(p.image, src, dst, paint);
        }
        if (p.outline) {
          if (p.black) {
            // Pure black, exactly 1 px: on whole pixels, not smoothed, so it prints sharp and not grey.
            final line = ui.Rect.fromLTRB(
                dst.left.roundToDouble() + 0.5, dst.top.roundToDouble() + 0.5, dst.right.roundToDouble() - 0.5, dst.bottom.roundToDouble() - 0.5);
            canvas.drawRect(
                line,
                ui.Paint()
                  ..style = ui.PaintingStyle.stroke
                  ..strokeWidth = 1
                  ..isAntiAlias = false
                  ..color = const ui.Color(0xFF000000));
          } else {
            canvas.drawRect(
                dst,
                ui.Paint()
                  ..style = ui.PaintingStyle.stroke
                  ..strokeWidth = 1.5
                  ..color = const ui.Color(0xFF9E9E9E));
          }
        }
      }
      final image = await recorder.endRecording().toImage(width, height);
      final data = await image.toByteData(format: ui.ImageByteFormat.png);
      image.dispose();
      out.add(data!.buffer.asUint8List());
    }
    return out;
  }
}
