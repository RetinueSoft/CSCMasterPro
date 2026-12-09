import 'dart:math' as math;
import 'dart:typed_data';
import 'dart:ui' as ui;

import 'package:flutter/material.dart';

import 'straighten.dart';

/// What the crop dialog gives back: the turn, then the part to keep (fractions of the turned
/// picture; null = all of it).
class CropResult {
  const CropResult(this.crop, this.turns, this.angle);
  final Rect? crop;
  final int turns;
  final double angle;
}

/// Turns, straightens and crops a picture: the box starts where the app found the card (or
/// around the whole picture); drag it to move, drag its corners to resize, or drag on the
/// picture to draw a new one. Turning puts the box around the card again. Pops a [CropResult].
class CropDialog extends StatefulWidget {
  const CropDialog({super.key, required this.bytes, this.initial, this.found, this.turns = 0, this.angle = 0});
  final Uint8List bytes;

  /// The crop picked before (fractions of the picture as turned), if any.
  final Rect? initial;
  final int turns;
  final double angle;

  /// Where the app found the card(s) on the picture (fractions); the biggest is used first.
  final List<Rect>? found;

  @override
  State<CropDialog> createState() => _CropDialogState();
}

class _CropDialogState extends State<CropDialog> {
  ui.Image? _image;
  late int _turns = widget.turns;
  late double _angle = widget.angle;
  Rect _box = const Rect.fromLTWH(0, 0, 1, 1);
  Offset? _drawFrom;

  double get _degrees => _turns * 90 + _angle;

  /// The biggest card found, as it lies on the picture turned as it is now.
  Rect? get _foundBox {
    final f = widget.found;
    final img = _image;
    if (f == null || f.isEmpty || img == null) return null;
    final biggest = f.reduce((a, b) => a.width * a.height >= b.width * b.height ? a : b);
    return rotateBox(biggest, img.width.toDouble(), img.height.toDouble(), _degrees);
  }

  @override
  void initState() {
    super.initState();
    ui.instantiateImageCodec(widget.bytes).then((c) => c.getNextFrame()).then((f) {
      if (!mounted) return;
      setState(() {
        _image = f.image;
        _box = widget.initial ?? _foundBox ?? const Rect.fromLTWH(0, 0, 1, 1);
      });
    });
  }

  /// Turned or straightened: the box goes around the card again on the turned picture.
  void _rotate(int turns, double angle) => setState(() {
        _turns = turns;
        _angle = angle;
        _box = _foundBox ?? const Rect.fromLTWH(0, 0, 1, 1);
      });

  Rect _clamp(Rect r) {
    final w = r.width.clamp(0.03, 1.0), h = r.height.clamp(0.03, 1.0);
    return Rect.fromLTWH(r.left.clamp(0.0, 1.0 - w), r.top.clamp(0.0, 1.0 - h), w, h);
  }

  @override
  Widget build(BuildContext context) {
    final size = MediaQuery.of(context).size;
    final img = _image;
    return Dialog(
      child: SizedBox(
        width: size.width * 0.8,
        height: size.height * 0.9,
        child: Column(children: [
          const ListTile(
            title: Text('Crop and turn'),
            subtitle: Text('Turn or straighten the picture first; the box goes around the card. Drag it to move, drag '
                'the corners to resize, or drag on the picture to draw a new box. Only what is inside is kept.'),
          ),
          const Divider(height: 1),
          Expanded(
            child: img == null
                ? const Center(child: CircularProgressIndicator())
                : Padding(
                    padding: const EdgeInsets.all(16),
                    child: LayoutBuilder(builder: (context, box) {
                      final turned = rotatedSize(img.width.toDouble(), img.height.toDouble(), _degrees);
                      final scale = math.min(box.maxWidth / turned.width, box.maxHeight / turned.height);
                      final w = turned.width * scale, h = turned.height * scale;
                      Offset frac(Offset p) => Offset((p.dx / w).clamp(0.0, 1.0), (p.dy / h).clamp(0.0, 1.0));
                      final r = _box;
                      Widget handle(Alignment a, Rect Function(Rect r, Offset d) move) => Align(
                            alignment: a,
                            child: GestureDetector(
                              onPanUpdate: (d) => setState(() => _box = _clamp(move(_box, Offset(d.delta.dx / w, d.delta.dy / h)))),
                              child: Container(
                                width: 16,
                                height: 16,
                                decoration: BoxDecoration(color: Colors.blue, border: Border.all(color: Colors.white, width: 2)),
                              ),
                            ),
                          );
                      return Center(
                        child: SizedBox(
                          width: w,
                          height: h,
                          child: GestureDetector(
                            onPanStart: (d) => _drawFrom = frac(d.localPosition),
                            onPanUpdate: (d) {
                              final from = _drawFrom;
                              if (from == null) return;
                              final nr = Rect.fromPoints(from, frac(d.localPosition));
                              if (nr.width > 0.02 && nr.height > 0.02) setState(() => _box = nr);
                            },
                            onPanEnd: (_) => _drawFrom = null,
                            child: Stack(children: [
                              Positioned.fill(child: RotatedPicture(image: img, degrees: _degrees)),
                              // Outside the box: darkened.
                              Positioned.fill(child: CustomPaint(painter: _Shade(Rect.fromLTWH(r.left * w, r.top * h, r.width * w, r.height * h)))),
                              Positioned(
                                left: r.left * w - 8,
                                top: r.top * h - 8,
                                width: r.width * w + 16,
                                height: r.height * h + 16,
                                child: Stack(children: [
                                  Positioned.fill(
                                    left: 8,
                                    top: 8,
                                    right: 8,
                                    bottom: 8,
                                    child: GestureDetector(
                                      onPanUpdate: (d) => setState(() => _box = _clamp(_box.shift(Offset(d.delta.dx / w, d.delta.dy / h)))),
                                      child: Container(decoration: BoxDecoration(border: Border.all(color: Colors.blue, width: 2))),
                                    ),
                                  ),
                                  handle(Alignment.topLeft, (b, d) => Rect.fromLTRB(b.left + d.dx, b.top + d.dy, b.right, b.bottom)),
                                  handle(Alignment.topRight, (b, d) => Rect.fromLTRB(b.left, b.top + d.dy, b.right + d.dx, b.bottom)),
                                  handle(Alignment.bottomLeft, (b, d) => Rect.fromLTRB(b.left + d.dx, b.top, b.right, b.bottom + d.dy)),
                                  handle(Alignment.bottomRight, (b, d) => Rect.fromLTRB(b.left, b.top, b.right + d.dx, b.bottom + d.dy)),
                                ]),
                              ),
                            ]),
                          ),
                        ),
                      );
                    }),
                  ),
          ),
          Padding(
            padding: const EdgeInsets.all(12),
            child: Row(children: [
              if (img != null) StraightenBar(turns: _turns, angle: _angle, onChanged: _rotate, dense: true, sliderWidth: 320),
              if (_foundBox != null)
                TextButton.icon(
                  onPressed: () => setState(() => _box = _foundBox!),
                  icon: const Icon(Icons.auto_fix_high, size: 18),
                  label: const Text('Find the card again'),
                ),
              TextButton(
                onPressed: () => setState(() => _box = const Rect.fromLTWH(0, 0, 1, 1)),
                child: const Text('Whole picture'),
              ),
              const Spacer(),
              TextButton(onPressed: () => Navigator.pop(context), child: const Text('Cancel')),
              const SizedBox(width: 8),
              FilledButton.icon(
                onPressed: img == null
                    ? null
                    : () => Navigator.pop(context, CropResult(_box.width > 0.995 && _box.height > 0.995 ? null : _box, _turns, _angle)),
                icon: const Icon(Icons.crop),
                label: const Text('Use this crop'),
              ),
            ]),
          ),
        ]),
      ),
    );
  }
}

class _Shade extends CustomPainter {
  _Shade(this.keep);
  final Rect keep;

  @override
  void paint(Canvas canvas, Size size) {
    final outside = Path()
      ..addRect(Offset.zero & size)
      ..addRect(keep)
      ..fillType = PathFillType.evenOdd;
    canvas.drawPath(outside, Paint()..color = Colors.black45);
  }

  @override
  bool shouldRepaint(_Shade old) => old.keep != keep;
}
