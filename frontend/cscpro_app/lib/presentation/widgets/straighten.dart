import 'dart:math' as math;
import 'dart:ui' as ui;

import 'package:flutter/material.dart';

/// The size of a w x h picture turned by [degrees] (clockwise): nothing is cut, the corners
/// that open up are white (as the server turns it).
Size rotatedSize(double w, double h, double degrees) {
  final r = degrees * math.pi / 180;
  final c = math.cos(r).abs(), s = math.sin(r).abs();
  return Size(w * c + h * s, w * s + h * c);
}

/// A box on the picture (fractions) as it lies once the picture is turned by [degrees]: the
/// fractions of the turned picture (see [rotatedSize]) around the turned box.
Rect rotateBox(Rect box, double w, double h, double degrees) {
  final t = rotatedSize(w, h, degrees);
  final r = degrees * math.pi / 180;
  final c = math.cos(r), s = math.sin(r);
  final corners = [box.topLeft, box.topRight, box.bottomLeft, box.bottomRight].map((p) {
    final x = p.dx * w - w / 2, y = p.dy * h - h / 2;
    return Offset((x * c - y * s + t.width / 2) / t.width, (x * s + y * c + t.height / 2) / t.height);
  }).toList();
  final xs = corners.map((p) => p.dx), ys = corners.map((p) => p.dy);
  return Rect.fromLTRB(xs.reduce(math.min).clamp(0.0, 1.0), ys.reduce(math.min).clamp(0.0, 1.0),
      xs.reduce(math.max).clamp(0.0, 1.0), ys.reduce(math.max).clamp(0.0, 1.0));
}

/// Part of a turned picture: the picture turned by [degrees] (white corners), then only [crop]
/// (fractions of the turned picture) shown, filling the box. As the server saves it.
class TurnedCropPicture extends StatelessWidget {
  const TurnedCropPicture({super.key, required this.image, required this.degrees, required this.crop});
  final ui.Image image;
  final double degrees;
  final Rect crop;

  @override
  Widget build(BuildContext context) => CustomPaint(painter: _TurnedCropPainter(image, degrees, crop), size: Size.infinite);
}

class _TurnedCropPainter extends CustomPainter {
  _TurnedCropPainter(this.image, this.degrees, this.crop);
  final ui.Image image;
  final double degrees;
  final Rect crop;

  @override
  void paint(Canvas canvas, Size size) {
    final t = rotatedSize(image.width.toDouble(), image.height.toDouble(), degrees);
    final cw = crop.width * t.width, ch = crop.height * t.height;
    final scale = math.min(size.width / cw, size.height / ch);
    canvas.save();
    canvas.clipRect(Offset.zero & size);
    canvas.drawRect(Offset.zero & size, Paint()..color = Colors.white);
    canvas.scale(scale);
    canvas.translate(-crop.left * t.width, -crop.top * t.height);
    canvas.translate(t.width / 2, t.height / 2);
    canvas.rotate(degrees * math.pi / 180);
    canvas.drawImage(image, Offset(-image.width / 2, -image.height / 2), Paint()..filterQuality = FilterQuality.medium);
    canvas.restore();
  }

  @override
  bool shouldRepaint(_TurnedCropPainter old) => old.image != image || old.degrees != degrees || old.crop != crop;
}

/// A picture turned by any angle, filling its box (give the box the shape of [rotatedSize]).
class RotatedPicture extends StatelessWidget {
  const RotatedPicture({super.key, required this.image, required this.degrees, this.source, this.fill = Colors.white});
  final ui.Image image;
  final double degrees;

  /// Part of the image to show (pixels); the whole image when null.
  final Rect? source;

  /// Painted behind the picture; transparent to let what is behind the widget show.
  final Color fill;

  @override
  Widget build(BuildContext context) => CustomPaint(painter: _RotatedPainter(image, degrees, source, fill), size: Size.infinite);
}

class _RotatedPainter extends CustomPainter {
  _RotatedPainter(this.image, this.degrees, this.source, this.fill);
  final ui.Image image;
  final double degrees;
  final Rect? source;
  final Color fill;

  @override
  void paint(Canvas canvas, Size size) {
    final src = source ?? Rect.fromLTWH(0, 0, image.width.toDouble(), image.height.toDouble());
    final turned = rotatedSize(src.width, src.height, degrees);
    final scale = math.min(size.width / turned.width, size.height / turned.height);
    canvas.drawRect(Offset.zero & size, Paint()..color = fill);
    canvas.save();
    canvas.translate(size.width / 2, size.height / 2);
    canvas.rotate(degrees * math.pi / 180);
    final dw = src.width * scale, dh = src.height * scale;
    canvas.drawImageRect(image, src, Rect.fromLTWH(-dw / 2, -dh / 2, dw, dh), Paint()..filterQuality = FilterQuality.medium);
    canvas.restore();
  }

  @override
  bool shouldRepaint(_RotatedPainter old) => old.image != image || old.degrees != degrees || old.source != source || old.fill != fill;
}

/// Up and down arrows beside a straighten slider: one step (0.5°) at a time, finer than dragging.
class StraightenSteps extends StatelessWidget {
  const StraightenSteps({super.key, required this.angle, required this.onChanged});
  final double angle; // degrees more, either way
  final void Function(double angle) onChanged;

  Widget _step(IconData icon, String tooltip, double by) {
    final next = (angle + by).clamp(-45.0, 45.0);
    return Tooltip(
      message: tooltip,
      child: InkWell(
        onTap: next == angle ? null : () => onChanged(next),
        child: SizedBox(width: 28, height: 20, child: Icon(icon, size: 20)),
      ),
    );
  }

  @override
  Widget build(BuildContext context) => Column(mainAxisSize: MainAxisSize.min, children: [
        _step(Icons.keyboard_arrow_up, 'Straighten up 0.5° (clockwise)', 0.5),
        _step(Icons.keyboard_arrow_down, 'Straighten down 0.5° (anticlockwise)', -0.5),
      ]);
}

/// Quarter turns, plus a slider to straighten a tilted picture by any angle (-45° to 45°).
class StraightenBar extends StatelessWidget {
  const StraightenBar({
    super.key,
    required this.turns,
    required this.angle,
    required this.onChanged,
    this.dense = false,
    this.sliderWidth,
  });
  /// The straighten slider's length (default 120 dense / 180).
  final double? sliderWidth;
  final int turns; // quarter turns clockwise
  final double angle; // degrees more, either way
  final void Function(int turns, double angle) onChanged;
  final bool dense;

  @override
  Widget build(BuildContext context) {
    final iconSize = dense ? 18.0 : 22.0;
    return Row(mainAxisSize: MainAxisSize.min, children: [
      IconButton(
        tooltip: 'Turn left (90°)',
        iconSize: iconSize,
        visualDensity: dense ? VisualDensity.compact : null,
        icon: const Icon(Icons.rotate_left),
        onPressed: () => onChanged((turns + 3) % 4, angle),
      ),
      IconButton(
        tooltip: 'Turn right (90°)',
        iconSize: iconSize,
        visualDensity: dense ? VisualDensity.compact : null,
        icon: const Icon(Icons.rotate_right),
        onPressed: () => onChanged((turns + 1) % 4, angle),
      ),
      Tooltip(
        message: 'Straighten: turn by any angle',
        child: Icon(Icons.straighten, size: dense ? 16 : 18, color: Theme.of(context).colorScheme.onSurfaceVariant),
      ),
      SizedBox(
        width: sliderWidth ?? (dense ? 120 : 180),
        child: Slider(
          value: angle.clamp(-45.0, 45.0),
          min: -45,
          max: 45,
          divisions: 180,
          label: '${angle.toStringAsFixed(1)}°',
          onChanged: (v) => onChanged(turns, v),
        ),
      ),
      SizedBox(
        width: dense ? 40 : 48,
        child: Text('${angle.toStringAsFixed(1)}°', style: TextStyle(fontSize: dense ? 11 : 12)),
      ),
      StraightenSteps(angle: angle, onChanged: (v) => onChanged(turns, v)),
      TextButton(
        onPressed: turns == 0 && angle == 0 ? null : () => onChanged(0, 0),
        style: dense ? TextButton.styleFrom(visualDensity: VisualDensity.compact, padding: const EdgeInsets.symmetric(horizontal: 6)) : null,
        child: Text('Original', style: TextStyle(fontSize: dense ? 12 : null)),
      ),
    ]);
  }
}
