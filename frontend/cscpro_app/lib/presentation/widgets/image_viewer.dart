import 'dart:math' as math;
import 'dart:typed_data';
import 'dart:ui' as ui;

import 'package:flutter/material.dart';

import 'straighten.dart';

/// A document picture with a toolbar: rotate left / right, zoom in / out, fit.
/// Mouse wheel and drag also zoom and move it.
class DocumentImageViewer extends StatefulWidget {
  const DocumentImageViewer({super.key, required this.bytes, this.onRotated, this.crop, this.onCrop, this.turns, this.angle});
  final Uint8List bytes;

  /// The turn set elsewhere (the crop dialog): the viewer follows it.
  final int? turns;
  final double? angle;

  /// Only this part is shown (fractions of the picture), as it will be saved.
  final Rect? crop;

  /// When given, a Crop button in the toolbar calls it.
  final VoidCallback? onCrop;

  /// When given, the picture can also be straightened by any angle; called with the quarter
  /// turns (clockwise) and the degrees more after each change. Without it, only 90° turns to look.
  final void Function(int turns, double angle)? onRotated;

  @override
  State<DocumentImageViewer> createState() => _DocumentImageViewerState();
}

class _DocumentImageViewerState extends State<DocumentImageViewer> {
  final _transform = TransformationController();
  int _quarterTurns = 0;
  double _angle = 0;
  ui.Image? _image; // for showing a crop

  @override
  void initState() {
    super.initState();
    ui.instantiateImageCodec(widget.bytes).then((c) => c.getNextFrame()).then((f) {
      if (mounted) setState(() => _image = f.image);
    });
    _quarterTurns = widget.turns ?? 0;
    _angle = widget.angle ?? 0;
  }

  @override
  void didUpdateWidget(DocumentImageViewer old) {
    super.didUpdateWidget(old);
    if (widget.turns != null && widget.turns != _quarterTurns) _quarterTurns = widget.turns!;
    if (widget.angle != null && widget.angle != _angle) _angle = widget.angle!;
  }

  static const _minScale = 0.5;
  static const _maxScale = 8.0;

  @override
  void dispose() {
    _transform.dispose();
    super.dispose();
  }

  double get _scale => _transform.value.getMaxScaleOnAxis();

  /// Zooms around the middle of the view, so the part being looked at stays in place.
  void _zoom(double factor, Size view) {
    final target = (_scale * factor).clamp(_minScale, _maxScale);
    final f = target / _scale;
    final centre = Offset(view.width / 2, view.height / 2);
    final m = Matrix4.identity()
      ..translateByDouble(centre.dx, centre.dy, 0, 1)
      ..scaleByDouble(f, f, 1, 1)
      ..translateByDouble(-centre.dx, -centre.dy, 0, 1);
    setState(() => _transform.value = m * _transform.value);
  }

  void _fit() => setState(() => _transform.value = Matrix4.identity());

  void _rotate(int by) => _set((_quarterTurns + by + 4) % 4, _angle);

  void _set(int turns, double angle) {
    setState(() {
      if (turns != _quarterTurns) _transform.value = Matrix4.identity();
      _quarterTurns = turns;
      _angle = angle;
    });
    widget.onRotated?.call(_quarterTurns, _angle);
  }

  /// The picture turned, then cropped (the crop is of the turned picture), as it will be saved.
  Widget _cropped(ui.Image img, Rect crop) {
    final degrees = _quarterTurns * 90 + _angle;
    final turned = rotatedSize(img.width.toDouble(), img.height.toDouble(), degrees);
    return AspectRatio(
      aspectRatio: (crop.width * turned.width) / (crop.height * turned.height),
      child: TurnedCropPicture(image: img, degrees: degrees, crop: crop),
    );
  }

  @override
  Widget build(BuildContext context) {
    return LayoutBuilder(builder: (context, box) {
      final view = Size(box.maxWidth, box.maxHeight - 48);
      return Column(children: [
        Container(
          height: 48,
          color: const Color(0xFFF1F5F9),
          // Shrinks to fit a narrow panel rather than overflow.
          child: FittedBox(fit: BoxFit.scaleDown, child: Row(mainAxisSize: MainAxisSize.min, children: [
            if (widget.onRotated != null)
              StraightenBar(turns: _quarterTurns, angle: _angle, onChanged: _set, dense: true)
            else ...[
              IconButton(tooltip: 'Rotate left', icon: const Icon(Icons.rotate_left), onPressed: () => _rotate(-1)),
              IconButton(tooltip: 'Rotate right', icon: const Icon(Icons.rotate_right), onPressed: () => _rotate(1)),
            ],
            if (widget.onCrop != null)
              TextButton.icon(onPressed: widget.onCrop, icon: const Icon(Icons.crop, size: 18), label: const Text('Crop')),
            const SizedBox(width: 16),
            IconButton(tooltip: 'Zoom out', icon: const Icon(Icons.zoom_out), onPressed: () => _zoom(1 / 1.4, view)),
            AnimatedBuilder(
              animation: _transform,
              builder: (_, _) => SizedBox(width: 52, child: Text('${(_scale * 100).round()}%', textAlign: TextAlign.center)),
            ),
            IconButton(tooltip: 'Zoom in', icon: const Icon(Icons.zoom_in), onPressed: () => _zoom(1.4, view)),
            IconButton(tooltip: 'Fit', icon: const Icon(Icons.fit_screen_outlined), onPressed: _fit),
          ])),
        ),
        Expanded(
          child: ClipRect(
            child: Container(
              color: const Color(0xFFF8FAFC),
              child: InteractiveViewer(
                transformationController: _transform,
                minScale: _minScale,
                maxScale: _maxScale,
                boundaryMargin: const EdgeInsets.all(400),
                child: Center(
                  child: widget.crop != null && _image != null
                      ? _cropped(_image!, widget.crop!)
                      : Transform.rotate(
                          angle: _angle * math.pi / 180,
                          child: RotatedBox(
                            quarterTurns: _quarterTurns,
                            child: Image.memory(widget.bytes, fit: BoxFit.contain, filterQuality: FilterQuality.high),
                          ),
                        ),
                ),
              ),
            ),
          ),
        ),
      ]);
    });
  }
}
