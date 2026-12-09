import 'dart:async';
import 'dart:typed_data';

import 'package:flutter/material.dart';

import '../../foundation/image_compress.dart';
import '../../foundation/save_file.dart';

/// Saves one picture (a merged card, a photo or a document, without any page layout) as a JPEG of a chosen file
/// size, like a chat app shrinks a picture. The result is shown at once so the operator can zoom in and check it is
/// still readable before saving it in the application's folder on this PC or downloading it.
class FileSaveDialog extends StatefulWidget {
  const FileSaveDialog({super.key, required this.title, required this.picture, required this.baseName, required this.saveToFolder});
  final String title;
  final Uint8List picture; // PNG or JPEG
  final String baseName; // "card-1", "photo", "document"
  /// Writes the file into the application's folder on this PC (name without extension, JPEG bytes); null: no agent here.
  final Future<bool> Function(String name, Uint8List jpeg)? saveToFolder;

  @override
  State<FileSaveDialog> createState() => _FileSaveDialogState();
}

class _FileSaveDialogState extends State<FileSaveDialog> {
  static const _sizes = [50, 100, 200, 300, 500, 1000, 2000]; // KB
  int _kb = 200;
  final _custom = TextEditingController();
  late final TextEditingController _name = TextEditingController(text: '${widget.baseName}-200kb');
  bool _nameEdited = false;
  CompressedImage? _result;
  bool _busy = true;
  bool _saving = false;
  int _run = 0; // a newer choice makes the older answer stale
  Timer? _debounce;

  @override
  void initState() {
    super.initState();
    _compute();
  }

  @override
  void dispose() {
    _debounce?.cancel();
    _custom.dispose();
    _name.dispose();
    super.dispose();
  }

  void _setKb(int kb) {
    setState(() {
      _kb = kb;
      if (!_nameEdited) _name.text = '${widget.baseName}-${kb >= 1000 ? '${kb ~/ 1000}mb' : '${kb}kb'}';
    });
    _debounce?.cancel();
    _debounce = Timer(const Duration(milliseconds: 300), _compute);
  }

  Future<void> _compute() async {
    final run = ++_run;
    setState(() => _busy = true);
    try {
      final r = await compressToTarget(widget.picture, _kb * 1024);
      if (mounted && run == _run) setState(() => _result = r);
    } catch (e) {
      if (mounted && run == _run) _error('The picture could not be made smaller: $e');
    } finally {
      if (mounted && run == _run) setState(() => _busy = false);
    }
  }

  void _error(String message) => ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(message), backgroundColor: Theme.of(context).colorScheme.error));

  String get _fileName {
    final n = _name.text.trim().replaceAll(RegExp(r'[^A-Za-z0-9\-_ ]+'), '_');
    return n.isEmpty ? widget.baseName : n;
  }

  Future<void> _saveFolder() async {
    final r = _result;
    if (r == null || widget.saveToFolder == null) return;
    setState(() => _saving = true);
    final ok = await widget.saveToFolder!(_fileName, r.bytes);
    if (!mounted) return;
    setState(() => _saving = false);
    if (ok) {
      Navigator.pop(context, true);
    } else {
      _error('The Shop Agent on this PC did not accept the file. Is it running (the newest version)?');
    }
  }

  void _download() {
    final r = _result;
    if (r == null) return;
    saveFile(r.bytes, '$_fileName.jpg', mimeType: 'image/jpeg');
  }

  String _kbText(int bytes) => bytes >= 1024 * 1024 ? '${(bytes / 1048576).toStringAsFixed(2)} MB' : '${(bytes / 1024).round()} KB';

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final size = MediaQuery.of(context).size;
    final r = _result;
    return Dialog(
      insetPadding: const EdgeInsets.all(16),
      child: SizedBox(
        width: size.width * 0.9,
        height: size.height * 0.9,
        child: Column(children: [
          ListTile(
            title: Text('Save as a file: ${widget.title}'),
            subtitle: const Text('Choose the file size. Check the preview is still readable (scroll to zoom, drag to move), then save.'),
            trailing: IconButton(icon: const Icon(Icons.close), onPressed: () => Navigator.pop(context)),
          ),
          const Divider(height: 1),
          Expanded(
            child: Row(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
              Expanded(
                child: Container(
                  color: const Color(0xFFEDEDF2),
                  child: r == null
                      ? const Center(child: CircularProgressIndicator())
                      : Stack(children: [
                          Positioned.fill(
                            child: InteractiveViewer(
                              minScale: 0.5,
                              maxScale: 12,
                              child: Center(child: Image.memory(r.bytes, fit: BoxFit.contain, filterQuality: FilterQuality.medium)),
                            ),
                          ),
                          if (_busy) const Positioned(left: 0, right: 0, top: 0, child: LinearProgressIndicator()),
                        ]),
                ),
              ),
              const VerticalDivider(width: 1),
              SizedBox(
                width: 360,
                child: ListView(padding: const EdgeInsets.all(16), children: [
                  Text('File size', style: theme.textTheme.titleSmall),
                  const SizedBox(height: 8),
                  Wrap(spacing: 6, runSpacing: 6, children: [
                    for (final kb in _sizes)
                      ChoiceChip(
                        label: Text(kb >= 1000 ? '${kb ~/ 1000} MB' : '$kb KB'),
                        selected: _kb == kb && _custom.text.isEmpty,
                        onSelected: (_) {
                          _custom.clear();
                          _setKb(kb);
                        },
                      ),
                  ]),
                  const SizedBox(height: 10),
                  TextField(
                    controller: _custom,
                    keyboardType: TextInputType.number,
                    decoration: const InputDecoration(isDense: true, labelText: 'Or type the size in KB', suffixText: 'KB'),
                    onChanged: (v) {
                      final n = int.tryParse(v);
                      if (n != null && n >= 10 && n <= 20000) _setKb(n);
                    },
                  ),
                  const Divider(height: 28),
                  Text('Result', style: theme.textTheme.titleSmall),
                  const SizedBox(height: 6),
                  if (r == null)
                    const Text('Working…')
                  else ...[
                    Text('${_kbText(r.size)}  ·  ${r.width} × ${r.height} px', style: theme.textTheme.titleMedium),
                    const SizedBox(height: 4),
                    Text(
                        r.resized
                            ? 'Made smaller from ${r.originalWidth} × ${r.originalHeight} px to fit the size; quality ${(r.quality * 100).round()}%.'
                            : 'Full size kept; quality ${(r.quality * 100).round()}%.',
                        style: theme.textTheme.bodySmall),
                    if (!r.metTarget)
                      Padding(
                        padding: const EdgeInsets.only(top: 6),
                        child: Text('The smallest this picture can be made is ${_kbText(r.size)}: a bigger size is needed.',
                            style: TextStyle(color: theme.colorScheme.error, fontSize: 12)),
                      ),
                  ],
                  const Divider(height: 28),
                  TextField(
                    controller: _name,
                    decoration: const InputDecoration(isDense: true, labelText: 'File name', suffixText: '.jpg'),
                    onChanged: (_) => _nameEdited = true,
                  ),
                  const SizedBox(height: 16),
                  FilledButton.icon(
                    onPressed: r == null || _busy || _saving || widget.saveToFolder == null ? null : _saveFolder,
                    icon: const Icon(Icons.folder_outlined, size: 18),
                    label: Text(_saving ? 'Saving…' : "Save in this application's folder"),
                  ),
                  if (widget.saveToFolder == null)
                    const Padding(
                      padding: EdgeInsets.only(top: 4),
                      child: Text('The Shop Agent is not running on this PC, so the folder cannot be written. You can download it.',
                          style: TextStyle(fontSize: 12)),
                    ),
                  const SizedBox(height: 8),
                  OutlinedButton.icon(
                    onPressed: r == null || _busy ? null : _download,
                    icon: const Icon(Icons.download_outlined, size: 18),
                    label: const Text('Download'),
                  ),
                ]),
              ),
            ]),
          ),
        ]),
      ),
    );
  }
}
