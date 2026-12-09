import 'dart:math' as math;
import 'dart:typed_data';
import 'dart:ui' as ui;

import 'package:flutter/material.dart';

import '../../core_engine/models.dart';
import 'search_select.dart';
import 'straighten.dart';

/// One piece of a scanned page: its box (fractions of the page), turns and the slot it goes to.
class ScanPiece {
  ScanPiece(this.rect, {this.turns = 0, this.slot});
  Rect rect; // fractions of the page: left, top, width, height
  int turns; // quarter turns clockwise
  double angle = 0; // degrees more, to straighten a tilted card
  UploadSlot? slot; // null = not kept

  Map<String, dynamic> toJson() => {
        'x': rect.left,
        'y': rect.top,
        'w': rect.width,
        'h': rect.height,
        'turns': turns,
        'angle': angle,
        'documentKey': slot!.documentKey,
        'side': slot!.side,
      };
}

/// A scanned A4 page with several proofs: the boxes the app found are shown on the page; the
/// operator moves or resizes them (or draws a new one), turns a piece upright and says which
/// document each piece is. Save (after a check) returns the pieces kept.
class ScanSplitDialog extends StatefulWidget {
  const ScanSplitDialog({
    super.key,
    required this.bytes,
    required this.boxes,
    required this.slots,
    this.title = 'Separate the scanned page',
    this.saveLabel = 'Save pieces',
    this.kept = 'saved',
    this.alreadyAdded = const {},
    this.addedPictures = const [],
  });
  /// The pieces added from earlier scans (label and picture), shown above the list so it is clear which card is which.
  final List<(String, Uint8List)> addedPictures;
  /// Slots (documentKey|side) that already hold a piece from an earlier scan: shown in the list.
  final Set<String> alreadyAdded;
  final String title;
  final String saveLabel;
  final String kept; // 'saved' or 'used' (shown in the counts)
  final Uint8List bytes;
  final List<Rect> boxes;
  final List<UploadSlot> slots;

  @override
  State<ScanSplitDialog> createState() => _ScanSplitDialogState();
}

class _ScanSplitDialogState extends State<ScanSplitDialog> {
  ui.Image? _image;
  late final List<ScanPiece> _pieces = [for (final b in widget.boxes) ScanPiece(b)];
  int? _selected;
  Offset? _drawFrom; // drawing a new box (fractions)

  static const _colors = [Colors.blue, Colors.deepOrange, Colors.green, Colors.purple, Colors.teal, Colors.pink, Colors.brown, Colors.indigo];
  Color _color(int i) => _colors[i % _colors.length];

  @override
  void initState() {
    super.initState();
    ui.instantiateImageCodec(widget.bytes).then((c) => c.getNextFrame()).then((f) {
      if (!mounted) return;
      setState(() {
        _image = f.image;
        _guessSlots();
      });
    });
  }

  String _slotLabel(UploadSlot s) => s.side == 'Single' ? s.name : '${s.name} - ${s.side}';

  /// A slot is taken when an earlier scan or another piece here already holds it.
  bool _taken(UploadSlot s) =>
      s.upload != null || widget.alreadyAdded.contains('${s.documentKey}|${s.side}') || _pieces.any((p) => p.slot == s);

  /// The first slot of that kind not taken yet (Photo, then Photo 2 ...), so a new photo does not replace the first.
  UploadSlot? _nextFree(bool Function(UploadSlot) kind) => widget.slots.where((s) => kind(s) && !_taken(s)).firstOrNull;

  /// A small tall piece is most likely a photo; a big one is a document (print service). Each takes the next free slot:
  /// the second photo is Photo 2, the second document Document 2.
  void _guessSlots() {
    final img = _image!;
    for (final p in _pieces) {
      final w = p.rect.width * img.width, h = p.rect.height * img.height;
      final area = p.rect.width * p.rect.height;
      if (h > w * 1.1 && area < 0.25) {
        p.slot ??= _nextFree((s) => s.documentKey.toLowerCase().contains('photo'));
      } else if (area >= 0.25) {
        p.slot ??= _nextFree((s) => s.documentKey.toLowerCase().startsWith('document'));
      }
    }
  }

  void _change(VoidCallback f) => setState(f);

  Rect _clamp(Rect r) {
    final w = r.width.clamp(0.02, 1.0), h = r.height.clamp(0.02, 1.0);
    return Rect.fromLTWH(r.left.clamp(0.0, 1.0 - w), r.top.clamp(0.0, 1.0 - h), w, h);
  }

  Future<void> _save() async {
    final kept = _pieces.where((p) => p.slot != null).toList();
    final ok = await showDialog<bool>(
      context: context,
      builder: (c) => AlertDialog(
        title: Text(widget.kept == 'saved' ? 'Save these pieces?' : 'Use these pieces?'),
        content: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.start, children: [
          for (final p in kept)
            Padding(
              padding: const EdgeInsets.symmetric(vertical: 2),
              child: Row(children: [
                CircleAvatar(radius: 10, backgroundColor: _color(_pieces.indexOf(p)), child: Text('${_pieces.indexOf(p) + 1}', style: const TextStyle(fontSize: 11, color: Colors.white))),
                const SizedBox(width: 8),
                Flexible(child: Text('→ ${_slotLabel(p.slot!)}${p.slot!.upload != null ? '  (replaces ${p.slot!.upload!.fileName})' : ''}')),
              ]),
            ),
          if (_pieces.length > kept.length)
            Padding(
              padding: const EdgeInsets.only(top: 8),
              child: Text('${_pieces.length - kept.length} piece(s) with no document are not ${widget.kept}.', style: const TextStyle(fontSize: 12)),
            ),
          const SizedBox(height: 8),
          if (widget.kept == 'saved') const Text('Each piece is saved in its document and read like a normal upload.', style: TextStyle(fontSize: 12)),
        ]),
        actions: [
          TextButton(onPressed: () => Navigator.pop(c, false), child: const Text('Back')),
          FilledButton(onPressed: () => Navigator.pop(c, true), child: Text(widget.kept == 'saved' ? 'Save' : 'Use')),
        ],
      ),
    );
    if (ok == true && mounted) Navigator.pop(context, kept);
  }

  @override
  Widget build(BuildContext context) {
    final size = MediaQuery.of(context).size;
    final kept = _pieces.where((p) => p.slot != null).toList();
    final twice = {
      for (final p in kept)
        if (kept.where((x) => x.slot == p.slot).length > 1) p.slot,
    };
    return Dialog(
      insetPadding: const EdgeInsets.all(16),
      child: SizedBox(
        width: size.width * 0.95,
        height: size.height * 0.92,
        child: Column(children: [
          ListTile(
            title: Text(widget.title),
            subtitle: const Text('The boxes were found on the page. Drag a box to move it, drag its corners to resize, '
                'or drag on the page to draw a new one. Then say what each piece is.'),
            trailing: IconButton(icon: const Icon(Icons.close), onPressed: () => Navigator.pop(context)),
          ),
          const Divider(height: 1),
          Expanded(
            child: _image == null
                ? const Center(child: CircularProgressIndicator())
                : Row(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
                    Expanded(flex: 3, child: Padding(padding: const EdgeInsets.all(12), child: _page())),
                    const VerticalDivider(width: 1),
                    SizedBox(
                      width: 380,
                      child: Column(children: [
                        if (widget.addedPictures.isNotEmpty) _added(),
                        Expanded(child: _list(twice)),
                      ]),
                    ),
                  ]),
          ),
          const Divider(height: 1),
          Padding(
            padding: const EdgeInsets.all(12),
            child: Row(children: [
              if (twice.isNotEmpty)
                Expanded(
                  child: Text('Two pieces are set to the same document.',
                      style: TextStyle(color: Theme.of(context).colorScheme.error, fontSize: 12)),
                )
              else
                Expanded(child: Text('${kept.length} of ${_pieces.length} piece(s) will be ${widget.kept}.', style: const TextStyle(fontSize: 12))),
              TextButton(onPressed: () => Navigator.pop(context), child: const Text('Cancel')),
              const SizedBox(width: 8),
              FilledButton.icon(
                onPressed: kept.isEmpty || twice.isNotEmpty ? null : _save,
                icon: const Icon(Icons.save_outlined),
                label: Text(widget.saveLabel),
              ),
            ]),
          ),
        ]),
      ),
    );
  }

  /// The page with the boxes on it.
  Widget _page() {
    final img = _image!;
    return LayoutBuilder(builder: (context, box) {
      final scale = math.min(box.maxWidth / img.width, box.maxHeight / img.height);
      final w = img.width * scale, h = img.height * scale;
      Offset frac(Offset local) => Offset((local.dx / w).clamp(0.0, 1.0), (local.dy / h).clamp(0.0, 1.0));
      return Center(
        child: SizedBox(
          width: w,
          height: h,
          child: GestureDetector(
            // Drag on the page (not on a box): draw a new box.
            onPanStart: (d) => (_drawFrom = frac(d.localPosition), _drawing = null),
            onPanUpdate: (d) {
              final from = _drawFrom;
              if (from == null) return;
              final r = Rect.fromPoints(from, frac(d.localPosition));
              _change(() {
                if (_drawing != null) {
                  _pieces[_drawing!].rect = r;
                } else if (r.width > 0.02 && r.height > 0.02) {
                  _pieces.add(ScanPiece(r));
                  _drawing = _selected = _pieces.length - 1;
                }
              });
            },
            onPanEnd: (_) => (_drawFrom = null, _drawing = null),
            child: Stack(children: [
              Positioned.fill(child: RawImage(image: img, fit: BoxFit.fill)),
              for (var i = 0; i < _pieces.length; i++) _boxOnPage(i, w, h),
            ]),
          ),
        ),
      );
    });
  }

  int? _drawing; // the box being drawn

  Widget _boxOnPage(int i, double w, double h) {
    final p = _pieces[i];
    final r = p.rect;
    final color = _color(i);
    final selected = _selected == i;
    Widget handle(Alignment a, void Function(Offset delta) drag) => Align(
          alignment: a,
          child: GestureDetector(
            onPanUpdate: (d) => _change(() => drag(Offset(d.delta.dx / w, d.delta.dy / h))),
            child: Container(width: 14, height: 14, decoration: BoxDecoration(color: color, border: Border.all(color: Colors.white, width: 2))),
          ),
        );
    return Positioned(
      left: r.left * w - 7,
      top: r.top * h - 7,
      width: r.width * w + 14,
      height: r.height * h + 14,
      child: Stack(children: [
        Positioned.fill(
          left: 7,
          top: 7,
          right: 7,
          bottom: 7,
          child: GestureDetector(
            onTap: () => _change(() => _selected = i),
            onPanStart: (_) => _change(() => _selected = i),
            onPanUpdate: (d) => _change(() => p.rect = _clamp(p.rect.shift(Offset(d.delta.dx / w, d.delta.dy / h)))),
            child: Container(
              decoration: BoxDecoration(
                color: color.withValues(alpha: selected ? 0.18 : 0.08),
                border: Border.all(color: color, width: selected ? 3 : 2),
              ),
              alignment: Alignment.topLeft,
              child: Container(
                color: color,
                padding: const EdgeInsets.symmetric(horizontal: 6, vertical: 2),
                child: Text(p.slot == null ? '${i + 1}' : '${i + 1}  ${_slotLabel(p.slot!)}',
                    style: const TextStyle(color: Colors.white, fontSize: 11)),
              ),
            ),
          ),
        ),
        handle(Alignment.topLeft, (d) => p.rect = _clamp(Rect.fromLTRB(p.rect.left + d.dx, p.rect.top + d.dy, p.rect.right, p.rect.bottom))),
        handle(Alignment.topRight, (d) => p.rect = _clamp(Rect.fromLTRB(p.rect.left, p.rect.top + d.dy, p.rect.right + d.dx, p.rect.bottom))),
        handle(Alignment.bottomLeft, (d) => p.rect = _clamp(Rect.fromLTRB(p.rect.left + d.dx, p.rect.top, p.rect.right, p.rect.bottom + d.dy))),
        handle(Alignment.bottomRight, (d) => p.rect = _clamp(Rect.fromLTRB(p.rect.left, p.rect.top, p.rect.right + d.dx, p.rect.bottom + d.dy))),
      ]),
    );
  }

  /// What was added from earlier scans, with its picture: Card 1 - Front is this one, and so on.
  Widget _added() {
    final theme = Theme.of(context);
    return Container(
      color: theme.colorScheme.surfaceContainerHighest.withValues(alpha: 0.5),
      padding: const EdgeInsets.all(8),
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Text('Already added (earlier scans)', style: theme.textTheme.labelMedium),
        const SizedBox(height: 6),
        SizedBox(
          height: 92,
          child: ListView(scrollDirection: Axis.horizontal, children: [
            for (final (label, bytes) in widget.addedPictures)
              Padding(
                padding: const EdgeInsets.only(right: 8),
                child: Column(children: [
                  Container(
                    width: 96,
                    height: 66,
                    decoration: BoxDecoration(border: Border.all(color: theme.dividerColor), color: Colors.white),
                    child: Image.memory(bytes, fit: BoxFit.contain),
                  ),
                  SizedBox(width: 96, child: Text(label, style: const TextStyle(fontSize: 11), overflow: TextOverflow.ellipsis, textAlign: TextAlign.center)),
                ]),
              ),
          ]),
        ),
      ]),
    );
  }

  /// A list entry: the slot, and who already has it (another piece here, or an earlier scan), so it is
  /// clear which card or photo is already taken.
  String _optionLabel(UploadSlot s, int piece) {
    final label = _slotLabel(s);
    final other = _pieces.indexed.where((e) => e.$2.slot == s && e.$1 != piece).map((e) => e.$1 + 1).firstOrNull;
    if (other != null) return '$label  -  already piece $other';
    if (widget.alreadyAdded.contains('${s.documentKey}|${s.side}')) return '$label  -  already added (replaces)';
    return '$label${s.upload != null ? ' (replace)' : ''}';
  }

  /// The pieces: a preview (as it will be saved), what it is, turn and remove.
  Widget _list(Set<UploadSlot?> twice) {
    if (_pieces.isEmpty) {
      return const Center(child: Padding(padding: EdgeInsets.all(16), child: Text('No pieces found. Drag on the page to draw a box.')));
    }
    return ListView.separated(
      padding: const EdgeInsets.all(12),
      itemCount: _pieces.length,
      separatorBuilder: (_, _) => const Divider(height: 20),
      itemBuilder: (_, i) {
        final p = _pieces[i];
        return InkWell(
          onTap: () => _change(() => _selected = i),
          child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
            CircleAvatar(radius: 12, backgroundColor: _color(i), child: Text('${i + 1}', style: const TextStyle(fontSize: 12, color: Colors.white))),
            const SizedBox(width: 8),
            Container(
              width: 110,
              height: 80,
              decoration: BoxDecoration(border: Border.all(color: Colors.grey.shade300)),
              child: RotatedPicture(
                image: _image!,
                degrees: p.turns * 90 + p.angle,
                source: Rect.fromLTWH(p.rect.left * _image!.width, p.rect.top * _image!.height, p.rect.width * _image!.width, p.rect.height * _image!.height),
              ),
            ),
            const SizedBox(width: 8),
            Expanded(
              child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                // "none" or the slot's place in the list ("3"): a list value cannot be null here.
                SearchSelect<String>(
                  label: 'This piece is',
                  value: p.slot == null ? 'none' : '${widget.slots.indexOf(p.slot!)}',
                  errorText: twice.contains(p.slot) && p.slot != null ? 'Used twice' : null,
                  items: [
                    SelectItem('none', widget.kept == 'saved' ? 'Not saved' : 'Not used'),
                    for (final (n, s) in widget.slots.indexed) SelectItem('$n', _optionLabel(s, i)),
                  ],
                  onChanged: (v) => _change(() => p.slot = v == null || v == 'none' ? null : widget.slots[int.parse(v)]),
                ),
                const SizedBox(height: 4),
                Row(children: [
                  Flexible(
                    child: FittedBox(
                      fit: BoxFit.scaleDown,
                      alignment: Alignment.centerLeft,
                      child: StraightenBar(
                        turns: p.turns,
                        angle: p.angle,
                        dense: true,
                        onChanged: (t, a) => _change(() => (p.turns = t, p.angle = a)),
                      ),
                    ),
                  ),
                  IconButton(
                    tooltip: 'Remove this box',
                    icon: const Icon(Icons.delete_outline, size: 18),
                    onPressed: () => _change(() {
                      _pieces.removeAt(i);
                      _selected = null;
                    }),
                  ),
                ]),
              ]),
            ),
          ]),
        );
      },
    );
  }
}
