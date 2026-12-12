import 'dart:math' as math;
import 'dart:typed_data';
import 'dart:ui' as ui;

import 'package:flutter/material.dart';

import 'person_select_dialog.dart';
import 'straighten.dart';

/// The colour settings of a picture: brightness, contrast and saturation (0 = black and white).
class ColourFix {
  const ColourFix({this.brightness = 0, this.contrast = 1, this.saturation = 1});
  final double brightness; // -100..100, added to each colour (0..255 scale)
  final double contrast; // 0.5..2
  final double saturation; // 0..2
  bool get isPlain => brightness == 0 && contrast == 1 && saturation == 1;
  ColourFix copyWith({double? brightness, double? contrast, double? saturation}) =>
      ColourFix(brightness: brightness ?? this.brightness, contrast: contrast ?? this.contrast, saturation: saturation ?? this.saturation);

  /// A 4x5 colour matrix: saturation first, then contrast and brightness.
  List<double> get matrix {
    const r = 0.2126, g = 0.7152, b = 0.0722;
    final s = saturation;
    final sr = (1 - s) * r, sg = (1 - s) * g, sb = (1 - s) * b;
    // Saturation rows (identity at s = 1), scaled by the contrast; brightness is the offset.
    final c = contrast;
    // Contrast around mid grey (128): out = c * (in - 128) + 128 + brightness.
    final off = 128 * (1 - c) + brightness;
    return [
      (sr + s) * c, sg * c, sb * c, 0, off, //
      sr * c, (sg + s) * c, sb * c, 0, off, //
      sr * c, sg * c, (sb + s) * c, 0, off, //
      0, 0, 0, 1, 0,
    ];
  }
}

/// Opens a picture to edit: turn, straighten, crop, colour correction and, for a photo, the background colour. Pops the edited picture (PNG bytes),
/// or null when cancelled. Used for the pieces to print.
class PieceEditDialog extends StatefulWidget {
  const PieceEditDialog({super.key, required this.bytes, required this.title, this.aspect});
  final Uint8List bytes;
  final String title;

  /// Width / height the crop box is locked to (a passport photo: 35 / 45); null = any shape.
  final double? aspect;

  @override
  State<PieceEditDialog> createState() => _PieceEditDialogState();
}

class _PieceEditDialogState extends State<PieceEditDialog> {
  ui.Image? _image;
  int _turns = 0;
  double _angle = 0;
  Rect _box = const Rect.fromLTWH(0, 0, 1, 1);
  Offset? _drawFrom;
  ColourFix _fix = const ColourFix();
  bool _saving = false;

  /// Photos: the colour behind the person (null: the picture as it is), what the operator selected, and
  /// the person cut out by it.
  Color? _background;
  PersonSelection? _selection;
  ui.Image? _person;

  static const _backgrounds = {
    'White': Color(0xFFFFFFFF),
    'Light blue': Color(0xFFBFE0F5),
    'Blue': Color(0xFF2F6FD0),
    'Red': Color(0xFFC8102E),
    'Grey': Color(0xFFD9D9D9),
  };

  /// Opens the select tool; the new colour is used once a selection is made.
  Future<void> _select(Color colour) async {
    final made = await showDialog<(PersonSelection, ui.Image)>(
        context: context, builder: (_) => PersonSelectDialog(image: _image!, colour: colour, selection: _selection));
    if (made == null || !mounted) return;
    setState(() => (_selection = made.$1, _person = made.$2, _background = colour));
  }

  void _setBackground(Color? colour) {
    if (colour != null && _person == null) {
      _select(colour);
    } else {
      setState(() => _background = colour);
    }
  }

  double get _degrees => _turns * 90 + _angle;

  @override
  void initState() {
    super.initState();
    ui.instantiateImageCodec(widget.bytes).then((c) => c.getNextFrame()).then((f) {
      if (!mounted) return;
      setState(() {
        _image = f.image;
        if (widget.aspect != null) _box = _biggestBox(null);
      });
    });
  }

  /// Height / width of the box in fractions of the turned picture, so it has the locked shape in pixels.
  double get _k {
    final t = rotatedSize(_image!.width.toDouble(), _image!.height.toDouble(), _degrees);
    return t.width / (widget.aspect! * t.height);
  }

  /// The biggest box of the locked shape that fits the turned picture, around [center] (or its middle).
  Rect _biggestBox(Offset? center, {double? width}) {
    final k = _k;
    final w = math.min(width ?? 1.0, math.min(1.0, 1 / k));
    final h = w * k;
    final c = center ?? const Offset(0.5, 0.5);
    final left = (c.dx - w / 2).clamp(0.0, 1.0 - w), top = (c.dy - h / 2).clamp(0.0, 1.0 - h);
    return Rect.fromLTWH(left, top, w, h);
  }

  /// A box of the locked shape that grows from [anchor] (a corner) towards the left/right and up/down.
  Rect _anchored(Offset anchor, bool left, bool top, double w) {
    final k = _k;
    final maxW = math.min(left ? anchor.dx : 1 - anchor.dx, (top ? anchor.dy : 1 - anchor.dy) / k);
    final ww = w.clamp(0.03, math.max(0.03, maxW));
    final hh = ww * k;
    return Rect.fromLTRB(left ? anchor.dx - ww : anchor.dx, top ? anchor.dy - hh : anchor.dy, left ? anchor.dx : anchor.dx + ww,
        top ? anchor.dy : anchor.dy + hh);
  }

  Rect _clamp(Rect r) {
    final w = r.width.clamp(0.03, 1.0), h = r.height.clamp(0.03, 1.0);
    return Rect.fromLTWH(r.left.clamp(0.0, 1.0 - w), r.top.clamp(0.0, 1.0 - h), w, h);
  }

  /// Turning or straightening keeps the crop box where it is on the screen (it is not reset): the box
  /// is kept as fractions of the turned picture, so it stays in the same place while the picture turns.
  void _rotate(int turns, double angle) => setState(() {
        _turns = turns;
        _angle = angle;
        // A locked shape is fitted again to the turned picture (same centre and width where it can).
        if (widget.aspect != null) _box = _biggestBox(_box.center, width: _box.width);
      });

  /// Stretches the picture's own range to the full range (dark scans get lighter, pale ones stronger).
  Future<void> _auto() async {
    final img = _image!;
    final data = await img.toByteData(format: ui.ImageByteFormat.rawRgba);
    if (data == null) return;
    final step = math.max(1, (img.width * img.height) ~/ 40000);
    final hist = List<int>.filled(256, 0);
    var n = 0;
    for (var i = 0; i < img.width * img.height; i += step) {
      final o = i * 4;
      final lum = (data.getUint8(o) * 0.299 + data.getUint8(o + 1) * 0.587 + data.getUint8(o + 2) * 0.114).round();
      hist[lum.clamp(0, 255)]++;
      n++;
    }
    int percentile(double p) {
      var sum = 0;
      for (var v = 0; v < 256; v++) {
        sum += hist[v];
        if (sum >= n * p) return v;
      }
      return 255;
    }
    final lo = percentile(0.01), hi = percentile(0.99);
    if (hi - lo < 20) return;
    final c = (255 / (hi - lo)).clamp(0.5, 2.0);
    // The wanted result is out = c * (in - lo); the matrix is c * in + 128 * (1 - c) + brightness.
    final brightness = (-(lo * c) + 128 * (c - 1)).clamp(-100.0, 100.0);
    setState(() => _fix = ColourFix(brightness: brightness, contrast: c, saturation: _fix.saturation));
  }

  /// Bakes the turn, crop and colours into a new PNG at the picture's own resolution.
  Future<void> _use() async {
    final img = _image!;
    setState(() => _saving = true);
    try {
      final t = rotatedSize(img.width.toDouble(), img.height.toDouble(), _degrees);
      final cw = (_box.width * t.width).round().clamp(1, 8000), ch = (_box.height * t.height).round().clamp(1, 8000);
      final recorder = ui.PictureRecorder();
      final canvas = ui.Canvas(recorder);
      canvas.drawRect(Rect.fromLTWH(0, 0, cw.toDouble(), ch.toDouble()), Paint()..color = _background ?? Colors.white);
      canvas.translate(-_box.left * t.width, -_box.top * t.height);
      canvas.translate(t.width / 2, t.height / 2);
      canvas.rotate(_degrees * math.pi / 180);
      final paint = Paint()..filterQuality = FilterQuality.high;
      if (!_fix.isPlain) paint.colorFilter = ColorFilter.matrix(_fix.matrix);
      canvas.drawImage(_background == null ? img : _person!, Offset(-img.width / 2, -img.height / 2), paint);
      final out = await recorder.endRecording().toImage(cw, ch);
      final png = await out.toByteData(format: ui.ImageByteFormat.png);
      out.dispose();
      if (mounted) Navigator.pop(context, png!.buffer.asUint8List());
    } finally {
      if (mounted) setState(() => _saving = false);
    }
  }

  /// A labelled slider as long as the tools panel allows.
  Widget _slider(String label, double value, double min, double max, void Function(double) onChanged, {String? shown, Widget? trailing}) => Row(children: [
        SizedBox(width: 84, child: Text(label, style: const TextStyle(fontSize: 13))),
        Expanded(child: Slider(value: value.clamp(min, max), min: min, max: max, onChanged: onChanged)),
        SizedBox(width: 48, child: Text(shown ?? value.toStringAsFixed(1), textAlign: TextAlign.end, style: const TextStyle(fontSize: 13))),
        ?trailing,
      ]);

  /// The tools, on the right: turn, straighten, crop, colours.
  Widget _tools(ui.Image? img) => ListView(padding: const EdgeInsets.all(16), children: [
        Text('Turn and straighten', style: Theme.of(context).textTheme.titleSmall),
        Row(children: [
          IconButton(tooltip: 'Turn left (90°)', icon: const Icon(Icons.rotate_left), onPressed: img == null ? null : () => _rotate((_turns + 3) % 4, _angle)),
          IconButton(tooltip: 'Turn right (90°)', icon: const Icon(Icons.rotate_right), onPressed: img == null ? null : () => _rotate((_turns + 1) % 4, _angle)),
          const Spacer(),
          TextButton(onPressed: _turns == 0 && _angle == 0 ? null : () => _rotate(0, 0), child: const Text('Original')),
        ]),
        _slider('Straighten', _angle, -45, 45, (v) => _rotate(_turns, v), shown: '${_angle.toStringAsFixed(1)}°',
            trailing: StraightenSteps(angle: _angle, onChanged: (v) => _rotate(_turns, v))),
        const Divider(height: 28),
        if (widget.aspect != null) ...[
          Text('Background', style: Theme.of(context).textTheme.titleSmall),
          const SizedBox(height: 8),
          Wrap(spacing: 8, runSpacing: 4, children: [
            ChoiceChip(label: const Text('As it is'), selected: _background == null, onSelected: (_) => _setBackground(null)),
            for (final b in _backgrounds.entries)
              ChoiceChip(
                avatar: CircleAvatar(backgroundColor: b.value, radius: 9),
                showCheckmark: false,
                label: Text(b.key),
                selected: _background == b.value,
                onSelected: img == null ? null : (_) => _setBackground(b.value),
              ),
          ]),
          Align(
            alignment: Alignment.centerLeft,
            child: TextButton.icon(
              onPressed: img == null ? null : () => _select(_background ?? Colors.white),
              icon: const Icon(Icons.gesture, size: 18),
              label: Text(_person == null ? 'Select the person' : 'Change selection'),
            ),
          ),
          const Divider(height: 28),
        ],
        Text('Crop', style: Theme.of(context).textTheme.titleSmall),
        const SizedBox(height: 4),
        Text(
            widget.aspect == null
                ? 'Drag the box to move it, its corners to resize, or draw a new box on the picture.'
                : 'The box is always the 35 × 45 mm shape of a passport photo. Drag it to move it, or its corners to make it bigger or smaller.',
            style: const TextStyle(fontSize: 12)),
        Align(
          alignment: Alignment.centerLeft,
          child: TextButton(
            onPressed: _image == null ? null : () => setState(() => _box = widget.aspect == null ? const Rect.fromLTWH(0, 0, 1, 1) : _biggestBox(null)),
            child: Text(widget.aspect == null ? 'Whole picture' : 'Biggest 35 × 45 box'),
          ),
        ),
        const Divider(height: 28),
        Text('Colour correction', style: Theme.of(context).textTheme.titleSmall),
        _slider('Brightness', _fix.brightness, -100, 100, (v) => setState(() => _fix = _fix.copyWith(brightness: v)), shown: _fix.brightness.round().toString()),
        _slider('Contrast', _fix.contrast, 0.5, 2, (v) => setState(() => _fix = _fix.copyWith(contrast: v))),
        _slider('Colour', _fix.saturation, 0, 2, (v) => setState(() => _fix = _fix.copyWith(saturation: v))),
        const SizedBox(height: 4),
        Wrap(spacing: 8, runSpacing: 4, children: [
          OutlinedButton.icon(onPressed: img == null ? null : _auto, icon: const Icon(Icons.auto_fix_high, size: 18), label: const Text('Auto')),
          OutlinedButton.icon(
            onPressed: () => setState(() => _fix = _fix.copyWith(saturation: 0)),
            icon: const Icon(Icons.filter_b_and_w, size: 18),
            label: const Text('Black & white'),
          ),
          TextButton(onPressed: _fix.isPlain ? null : () => setState(() => _fix = const ColourFix()), child: const Text('Reset colours')),
        ]),
      ]);

  /// The picture with its crop box (left side, as large as the dialog allows).
  Widget _picture(ui.Image img) => Padding(
        padding: const EdgeInsets.all(16),
        child: LayoutBuilder(builder: (context, box) {
          final turned = rotatedSize(img.width.toDouble(), img.height.toDouble(), _degrees);
          final scale = math.min(box.maxWidth / turned.width, box.maxHeight / turned.height);
          final w = turned.width * scale, h = turned.height * scale;
          Offset frac(Offset p) => Offset((p.dx / w).clamp(0.0, 1.0), (p.dy / h).clamp(0.0, 1.0));
          final r = _box;
          Rect resized(Alignment a, Rect raw) {
            // The shape is locked: the corner opposite the one dragged stays, the width follows the drag.
            if (widget.aspect == null) return _clamp(raw);
            final left = a.x < 0, top = a.y < 0;
            final anchor = Offset(left ? raw.right : raw.left, top ? raw.bottom : raw.top);
            return _anchored(anchor, left, top, raw.width);
          }
          Widget handle(Alignment a, Rect Function(Rect r, Offset d) move) => Align(
                alignment: a,
                child: GestureDetector(
                  onPanUpdate: (d) => setState(() => _box = resized(a, move(_box, Offset(d.delta.dx / w, d.delta.dy / h)))),
                  child: Container(
                    width: 16,
                    height: 16,
                    decoration: BoxDecoration(color: Colors.blue, border: Border.all(color: Colors.white, width: 2)),
                  ),
                ),
              );
          Widget picture = RotatedPicture(
              image: _background == null ? img : _person!, degrees: _degrees, fill: _background == null ? Colors.white : Colors.transparent);
          if (!_fix.isPlain) picture = ColorFiltered(colorFilter: ColorFilter.matrix(_fix.matrix), child: picture);
          // The new colour stays as chosen: colour correction changes the person only.
          if (_background != null) picture = ColoredBox(color: _background!, child: picture);
          return Center(
            child: SizedBox(
              width: w,
              height: h,
              child: GestureDetector(
                onPanStart: (d) => _drawFrom = frac(d.localPosition),
                onPanUpdate: (d) {
                  final from = _drawFrom;
                  if (from == null) return;
                  final to = frac(d.localPosition);
                  final nr = Rect.fromPoints(from, to);
                  if (widget.aspect != null) {
                    if (nr.width > 0.02) setState(() => _box = _anchored(from, to.dx < from.dx, to.dy < from.dy, nr.width));
                  } else if (nr.width > 0.02 && nr.height > 0.02) {
                    setState(() => _box = nr);
                  }
                },
                onPanEnd: (_) => _drawFrom = null,
                child: Stack(children: [
                  Positioned.fill(child: picture),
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
      );

  @override
  Widget build(BuildContext context) {
    final size = MediaQuery.of(context).size;
    final img = _image;
    return Dialog(
      insetPadding: const EdgeInsets.all(16),
      child: SizedBox(
        width: size.width * 0.95,
        height: size.height * 0.94,
        child: Column(children: [
          ListTile(
            title: Text('Edit: ${widget.title}'),
            trailing: IconButton(icon: const Icon(Icons.close), onPressed: () => Navigator.pop(context)),
          ),
          const Divider(height: 1),
          Expanded(
            // The picture is the big part on the left; the tools are on the right.
            child: Row(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
              Expanded(child: img == null ? const Center(child: CircularProgressIndicator()) : _picture(img)),
              const VerticalDivider(width: 1),
              SizedBox(width: 400, child: _tools(img)),
            ]),
          ),
          const Divider(height: 1),
          Padding(
            padding: const EdgeInsets.all(12),
            child: Row(children: [
              const Spacer(),
              TextButton(onPressed: () => Navigator.pop(context), child: const Text('Cancel')),
              const SizedBox(width: 8),
              FilledButton.icon(
                onPressed: img == null || _saving ? null : _use,
                icon: const Icon(Icons.check),
                label: Text(_saving ? 'Saving…' : 'Use this'),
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
