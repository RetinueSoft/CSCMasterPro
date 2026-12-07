import 'dart:typed_data';
import 'dart:ui' as ui;

import 'package:flutter/material.dart';

/// Places e-Sevai's photo frame (35 x 45 mm, shape 7 : 9) on a photo. Drag the frame to move it,
/// the slider makes it bigger or smaller; the turn buttons rotate the picture. Pops
/// "x,y,width,height,turns": fractions of the picture as turned, and quarter turns clockwise.
class PhotoCropDialog extends StatefulWidget {
  const PhotoCropDialog({super.key, required this.bytes, this.initial});
  final Uint8List bytes;

  /// A frame picked before: "x,y,width,height[,turns]" as fractions.
  final String? initial;

  @override
  State<PhotoCropDialog> createState() => _PhotoCropDialogState();
}

class _PhotoCropDialogState extends State<PhotoCropDialog> {
  ui.Image? _image;
  double _w = 1;   // frame width, fraction of the picture's width
  double _cx = .5, _cy = .5;   // frame centre, fractions
  int _turns = 0;   // quarter turns clockwise

  bool get _odd => _turns.isOdd;
  // The picture as turned.
  double get _iw => _image == null ? 1 : (_odd ? _image!.height : _image!.width).toDouble();
  double get _ih => _image == null ? 1 : (_odd ? _image!.width : _image!.height).toDouble();

  @override
  void initState() {
    super.initState();
    ui.decodeImageFromList(widget.bytes, (img) {
      if (!mounted) return;
      setState(() {
        _image = img;
        final parts = widget.initial?.split(',').map(double.tryParse).toList();
        if (parts != null && parts.length == 5 && parts[4] != null) _turns = ((parts[4]! % 4) + 4).toInt() % 4;
        if (parts != null && parts.length >= 4 && parts.take(4).every((p) => p != null)) {
          _w = parts[2]!.clamp(.05, _maxW);
          _cx = parts[0]! + parts[2]! / 2;
          _cy = parts[1]! + parts[3]! / 2;
        } else {
          _w = _maxW;
          _cx = .5;
          _cy = (1 - _h) * .25 + _h / 2;   // a little towards the top, as the robot does
        }
        _keepInside();
      });
    });
  }

  double get _maxW => _image == null ? 1 : (_ih * 7 / (9 * _iw)).clamp(.05, 1.0);
  double get _h => _image == null ? 1 : _w * _iw * 9 / (7 * _ih);

  /// Turn the picture a quarter and put the frame at its first place again.
  void _turn(int by) => setState(() {
        _turns = (_turns + by + 4) % 4;
        _resetFrame();
      });

  void _resetFrame() {
    _w = _maxW;
    _cx = .5;
    _cy = (1 - _h) * .25 + _h / 2;
    _keepInside();
  }

  void _keepInside() {
    _cx = _cx.clamp(_w / 2, 1 - _w / 2);
    _cy = _cy.clamp(_h / 2, 1 - _h / 2);
  }

  @override
  Widget build(BuildContext context) {
    final img = _image;
    final size = MediaQuery.of(context).size;
    return Dialog(
      child: SizedBox(
        width: size.width * .6,
        height: size.height * .9,
        child: Column(children: [
          const ListTile(
            title: Text('Photo frame: 35 × 45 mm'),
            subtitle: Text('e-Sevai takes a 35 × 45 mm photo, up to 50 KB. Drag the frame over the face and shoulders; turn the picture if it lies on its side.'),
          ),
          Expanded(
            child: img == null
                ? const Center(child: CircularProgressIndicator())
                : LayoutBuilder(builder: (context, box) {
                    final aspect = _iw / _ih;
                    var dw = box.maxWidth - 16, dh = dw / aspect;
                    if (dh > box.maxHeight - 16) {
                      dh = box.maxHeight - 16;
                      dw = dh * aspect;
                    }
                    return Center(
                      child: GestureDetector(
                        onPanUpdate: (d) => setState(() {
                          _cx += d.delta.dx / dw;
                          _cy += d.delta.dy / dh;
                          _keepInside();
                        }),
                        child: SizedBox(
                          width: dw,
                          height: dh,
                          child: Stack(children: [
                            Positioned.fill(child: RotatedBox(quarterTurns: _turns, child: Image.memory(widget.bytes, fit: BoxFit.fill))),
                            Positioned.fill(child: CustomPaint(painter: _FramePainter(Rect.fromCenter(
                                center: Offset(_cx * dw, _cy * dh), width: _w * dw, height: _h * dh)))),
                          ]),
                        ),
                      ),
                    );
                  }),
          ),
          if (img != null)
            Padding(
              padding: const EdgeInsets.symmetric(horizontal: 16),
              child: Row(children: [
                IconButton(tooltip: 'Turn left', onPressed: () => _turn(-1), icon: const Icon(Icons.rotate_left)),
                IconButton(tooltip: 'Turn right', onPressed: () => _turn(1), icon: const Icon(Icons.rotate_right)),
                TextButton(
                  onPressed: () => setState(() {
                    _turns = 0;
                    _resetFrame();
                  }),
                  child: const Text('Original'),
                ),
                const SizedBox(width: 8),
                const Text('Frame size'),
                Expanded(
                  child: Slider(
                    value: _w.clamp(.1 * _maxW, _maxW),
                    min: .1 * _maxW,
                    max: _maxW,
                    onChanged: (v) => setState(() {
                      _w = v;
                      _keepInside();
                    }),
                  ),
                ),
              ]),
            ),
          Padding(
            padding: const EdgeInsets.all(12),
            child: Row(mainAxisAlignment: MainAxisAlignment.end, children: [
              TextButton(onPressed: () => Navigator.pop(context), child: const Text('Cancel')),
              const SizedBox(width: 8),
              FilledButton(
                onPressed: img == null
                    ? null
                    : () => Navigator.pop(context, '${_cx - _w / 2},${_cy - _h / 2},$_w,$_h,$_turns'),
                child: const Text('Use this frame'),
              ),
            ]),
          ),
        ]),
      ),
    );
  }
}

class _FramePainter extends CustomPainter {
  _FramePainter(this.frame);
  final Rect frame;

  @override
  void paint(Canvas canvas, Size size) {
    final outside = Path()
      ..addRect(Offset.zero & size)
      ..addRect(frame)
      ..fillType = PathFillType.evenOdd;
    canvas.drawPath(outside, Paint()..color = Colors.black54);
    canvas.drawRect(frame, Paint()
      ..color = Colors.white
      ..style = PaintingStyle.stroke
      ..strokeWidth = 2);
  }

  @override
  bool shouldRepaint(_FramePainter old) => old.frame != frame;
}
