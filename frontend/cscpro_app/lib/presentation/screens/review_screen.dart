import 'package:file_picker/file_picker.dart';
import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../application/providers.dart';
import '../../business_service/review_merge.dart';
import '../../core_engine/models.dart';
import '../../foundation/api_client.dart';
import '../widgets/common.dart';

/// Scan documents and review the fields read from them, then save the profile.
/// With [customerId] it edits an existing customer (and adds documents to it).
class ReviewScreen extends ConsumerStatefulWidget {
  const ReviewScreen({super.key, this.customerId});
  final String? customerId;

  @override
  ConsumerState<ReviewScreen> createState() => _ReviewScreenState();
}

class _ReviewScreenState extends ConsumerState<ReviewScreen> {
  List<FieldInfo>? _catalog;
  ReviewMerge? _merge;
  Customer? _existing;
  String? _loadError;

  final _scans = <ScanResult>[];
  final _controllers = <String, TextEditingController>{};
  final _qrText = TextEditingController();
  final _fullAadhaar = TextEditingController();
  Map<String, String> _fieldErrors = {};
  int _scanning = 0;
  bool _saving = false;

  @override
  void initState() {
    super.initState();
    _load();
  }

  @override
  void dispose() {
    for (final c in _controllers.values) {
      c.dispose();
    }
    _qrText.dispose();
    _fullAadhaar.dispose();
    super.dispose();
  }

  Future<void> _load() async {
    try {
      final catalog = await ref.read(fieldCatalogProvider.future);
      final existing = widget.customerId == null ? null : await ref.read(customerRepositoryProvider).get(widget.customerId!);
      final merge = ReviewMerge(catalog, existing: existing);
      for (final f in catalog) {
        _controllers[f.key] = TextEditingController(text: merge.rows[f.key]!.value);
      }
      setState(() {
        _catalog = catalog;
        _existing = existing;
        _merge = merge;
      });
    } catch (e) {
      setState(() => _loadError = '$e');
    }
  }

  void _applyScan(ScanResult scan) {
    setState(() {
      _scans.add(scan);
      _merge!.addScan(scan);
      _syncControllers();
    });
  }

  void _syncControllers() {
    for (final row in _merge!.rows.values) {
      final c = _controllers[row.key]!;
      if (c.text != row.value) c.text = row.value;
    }
  }

  Future<void> _pickImages() async {
    final picked = await FilePicker.platform.pickFiles(type: FileType.image, allowMultiple: true, withData: true);
    if (picked == null) return;
    for (final file in picked.files) {
      if (file.bytes == null) continue;
      setState(() => _scanning++);
      try {
        _applyScan(await ref.read(documentRepositoryProvider).scanImage(file.name, file.bytes!));
      } catch (e) {
        if (mounted) showMessage(context, '${file.name}: $e', error: true);
      } finally {
        if (mounted) setState(() => _scanning--);
      }
    }
  }

  Future<void> _readQrText() async {
    final text = _qrText.text.trim();
    if (text.isEmpty) return;
    setState(() => _scanning++);
    try {
      _applyScan(await ref.read(documentRepositoryProvider).scanQrText(text));
      _qrText.clear();
    } catch (e) {
      if (mounted) showMessage(context, '$e', error: true);
    } finally {
      if (mounted) setState(() => _scanning--);
    }
  }

  List<String> get _scanIds => [for (final s in _scans) if (s.scanId != null) s.scanId!];

  Future<void> _save() async {
    final fields = _merge!.toSave();
    final full = _fullAadhaar.text.replaceAll(' ', '');
    if (full.isNotEmpty) fields.add(FieldValue('aadhaar.number', full, FieldSource.operator, null, null));

    setState(() {
      _saving = true;
      _fieldErrors = {};
    });
    try {
      final saved = await ref.read(customerRepositoryProvider).save(widget.customerId, fields, _scanIds);
      if (!mounted) return;
      showMessage(context, 'Saved ${saved.displayName}');
      context.pushReplacement('/customers/${saved.id}');
    } on ApiException catch (e) {
      if (!mounted) return;
      final existingId = e.fieldErrors['existingCustomerId'];
      if (e.statusCode == 409 && existingId != null) {
        await _offerExisting(e.message, existingId);
      } else {
        setState(() => _fieldErrors = e.fieldErrors);
        showMessage(context, e.message, error: true);
      }
    } finally {
      if (mounted) setState(() => _saving = false);
    }
  }

  /// Same person already saved: attach the scanned documents there instead.
  Future<void> _offerExisting(String message, String existingId) async {
    final attach = await showDialog<bool>(
      context: context,
      builder: (context) => AlertDialog(
        title: const Text('Customer already saved'),
        content: Text(message),
        actions: [
          TextButton(onPressed: () => Navigator.pop(context, false), child: const Text('Cancel')),
          FilledButton(
            onPressed: () => Navigator.pop(context, true),
            child: Text(_scanIds.isEmpty ? 'Open that customer' : 'Add these documents there'),
          ),
        ],
      ),
    );
    if (attach != true || !mounted) return;
    try {
      if (_scanIds.isNotEmpty) await ref.read(customerRepositoryProvider).save(existingId, [], _scanIds);
      if (mounted) context.pushReplacement('/customers/$existingId');
    } catch (e) {
      if (mounted) showMessage(context, '$e', error: true);
    }
  }

  @override
  Widget build(BuildContext context) {
    final title = _existing == null ? 'New customer from documents' : 'Edit ${_existing!.displayName}';
    return Scaffold(
      appBar: AppBar(
        title: Text(title),
        actions: [
          Padding(
            padding: const EdgeInsets.only(right: 12),
            child: FilledButton.icon(
              onPressed: _merge == null || _saving || _scanning > 0 ? null : _save,
              icon: const Icon(Icons.save_outlined),
              label: Text(_saving ? 'Saving…' : 'Save customer'),
            ),
          ),
        ],
      ),
      body: _loadError != null
          ? ErrorView(message: _loadError!, onRetry: () {
              setState(() => _loadError = null);
              _load();
            })
          : _merge == null
              ? const Center(child: CircularProgressIndicator())
              : Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
                  SizedBox(width: 340, child: _documentsPanel()),
                  const VerticalDivider(width: 1),
                  Expanded(child: _fieldsPanel()),
                ]),
    );
  }

  Widget _documentsPanel() {
    return ListView(padding: const EdgeInsets.all(16), children: [
      Text('Documents', style: Theme.of(context).textTheme.titleMedium),
      const SizedBox(height: 8),
      const Text('Add a photo or scan of each card. Aadhaar is read from its QR code; '
          'other cards are read on this PC. Check every value before saving.'),
      const SizedBox(height: 12),
      FilledButton.tonalIcon(
        onPressed: _pickImages,
        icon: const Icon(Icons.add_photo_alternate_outlined),
        label: const Text('Add document images'),
      ),
      const SizedBox(height: 12),
      TextField(
        controller: _qrText,
        decoration: InputDecoration(
          labelText: 'Aadhaar QR (handheld scanner)',
          hintText: 'Click here, then scan the QR',
          suffixIcon: IconButton(icon: const Icon(Icons.qr_code), onPressed: _readQrText, tooltip: 'Read'),
        ),
        onSubmitted: (_) => _readQrText(),
      ),
      if (_scanning > 0) const Padding(padding: EdgeInsets.only(top: 12), child: LinearProgressIndicator()),
      const SizedBox(height: 12),
      for (final s in _scans) _ScanCard(scan: s),
      if (_existing != null && _existing!.documents.isNotEmpty) ...[
        const SizedBox(height: 8),
        Text('Already saved: ${_existing!.documents.length} document(s)', style: Theme.of(context).textTheme.bodySmall),
      ],
    ]);
  }

  Widget _fieldsPanel() {
    final groups = <String, List<FieldInfo>>{};
    for (final f in _catalog!) {
      groups.putIfAbsent(f.group, () => []).add(f);
    }
    return ListView(padding: const EdgeInsets.all(16), children: [
      for (final entry in groups.entries) ...[
        Padding(
          padding: const EdgeInsets.only(top: 8, bottom: 8),
          child: Text(entry.key, style: Theme.of(context).textTheme.titleMedium),
        ),
        Card(
          child: Padding(
            padding: const EdgeInsets.all(12),
            child: Wrap(spacing: 16, runSpacing: 12, children: [
              for (final f in entry.value) SizedBox(width: 360, child: _fieldEditor(f)),
              if (entry.key == 'IDs') SizedBox(width: 360, child: _fullAadhaarEditor()),
            ]),
          ),
        ),
      ],
      const SizedBox(height: 40),
    ]);
  }

  Widget _fieldEditor(FieldInfo info) {
    final row = _merge!.rows[info.key]!;
    final hasValue = row.value.trim().isNotEmpty;
    final warn = row.needsCheck && hasValue;
    final hint = info.key == 'dob'
        ? 'yyyy-MM-dd'
        : info.key == 'gender'
            ? 'M / F / T'
            : null;
    return Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
      TextField(
        controller: _controllers[info.key],
        decoration: InputDecoration(
          labelText: info.label,
          hintText: hint,
          errorText: _fieldErrors[info.key],
          suffixIcon: hasValue
              ? Padding(
                  padding: const EdgeInsets.all(8),
                  child: SourceChip(source: row.source, confidence: row.confidence),
                )
              : null,
          enabledBorder: warn
              ? const OutlineInputBorder(borderSide: BorderSide(color: Color(0xFFD97706), width: 1.5))
              : null,
          helperText: warn ? 'Not clearly read: please check' : null,
        ),
        onChanged: (text) => setState(() => row.typed(text)),
      ),
      if (row.alternatives.isNotEmpty)
        Padding(
          padding: const EdgeInsets.only(top: 4),
          child: Wrap(spacing: 6, runSpacing: 4, children: [
            const Text('Also read:', style: TextStyle(fontSize: 12)),
            for (final alt in row.alternatives)
              ActionChip(
                visualDensity: VisualDensity.compact,
                label: Text('${alt.value}  (${alt.fileName})', style: const TextStyle(fontSize: 12)),
                onPressed: () => setState(() {
                  row
                    ..set(alt)
                    ..locked = true;
                  _controllers[row.key]!.text = alt.value;
                }),
              ),
          ]),
        ),
    ]);
  }

  Widget _fullAadhaarEditor() {
    final fromScan = _scans.any((s) => s.fullAadhaarRead);
    return TextField(
      controller: _fullAadhaar,
      obscureText: true,
      keyboardType: TextInputType.number,
      decoration: InputDecoration(
        labelText: 'Full Aadhaar number (optional)',
        errorText: _fieldErrors['aadhaar.number'],
        helperText: _existing?.hasFullAadhaar == true
            ? 'Already stored (encrypted). Type only to replace it.'
            : fromScan
                ? 'Read from the card image; it will be stored encrypted. Leave this empty.'
                : 'Stored encrypted; shown only when a form needs it.',
        helperMaxLines: 2,
      ),
    );
  }
}

class _ScanCard extends StatelessWidget {
  const _ScanCard({required this.scan});
  final ScanResult scan;

  @override
  Widget build(BuildContext context) {
    return Card(
      margin: const EdgeInsets.only(bottom: 8),
      child: Padding(
        padding: const EdgeInsets.all(12),
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Row(children: [
            Icon(scan.documentType == 'Unknown' ? Icons.help_outline : Icons.badge_outlined, size: 18),
            const SizedBox(width: 6),
            Expanded(
              child: Text(documentTypeLabel(scan.documentType), style: const TextStyle(fontWeight: FontWeight.w600)),
            ),
            if (scan.qrFound)
              Tooltip(
                message: scan.qrSignatureValid == true
                    ? 'UIDAI signature verified'
                    : scan.qrSignatureValid == false
                        ? 'Signature did NOT verify'
                        : 'Signature not checked (no UIDAI certificate set up)',
                child: Icon(
                  scan.qrSignatureValid == false ? Icons.gpp_bad_outlined : Icons.verified_outlined,
                  size: 18,
                  color: scan.qrSignatureValid == false ? Colors.red : Colors.green,
                ),
              ),
          ]),
          Text(scan.fileName, style: Theme.of(context).textTheme.bodySmall, overflow: TextOverflow.ellipsis),
          Text('${scan.fields.length} value(s) read${scan.aadhaarMasked != null ? '  ·  ${scan.aadhaarMasked}' : ''}',
              style: Theme.of(context).textTheme.bodySmall),
          for (final w in scan.warnings)
            Padding(
              padding: const EdgeInsets.only(top: 4),
              child: Text(w, style: const TextStyle(fontSize: 12, color: Color(0xFFB45309))),
            ),
          if (scan.ocrText != null && scan.ocrText!.trim().isNotEmpty)
            ExpansionTile(
              tilePadding: EdgeInsets.zero,
              dense: true,
              title: const Text('Text read from the image', style: TextStyle(fontSize: 12)),
              children: [SelectableText(scan.ocrText!, style: const TextStyle(fontSize: 12))],
            ),
        ]),
      ),
    );
  }
}
