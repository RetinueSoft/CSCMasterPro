import 'dart:async';
import 'dart:math' as math;
import 'dart:typed_data';
import 'dart:ui' as ui;

import 'package:flutter/material.dart';

/// What the operator selected on a photo, kept so the tool can be opened again.
class PersonSelection {
  const PersonSelection(this.mask, this.shrink, this.soft, this.hair);

  /// One value per pixel: 1 = the person, 0 = background.
  final Uint8List mask;
  final int shrink; // pixels taken off the edge, so no rim of the old background stays
  final double soft; // softness of the cut edge in pixels (a feather)
  final double hair; // 0..100, how much dark hair is brought back around the head (0 = off)
}

/// The photo's pixels and the selection work on them.
class _Photo {
  _Photo(this.width, this.height, this.rgba);
  final int width;
  final int height;
  final Uint8List rgba;

  static Future<_Photo> of(ui.Image image) async {
    final data = (await image.toByteData(format: ui.ImageByteFormat.rawStraightRgba))!;
    return _Photo(image.width, image.height, data.buffer.asUint8List());
  }

  bool _near(int pixel, List<int> colour, int tolerance) {
    final r = rgba[pixel * 4] - colour[0], g = rgba[pixel * 4 + 1] - colour[1], b = rgba[pixel * 4 + 2] - colour[2];
    return r * r + g * g + b * b <= tolerance * tolerance * 3;
  }

  /// Sets [value] on every pixel of about [colour] that is joined to one of the [seeds] (a magic wand).
  void flood(Uint8List mask, Iterable<int> seeds, List<int> colour, int tolerance, int value) {
    final done = Uint8List(width * height);
    final todo = <int>[];
    void add(int p) {
      if (done[p] != 0) return;
      done[p] = 1;
      if (_near(p, colour, tolerance)) todo.add(p);
    }

    seeds.forEach(add);
    while (todo.isNotEmpty) {
      final p = todo.removeLast();
      mask[p] = value;
      final x = p % width;
      if (x > 0) add(p - 1);
      if (x < width - 1) add(p + 1);
      if (p >= width) add(p - width);
      if (p < width * (height - 1)) add(p + width);
    }
  }

  /// The colour around one pixel (3 x 3), so a click on a speck still takes the wall's colour.
  List<int> colourAt(int x, int y) {
    final sum = [0, 0, 0];
    var n = 0;
    for (var j = math.max(0, y - 1); j <= math.min(height - 1, y + 1); j++) {
      for (var i = math.max(0, x - 1); i <= math.min(width - 1, x + 1); i++) {
        for (var k = 0; k < 3; k++) {
          sum[k] += rgba[(j * width + i) * 4 + k];
        }
        n++;
      }
    }
    return [for (final s in sum) s ~/ n];
  }

  /// The first guess: the colour seen most along the top and the upper sides is the background.
  Uint8List autoSelect(int tolerance) {
    final edge = <int>[
      for (var x = 0; x < width; x++) x + width * math.min(2, height - 1),
      for (var y = 0; y < height * 0.6; y++) ...[y * width + math.min(2, width - 1), y * width + math.max(0, width - 3)],
    ];
    final colour = [
      for (var k = 0; k < 3; k++) ([for (final p in edge) rgba[p * 4 + k]]..sort())[edge.length ~/ 2],
    ];
    final mask = Uint8List(width * height)..fillRange(0, width * height, 1);
    // From the very border inwards (the seeds above sit two pixels in).
    flood(mask, [
      for (var x = 0; x < width; x++) x,
      for (var y = 0; y < height; y++) ...[y * width, y * width + width - 1],
      ...edge,
    ], colour, tolerance, 0);
    return mask;
  }

  /// Sets [value] inside the closed line [points] (a lasso).
  void fillShape(Uint8List mask, List<Offset> points, int value) {
    for (var y = 0; y < height; y++) {
      final cy = y + 0.5;
      final cuts = <double>[];
      for (var i = 0; i < points.length; i++) {
        final a = points[i], b = points[(i + 1) % points.length];
        if ((a.dy <= cy) != (b.dy <= cy)) cuts.add(a.dx + (cy - a.dy) / (b.dy - a.dy) * (b.dx - a.dx));
      }
      cuts.sort();
      for (var i = 0; i + 1 < cuts.length; i += 2) {
        for (var x = math.max(0, cuts[i].round()); x < math.min(width, cuts[i + 1].round()); x++) {
          mask[y * width + x] = value;
        }
      }
    }
  }

  /// How many selected pixels lie in the square of [radius] around each pixel.
  Int32List _counts(Uint8List mask) {
    final sums = Int32List((width + 1) * (height + 1));
    for (var y = 0; y < height; y++) {
      var row = 0;
      for (var x = 0; x < width; x++) {
        row += mask[y * width + x];
        sums[(y + 1) * (width + 1) + x + 1] = sums[y * (width + 1) + x + 1] + row;
      }
    }
    return sums;
  }

  (int, int) _around(Int32List sums, int x, int y, int radius) {
    final l = math.max(0, x - radius), r = math.min(width, x + radius + 1);
    final t = math.max(0, y - radius), b = math.min(height, y + radius + 1);
    final w = width + 1;
    return (sums[b * w + r] - sums[t * w + r] - sums[b * w + l] + sums[t * w + l], (r - l) * (b - t));
  }

  /// The selection as 0..255 with its edge feathered: a Gaussian blur of [radius] pixels, across then down.
  Uint8List _feather(Uint8List mask, double radius) {
    final out = Uint8List(width * height);
    for (var i = 0; i < out.length; i++) {
      out[i] = mask[i] * 255;
    }
    if (radius <= 0) return out;
    final reach = (radius * 2).ceil();
    final weights = [for (var d = -reach; d <= reach; d++) math.exp(-d * d / (2 * radius * radius))];
    final total = weights.reduce((a, b) => a + b);
    final across = Float32List(width * height);
    for (var y = 0; y < height; y++) {
      for (var x = 0; x < width; x++) {
        var sum = 0.0;
        for (var d = -reach; d <= reach; d++) {
          sum += out[y * width + (x + d).clamp(0, width - 1)] * weights[d + reach];
        }
        across[y * width + x] = sum / total;
      }
    }
    for (var y = 0; y < height; y++) {
      for (var x = 0; x < width; x++) {
        var sum = 0.0;
        for (var d = -reach; d <= reach; d++) {
          sum += across[(y + d).clamp(0, height - 1) * width + x] * weights[d + reach];
        }
        out[y * width + x] = (sum / total).round().clamp(0, 255);
      }
    }
    return out;
  }

  /// How solid each pixel is (0..255): the selection with its edge taken in by [shrink] and softened, plus,
  /// around the head, the dark hair outside it (what Levels with a black point does on a copy of the head).
  Uint8List alpha(PersonSelection s) {
    var mask = s.mask;
    if (s.shrink > 0) {
      final sums = _counts(mask);
      final taken = Uint8List(width * height);
      for (var y = 0; y < height; y++) {
        for (var x = 0; x < width; x++) {
          final (n, all) = _around(sums, x, y, s.shrink);
          taken[y * width + x] = n == all ? 1 : 0;
        }
      }
      mask = taken;
    }
    final sums = _counts(mask);
    final out = _feather(mask, s.soft);
    var top = height, bottom = 0;
    for (var y = 0; y < height; y++) {
      for (var x = 0; x < width; x++) {
        if (mask[y * width + x] == 1) {
          top = math.min(top, y);
          bottom = math.max(bottom, y);
        }
      }
    }
    if (s.hair <= 0 || bottom <= top) return out;
    final reach = math.max(2, width ~/ 14);
    final end = top + ((bottom - top) * 0.5).round(); // the head: the upper half of the person
    final black = s.hair * 2; // darker than this is hair
    for (var y = math.max(0, top - reach); y < end; y++) {
      for (var x = 0; x < width; x++) {
        final p = y * width + x;
        if (out[p] == 255 || _around(sums, x, y, reach).$1 == 0) continue;
        final light = rgba[p * 4] * 0.299 + rgba[p * 4 + 1] * 0.587 + rgba[p * 4 + 2] * 0.114;
        final a = (((black + 25 - light) / 50).clamp(0.0, 1.0) * 255).round();
        if (a > out[p]) out[p] = a;
      }
    }
    return out;
  }

  Future<ui.Image> image(Uint8List pixels) {
    final done = Completer<ui.Image>();
    ui.decodeImageFromPixels(pixels, width, height, ui.PixelFormat.rgba8888, done.complete);
    return done.future;
  }

  /// The person alone, see-through elsewhere (colours already multiplied, as decodeImageFromPixels wants).
  Future<ui.Image> cutOut(Uint8List alpha) {
    final out = Uint8List(width * height * 4);
    for (var i = 0; i < width * height; i++) {
      for (var k = 0; k < 3; k++) {
        out[i * 4 + k] = rgba[i * 4 + k] * alpha[i] ~/ 255;
      }
      out[i * 4 + 3] = alpha[i];
    }
    return image(out);
  }

  /// What the tool shows: the result on [colour], or the photo with what will be removed tinted red.
  Future<ui.Image> view(Uint8List alpha, Color colour, {required bool tinted}) {
    final behind = [(colour.r * 255).round(), (colour.g * 255).round(), (colour.b * 255).round()];
    final out = Uint8List(width * height * 4);
    for (var i = 0; i < width * height; i++) {
      final a = alpha[i];
      for (var k = 0; k < 3; k++) {
        final c = rgba[i * 4 + k];
        final back = tinted ? (c + (k == 0 ? 255 : 0)) ~/ 2 : behind[k];
        out[i * 4 + k] = (c * a + back * (255 - a)) ~/ 255;
      }
      out[i * 4 + 3] = 255;
    }
    return image(out);
  }
}

/// Selects the person on a photo: the background is guessed first; the operator corrects it with a magic wand
/// or a lasso (remove or add back), and brings hair back with one slider. Pops the selection and the cut-out.
class PersonSelectDialog extends StatefulWidget {
  const PersonSelectDialog({super.key, required this.image, required this.colour, this.selection});
  final ui.Image image;
  final Color colour;
  final PersonSelection? selection;

  @override
  State<PersonSelectDialog> createState() => _PersonSelectDialogState();
}

class _PersonSelectDialogState extends State<PersonSelectDialog> {
  _Photo? _photo;
  Uint8List? _mask;
  ui.Image? _view;
  final _undo = <Uint8List>[];
  bool _lasso = false; // else the magic wand
  bool _add = false; // else remove
  bool _tinted = false;
  double _tolerance = 32;
  late double _shrink = (widget.selection?.shrink ?? 1).toDouble();
  late double _soft = widget.selection?.soft ?? 1.5;
  late double _hair = widget.selection?.hair ?? 45;
  final _line = <Offset>[]; // the lasso being drawn, in picture pixels

  PersonSelection get _selection => PersonSelection(_mask!, _shrink.round(), _soft, _hair);

  @override
  void initState() {
    super.initState();
    _Photo.of(widget.image).then((photo) {
      if (!mounted) return;
      _photo = photo;
      _mask = widget.selection?.mask ?? photo.autoSelect(_tolerance.round());
      _refresh();
    });
  }

  Future<void> _refresh() async {
    final photo = _photo!;
    final view = await photo.view(photo.alpha(_selection), widget.colour, tinted: _tinted);
    if (mounted) setState(() => _view = view);
  }

  /// A change to the selection, on a copy so that Undo goes back.
  void _change(void Function(Uint8List mask) edit) {
    _undo.add(_mask!);
    if (_undo.length > 20) _undo.removeAt(0);
    _mask = Uint8List.fromList(_mask!);
    edit(_mask!);
    _refresh();
    setState(() {});
  }

  void _wand(Offset at) {
    final photo = _photo!;
    final x = at.dx.floor().clamp(0, photo.width - 1), y = at.dy.floor().clamp(0, photo.height - 1);
    _change((mask) => photo.flood(mask, [y * photo.width + x], photo.colourAt(x, y), _tolerance.round(), _add ? 1 : 0));
  }

  void _lassoDone() {
    final points = [..._line];
    _line.clear();
    if (points.length > 2) {
      _change((mask) => _photo!.fillShape(mask, points, _add ? 1 : 0));
    } else {
      setState(() {});
    }
  }

  Widget _canvas() => LayoutBuilder(builder: (context, box) {
        final iw = widget.image.width.toDouble(), ih = widget.image.height.toDouble();
        final scale = math.min(box.maxWidth / iw, box.maxHeight / ih);
        Offset toImage(Offset p) => Offset((p.dx / scale).clamp(0.0, iw), (p.dy / scale).clamp(0.0, ih));
        return InteractiveViewer(
          panEnabled: false, // dragging draws the lasso; the mouse wheel zooms
          maxScale: 8,
          child: Center(
            child: SizedBox(
              width: iw * scale,
              height: ih * scale,
              child: MouseRegion(
                cursor: SystemMouseCursors.precise,
                child: GestureDetector(
                  onTapUp: _lasso ? null : (d) => _wand(toImage(d.localPosition)),
                  onPanStart: !_lasso ? null : (d) => setState(() => _line..clear()..add(toImage(d.localPosition))),
                  onPanUpdate: !_lasso ? null : (d) => setState(() => _line.add(toImage(d.localPosition))),
                  onPanEnd: !_lasso ? null : (_) => _lassoDone(),
                  child: CustomPaint(
                    foregroundPainter: _Lasso([..._line], scale, _add),
                    child: RawImage(image: _view, fit: BoxFit.fill),
                  ),
                ),
              ),
            ),
          ),
        );
      });

  Widget _slider(String label, double value, double max, void Function(double) set, {String? shown}) => Row(children: [
        SizedBox(width: 92, child: Text(label, style: const TextStyle(fontSize: 13))),
        Expanded(
          child: Slider(
            value: value,
            max: max,
            onChanged: (v) => setState(() => set(v)),
            onChangeEnd: (_) => _refresh(),
          ),
        ),
        SizedBox(width: 32, child: Text(shown ?? '${value.round()}', textAlign: TextAlign.end, style: const TextStyle(fontSize: 13))),
      ]);

  Widget _tools() => ListView(padding: const EdgeInsets.all(16), children: [
        SegmentedButton<bool>(
          segments: const [
            ButtonSegment(value: false, label: Text('Magic wand'), icon: Icon(Icons.auto_fix_normal)),
            ButtonSegment(value: true, label: Text('Lasso'), icon: Icon(Icons.gesture)),
          ],
          selected: {_lasso},
          onSelectionChanged: (v) => setState(() => _lasso = v.first),
        ),
        const SizedBox(height: 8),
        SegmentedButton<bool>(
          segments: const [
            ButtonSegment(value: false, label: Text('Remove'), icon: Icon(Icons.remove)),
            ButtonSegment(value: true, label: Text('Add back'), icon: Icon(Icons.add)),
          ],
          selected: {_add},
          onSelectionChanged: (v) => setState(() => _add = v.first),
        ),
        const SizedBox(height: 8),
        Text(
            _lasso
                ? 'Hold and draw around a part; it is ${_add ? 'brought back' : 'removed'} when you let go.'
                : 'Click a colour; the joined area of that colour is ${_add ? 'brought back' : 'removed'}.',
            style: const TextStyle(fontSize: 13)),
        if (!_lasso) _slider('Tolerance', _tolerance, 100, (v) => _tolerance = v),
        const SizedBox(height: 8),
        Wrap(spacing: 8, runSpacing: 4, children: [
          OutlinedButton.icon(
            onPressed: _undo.isEmpty
                ? null
                : () {
                    setState(() => _mask = _undo.removeLast());
                    _refresh();
                  },
            icon: const Icon(Icons.undo, size: 18),
            label: const Text('Undo'),
          ),
          OutlinedButton.icon(
            onPressed: _photo == null ? null : () => _change((mask) => mask.setAll(0, _photo!.autoSelect(_tolerance.round()))),
            icon: const Icon(Icons.auto_fix_high, size: 18),
            label: const Text('Auto again'),
          ),
        ]),
        const Divider(height: 28),
        _slider('Hair', _hair, 100, (v) => _hair = v),
        const Text('Brings dark hair back around the head. Raise it for more hair, lower it if the wall shows.', style: TextStyle(fontSize: 12)),
        _slider('Soft edge', _soft, 5, (v) => _soft = (v * 2).round() / 2, shown: _soft.toStringAsFixed(1)),
        _slider('Trim edge', _shrink, 6, (v) => _shrink = v.roundToDouble()),
        const Text('Takes off a rim of the old colour.', style: TextStyle(fontSize: 12)),
        const Divider(height: 28),
        SwitchListTile(
          contentPadding: EdgeInsets.zero,
          title: const Text('Show removed area in red', style: TextStyle(fontSize: 13)),
          value: _tinted,
          onChanged: (v) {
            setState(() => _tinted = v);
            _refresh();
          },
        ),
        const Text('Mouse wheel: zoom.', style: TextStyle(fontSize: 12)),
      ]);

  Future<void> _done() async {
    final photo = _photo!, selection = _selection;
    final cut = await photo.cutOut(photo.alpha(selection));
    if (mounted) Navigator.pop(context, (selection, cut));
  }

  @override
  Widget build(BuildContext context) {
    final size = MediaQuery.of(context).size;
    return Dialog(
      insetPadding: const EdgeInsets.all(16),
      child: SizedBox(
        width: size.width * 0.95,
        height: size.height * 0.94,
        child: Column(children: [
          ListTile(
            title: const Text('Change the background'),
            trailing: IconButton(icon: const Icon(Icons.close), onPressed: () => Navigator.pop(context)),
          ),
          const Divider(height: 1),
          Expanded(
            child: Row(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
              Expanded(
                child: Padding(
                  padding: const EdgeInsets.all(16),
                  child: _view == null ? const Center(child: CircularProgressIndicator()) : _canvas(),
                ),
              ),
              const VerticalDivider(width: 1),
              SizedBox(width: 340, child: _tools()),
            ]),
          ),
          const Divider(height: 1),
          Padding(
            padding: const EdgeInsets.all(12),
            child: Row(children: [
              const Spacer(),
              TextButton(onPressed: () => Navigator.pop(context), child: const Text('Cancel')),
              const SizedBox(width: 8),
              FilledButton.icon(onPressed: _view == null ? null : _done, icon: const Icon(Icons.check), label: const Text('Done')),
            ]),
          ),
        ]),
      ),
    );
  }
}

/// The lasso line while it is drawn.
class _Lasso extends CustomPainter {
  _Lasso(this.points, this.scale, this.add);
  final List<Offset> points; // picture pixels
  final double scale;
  final bool add;

  @override
  void paint(Canvas canvas, Size size) {
    if (points.length < 2) return;
    final path = Path()..addPolygon([for (final p in points) p * scale], true);
    canvas.drawPath(
        path,
        Paint()
          ..color = add ? Colors.green : Colors.red
          ..style = PaintingStyle.stroke
          ..strokeWidth = 1.5);
  }

  @override
  bool shouldRepaint(_Lasso old) => true;
}
