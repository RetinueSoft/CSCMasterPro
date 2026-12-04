import 'dart:typed_data';

import 'package:flutter/material.dart';

/// A document picture with a toolbar: rotate left / right, zoom in / out, fit.
/// Mouse wheel and drag also zoom and move it.
class DocumentImageViewer extends StatefulWidget {
  const DocumentImageViewer({super.key, required this.bytes, this.onTurned});
  final Uint8List bytes;

  /// Called with the quarter turns (clockwise) after each rotate.
  final ValueChanged<int>? onTurned;

  @override
  State<DocumentImageViewer> createState() => _DocumentImageViewerState();
}

class _DocumentImageViewerState extends State<DocumentImageViewer> {
  final _transform = TransformationController();
  int _quarterTurns = 0;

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

  void _rotate(int by) {
    setState(() {
      _quarterTurns = (_quarterTurns + by) % 4;
      _transform.value = Matrix4.identity();
    });
    widget.onTurned?.call(_quarterTurns);
  }

  @override
  Widget build(BuildContext context) {
    return LayoutBuilder(builder: (context, box) {
      final view = Size(box.maxWidth, box.maxHeight - 48);
      return Column(children: [
        Container(
          height: 48,
          color: const Color(0xFFF1F5F9),
          child: Row(mainAxisAlignment: MainAxisAlignment.center, children: [
            IconButton(tooltip: 'Rotate left', icon: const Icon(Icons.rotate_left), onPressed: () => _rotate(-1)),
            IconButton(tooltip: 'Rotate right', icon: const Icon(Icons.rotate_right), onPressed: () => _rotate(1)),
            const SizedBox(width: 16),
            IconButton(tooltip: 'Zoom out', icon: const Icon(Icons.zoom_out), onPressed: () => _zoom(1 / 1.4, view)),
            AnimatedBuilder(
              animation: _transform,
              builder: (_, _) => SizedBox(width: 52, child: Text('${(_scale * 100).round()}%', textAlign: TextAlign.center)),
            ),
            IconButton(tooltip: 'Zoom in', icon: const Icon(Icons.zoom_in), onPressed: () => _zoom(1.4, view)),
            IconButton(tooltip: 'Fit', icon: const Icon(Icons.fit_screen_outlined), onPressed: _fit),
          ]),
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
                  child: RotatedBox(
                    quarterTurns: _quarterTurns,
                    child: Image.memory(widget.bytes, fit: BoxFit.contain, filterQuality: FilterQuality.high),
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
