import 'dart:typed_data';

import 'package:file_picker/file_picker.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../application/providers.dart';
import '../../core_engine/models.dart';
import '../../foundation/api_client.dart';
import '../../foundation/open_pdf.dart';
import '../../foundation/print_layout.dart';
import '../widgets/common.dart';
import '../widgets/piece_edit_dialog.dart';
import '../widgets/scan_split_dialog.dart';

/// The Print service (PRT): one upload for everything. The operator picks a scan or picture, separates
/// the pieces (crop, turn, straighten) and says what each is: "Card n - Front", "Card n - Back", "Photo"
/// or "Document". Each piece is put on a print page (Page 1, Page 2 ...); the pieces of one page are laid
/// out together on its paper (A4 or A3): the two sides of one card number merged side by side at real size,
/// photos with their own size and copies, documents with their own size and copies. Each page has its own
/// options and its own Print button. The pieces are cut by the server for this request only and are not saved.
class PrintCardPanel extends ConsumerStatefulWidget {
  const PrintCardPanel({super.key, required this.application, required this.onChanged});
  final Application application;
  final void Function(Application) onChanged;

  @override
  ConsumerState<PrintCardPanel> createState() => _PrintCardPanelState();
}

class _Item {
  _Item(this.label, this.bytes, [this.page = 0, this.qty = 8]);
  final String label;
  final Uint8List bytes;
  int page; // cards and documents: the print page; photos: the 4 x 6 inch photo sheet
  int qty; // photos: copies of it on its sheet (all the photos of a sheet together: at most 8)
}

/// One print page: its paper, its options and the sheets made from its pieces.
class _PageDef {
  String paper = 'A4';
  String documentSize = documentSizes.first;
  List<Uint8List> sheets = [];
  String? problem;
  bool busy = false;
  void dispose() {
  }
}

class _PrintCardPanelState extends ConsumerState<PrintCardPanel> {
  static const _cards = 6, _photos = 4, _documents = 4;

  final List<_PageDef> _pages = [_PageDef()];
  /// Pieces by slot key, in the order of the slots.
  final Map<String, _Item> _items = {};
  bool _busy = false;

  @override
  void dispose() {
    for (final p in _pages) {
      p.dispose();
    }
    super.dispose();
  }

  UploadSlot _slot(String key, String side, String name) => UploadSlot(key, side, name, null, 'applicant', '', true, null, 'start', false);

  /// What a piece can be: a card side, a photo or a document.
  late final List<UploadSlot> _slots = [
    for (var i = 1; i <= _cards; i++) ...[_slot('card$i', 'Front', 'Card $i'), _slot('card$i', 'Back', 'Card $i')],
    for (var i = 1; i <= _photos; i++) _slot('photo$i', 'Single', i == 1 ? 'Photo' : 'Photo $i'),
    for (var i = 1; i <= _documents; i++) _slot('document$i', 'Single', i == 1 ? 'Document' : 'Document $i'),
  ];

  String _key(String documentKey, String side) => '$documentKey|$side';

  Future<void> _pick() async {
    final picked = await FilePicker.platform.pickFiles(type: FileType.custom, allowedExtensions: ['jpg', 'jpeg', 'png', 'webp'], withData: true);
    final file = picked?.files.firstOrNull;
    if (file?.bytes == null || !mounted) return;
    final repo = ref.read(applicationRepositoryProvider);
    setState(() => _busy = true);
    try {
      final boxes = await repo.findScanPieces(widget.application.id, file!.name, file.bytes!);
      if (!mounted) return;
      final pieces = await showDialog<List<ScanPiece>>(
        context: context,
        barrierDismissible: false,
        builder: (_) => ScanSplitDialog(
          bytes: file.bytes!,
          boxes: boxes,
          slots: _slots,
          title: 'Separate the pieces: crop and turn each, then say what it is (Card n - Front / Back, Photo, Document)',
          alreadyAdded: _items.keys.toSet(),
          addedPictures: [for (final e in _ordered) (e.value.label, e.value.bytes)],
          saveLabel: 'Use pieces',
          kept: 'used',
        ),
      );
      if (pieces == null || pieces.isEmpty || !mounted) return;
      final cut = await repo.cutScanPieces(widget.application.id, file.name, file.bytes!, [for (final p in pieces) p.toJson()]);
      if (!mounted) return;
      final touchedPages = <int>{};
      final touchedPhotos = <int>{};
      setState(() {
        for (var i = 0; i < pieces.length; i++) {
          final slot = pieces[i].slot!;
          final key = _key(slot.documentKey, slot.side);
          // Stays on its page when picked again; a card side joins the page of its other side.
          final other = _otherSide(key);
          final page = _items[key]?.page ?? (other == null ? null : _items[other]?.page) ?? 0;
          _items[key] = _Item(slot.side == 'Single' ? slot.name : '${slot.name} - ${slot.side}', cut[i], page, _items[key]?.qty ?? 8);
          if (_isPhoto(key)) {
            touchedPhotos.add(page);
          } else {
            touchedPages.add(page);
          }
        }
      });
      // Only the pages and photo sheets that got a new picture are made again.
      for (final g in touchedPhotos) {
        _fitCopies(g);
      }
      await _refresh(pages: touchedPages, photos: touchedPhotos);
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message, error: true);
    } finally {
      if (mounted) setState(() => _busy = false);
    }
  }

  void _remove(String key) {
    final page = _items[key]!.page;
    setState(() => _items.remove(key));
    _refresh(pages: _isPhoto(key) ? {} : {page}, photos: _isPhoto(key) ? {page} : {});
  }

  /// The other side of the same card ("card2|Front" <-> "card2|Back"), or null for a photo or document.
  String? _otherSide(String key) {
    if (!key.startsWith('card')) return null;
    final parts = key.split('|');
    return '${parts[0]}|${parts[1] == 'Front' ? 'Back' : 'Front'}';
  }

  /// Both sides of a card always stay on the same page, so moving one moves the other.
  void _movePiece(String key, int page) {
    final other = _otherSide(key);
    // Only the page it leaves and the page it joins are made again.
    final touched = {_items[key]!.page, page};
    if (other != null && _items.containsKey(other)) touched.add(_items[other]!.page);
    setState(() {
      _items[key]!.page = page;
      if (other != null && _items.containsKey(other)) _items[other]!.page = page;
    });
    _refresh(pages: touched);
  }

  void _addPage() => setState(() => _pages.add(_PageDef()));

  void _removePage(int index) {
    setState(() {
      for (final entry in _items.entries) {
        if (_isPhoto(entry.key)) continue; // photo sheets are numbered apart from the pages
        final item = entry.value;
        if (item.page == index) {
          item.page = 0;
        } else if (item.page > index) {
          item.page--;
        }
      }
      _pages.removeAt(index).dispose();
    });
    _refresh(pages: {0}); // its pieces joined Page 1; the other pages keep their sheets
  }

  /// The pieces in slot order.
  List<MapEntry<String, _Item>> get _ordered {
    final order = [for (final s in _slots) _key(s.documentKey, s.side)];
    return _items.entries.toList()..sort((a, b) => order.indexOf(a.key).compareTo(order.indexOf(b.key)));
  }

  /// The cards and documents on a print page (photos have their own 4 x 6 sheets).
  List<MapEntry<String, _Item>> _on(int page) => [for (final e in _ordered) if (e.value.page == page && !_isPhoto(e.key)) e];

  bool _isPhoto(String key) => key.startsWith('photo');

  /// The 4 x 6 inch photo sheets by sheet number: each holds one or more photos (up to 8 copies together).
  final Map<int, Uint8List> _photoSheets = {};
  final Map<int, String> _photoProblems = {};

  List<MapEntry<String, _Item>> _photosOn(int sheet) => [for (final e in _ordered) if (_isPhoto(e.key) && e.value.page == sheet) e];

  /// More than 8 copies on a sheet: the photos get 4 copies each (2 photos = 4 + 4).
  void _fitCopies(int sheet) {
    final photos = _photosOn(sheet);
    final total = photos.fold<int>(0, (sum, e) => sum + e.value.qty);
    if (total <= PrintLayout.photosPerSheet) return;
    setState(() {
      for (final e in photos) {
        e.value.qty = 4;
      }
    });
  }

  /// One photo sheet made again from the photos on it (or dropped when none are left).
  Future<void> _rebuildPhoto(int sheet) async {
    final photos = _photosOn(sheet);
    if (photos.isEmpty) {
      if (mounted) setState(() => (_photoSheets.remove(sheet), _photoProblems.remove(sheet)));
      return;
    }
    try {
      final image = await PrintLayout.photoSheet([for (final e in photos) (e.value.bytes, e.value.qty)]);
      if (mounted) {
        setState(() {
          _photoSheets[sheet] = image;
          _photoProblems.remove(sheet);
        });
      }
    } on ArgumentError catch (err) {
      if (mounted) setState(() => (_photoSheets.remove(sheet), _photoProblems[sheet] = '${err.message}'));
    }
  }

  /// A photo goes to another photo sheet (or a new one): only the sheet it leaves and the one it joins are made again.
  void _movePhoto(String key, int sheet) {
    final old = _items[key]!.page;
    setState(() => _items[key]!.page = sheet);
    _fitCopies(sheet);
    _refresh(photos: {old, sheet});
  }

  /// Makes again only what changed: the given print pages and photo sheets. The others stay as they are.
  Future<void> _refresh({Set<int> pages = const {}, Set<int> photos = const {}}) async {
    for (final g in photos) {
      await _rebuildPhoto(g);
    }
    for (final i in pages) {
      await _rebuild(i);
    }
  }

  /// The sheets of one page from the pieces on it: card sides of one number merged, then photos, then documents.
  Future<void> _rebuild(int index) async {
    if (index >= _pages.length) return;
    final page = _pages[index];
    final mine = _on(index);
    if (mine.isEmpty) {
      if (mounted) setState(() => (page.sheets = [], page.problem = null));
      return;
    }
    setState(() => (page.busy = true, page.problem = null));
    try {
      final entries = <PageEntry>[];
      for (var n = 1; n <= _cards; n++) {
        final front = mine.where((e) => e.key == _key('card$n', 'Front')).firstOrNull?.value.bytes;
        final back = mine.where((e) => e.key == _key('card$n', 'Back')).firstOrNull?.value.bytes;
        if (front != null || back != null) entries.add(PageEntry.card(n, front, back));
      }
      for (final e in mine) {
        if (e.key.startsWith('document')) entries.add(PageEntry.document(e.value.bytes));
      }
      final sheets = await PrintLayout.page(entries, page.paper,
          documentSize: page.documentSize);
      if (mounted) setState(() => page.sheets = sheets);
    } on ArgumentError catch (e) {
      if (mounted) setState(() => (page.sheets = [], page.problem = '${e.message}'));
    } finally {
      if (mounted) setState(() => page.busy = false);
    }
  }

  /// All sheets made for one paper size, in page order: one print document for A4, another for A3.
  List<Uint8List> _sheetsOf(String paper) => [for (final p in _pages) if (p.paper == paper) ...p.sheets];

  Future<void> _done() async {
    try {
      final a = await ref.read(applicationRepositoryProvider).setStage(widget.application.id, 'Complete', 'Printed');
      widget.onChanged(a);
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message, error: true);
    }
  }

  Widget _pageCard(ThemeData theme, int index, double width) {
    final page = _pages[index];
    final mine = _on(index);
    final hasDocument = mine.any((e) => e.key.startsWith('document'));
    return Card(
      child: Padding(
        padding: const EdgeInsets.all(12),
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Row(children: [
            Expanded(child: Text('Page ${index + 1}', style: theme.textTheme.titleMedium)),
            if (_pages.length > 1)
              IconButton(tooltip: 'Remove this page (its pieces go to Page 1)', icon: const Icon(Icons.delete_outline), onPressed: () => _removePage(index)),
          ]),
          const SizedBox(height: 4),
          Text(mine.isEmpty ? 'No pieces on this page: choose "Page ${index + 1}" on a piece above.' : mine.map((e) => e.value.label).join('  ·  '),
              style: theme.textTheme.bodySmall),
          if (mine.isNotEmpty) ...[
            const SizedBox(height: 12),
            Wrap(spacing: 16, runSpacing: 12, crossAxisAlignment: WrapCrossAlignment.center, children: [
              if (hasDocument) ...[
                DropdownButton<String>(
                  value: page.documentSize,
                  items: [for (final k in documentSizes) DropdownMenuItem(value: k, child: Text('Document: $k'))],
                  onChanged: (v) {
                    setState(() => page.documentSize = v!);
                    _rebuild(index);
                  },
                ),
              ],
            ]),
            const SizedBox(height: 8),
            if (page.busy) const LinearProgressIndicator(),
            if (page.problem != null) Text(page.problem!, style: TextStyle(color: theme.colorScheme.error)),
            if (page.sheets.isNotEmpty) ...[
              Text('${page.sheets.length} sheet(s) of ${page.paper}', style: theme.textTheme.bodyMedium),
              const SizedBox(height: 8),
              SizedBox(
                // One sheet as wide as the card; more sheets scroll sideways.
                height: (width - 34) * paperSizes[page.paper]!.$2 / paperSizes[page.paper]!.$1,
                child: ListView(scrollDirection: Axis.horizontal, children: [
                  for (final sheet in page.sheets)
                    Padding(
                      padding: const EdgeInsets.only(right: 12),
                      child: AspectRatio(
                        aspectRatio: paperSizes[page.paper]!.$1 / paperSizes[page.paper]!.$2,
                        child: Container(
                          decoration: BoxDecoration(border: Border.all(color: theme.dividerColor), boxShadow: const [BoxShadow(blurRadius: 4, color: Colors.black12)]),
                          child: Image.memory(sheet, fit: BoxFit.contain),
                        ),
                      ),
                    ),
                ]),
              ),
            ],
          ],
        ]),
      ),
    );
  }

  /// A picture to click: it opens the editor (crop, turn, straighten, colours).
  Widget _thumb(String key, {double width = 130}) {
    final item = _items[key]!;
    return Tooltip(
      message: 'Edit ${item.label}',
      child: InkWell(
        onTap: () => _edit(key),
        child: Container(
          width: width,
          height: 90,
          decoration: BoxDecoration(border: Border.all(color: Theme.of(context).dividerColor)),
          child: Stack(children: [
            Positioned.fill(child: Image.memory(item.bytes, fit: BoxFit.contain)),
            const Positioned(right: 2, top: 2, child: Icon(Icons.edit, size: 14, color: Colors.black45)),
          ]),
        ),
      ),
    );
  }

  /// Opens the editor for a piece; the edited picture replaces it and the sheets are made again.
  Future<void> _edit(String key) async {
    final item = _items[key]!;
    final edited = await showDialog<Uint8List>(
      context: context,
      barrierDismissible: false,
      // A photo's crop is always the 35 x 45 mm shape.
      builder: (_) => PieceEditDialog(bytes: item.bytes, title: item.label, aspect: _isPhoto(key) ? photoWidthMm / photoHeightMm : null),
    );
    if (edited == null || !mounted) return;
    setState(() => _items[key] = _Item(item.label, edited, item.page, item.qty));
    await _refresh(pages: _isPhoto(key) ? {} : {item.page}, photos: _isPhoto(key) ? {item.page} : {});
  }

  /// The page and paper choice of a page (cards and documents): shared by the pieces on that page.
  List<Widget> _pageChoice(String key) {
    final item = _items[key]!;
    return [
      DropdownButton<int>(
        isDense: true,
        isExpanded: true,
        value: item.page,
        items: [
          for (var i = 0; i < _pages.length; i++) DropdownMenuItem(value: i, child: Text('On page ${i + 1}')),
          const DropdownMenuItem(value: -1, child: Text('+ Add a page')),
        ],
        onChanged: (v) {
          if (v == -1) {
            // A new page, and this piece goes on it.
            _addPage();
            _movePiece(key, _pages.length - 1);
          } else {
            _movePiece(key, v!);
          }
        },
      ),
      // The paper of the page this piece is on (all pieces of a page share it).
      SegmentedButton<String>(
        showSelectedIcon: false,
        style: const ButtonStyle(visualDensity: VisualDensity.compact),
        segments: const [ButtonSegment(value: 'A4', label: Text('A4')), ButtonSegment(value: 'A3', label: Text('A3'))],
        selected: {_pages[item.page].paper},
        onSelectionChanged: (s) {
          setState(() => _pages[item.page].paper = s.first);
          _rebuild(item.page);
        },
      ),
    ];
  }

  /// Card n: front and back together, one page choice and one paper choice.
  Widget _cardTile(ThemeData theme, int n) {
    final front = _key('card$n', 'Front'), back = _key('card$n', 'Back');
    final any = _items.containsKey(front) ? front : back; // the page lives on both sides
    Widget side(String key, String name) => SizedBox(
          width: 130,
          child: Column(children: [
            if (_items.containsKey(key)) ...[
              _thumb(key),
              Row(children: [
                Expanded(child: Text(name, style: theme.textTheme.bodySmall)),
                IconButton(
                  tooltip: 'Remove',
                  iconSize: 16,
                  visualDensity: VisualDensity.compact,
                  icon: const Icon(Icons.close),
                  onPressed: () => _remove(key),
                ),
              ]),
            ] else
              Container(
                height: 90,
                alignment: Alignment.center,
                decoration: BoxDecoration(border: Border.all(color: theme.dividerColor, style: BorderStyle.solid)),
                child: Text('No $name yet', style: theme.textTheme.bodySmall),
              ),
          ]),
        );
    return SizedBox(
      width: 280,
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Text('Card $n', style: theme.textTheme.titleSmall),
        const SizedBox(height: 4),
        Row(children: [side(front, 'Front'), const SizedBox(width: 12), side(back, 'Back')]),
        ..._pageChoice(any),
      ]),
    );
  }

  /// A photo or a document.
  Widget _singleTile(ThemeData theme, MapEntry<String, _Item> e) => SizedBox(
        width: 150,
        child: Column(children: [
          _thumb(e.key, width: 150),
          Row(children: [
            Expanded(child: Text(e.value.label, style: theme.textTheme.bodySmall, overflow: TextOverflow.ellipsis)),
            IconButton(
              tooltip: 'Remove',
              iconSize: 16,
              visualDensity: VisualDensity.compact,
              icon: const Icon(Icons.close),
              onPressed: () => _remove(e.key),
            ),
          ]),
          if (_isPhoto(e.key)) ...[
            // A photo prints on a 4 x 6 inch sheet (35 x 45 mm); photos can share a sheet.
            DropdownButton<int>(
              isDense: true,
              isExpanded: true,
              value: e.value.page,
              items: [
                for (var g = 0; g <= _items.entries.where((x) => _isPhoto(x.key)).fold<int>(0, (m, x) => x.value.page > m ? x.value.page : m); g++)
                  DropdownMenuItem(value: g, child: Text('On photo sheet ${g + 1}')),
                const DropdownMenuItem(value: -1, child: Text('+ New photo sheet')),
              ],
              onChanged: (v) {
                if (v == -1) {
                  final next = _items.entries.where((x) => _isPhoto(x.key)).fold<int>(0, (m, x) => x.value.page > m ? x.value.page : m) + 1;
                  _movePhoto(e.key, next);
                } else {
                  _movePhoto(e.key, v!);
                }
              },
            ),
            SegmentedButton<int>(
              showSelectedIcon: false,
              style: const ButtonStyle(visualDensity: VisualDensity.compact),
              segments: const [ButtonSegment(value: 4, label: Text('4 copies')), ButtonSegment(value: 8, label: Text('8 copies'))],
              selected: {e.value.qty},
              onSelectionChanged: (v) {
                setState(() => e.value.qty = v.first);
                _rebuildPhoto(e.value.page);
              },
            ),
          ] else
            ..._pageChoice(e.key),
        ]),
      );

  /// One photo sheet (4 x 6 inch) as a column of its own after the pages.
  Widget _photoCard(ThemeData theme, double width, int g) => Card(
        margin: EdgeInsets.zero,
        child: Padding(
          padding: const EdgeInsets.all(12),
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text('Photo sheet ${g + 1} (4 x 6 inch)', style: theme.textTheme.titleMedium),
            const SizedBox(height: 4),
            Text(_photosOn(g).map((e) => '${e.value.label} × ${e.value.qty}').join(' + '), style: theme.textTheme.bodySmall),
            if (_photoProblems[g] != null) Text(_photoProblems[g]!, style: TextStyle(color: theme.colorScheme.error)),
            if (_photoSheets[g] != null) ...[
              const SizedBox(height: 8),
              AspectRatio(
                aspectRatio: photoPaperSize.$1 / photoPaperSize.$2,
                child: Container(
                  decoration: BoxDecoration(border: Border.all(color: theme.dividerColor), boxShadow: const [BoxShadow(blurRadius: 4, color: Colors.black12)]),
                  child: Image.memory(_photoSheets[g]!, fit: BoxFit.contain),
                ),
              ),
            ],
          ]),
        ),
      );

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    return Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
      Card(
        child: Padding(
          padding: const EdgeInsets.all(16),
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text('1. Upload and name the pieces', style: theme.textTheme.titleMedium),
            const SizedBox(height: 4),
            const Text('One upload for everything. Separate the pieces, crop and turn each one upright, and say what it is: '
                '"Card n - Front", "Card n - Back", "Photo" or "Document". You can add more scans (e.g. the backs on another page). '
                'Then choose the print page of each piece: pieces on the same page are printed together on one sheet; '
                'the front and back with the same card number are merged side by side.'),
            const SizedBox(height: 12),
            Wrap(spacing: 8, runSpacing: 8, children: [
              FilledButton.icon(
                onPressed: _busy ? null : _pick,
                icon: const Icon(Icons.add_photo_alternate_outlined),
                label: Text(_items.isEmpty ? 'Upload scan / picture' : 'Upload another scan / picture'),
              ),
              if (_items.isNotEmpty)
                OutlinedButton.icon(
                  onPressed: _busy
                      ? null
                      : () => setState(() {
                            _items.clear();
                            _photoSheets.clear();
                            _photoProblems.clear();
                            for (final p in _pages) {
                              p.sheets = [];
                              p.problem = null;
                            }
                          }),
                  icon: const Icon(Icons.clear_all),
                  label: const Text('Clear all'),
                ),
            ]),
            if (_busy) const Padding(padding: EdgeInsets.only(top: 8), child: LinearProgressIndicator()),
            if (_items.isNotEmpty) ...[
              const SizedBox(height: 12),
              Text('Click a picture to edit it: crop, turn, straighten, colour correction.', style: theme.textTheme.bodySmall),
              const SizedBox(height: 8),
              Wrap(spacing: 12, runSpacing: 12, crossAxisAlignment: WrapCrossAlignment.start, children: [
                // A card's two sides are one tile: one page and one paper choice for the card.
                for (var n = 1; n <= _cards; n++)
                  if (_items.containsKey(_key('card$n', 'Front')) || _items.containsKey(_key('card$n', 'Back'))) _cardTile(theme, n),
                for (final e in _ordered)
                  if (!e.key.startsWith('card')) _singleTile(theme, e),
              ]),
            ],
          ]),
        ),
      ),
      const SizedBox(height: 12),
      // Pages side by side: up to 6 in a row, the 7th starts a new row (fewer when the window is narrow).
      LayoutBuilder(builder: (context, box) {
        const gap = 12.0, minWidth = 250.0;
        final columns = ((box.maxWidth + gap) / (minWidth + gap)).floor().clamp(1, 6);
        final width = (box.maxWidth - gap * (columns - 1)) / columns;
        return Wrap(
          spacing: gap,
          runSpacing: gap,
          crossAxisAlignment: WrapCrossAlignment.start,
          children: [
            // Grouped by layout: the A4 pages, then the A3 pages, then the photos (4 x 6 inch) as the last column.
            for (final paper in paperSizes.keys)
              for (var i = 0; i < _pages.length; i++)
                if (_pages[i].paper == paper) SizedBox(width: width, child: _pageCard(theme, i, width)),
            // The photos come last, as the next column after the pages.
            for (final g in ({..._photoSheets.keys, ..._photoProblems.keys}.toList()..sort()))
              SizedBox(width: width, child: _photoCard(theme, width, g)),
          ],
        );
      }),
      const SizedBox(height: 12),
      Wrap(spacing: 8, runSpacing: 8, children: [
        OutlinedButton.icon(onPressed: _addPage, icon: const Icon(Icons.note_add_outlined), label: const Text('Add a page')),
        // Two documents: every A4 sheet in one, every A3 sheet in the other (a print job has one paper size).
        for (final paper in paperSizes.keys)
          if (_sheetsOf(paper).isNotEmpty)
            FilledButton.icon(
              onPressed: () => printSheets(_sheetsOf(paper), paper),
              icon: const Icon(Icons.print_outlined),
              label: Text('Print all $paper (${_sheetsOf(paper).length} sheet${_sheetsOf(paper).length == 1 ? '' : 's'})'),
            ),
        // The photos: one more document, on 4 x 6 inch paper.
        if (_photoSheets.isNotEmpty)
          FilledButton.icon(
            onPressed: () => printSheets([for (final k in _photoSheets.keys.toList()..sort()) _photoSheets[k]!], photoPaper),
            icon: const Icon(Icons.print_outlined),
            label: Text('Print all 6×4 (${_photoSheets.length} sheet${_photoSheets.length == 1 ? '' : 's'})'),
          ),
        if ((_pages.any((p) => p.sheets.isNotEmpty) || _photoSheets.isNotEmpty) && widget.application.portalStage != 'Complete')
          OutlinedButton.icon(onPressed: _done, icon: const Icon(Icons.check_circle_outline), label: const Text('Printed - mark done')),
      ]),
      if (_pages.any((p) => p.sheets.isNotEmpty) || _photoSheets.isNotEmpty)
        Padding(
          padding: const EdgeInsets.only(top: 8),
          child: Text('In the print window choose the printer, set scale to 100% (no "fit to page") and margins to none.',
              style: theme.textTheme.bodySmall),
        ),
    ]);
  }
}
