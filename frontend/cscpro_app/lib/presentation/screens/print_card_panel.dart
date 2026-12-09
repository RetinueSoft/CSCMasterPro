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

  // ---- Look: tiles and page cards in a grid of up to 6 columns ----

  static const _border = Color(0xFFE2E2EA);
  static const _panelColor = Color(0xFFF1F1F6);

  /// A white rounded card.
  Widget _surface({required Widget child}) => Container(
        padding: const EdgeInsets.all(12),
        decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(12), border: Border.all(color: _border)),
        child: child,
      );

  /// A light grey area inside a card (pictures sit on it).
  Widget _panel({required Widget child}) => Container(
        width: double.infinity,
        padding: const EdgeInsets.all(8),
        decoration: BoxDecoration(color: _panelColor, borderRadius: BorderRadius.circular(8)),
        child: child,
      );

  /// A small two or three way switch (A4 | A3, 4 | 8).
  Widget _pill<T>(List<(T, String)> options, T selected, void Function(T) onChanged) {
    final primary = Theme.of(context).colorScheme.primary;
    return Container(
      decoration: BoxDecoration(color: _panelColor, borderRadius: BorderRadius.circular(20), border: Border.all(color: _border)),
      padding: const EdgeInsets.all(2),
      child: Row(mainAxisSize: MainAxisSize.min, children: [
        for (final (value, label) in options)
          InkWell(
            borderRadius: BorderRadius.circular(18),
            onTap: () => onChanged(value),
            child: Container(
              padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 5),
              decoration: BoxDecoration(color: value == selected ? primary.withValues(alpha: 0.18) : null, borderRadius: BorderRadius.circular(18)),
              child: Text(label, style: TextStyle(fontSize: 12, fontWeight: value == selected ? FontWeight.w600 : FontWeight.w400)),
            ),
          ),
      ]),
    );
  }

  /// Equal columns, up to 6 across; the next one starts a new row (fewer across when the window is narrow).
  Widget _grid(List<Widget Function(double width)> children, {double minWidth = 230}) => LayoutBuilder(builder: (context, box) {
        const gap = 12.0;
        final columns = ((box.maxWidth + gap) / (minWidth + gap)).floor().clamp(1, 6);
        final width = (box.maxWidth - gap * (columns - 1)) / columns;
        return Wrap(
          spacing: gap,
          runSpacing: gap,
          crossAxisAlignment: WrapCrossAlignment.start,
          children: [for (final c in children) SizedBox(width: width, child: c(width))],
        );
      });

  /// A grey band holding a grid.
  Widget _band(Color color, Widget child) => Container(
        width: double.infinity,
        padding: const EdgeInsets.all(14),
        decoration: BoxDecoration(color: color, borderRadius: BorderRadius.circular(14)),
        child: child,
      );

  Widget _sheetPreview(List<Uint8List> sheets, String paper, double cardWidth) {
    final ratio = paperSizes[paper]?.$1 == null ? photoPaperSize.$1 / photoPaperSize.$2 : paperSizes[paper]!.$1 / paperSizes[paper]!.$2;
    final w = cardWidth - 24 - 16; // card padding and panel padding
    return _panel(
      child: SizedBox(
        // One sheet as wide as the card; more sheets scroll sideways.
        height: w / ratio,
        child: ListView(scrollDirection: Axis.horizontal, children: [
          for (final sheet in sheets)
            Padding(
              padding: const EdgeInsets.only(right: 8),
              child: AspectRatio(
                aspectRatio: ratio,
                child: Container(
                  decoration: const BoxDecoration(color: Colors.white, boxShadow: [BoxShadow(blurRadius: 3, color: Colors.black12)]),
                  child: Image.memory(sheet, fit: BoxFit.contain),
                ),
              ),
            ),
        ]),
      ),
    );
  }

  Widget _pageCard(ThemeData theme, int index, double width) {
    final page = _pages[index];
    final mine = _on(index);
    final hasDocument = mine.any((e) => e.key.startsWith('document'));
    return _surface(
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Row(children: [
          Expanded(child: Text('Page ${index + 1}', style: theme.textTheme.titleMedium?.copyWith(fontWeight: FontWeight.w600))),
          if (_pages.length > 1)
            InkWell(
              onTap: () => _removePage(index),
              child: const Tooltip(message: 'Remove this page (its pieces go to Page 1)', child: Icon(Icons.delete_outline, size: 20)),
            ),
        ]),
        const SizedBox(height: 2),
        Text(mine.isEmpty ? 'No pieces yet' : mine.map((e) => e.value.label).join(' · '),
            style: theme.textTheme.bodySmall, maxLines: 2, overflow: TextOverflow.ellipsis),
        const Divider(height: 20),
        if (mine.isNotEmpty) ...[
          Row(children: [
            Expanded(child: Text(page.sheets.isEmpty ? '' : '${page.sheets.length} sheet(s) of ${page.paper}', style: theme.textTheme.bodySmall)),
            if (hasDocument)
              DropdownButton<String>(
                isDense: true,
                underline: const SizedBox.shrink(),
                value: page.documentSize,
                items: [for (final k in documentSizes) DropdownMenuItem(value: k, child: Text('Document: $k', style: const TextStyle(fontSize: 12)))],
                onChanged: (v) {
                  setState(() => page.documentSize = v!);
                  _rebuild(index);
                },
              ),
          ]),
          const SizedBox(height: 6),
          if (page.busy) const LinearProgressIndicator(),
          if (page.problem != null) Text(page.problem!, style: TextStyle(color: theme.colorScheme.error, fontSize: 12)),
          if (page.sheets.isNotEmpty) _sheetPreview(page.sheets, page.paper, width),
        ],
      ]),
    );
  }

  /// One photo sheet (4 x 6 inch) as a card of its own.
  Widget _photoCard(ThemeData theme, double width, int g) => _surface(
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Text('Photo sheet ${g + 1} (4 × 6 inch)', style: theme.textTheme.titleMedium?.copyWith(fontWeight: FontWeight.w600)),
          const SizedBox(height: 2),
          Text('35×45 mm passport grid', style: theme.textTheme.bodySmall),
          const Divider(height: 20),
          Row(children: [
            Expanded(child: Text(_photoSheets[g] == null ? '' : '1 sheet(s) of 6×4', style: theme.textTheme.bodySmall)),
            Flexible(
              child: Container(
                padding: const EdgeInsets.symmetric(horizontal: 10, vertical: 5),
                decoration: BoxDecoration(color: _panelColor, borderRadius: BorderRadius.circular(20), border: Border.all(color: _border)),
                child: Text(_photosOn(g).map((e) => '${e.value.label} × ${e.value.qty}').join(' + '),
                    style: const TextStyle(fontSize: 12), overflow: TextOverflow.ellipsis),
              ),
            ),
          ]),
          const SizedBox(height: 6),
          if (_photoProblems[g] != null) Text(_photoProblems[g]!, style: TextStyle(color: theme.colorScheme.error, fontSize: 12)),
          if (_photoSheets[g] != null) _sheetPreview([_photoSheets[g]!], photoPaper, width),
        ]),
      );

  /// A picture to click: it opens the editor (crop, turn, straighten, colours).
  Widget _thumb(String key, {double height = 70}) {
    final item = _items[key]!;
    return Tooltip(
      message: 'Edit ${item.label}',
      child: InkWell(
        borderRadius: BorderRadius.circular(6),
        onTap: () => _edit(key),
        child: Container(
          height: height,
          width: double.infinity,
          decoration: BoxDecoration(color: Colors.white, borderRadius: BorderRadius.circular(6), border: Border.all(color: _border)),
          child: Stack(children: [
            Positioned.fill(child: Padding(padding: const EdgeInsets.all(2), child: Image.memory(item.bytes, fit: BoxFit.contain))),
            Positioned(
              right: 3,
              top: 3,
              child: Container(
                padding: const EdgeInsets.all(3),
                decoration: const BoxDecoration(color: Colors.white70, shape: BoxShape.circle),
                child: const Icon(Icons.edit, size: 12, color: Colors.black54),
              ),
            ),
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

  Widget _removeButton(String key) => InkWell(
        onTap: () => _remove(key),
        child: const Tooltip(message: 'Remove', child: Padding(padding: EdgeInsets.all(2), child: Icon(Icons.close, size: 16))),
      );

  Widget _tileTitle(ThemeData theme, String title, Widget trailing) => Row(children: [
        Expanded(child: Text(title, style: theme.textTheme.titleSmall?.copyWith(fontWeight: FontWeight.w700))),
        trailing,
      ]);

  /// The page (and its paper) of a card or document: one dropdown and one A4 | A3 choice.
  Widget _pageFooter(String key) {
    final item = _items[key]!;
    return Row(children: [
      Expanded(
        child: DropdownButton<int>(
          isDense: true,
          isExpanded: true,
          underline: const SizedBox.shrink(),
          value: item.page,
          items: [
            for (var i = 0; i < _pages.length; i++) DropdownMenuItem(value: i, child: Text('On page ${i + 1}', style: const TextStyle(fontSize: 13))),
            const DropdownMenuItem(value: -1, child: Text('+ Add a page', style: TextStyle(fontSize: 13))),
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
      ),
      const SizedBox(width: 6),
      // The paper of the page this piece is on (all pieces of a page share it).
      _pill<String>([('A4', 'A4'), ('A3', 'A3')], _pages[item.page].paper, (v) {
        setState(() => _pages[item.page].paper = v);
        _rebuild(item.page);
      }),
    ]);
  }

  /// Card n: front and back together in one tile, with one page and one paper choice.
  Widget _cardTile(ThemeData theme, int n) {
    final front = _key('card$n', 'Front'), back = _key('card$n', 'Back');
    final any = _items.containsKey(front) ? front : back; // the page lives on both sides
    Widget side(String key, String name) => Expanded(
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            if (_items.containsKey(key)) ...[
              _thumb(key),
              const SizedBox(height: 2),
              Row(children: [Expanded(child: Text(name, style: const TextStyle(fontSize: 12))), _removeButton(key)]),
            ] else ...[
              Container(
                height: 70,
                alignment: Alignment.center,
                decoration: BoxDecoration(borderRadius: BorderRadius.circular(6), border: Border.all(color: _border)),
                child: Text('No $name yet', style: theme.textTheme.bodySmall),
              ),
              const SizedBox(height: 2),
              Text(name, style: const TextStyle(fontSize: 12)),
            ],
          ]),
        );
    return _surface(
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        _tileTitle(theme, 'Card $n', Text('Front & Back', style: theme.textTheme.bodySmall)),
        const SizedBox(height: 8),
        _panel(child: Row(crossAxisAlignment: CrossAxisAlignment.start, children: [side(front, 'Front'), const SizedBox(width: 8), side(back, 'Back')])),
        const Divider(height: 20),
        _pageFooter(any),
      ]),
    );
  }

  /// A photo or a document.
  Widget _singleTile(ThemeData theme, MapEntry<String, _Item> e) {
    final photo = _isPhoto(e.key);
    return _surface(
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        _tileTitle(theme, e.value.label, _removeButton(e.key)),
        const SizedBox(height: 8),
        _panel(child: _thumb(e.key, height: 110)),
        const Divider(height: 20),
        if (photo) ...[
          // A photo goes on a 4 x 6 inch sheet (35 x 45 mm); photos can share a sheet, 4 or 8 copies each.
          DropdownButton<int>(
            isDense: true,
            isExpanded: true,
            underline: const SizedBox.shrink(),
            value: e.value.page,
            items: [
              for (var g = 0; g <= _lastPhotoSheet; g++) DropdownMenuItem(value: g, child: Text('On photo sheet ${g + 1}', style: const TextStyle(fontSize: 13))),
              const DropdownMenuItem(value: -1, child: Text('+ New photo sheet', style: TextStyle(fontSize: 13))),
            ],
            onChanged: (v) => _movePhoto(e.key, v == -1 ? _lastPhotoSheet + 1 : v!),
          ),
          const SizedBox(height: 4),
          Row(children: [
            Expanded(child: Text('4×6 in · 35×45 mm', style: theme.textTheme.bodySmall)),
            _pill<int>([(4, '4'), (8, '8')], e.value.qty, (v) {
              setState(() => e.value.qty = v);
              _rebuildPhoto(e.value.page);
            }),
          ]),
        ] else
          _pageFooter(e.key),
      ]),
    );
  }

  /// The highest photo sheet number in use.
  int get _lastPhotoSheet => _items.entries.where((x) => _isPhoto(x.key)).fold<int>(0, (m, x) => x.value.page > m ? x.value.page : m);

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final photoGroups = {..._photoSheets.keys, ..._photoProblems.keys}.toList()..sort();
    final anySheets = _pages.any((p) => p.sheets.isNotEmpty) || _photoSheets.isNotEmpty;
    final pieceTiles = <Widget Function(double)>[
      for (var n = 1; n <= _cards; n++)
        if (_items.containsKey(_key('card$n', 'Front')) || _items.containsKey(_key('card$n', 'Back'))) (_) => _cardTile(theme, n),
      for (final e in _ordered)
        if (!e.key.startsWith('card')) (_) => _singleTile(theme, e),
    ];
    return Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
      Text(
          'One upload for everything. Separate the pieces, crop and turn each one upright, and say what it is: "Card n - Front", '
          '"Card n - Back", "Photo" or "Document". You can add more scans (e.g. the backs on another page). Then choose the print page of '
          'each piece: pieces on the same page are printed together on one sheet; the front and back with the same card number are merged side by side.',
          style: theme.textTheme.bodySmall),
      const SizedBox(height: 12),
      Row(children: [
        FilledButton.icon(
          style: FilledButton.styleFrom(shape: const StadiumBorder()),
          onPressed: _busy ? null : _pick,
          icon: const Icon(Icons.add_photo_alternate_outlined, size: 18),
          label: Text(_items.isEmpty ? 'Upload scan / picture' : 'Upload another scan / picture'),
        ),
        const SizedBox(width: 8),
        if (_items.isNotEmpty)
          OutlinedButton.icon(
            style: OutlinedButton.styleFrom(shape: const StadiumBorder()),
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
            icon: const Icon(Icons.clear_all, size: 18),
            label: const Text('Clear all'),
          ),
        const Spacer(),
        if (_items.isNotEmpty)
          Flexible(
            child: Row(mainAxisSize: MainAxisSize.min, children: [
              const Icon(Icons.edit_outlined, size: 14),
              const SizedBox(width: 4),
              Flexible(child: Text('Click a picture to edit it: crop, turn, straighten, colour correction.', style: theme.textTheme.bodySmall)),
            ]),
          ),
      ]),
      if (_busy) const Padding(padding: EdgeInsets.only(top: 8), child: LinearProgressIndicator()),
      if (_items.isNotEmpty) ...[
        const SizedBox(height: 12),
        _band(const Color(0xFFF8F8FC), _grid(pieceTiles)),
      ],
      const SizedBox(height: 16),
      // Pages grouped by layout: the A4 pages, then the A3 pages, then the photo sheets (4 x 6 inch) as the last columns.
      _band(
        const Color(0xFFF0F0F6),
        _grid([
          for (final paper in paperSizes.keys)
            for (var i = 0; i < _pages.length; i++)
              if (_pages[i].paper == paper) (w) => _pageCard(theme, i, w),
          for (final g in photoGroups) (w) => _photoCard(theme, w, g),
        ]),
      ),
      const SizedBox(height: 16),
      const Divider(height: 1),
      const SizedBox(height: 12),
      Wrap(spacing: 8, runSpacing: 8, children: [
        OutlinedButton.icon(
          style: OutlinedButton.styleFrom(shape: const StadiumBorder()),
          onPressed: _addPage,
          icon: const Icon(Icons.note_add_outlined, size: 18),
          label: const Text('Add a page'),
        ),
        // Three documents: every A4 sheet in one, every A3 sheet in the other, every 4 x 6 inch photo sheet in the third.
        for (final paper in paperSizes.keys)
          if (_sheetsOf(paper).isNotEmpty)
            FilledButton.icon(
              style: FilledButton.styleFrom(shape: const StadiumBorder()),
              onPressed: () => printSheets(_sheetsOf(paper), paper),
              icon: const Icon(Icons.print_outlined, size: 18),
              label: Text('Print all $paper (${_sheetsOf(paper).length} sheet${_sheetsOf(paper).length == 1 ? '' : 's'})'),
            ),
        if (_photoSheets.isNotEmpty)
          FilledButton.icon(
            style: FilledButton.styleFrom(shape: const StadiumBorder()),
            onPressed: () => printSheets([for (final k in _photoSheets.keys.toList()..sort()) _photoSheets[k]!], photoPaper),
            icon: const Icon(Icons.print_outlined, size: 18),
            label: Text('Print all 6×4 (${_photoSheets.length} sheet${_photoSheets.length == 1 ? '' : 's'})'),
          ),
        if (anySheets && widget.application.portalStage != 'Complete')
          OutlinedButton.icon(
            style: OutlinedButton.styleFrom(shape: const StadiumBorder()),
            onPressed: _done,
            icon: const Icon(Icons.check_circle_outline, size: 18),
            label: const Text('Printed — mark done'),
          ),
      ]),
      if (anySheets)
        Padding(
          padding: const EdgeInsets.only(top: 8),
          child: Text('In the print window choose the printer, set scale to 100% (no "fit to page") and margins to none.',
              style: theme.textTheme.bodySmall),
        ),
    ]);
  }
}
