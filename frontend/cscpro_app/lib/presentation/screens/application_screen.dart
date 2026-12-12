import 'dart:async';

import 'package:file_picker/file_picker.dart';
import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../application/providers.dart';
import '../../core_engine/models.dart';
import '../../foundation/api_client.dart';
import '../../foundation/image_compress.dart';
import '../widgets/common.dart';
import '../../foundation/local_store.dart';
import '../../foundation/open_pdf.dart';
import '../widgets/image_viewer.dart';
import '../widgets/photo_crop.dart';
import '../widgets/scan_split_dialog.dart';
import '../widgets/search_select.dart';
import '../widgets/tamil_text_field.dart';
import '../widgets/crop_dialog.dart';
import '../widgets/stage_chip.dart';
import 'can_registration_dialog.dart';
import 'print_card_panel.dart';

/// One application: upload each needed document into its slot (grouped by whose
/// document it is; two-sided ones have Front and Back), see what was read, and log in
/// to the e-Sevai portal.
class ApplicationScreen extends ConsumerStatefulWidget {
  const ApplicationScreen({super.key, required this.id});
  final String id;

  @override
  ConsumerState<ApplicationScreen> createState() => _ApplicationScreenState();
}

class _ApplicationScreenState extends ConsumerState<ApplicationScreen> {
  Application? _app;
  String? _error;
  bool _serviceOpen = false;
  final _busy = <String>{};

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try {
      final a = await ref.read(applicationRepositoryProvider).get(widget.id);
      if (mounted) setState(() => (_app = a, _error = null));
    } catch (e) {
      if (mounted) setState(() => _error = '$e');
    }
  }

  String _slotId(UploadSlot s) => '${s.documentKey}/${s.side}';

  Future<void> _upload(UploadSlot slot) async {
    final picked = await FilePicker.platform.pickFiles(
      type: FileType.custom,
      allowedExtensions: ['jpg', 'jpeg', 'png', 'webp', 'pdf'],
      withData: true,
    );
    final file = picked?.files.firstOrNull;
    if (file?.bytes == null || !mounted) return;
    setState(() => _busy.add(_slotId(slot)));
    try {
      final agent = await LocalAgent.find();
      final ready = await _prepare(agent, slot, file!.name, file.bytes!);
      final a = await ref.read(applicationRepositoryProvider)
          .upload(widget.id, slot, ready.name, ready.bytes, shopPcPath: ready.path);
      if (!mounted) return;
      setState(() => _app = a);
      if (ready.path == null) showMessage(context, _notKept(agent), error: true);
    } catch (e) {
      if (mounted) showMessage(context, '${slot.name}: $e', error: true);
    } finally {
      if (mounted) setState(() => _busy.remove(_slotId(slot)));
    }
  }

  /// One upload made ready, both at once: the full file saved in this PC's agent folder (as Print
  /// does), and the compressed one the server gets (a PDF or a small picture goes as it is).
  Future<({String name, Uint8List bytes, String? path})> _prepare(
      LocalAgent? agent, UploadSlot slot, String name, Uint8List full) async {
    final folder = _app?.folderName;
    final side = switch (slot.side) { 'Front' => '-front', 'Back' => '-back', _ => '' };
    Future<String?> keep() async =>
        agent == null || folder == null ? null : agent.keepUpload(folder, '${slot.documentKey}$side', full);
    Future<(String, Uint8List)> small() async {
      if (name.toLowerCase().endsWith('.pdf') || full.length <= _serverBytes) return (name, full);
      try {
        final made = await compressToTarget(full, _serverBytes);
        final dot = name.lastIndexOf('.');
        return ('${dot > 0 ? name.substring(0, dot) : name}.jpg', made.bytes);
      } catch (_) {
        return (name, full); // not a picture the browser can open: the server says why
      }
    }

    final (path, (sentName, sent)) = await (keep(), small()).wait;
    return (name: sentName, bytes: sent, path: path);
  }

  /// About the size sent to the server, which keeps a still smaller copy after reading it.
  static const _serverBytes = 600 * 1024;

  String _notKept(LocalAgent? agent) => agent == null
      ? 'Uploaded, but not saved in a folder on this PC (no Shop Agent running here). It is copied to a shop PC when one connects.'
      : !agent.keepsUploads
          ? 'Uploaded, but not saved on this PC: install the newest Shop Agent here (Config > Storage).'
          : "Uploaded, but it could not be saved in the agent's folder on this PC.";

  /// Deletes this application after two confirmations: first what is deleted, then typing DELETE.
  Future<void> _delete(Application a) async {
    final uploads = a.slots.where((s) => s.upload != null).length;
    final first = await showDialog<bool>(
      context: context,
      builder: (c) => AlertDialog(
        icon: Icon(Icons.warning_amber_rounded, color: Theme.of(c).colorScheme.error, size: 36),
        title: const Text('Delete this application?'),
        content: Text('${a.serviceCode} ${a.serviceName}\n'
            'Status: ${portalStageLabel(a.portalStage)}${a.canNumber == null ? '' : '  ·  CAN ${a.canNumber}'}\n\n'
            'It is removed from the app with its $uploads upload(s). The pictures on this PC (the application folder '
            'and the Shop Agent folder) are kept. Nothing is changed on e-Sevai.'),
        actions: [
          TextButton(onPressed: () => Navigator.pop(c, false), child: const Text('Cancel')),
          FilledButton(
            style: FilledButton.styleFrom(backgroundColor: Theme.of(c).colorScheme.error),
            onPressed: () => Navigator.pop(c, true),
            child: const Text('Continue'),
          ),
        ],
      ),
    );
    if (first != true || !mounted) return;
    final typed = TextEditingController();
    final second = await showDialog<bool>(
      context: context,
      builder: (c) => StatefulBuilder(
        builder: (c, set) => AlertDialog(
          title: const Text('Are you sure?'),
          content: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.start, children: [
            const Text('This cannot be undone. Type DELETE to confirm.'),
            const SizedBox(height: 12),
            TextField(controller: typed, autofocus: true, onChanged: (_) => set(() {}), decoration: const InputDecoration(labelText: 'Type DELETE')),
          ]),
          actions: [
            TextButton(onPressed: () => Navigator.pop(c, false), child: const Text('Cancel')),
            FilledButton(
              style: FilledButton.styleFrom(backgroundColor: Theme.of(c).colorScheme.error),
              onPressed: typed.text.trim() == 'DELETE' ? () => Navigator.pop(c, true) : null,
              child: const Text('Delete application'),
            ),
          ],
        ),
      ),
    );
    typed.dispose();
    if (second != true || !mounted) return;
    try {
      await ref.read(applicationRepositoryProvider).deleteApplication(a.id);
      await localDelete('print:${a.id}'); // what the Print service kept in this browser
      if (!mounted) return;
      showMessage(context, 'Application deleted.');
      Navigator.of(context).pop();
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message, error: true);
    }
  }

  /// The operator sets the e-Sevai status by hand (a step was done on e-Sevai outside the app).
  Future<void> _setStage(Application a) async {
    var stage = a.portalStage;
    final note = TextEditingController();
    final ok = await showDialog<bool>(
      context: context,
      builder: (c) => StatefulBuilder(
        builder: (c, set) => AlertDialog(
          title: const Text('Update status'),
          content: SizedBox(
            width: 420,
            child: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.start, children: [
              const Text('Use this when a step was done on e-Sevai by hand, or the app missed it.'),
              const SizedBox(height: 12),
              RadioGroup<String>(
                groupValue: stage,
                onChanged: (v) => set(() => stage = v ?? stage),
                child: Column(mainAxisSize: MainAxisSize.min, children: [
                  for (final s in portalStages)
                    RadioListTile<String>(dense: true, contentPadding: EdgeInsets.zero, value: s, title: Text(portalStageLabel(s))),
                ]),
              ),
              TextField(controller: note, decoration: const InputDecoration(labelText: 'Why (recorded)')),
            ]),
          ),
          actions: [
            TextButton(onPressed: () => Navigator.pop(c, false), child: const Text('Cancel')),
            FilledButton(onPressed: () => Navigator.pop(c, true), child: const Text('Save')),
          ],
        ),
      ),
    );
    if (ok != true || !mounted || stage == a.portalStage) return;
    try {
      final updated = await ref.read(applicationRepositoryProvider).setStage(a.id, stage, note.text.trim());
      if (mounted) setState(() => _app = updated);
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message, error: true);
    }
  }

  /// Checks the application's status on e-Sevai (what the robot does there is to be decided).
  void _checkStatus(Application a) =>
      showMessage(context, 'Status check on e-Sevai is not set up yet: tell us what the robot should look at.');

  /// The operator gives or corrects the applicant's mobile number.
  Future<void> _editMobile(Application a) async {
    final m = await askMobileNumber(context,
        current: a.mobile, title: 'Mobile number', hint: "The mobile number of the applicant (the CAN's, where e-Sevai sends OTPs).");
    if (m == null || !mounted) return;
    try {
      final updated = await ref.read(applicationRepositoryProvider).setMobile(a.id, m);
      if (mounted) setState(() => _app = updated);
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.fieldErrors['mobile'] ?? e.message, error: true);
    }
  }

  /// Step 1 done: the step folds and the e-Sevai login opens.
  Future<void> _completeDocuments(Application a) async {
    setState(() => _busy.add('complete'));
    try {
      final updated = await ref.read(applicationRepositoryProvider).completeDocuments(a.id);
      if (mounted) setState(() => _app = updated);
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message, error: true);
    } finally {
      if (mounted) setState(() => _busy.remove('complete'));
    }
  }

  /// A scanned A4 page with several proofs: the app finds the cards, the operator checks the
  /// boxes and says what each piece is, and each piece is saved in its document: the full piece
  /// in this PC's agent folder, a compressed one on the server (as Print works).
  Future<void> _splitPage(Application a) async {
    final picked = await FilePicker.platform.pickFiles(type: FileType.custom, allowedExtensions: ['jpg', 'jpeg', 'png', 'webp'], withData: true);
    final file = picked?.files.firstOrNull;
    if (file?.bytes == null || !mounted) return;
    final repo = ref.read(applicationRepositoryProvider);
    try {
      showMessage(context, 'Finding the cards on the page…');
      final boxes = await repo.findScanPieces(a.id, file!.name, file.bytes!);
      if (!mounted) return;
      final pieces = await showDialog<List<ScanPiece>>(
        context: context,
        barrierDismissible: false,
        builder: (_) => ScanSplitDialog(
          bytes: file.bytes!,
          boxes: boxes,
          // Pictures only (a PDF cannot be cut): the documents asked for at the start.
          slots: a.slots.where((s) => s.stage == 'start').toList(),
        ),
      );
      if (pieces == null || pieces.isEmpty || !mounted) return;
      setState(() => _busy.add('split'));
      if ({for (final p in pieces) '${p.slot!.documentKey}|${p.slot!.side}'}.length < pieces.length) {
        showMessage(context, 'Two pieces are set to the same document. Give each piece its own.', error: true);
        return;
      }
      final full = await repo.cutScanPieces(a.id, file.name, file.bytes!, [for (final p in pieces) p.toJson()]);
      final agent = await LocalAgent.find();
      final ready = await [
        for (var i = 0; i < pieces.length; i++)
          _prepare(agent, pieces[i].slot!, '${pieces[i].slot!.documentKey}.jpg', full[i]),
      ].wait;
      // One after another: each upload updates the same application.
      for (var i = 0; i < pieces.length; i++) {
        final updated = await repo.upload(a.id, pieces[i].slot!, ready[i].name, ready[i].bytes, shopPcPath: ready[i].path);
        if (!mounted) return;
        setState(() => _app = updated);
      }
      if (!mounted) return;
      final missed = ready.any((r) => r.path == null);
      showMessage(context, missed ? _notKept(agent) : '${pieces.length} piece(s) saved. Check each one with Check & correct.',
          error: missed);
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message, error: true);
    } finally {
      if (mounted) setState(() => _busy.remove('split'));
    }
  }

  /// Opens an upload kept on the shop PC in the agent's viewer window.
  Future<void> _openOnShopPc(UploadedDocument up) async {
    try {
      await ref.read(applicationRepositoryProvider).viewOnAgent(widget.id, up.id);
      if (mounted) showMessage(context, 'Opened ${up.fileName} in the agent window on the shop PC.');
    } catch (e) {
      if (mounted) showMessage(context, '$e', error: true);
    }
  }

  Future<void> _remove(UploadSlot slot) async {
    setState(() => _busy.add(_slotId(slot)));
    try {
      final a = await ref.read(applicationRepositoryProvider).remove(widget.id, slot);
      if (mounted) setState(() => _app = a);
    } catch (e) {
      if (mounted) showMessage(context, '$e', error: true);
    } finally {
      if (mounted) setState(() => _busy.remove(_slotId(slot)));
    }
  }

  /// Image, the details read from it (editable) and the OCR text, side by side.
  Future<void> _check(UploadSlot slot) async {
    final up = slot.upload!;
    Uint8List? bytes;
    if (up.contentType != 'application/pdf' && !up.onShopPc) {
      try {
        bytes = await ref.read(applicationRepositoryProvider).file(widget.id, up.id);
      } catch (_) {/* show the details without the picture */}
    }
    if (!mounted) return;
    final result = await showDialog<_CheckResult>(
      context: context,
      builder: (_) => _CheckDialog(applicationId: widget.id, slot: slot, image: bytes),
    );
    if (result == null || !mounted) return;
    setState(() => _app = result.application);
    if (result.readAgain) {
      // Show the new reading straight away.
      final again = result.application.slots
          .firstWhere((s) => s.documentKey == slot.documentKey && s.side == slot.side);
      if (again.upload != null) _check(again);
    }
  }

  Future<void> _view(UploadSlot slot) async {
    final up = slot.upload!;
    if (up.onShopPc) {
      await _openOnShopPc(up);
      return;
    }
    if (up.contentType == 'application/pdf') {
      try {
        openPdf(await ref.read(applicationRepositoryProvider).file(widget.id, up.id));
      } catch (e) {
        if (mounted) showMessage(context, '${up.fileName}: $e', error: true);
      }
      return;
    }
    try {
      final bytes = await ref.read(applicationRepositoryProvider).file(widget.id, up.id);
      if (!mounted) return;
      final size = MediaQuery.of(context).size;
      await showDialog<void>(
        context: context,
        builder: (c) => Dialog(
          child: SizedBox(
            width: size.width * 0.85,
            height: size.height * 0.85,
            child: Column(children: [
              Expanded(child: DocumentImageViewer(bytes: bytes)),
              TextButton(onPressed: () => Navigator.pop(c), child: const Text('Close')),
            ]),
          ),
        ),
      );
    } catch (e) {
      if (mounted) showMessage(context, '$e', error: true);
    }
  }

  @override
  Widget build(BuildContext context) {
    final a = _app;
    return Scaffold(
      appBar: AppBar(
        title: Text(a == null ? 'Application' : '${a.serviceCode}  ${a.serviceName}'),
        actions: [
          if (a != null)
            Padding(
              padding: const EdgeInsets.only(right: 8),
              child: TextButton.icon(
                style: TextButton.styleFrom(foregroundColor: Theme.of(context).colorScheme.error),
                onPressed: () => _delete(a),
                icon: const Icon(Icons.delete_outline),
                label: const Text('Delete'),
              ),
            ),
        ],
      ),
      body: _error != null
          ? ErrorView(message: _error!, onRetry: _load)
          : a == null
              ? const Center(child: CircularProgressIndicator())
              : _body(context, a),
    );
  }

  Widget _body(BuildContext context, Application a) {
    final theme = Theme.of(context);
    // Printing services have no e-Sevai steps: the print panel does the work.
    if (a.serviceKey == 'PRT') {
      return ListView(padding: const EdgeInsets.all(16), children: [
        PrintCardPanel(application: a, onChanged: (updated) => setState(() => _app = updated)),
        const SizedBox(height: 40),
      ]);
    }
    final labels = {for (final f in ref.watch(fieldCatalogProvider).value ?? <FieldInfo>[]) f.key: f.label};
    final ready = a.requiredUploaded == a.requiredSlots;
    return ListView(padding: const EdgeInsets.all(16), children: [
      Card(
        child: Padding(
          padding: const EdgeInsets.all(16),
          child: Row(children: [
            Expanded(
              child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Wrap(spacing: 8, runSpacing: 6, crossAxisAlignment: WrapCrossAlignment.center, children: [
                  StageChip(stage: a.portalStage),
                  // A step done outside the app (or missed by it): set the status by hand.
                  if (a.portalStage != 'Complete')
                    TextButton.icon(
                      onPressed: () => _setStage(a),
                      icon: const Icon(Icons.edit_outlined, size: 16),
                      label: const Text('Update status'),
                    ),
                  if (a.portalStage == 'PaymentMade' || a.portalStage == 'Complete')
                    OutlinedButton.icon(
                      onPressed: () => _checkStatus(a),
                      icon: const Icon(Icons.travel_explore, size: 16),
                      label: const Text('Check status on e-Sevai'),
                    ),
                ]),
                const SizedBox(height: 6),
                Text(applicationStatusLabel(a.status), style: theme.textTheme.bodySmall),
                const SizedBox(height: 6),
                LinearProgressIndicator(value: a.requiredSlots == 0 ? 1 : a.requiredUploaded / a.requiredSlots),
                const SizedBox(height: 6),
                Text('${a.requiredUploaded} of ${a.requiredSlots} required uploads done'),
                Row(children: [
                  const Icon(Icons.phone_android, size: 16),
                  const SizedBox(width: 4),
                  Text(a.mobile == null ? 'Mobile: not given yet' : 'Mobile: ${a.mobile}', style: theme.textTheme.bodyMedium),
                  TextButton(onPressed: () => _editMobile(a), child: Text(a.mobile == null ? 'Add' : 'Change')),
                ]),
                for (final folder in a.shopPcFolders) ...[
                  const SizedBox(height: 4),
                  Row(children: [
                    const Icon(Icons.folder_outlined, size: 16),
                    const SizedBox(width: 4),
                    Flexible(
                      child: SelectableText('Images saved in ${folder.path}${folder.pc == null ? '' : '  (on ${folder.pc})'}',
                          style: theme.textTheme.bodySmall),
                    ),
                    IconButton(
                      tooltip: 'Copy folder path',
                      iconSize: 16,
                      visualDensity: VisualDensity.compact,
                      icon: const Icon(Icons.copy),
                      onPressed: () {
                        Clipboard.setData(ClipboardData(text: folder.path));
                        showMessage(context, 'Folder path copied. Paste it in File Explorer on that PC.');
                      },
                    ),
                  ]),
                ],
                if (a.shopPcFolders.isEmpty && a.slots.any((s) => s.upload != null))
                  Text('Not saved on a shop PC yet: start the Shop Agent there.', style: theme.textTheme.bodySmall),
              ]),
            ),
            const SizedBox(width: 16),
            Icon(ready ? Icons.check_circle : Icons.pending_outlined, color: ready ? Colors.green : Colors.orange, size: 36),
          ]),
        ),
      ),
      const SizedBox(height: 16),
      // Each step folds up once done; the step being worked on is open (any step opens with a click).
      ...() {
        final steps = _steps(a, ready, labels, theme);
        return [for (final step in steps) _stepSection(theme, step, steps: steps)];
      }(),
      const SizedBox(height: 40),
    ]);
  }

  /// Logged in to e-Sevai now (reported by the login card).
  bool _loggedIn = false;
  /// After a login the e-Sevai steps are walked again one by one (the robot's new window knows
  /// nothing yet): steps from 3 count as done only once passed in this session, even when they
  /// were done before (the CAN is kept, but it is picked again on e-Sevai).
  int _sessionStep = 3;

  /// A step's card reports a change: reload, and when that step is now done, go on to the next.
  Future<void> _afterStep(int n) async {
    await _load();
    final a = _app;
    if (a == null || !mounted) return;
    final done = switch (n) { 3 => a.canNumber != null, 4 => _formDone.contains(a.status), _ => false };
    if (done && _sessionStep <= n) setState(() => _sessionStep = n + 1);
  }
  /// Steps the operator opened or closed by hand (by number); reset when the current step changes.
  final Map<int, bool> _opened = {};
  int? _lastCurrent;

  static const _formDone = {'Filling', 'WaitingForOperator', 'Submitted', 'Delivered', 'Billed'};
  static const _paymentDone = {'WaitingForOperator', 'Submitted', 'Delivered', 'Billed'};

  /// e-Sevai steps (3 and later): done only when passed in this login session.
  _Step _portalStep(int n, String title, bool doneBefore, Widget body) =>
      _Step(n, title, doneBefore && n < _sessionStep, body, doneBefore: doneBefore);

  List<_Step> _steps(Application a, bool ready, Map<String, String> labels, ThemeData theme) => [
        _Step(1, 'Documents', ready && a.documentsCompleted, Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          // Several proofs scanned on one page: separate them into their documents.
          Align(
            alignment: Alignment.centerRight,
            child: OutlinedButton.icon(
              onPressed: _busy.contains('split') ? null : () => _splitPage(a),
              icon: const Icon(Icons.crop_free),
              label: Text(_busy.contains('split') ? 'Saving pieces…' : 'Split a scanned page'),
            ),
          ),
          // Only the documents needed now. "Before payment" ones (e.g. the signed self
          // declaration) are asked for at the payment step, not here.
          ..._byPerson(theme, a.slots.where((s) => s.stage == 'start').toList(), labels),
          const SizedBox(height: 12),
          // All uploaded: the operator checks them and presses Complete; then the e-Sevai login opens.
          Row(children: [
            Expanded(
              child: Text(
                !ready
                    ? 'Upload every required document, then press Complete.'
                    : a.documentsCompleted
                        ? 'Documents completed.'
                        : 'All documents are uploaded. Check them (Check & correct), then press Complete.',
                style: theme.textTheme.bodySmall,
              ),
            ),
            FilledButton.icon(
              onPressed: !ready || a.documentsCompleted || _busy.contains('complete') ? null : () => _completeDocuments(a),
              icon: Icon(a.documentsCompleted ? Icons.check_circle : Icons.task_alt),
              label: Text(a.documentsCompleted ? 'Completed' : 'Complete'),
            ),
          ]),
        ])),
        // Done once logged in AND this service's page (the CAN step) is open on e-Sevai.
        _Step(2, 'Log in to e-Sevai', _loggedIn && _serviceOpen,
            _EsevaiLoginCard(
              documentsReady: ready && a.documentsCompleted,
              serviceKey: a.serviceKey,
              serviceCode: a.serviceCode,
              onServiceOpen: () => setState(() => _serviceOpen = true),
              onLoggedIn: (v) {
                if (!mounted || v == _loggedIn) return;
                setState(() {
                  if (v) {
                    _sessionStep = 3;   // a new login: walk the e-Sevai steps again from the CAN
                    _serviceOpen = false;   // until the service's page opens (told right after, if it is)
                  }
                  _loggedIn = v;
                });
              },
            )),
        if (_serviceOpen || a.canNumber != null) ...[
          _portalStep(3, 'Citizen account (CAN)', a.canNumber != null, _CanCard(application: a, onChanged: () => _afterStep(3))),
          if (a.hasPortalForm && a.canNumber != null) ...[
            _portalStep(4, 'Application form (${a.serviceCode})', _formDone.contains(a.status),
                _ServiceFormCard(application: a, onChanged: () => _afterStep(4))),
            _portalStep(5, 'Documents on e-Sevai', _paymentDone.contains(a.status), _PortalDocumentsCard(application: a, onUpload: _upload, onPaid: _load)),
          ],
        ],
      ];

  Widget _stepSection(ThemeData theme, _Step step, {required List<_Step> steps}) {
    final current = steps.where((x) => !x.done).firstOrNull?.number;
    if (current != _lastCurrent) {
      _lastCurrent = current;
      _opened.clear();   // a new step to work on: it opens, the others fold
    }
    final open = _opened[step.number] ?? step.number == current;
    final isCurrent = step.number == current;
    return Padding(
      padding: const EdgeInsets.only(bottom: 12),
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        InkWell(
          borderRadius: BorderRadius.circular(8),
          onTap: () => setState(() => _opened[step.number] = !open),
          child: Padding(
            padding: const EdgeInsets.symmetric(vertical: 8, horizontal: 4),
            child: Row(children: [
              CircleAvatar(
                radius: 13,
                backgroundColor: step.done
                    ? Colors.green
                    : isCurrent
                        ? theme.colorScheme.primary
                        : theme.colorScheme.surfaceContainerHighest,
                child: step.done
                    ? const Icon(Icons.check, size: 16, color: Colors.white)
                    : Text('${step.number}',
                        style: TextStyle(fontSize: 12, color: isCurrent ? theme.colorScheme.onPrimary : theme.colorScheme.onSurfaceVariant)),
              ),
              const SizedBox(width: 10),
              Expanded(child: Text(step.title, style: theme.textTheme.titleMedium)),
              if (step.done)
                Text('Done', style: theme.textTheme.labelMedium?.copyWith(color: Colors.green.shade700))
              else if (isCurrent && step.doneBefore) ...[
                // Done in an earlier session: the operator checks it and goes on (nothing is skipped by itself).
                Text('Done before', style: theme.textTheme.labelMedium?.copyWith(color: Colors.green.shade700)),
                const SizedBox(width: 8),
                TextButton(
                  onPressed: () => setState(() => _sessionStep = step.number + 1),
                  child: const Text('Next step'),
                ),
              ] else if (isCurrent)
                Text('Now', style: theme.textTheme.labelMedium?.copyWith(color: theme.colorScheme.primary)),
              const SizedBox(width: 4),
              Icon(open ? Icons.expand_less : Icons.expand_more),
            ]),
          ),
        ),
        // Kept alive when folded (e.g. the login card keeps watching the robot).
        Visibility(
          visible: open,
          maintainState: true,
          child: Padding(padding: const EdgeInsets.only(top: 4), child: step.body),
        ),
      ]),
    );
  }

  /// Slots grouped by whose document it is, in the order they first appear.
  List<Widget> _byPerson(ThemeData theme, List<UploadSlot> slots, Map<String, String> labels) => [
        for (final whose in {for (final s in slots) s.whose}) ...[
          Padding(
            padding: const EdgeInsets.only(top: 8, bottom: 6),
            child: Row(children: [
              Icon(Icons.person_outline, size: 18, color: theme.colorScheme.primary),
              const SizedBox(width: 6),
              Text(slots.firstWhere((s) => s.whose == whose).whoseLabel,
                  style: theme.textTheme.titleSmall?.copyWith(color: theme.colorScheme.primary)),
            ]),
          ),
          Card(
            child: Column(children: [
              for (final s in slots.where((s) => s.whose == whose)) _slotTile(theme, s, labels),
            ]),
          ),
        ],
      ];

  Widget _slotTile(ThemeData theme, UploadSlot s, Map<String, String> labels) {
    final up = s.upload;
    final busy = _busy.contains(_slotId(s));
    final side = s.side == 'Single' ? '' : ' - ${s.side}';
    return Padding(
      padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 8),
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Row(children: [
          Icon(
            up != null ? Icons.check_circle : (s.optional ? Icons.radio_button_unchecked : Icons.error_outline),
            color: up != null ? Colors.green : (s.optional ? Colors.grey : Colors.orange),
          ),
          const SizedBox(width: 10),
          Expanded(
            child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Text('${s.name}$side${s.optional ? '  (if available)' : ''}', style: theme.textTheme.bodyLarge),
              if (up != null)
                Text('${up.fileName}${up.detectedType != 'Other' ? '  ·  read as ${documentTypeLabel(up.detectedType)}' : ''}'
                    '${up.aadhaarMasked != null ? '  ·  ${up.aadhaarMasked}' : ''}',
                    style: theme.textTheme.bodySmall)
              else if (s.note != null)
                Text(s.note!, style: theme.textTheme.bodySmall),
            ]),
          ),
          if (busy)
            const Padding(padding: EdgeInsets.all(8), child: SizedBox(width: 18, height: 18, child: CircularProgressIndicator(strokeWidth: 2)))
          else ...[
            if (up != null)
              TextButton.icon(
                onPressed: () => _check(s),
                icon: const Icon(Icons.fact_check_outlined, size: 18),
                label: const Text('Check & correct'),
              ),
            if (up != null) IconButton(tooltip: 'View', icon: const Icon(Icons.visibility_outlined), onPressed: () => _view(s)),
            if (up != null) IconButton(tooltip: 'Remove', icon: const Icon(Icons.delete_outline), onPressed: () => _remove(s)),
            const SizedBox(width: 4),
            up == null
                ? FilledButton.tonalIcon(onPressed: () => _upload(s), icon: const Icon(Icons.upload), label: const Text('Upload'))
                : OutlinedButton(onPressed: () => _upload(s), child: const Text('Replace')),
          ],
        ]),
        if (up != null && up.fields.isNotEmpty)
          Padding(
            padding: const EdgeInsets.only(left: 34, top: 6),
            child: Wrap(spacing: 6, runSpacing: 6, children: [
              for (final f in up.fields)
                Chip(
                  visualDensity: VisualDensity.compact,
                  label: Text('${labels[f.key] ?? f.key}: ${f.key == 'dob' ? formatDate(f.value) : f.value}',
                      style: const TextStyle(fontSize: 12)),
                  avatar: SourceChip(source: f.source, confidence: f.confidence),
                ),
            ]),
          ),
        if (up != null)
          for (final w in up.warnings)
            Padding(
              padding: const EdgeInsets.only(left: 34, top: 4),
              child: Text(w, style: const TextStyle(fontSize: 12, color: Color(0xFFB45309))),
            ),
      ]),
    );
  }
}

/// "Log in to e-Sevai": the robot opens e-Sevai in a HIDDEN browser on the shop PC and
/// types the saved user ID and password. The CAPTCHA picture is shown here; the operator
/// types it here and the robot presses Login. Fallbacks: see the hidden screen, or open
/// a visible browser window.
/// One step of the application: its number, title, whether it is done, and its content.
class _Step {
  const _Step(this.number, this.title, this.done, this.body, {this.doneBefore = false});
  final int number;
  final String title;
  final bool done;
  final Widget body;
  /// Done in an earlier session (shown as such; the step is still walked through again).
  final bool doneBefore;
}

class _EsevaiLoginCard extends ConsumerStatefulWidget {
  const _EsevaiLoginCard(
      {required this.documentsReady,
      required this.serviceKey,
      required this.serviceCode,
      required this.onServiceOpen,
      this.onLoggedIn});

  /// Told whether the robot is logged in to e-Sevai (the step is done then).
  final ValueChanged<bool>? onLoggedIn;
  final String serviceKey;
  final String serviceCode;

  /// Called when the service form is open on the portal (the CAN step can start).
  final VoidCallback onServiceOpen;

  /// The login is the last step: it is offered once the start documents are uploaded.
  final bool documentsReady;

  @override
  ConsumerState<_EsevaiLoginCard> createState() => _EsevaiLoginCardState();
}

class _EsevaiLoginCardState extends ConsumerState<_EsevaiLoginCard> {
  static const _portal = 'tn.esevai';
  final _captchaText = TextEditingController();
  final _captchaFocus = FocusNode();
  RobotStatus? _status;
  Uint8List? _captcha;
  int? _captchaShown;
  bool _working = false;

  @override
  void initState() {
    super.initState();
    _run(() => ref.read(portalRepositoryProvider).session(_portal), quiet: true);
  }

  @override
  void dispose() {
    _captchaText.dispose();
    _captchaFocus.dispose();
    super.dispose();
  }

  /// Runs a robot call, then fetches the new CAPTCHA picture when there is one.
  Future<void> _run(Future<RobotStatus> Function() call, {bool quiet = false}) async {
    setState(() => _working = true);
    try {
      final s = await call();
      if (s.captchaVersion != null && s.captchaVersion != _captchaShown) {
        final picture = await ref.read(portalRepositoryProvider).captcha(_portal);
        _captcha = picture;
        _captchaShown = s.captchaVersion;
        _captchaText.clear();
        _captchaFocus.requestFocus();
      }
      if (mounted) setState(() => _status = s);
      widget.onLoggedIn?.call(s.state == 'LoggedIn');
      if (s.openServiceCode == widget.serviceCode) widget.onServiceOpen();
      // Logged in: open this application's service form on e-Sevai (once).
      if (s.state == 'LoggedIn' && s.openServiceCode != widget.serviceCode && !_openTried) {
        _openTried = true;
        final opened = await ref.read(portalRepositoryProvider).openService(_portal, widget.serviceKey);
        if (mounted) setState(() => _status = opened);
        if (opened.openServiceCode == widget.serviceCode) widget.onServiceOpen();
      }
    } catch (e) {
      if (mounted && !quiet) showMessage(context, '$e', error: true);
    } finally {
      if (mounted) setState(() => _working = false);
    }
  }

  bool _openTried = false;
  /// Closes the robot's e-Sevai window and starts again from the login (step 2): new CAPTCHA,
  /// then this application's service opens again.
  Future<void> _logInAgain() async {
    final ok = await showDialog<bool>(
      context: context,
      builder: (c) => AlertDialog(
        title: const Text('Log in to e-Sevai again?'),
        content: const Text('The e-Sevai window the robot is using is closed, with anything not yet submitted on it. '
            'Then the robot logs in again: you type a new CAPTCHA.'),
        actions: [
          TextButton(onPressed: () => Navigator.pop(c, false), child: const Text('Cancel')),
          FilledButton(onPressed: () => Navigator.pop(c, true), child: const Text('Log in again')),
        ],
      ),
    );
    if (ok != true || !mounted) return;
    _openTried = false;
    _captchaShown = null;
    _captcha = null;
    await _run(() => ref.read(portalRepositoryProvider).login(_portal, fresh: true));
  }

  void _openAgain() {
    _openTried = true;
    _run(() => ref.read(portalRepositoryProvider).openService(_portal, widget.serviceKey));
  }

  void _submit() {
    final text = _captchaText.text.trim();
    if (text.isEmpty || _working) return;
    _run(() => ref.read(portalRepositoryProvider).submitCaptcha(_portal, text));
  }

  /// Writes the fields of the e-Sevai form now open to a file, to build its field map.
  Future<void> _recordForm() async {
    try {
      final file = await ref.read(portalRepositoryProvider).recordForm(_portal);
      if (mounted) showMessage(context, 'Form fields recorded: $file');
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.message, error: true);
    }
  }

  Future<void> _seeScreen() async {
    try {
      final png = await ref.read(portalRepositoryProvider).screen(_portal);
      if (!mounted) return;
      await showDialog<void>(
        context: context,
        builder: (c) => Dialog(
          child: Column(mainAxisSize: MainAxisSize.min, children: [
            const Padding(padding: EdgeInsets.all(12), child: Text('What the hidden e-Sevai browser shows now')),
            Flexible(child: InteractiveViewer(child: Image.memory(png))),
            TextButton(onPressed: () => Navigator.pop(c), child: const Text('Close')),
          ]),
        ),
      );
    } catch (e) {
      if (mounted) showMessage(context, '$e', error: true);
    }
  }

  @override
  Widget build(BuildContext context) {
    final s = _status;
    final state = s?.state ?? 'NotStarted';
    final waiting = state == 'WaitingForCaptcha' && _captcha != null;
    final browserOpen = state != 'NotStarted' && state != 'Closed';
    final (icon, color) = switch (state) {
      'LoggedIn' => (Icons.verified_user, Colors.green),
      'WaitingForCaptcha' || 'Opening' || 'CheckingCaptcha' => (Icons.hourglass_top, Colors.orange),
      'Failed' || 'Closed' => (Icons.error_outline, Colors.red),
      _ => (Icons.login, Colors.grey),
    };
    return Card(
      child: Padding(
        padding: const EdgeInsets.all(12),
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Row(children: [
            Icon(icon, color: color),
            const SizedBox(width: 12),
            Expanded(
              child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                Text(
                    state == 'LoggedIn'
                        ? (s?.openServiceCode == widget.serviceCode
                            ? 'e-Sevai: ${widget.serviceCode} form is open'
                            : 'Logged in to e-Sevai')
                        : 'e-Sevai login',
                    style: Theme.of(context).textTheme.titleSmall),
                Text(state == 'NotStarted'
                    ? (widget.documentsReady
                        ? 'Logs in to e-Sevai in the background with the saved user ID and password. You only type the CAPTCHA, here.'
                        : 'Upload the documents and press Complete (step 1) first.')
                    : s!.message),
              ]),
            ),
            if (_working) const Padding(padding: EdgeInsets.all(8), child: SizedBox(width: 18, height: 18, child: CircularProgressIndicator(strokeWidth: 2))),
            if (state == 'LoggedIn' && s?.openServiceCode != widget.serviceCode && !_working)
              OutlinedButton(onPressed: _openAgain, child: Text('Open ${widget.serviceCode}')),
            // The robot's window is open: only "Log in again" (closes it and starts over from the login).
            if (browserOpen && !_working)
              OutlinedButton.icon(
                onPressed: _logInAgain,
                icon: const Icon(Icons.restart_alt),
                label: const Text('Log in again'),
              ),
            if (!browserOpen && !waiting && state != 'LoggedIn' && !_working)
              FilledButton.icon(
                // The first login waits for the start documents; trying again (browser closed, login failed) never does.
                onPressed: state == 'NotStarted' && !widget.documentsReady ? null : () => _run(() => ref.read(portalRepositoryProvider).login(_portal)),
                icon: const Icon(Icons.login),
                label: Text(state == 'NotStarted' ? 'Log in to e-Sevai' : 'Try again'),
              ),
            if (browserOpen)
              PopupMenuButton<String>(
                tooltip: 'More',
                onSelected: (v) => switch (v) {
                  'screen' => _seeScreen(),
                  'record' => _recordForm(),
                  _ => _run(() => ref.read(portalRepositoryProvider).show(_portal)),
                },
                itemBuilder: (_) => [
                  const PopupMenuItem(value: 'screen', child: Text('See e-Sevai screen')),
                  const PopupMenuItem(value: 'show', child: Text('Show browser window')),
                  if (ref.read(sessionProvider).isAdmin)
                    const PopupMenuItem(value: 'record', child: Text('Record form fields (admin)')),
                ],
              ),
          ]),
          if (waiting) ...[
            const SizedBox(height: 12),
            Wrap(spacing: 12, runSpacing: 8, crossAxisAlignment: WrapCrossAlignment.center, children: [
              Container(
                decoration: BoxDecoration(border: Border.all(color: Colors.grey.shade400), borderRadius: BorderRadius.circular(6)),
                padding: const EdgeInsets.all(6),
                // Shown larger so it is easy to read.
                child: Image.memory(_captcha!, height: 60, fit: BoxFit.contain, filterQuality: FilterQuality.high, gaplessPlayback: true),
              ),
              IconButton(
                tooltip: 'New CAPTCHA',
                icon: const Icon(Icons.refresh),
                onPressed: _working ? null : () => _run(() => ref.read(portalRepositoryProvider).newCaptcha(_portal)),
              ),
              SizedBox(
                width: 200,
                child: TextField(
                  controller: _captchaText,
                  focusNode: _captchaFocus,
                  autofocus: true,
                  enabled: !_working,
                  decoration: const InputDecoration(labelText: 'Type the CAPTCHA'),
                  onSubmitted: (_) => _submit(),
                ),
              ),
              FilledButton(onPressed: _working ? null : _submit, child: const Text('Login')),
            ]),
          ],
        ]),
      ),
    );
  }
}

/// CAN step: search e-District by the applicant's Aadhaar, show every CAN found (one
/// Aadhaar can have several), use the one the operator picks, or register a new CAN.
class _CanCard extends ConsumerStatefulWidget {
  const _CanCard({required this.application, required this.onChanged});
  final Application application;
  final VoidCallback onChanged;

  @override
  ConsumerState<_CanCard> createState() => _CanCardState();
}

class _CanCardState extends ConsumerState<_CanCard> {
  final _aadhaar = TextEditingController();
  CanSearchResult? _result;
  String? _message;
  String? _aadhaarError;
  bool _working = false;
  bool _typeOther = false;   // search with a number typed here instead of the uploaded one
  bool _waitingOtp = false;  // picked a CAN; e-Sevai sent the citizen an OTP
  final _otp = TextEditingController();

  @override
  void initState() {
    super.initState();
    // The application already has the applicant's full Aadhaar (from the upload): search
    // the CAN with it straight away.
    if (widget.application.fullAadhaarKnown && widget.application.canNumber == null) {
      WidgetsBinding.instance.addPostFrameCallback((_) {
        if (mounted) _search();
      });
    }
  }

  @override
  void dispose() {
    _aadhaar.dispose();
    _otp.dispose();
    super.dispose();
  }

  Future<void> _do(Future<void> Function() action) async {
    setState(() => _working = true);
    try {
      await action();
    } on ApiException catch (e) {
      if (mounted) setState(() => (_aadhaarError = e.fieldErrors['aadhaar'], _message = e.fieldErrors.isEmpty ? e.message : null));
    } catch (e) {
      if (mounted) setState(() => _message = '$e');
    } finally {
      if (mounted) setState(() => _working = false);
    }
  }

  void _search() => _do(() async {
        _aadhaarError = null;
        final typed = _typeOther || !widget.application.fullAadhaarKnown ? _aadhaar.text.replaceAll(' ', '') : '';
        final r = await ref.read(applicationRepositoryProvider).searchCan(widget.application.id, typed.isEmpty ? null : typed);
        if (mounted) setState(() => (_result = r, _message = r.message));
      });

  void _select(CanRow row) => _do(() async {
        final s = await ref.read(applicationRepositoryProvider).selectCan(widget.application.id, _result!.rows.indexOf(row));
        if (!mounted) return;
        setState(() => (_waitingOtp = s.waitingForOtp, _message = s.message, _result = s.waitingForOtp ? _result : null));
        if (!s.waitingForOtp) widget.onChanged();
        if (s.alreadyApplied) await _openSaved();
      });

  void _confirmSelectOtp() => _do(() async {
        final s = await ref.read(applicationRepositoryProvider).confirmSelectOtp(widget.application.id, _otp.text.trim());
        if (!mounted) return;
        setState(() => (_waitingOtp = s.waitingForOtp, _message = s.message, _result = s.waitingForOtp ? _result : null));
        if (!s.waitingForOtp) {
          _otp.clear();
          widget.onChanged();
        }
        if (s.alreadyApplied) await _openSaved();
      });

  /// Opens e-Sevai's registration form and shows it here to check (reading e-Sevai's lists
  /// takes a little while).
  void _register() => _do(() async {
        setState(() => _message = 'Opening the CAN registration form on e-Sevai and reading its lists…');
        final form = await ref.read(applicationRepositoryProvider).openCanRegistration(widget.application.id);
        if (!mounted) return;
        setState(() => (_result = null, _message = null));
        final can = await showDialog<String?>(
          context: context,
          barrierDismissible: false,
          builder: (_) => CanRegistrationDialog(applicationId: widget.application.id, form: form),
        );
        if (!mounted || can == null) return;
        // Next step: search the CAN on e-Sevai and use it (the new one, or the one e-Sevai
        // says this Aadhaar already has).
        await _searchAndUse(can);
      });

  Future<void> _searchAndUse(String can) async {
    final repo = ref.read(applicationRepositoryProvider);
    setState(() => _message = 'Searching the CAN on e-Sevai…');
    final r = await repo.searchCan(widget.application.id, null);
    if (!mounted) return;
    setState(() => (_result = r, _message = r.message));
    final row = r.rows.where((x) => can.isNotEmpty && x.canNumber == can).firstOrNull ?? (r.rows.length == 1 ? r.rows.first : null);
    if (row == null) {
      setState(() => _message = '${r.message} Pick the CAN to use.');
      return;
    }
    final s = await repo.selectCan(widget.application.id, r.rows.indexOf(row));
    if (!mounted) return;
    setState(() => (_waitingOtp = s.waitingForOtp, _message = s.message, _result = s.waitingForOtp ? _result : null));
    if (!s.waitingForOtp) widget.onChanged();
    if (s.alreadyApplied) await _openSaved();
  }

  /// e-Sevai's saved applications, like the CAN list: the operator picks the one to open.
  Future<CanRow?> _pickSaved(PortalForm form) => showDialog<CanRow>(
        context: context,
        builder: (c) => AlertDialog(
          title: const Text('Saved applications on e-Sevai'),
          content: SizedBox(
            width: MediaQuery.of(c).size.width * 0.8,
            child: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.start, children: [
              Text(form.message),
              const SizedBox(height: 8),
              Flexible(
                child: SingleChildScrollView(
                  child: SingleChildScrollView(
                    scrollDirection: Axis.horizontal,
                    child: DataTable(
                      columns: [
                        for (final h in form.savedHeaders) DataColumn(label: Text(h)),
                        const DataColumn(label: Text('')),
                      ],
                      rows: [
                        for (final row in form.savedRows)
                          DataRow(cells: [
                            for (var i = 0; i < form.savedHeaders.length; i++) DataCell(Text(i < row.cells.length ? row.cells[i] : '')),
                            DataCell(FilledButton.tonal(onPressed: () => Navigator.pop(c, row), child: const Text('Open this'))),
                          ]),
                      ],
                    ),
                  ),
                ),
              ),
            ]),
          ),
          actions: [TextButton(onPressed: () => Navigator.pop(c), child: const Text('Cancel'))],
        ),
      );

  /// e-Sevai refused a new application (already applied with this CAN): the robot opens the
  /// saved application (Saved Application > View) and shows its details here to check.
  Future<void> _openSaved() async {
    setState(() => _message = 'Already applied with this CAN. Opening the saved application on e-Sevai…');
    final repo = ref.read(applicationRepositoryProvider);
    var form = await repo.openSavedApplication(widget.application.id);
    if (!mounted) return;
    // Not one clear row on e-Sevai: the operator picks the saved application here.
    if (form.stage == 'pick-saved') {
      final row = await _pickSaved(form);
      if (row == null || !mounted) {
        if (mounted) setState(() => _message = 'No saved application picked. Use the CAN again to see the list.');
        return;
      }
      setState(() => _message = 'Opening the saved application on e-Sevai…');
      form = await repo.openSavedApplication(widget.application.id, row: row.index);
      if (!mounted) return;
    }
    setState(() => _message = null);
    final a = widget.application;
    final result = await showDialog<String?>(
      context: context,
      barrierDismissible: false,
      builder: (_) => CanRegistrationDialog(
        applicationId: a.id,
        form: form,
        serviceForm: true,
        title: '${a.serviceCode} ${a.serviceName}: saved application on e-Sevai',
      ),
    );
    if (!mounted) return;
    if (result == 'submitted') setState(() => _message = 'Submitted on e-Sevai. Next: the documents (step 5).');
    widget.onChanged();
  }

  @override
  Widget build(BuildContext context) {
    final a = widget.application;
    final theme = Theme.of(context);
    final r = _result;
    return Card(
      child: Padding(
        padding: const EdgeInsets.all(12),
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          if (a.canNumber != null)
            Padding(
              padding: const EdgeInsets.only(bottom: 8),
              child: Row(children: [
                const Icon(Icons.verified, color: Colors.green),
                const SizedBox(width: 8),
                Text('CAN ${a.canNumber} selected for this application.', style: theme.textTheme.titleSmall),
              ]),
            ),
          Wrap(spacing: 12, runSpacing: 8, crossAxisAlignment: WrapCrossAlignment.center, children: [
            if (a.fullAadhaarKnown && !_typeOther) ...[
              Text('Applicant Aadhaar: ${a.aadhaarMasked ?? 'from the upload'}', style: theme.textTheme.titleSmall),
              TextButton(
                onPressed: _working ? null : () => setState(() => _typeOther = true),
                child: const Text('Search another number'),
              ),
            ] else
              SizedBox(
                width: 260,
                child: TextField(
                  controller: _aadhaar,
                  keyboardType: TextInputType.number,
                  enabled: !_working,
                  decoration: InputDecoration(
                    labelText: 'Applicant Aadhaar number',
                    errorText: _aadhaarError,
                    helperText: a.aadhaarMasked != null && !a.fullAadhaarKnown
                        ? 'Only ${a.aadhaarMasked} was read from the upload: type the full number'
                        : 'Type the 12-digit number',
                    helperMaxLines: 2,
                  ),
                  onSubmitted: (_) => _search(),
                ),
              ),
            FilledButton.icon(onPressed: _working ? null : _search, icon: const Icon(Icons.search), label: const Text('Search CAN')),
            OutlinedButton.icon(
              onPressed: _working ? null : _register,
              icon: const Icon(Icons.person_add_alt),
              label: const Text('Register new CAN'),
            ),
            if (_working) const SizedBox(width: 18, height: 18, child: CircularProgressIndicator(strokeWidth: 2)),
          ]),
          if (_waitingOtp)
            Padding(
              padding: const EdgeInsets.only(top: 8),
              child: Wrap(spacing: 12, crossAxisAlignment: WrapCrossAlignment.center, children: [
                SizedBox(
                  width: 200,
                  child: TextField(
                    controller: _otp,
                    keyboardType: TextInputType.number,
                    enabled: !_working,
                    decoration: const InputDecoration(labelText: "OTP sent to the CAN's mobile", isDense: true),
                    onSubmitted: (_) => _confirmSelectOtp(),
                  ),
                ),
                FilledButton(onPressed: _working ? null : _confirmSelectOtp, child: const Text('Confirm OTP')),
              ]),
            ),
          if (_working && _result == null)
            const Padding(padding: EdgeInsets.only(top: 8), child: Text('Searching CAN on e-Sevai…')),
          if (_message != null) Padding(padding: const EdgeInsets.only(top: 8), child: Text(_message!)),
          if (r != null && r.rows.isNotEmpty) ...[
            const SizedBox(height: 8),
            SingleChildScrollView(
              scrollDirection: Axis.horizontal,
              child: DataTable(
                columns: [
                  for (final h in r.headers) DataColumn(label: Text(h)),
                  const DataColumn(label: Text('')),
                ],
                rows: [
                  for (final row in r.rows)
                    DataRow(cells: [
                      for (var i = 0; i < r.headers.length; i++) DataCell(Text(i < row.cells.length ? row.cells[i] : '')),
                      DataCell(FilledButton.tonal(onPressed: _working ? null : () => _select(row), child: const Text('Use this CAN'))),
                    ]),
                ],
              ),
            ),
          ],
        ]),
      ),
    );
  }
}

/// Step 4: the service's own application form on e-Sevai (after the CAN), checked in the
/// app and filled by the robot; e-Sevai's Submit only when the operator presses it.
class _ServiceFormCard extends ConsumerStatefulWidget {
  const _ServiceFormCard({required this.application, required this.onChanged});
  final Application application;
  final VoidCallback onChanged;

  @override
  ConsumerState<_ServiceFormCard> createState() => _ServiceFormCardState();
}

class _ServiceFormCardState extends ConsumerState<_ServiceFormCard> {
  bool _working = false;
  String? _message;

  Future<void> _open({bool saved = false}) async {
    final a = widget.application;
    setState(() => (_working = true, _message = saved
        ? 'Opening the saved application on e-Sevai…'
        : 'Reading the ${a.serviceCode} form on e-Sevai…'));
    try {
      final repo = ref.read(applicationRepositoryProvider);
      final form = saved ? await repo.openSavedApplication(a.id) : await repo.openServiceForm(a.id);
      if (!mounted) return;
      setState(() => _message = null);
      // The CAN step, the CAN list or this form may have given the mobile number; when none did,
      // it is asked now, before the application is submitted.
      final known = (await repo.get(a.id)).mobile != null;
      if (!mounted) return;
      if (!known) {
        final m = await askMobileNumber(context,
            title: 'Applicant mobile number',
            hint: "The mobile number is not known yet (not on the CAN registration, the CAN list or e-Sevai's form). "
                "Give the applicant's number before the application is submitted.");
        if (m == null || !mounted) return;
        await repo.setMobile(a.id, m);
        if (!mounted) return;
        widget.onChanged();
      }
      final result = await showDialog<String?>(
        context: context,
        barrierDismissible: false,
        builder: (_) => CanRegistrationDialog(
          applicationId: a.id,
          form: form,
          serviceForm: true,
          title: '${a.serviceCode} ${a.serviceName}: ${saved ? 'saved application' : 'application form'} on e-Sevai',
        ),
      );
      if (!mounted) return;
      if (result == 'submitted') setState(() => _message = 'Submitted on e-Sevai. Next: upload the documents, then payment.');
      widget.onChanged();
    } on ApiException catch (e) {
      if (mounted) setState(() => _message = e.message);
    } finally {
      if (mounted) setState(() => _working = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    return Card(
      child: Padding(
        padding: const EdgeInsets.all(12),
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          // e-Sevai said "Service Already applied with same CAN Number": only the saved application.
          if (widget.application.alreadyApplied)
            Row(children: [
              const Expanded(
                child: Text('e-Sevai says this service was already applied for with this CAN. The robot opens the saved '
                    "application for you to check; e-Sevai's Submit only when you press it."),
              ),
              const SizedBox(width: 12),
              FilledButton.icon(
                onPressed: _working ? null : () => _open(saved: true),
                icon: const Icon(Icons.folder_open),
                label: const Text('Already applied: open saved application'),
              ),
            ])
          else
            Row(children: [
              const Expanded(
                child: Text("The robot reads the e-Sevai form (the applicant's details come from the CAN). "
                    "You check it and give what is missing; e-Sevai's Submit only when you press it."),
              ),
              const SizedBox(width: 12),
              // e-Sevai opened a new application form after the CAN: no saved application to open.
              FilledButton.icon(
                onPressed: _working ? null : _open,
                icon: const Icon(Icons.edit_document),
                label: const Text('Fill application form'),
              ),
            ]),
          if (_working) const Padding(padding: EdgeInsets.only(top: 8), child: LinearProgressIndicator()),
          if (_message != null) Padding(padding: const EdgeInsets.only(top: 8), child: Text(_message!)),
        ]),
      ),
    );
  }
}

/// Step 5: the application's documents onto e-Sevai's upload page, after the form was
/// submitted. Payment on e-Sevai stays with the operator.
class _PortalDocumentsCard extends ConsumerStatefulWidget {
  const _PortalDocumentsCard({required this.application, required this.onUpload, this.onPaid});

  /// Paid on e-Sevai: the application is read again (step 5 done).
  final VoidCallback? onPaid;
  final Application application;

  /// Uploads a file into one of the application's slots (the screen's own Upload).
  final Future<void> Function(UploadSlot slot) onUpload;

  @override
  ConsumerState<_PortalDocumentsCard> createState() => _PortalDocumentsCardState();
}

class _PortalDocumentsCardState extends ConsumerState<_PortalDocumentsCard> {
  PortalDocuments? _docs;
  final Map<String, TextEditingController> _numbers = {};
  /// The files as they will go to e-Sevai, by e-Sevai document type (null = could not be made).
  final Map<String, Uint8List?> _previews = {};
  final Map<String, String> _previewProblems = {};
  /// Document types the operator ticked as readable.
  final Set<String> _readable = {};
  /// Pictures that stay on the shop PC: shown by the Shop Agent's window there, not here.
  final Set<String> _inAgentWindow = {};
  /// The photo's 35 x 45 frame the operator placed, "x,y,w,h" (none: the robot's own frame).
  final Map<String, String> _crops = {};
  bool _working = false;
  String? _message;

  @override
  void dispose() {
    for (final c in _numbers.values) {
      c.dispose();
    }
    super.dispose();
  }

  List<PortalDocumentRow> get _pending => _docs?.rows.where((r) => !r.uploaded && r.uploadIds.isNotEmpty).toList() ?? [];

  Future<void> _run(Future<PortalDocuments> Function() call, String working) async {
    setState(() => (_working = true, _message = working));
    try {
      final docs = await call();
      if (!mounted) return;
      setState(() {
        _docs = docs;
        _message = docs.message;
        for (final r in docs.rows) {
          _numbers.putIfAbsent(r.portalText, () => TextEditingController(text: r.documentNumber ?? ''));
        }
      });
      await _loadPreviews();
    } on ApiException catch (e) {
      if (mounted) setState(() => _message = e.message);
    } finally {
      if (mounted) setState(() => _working = false);
    }
  }

  /// Makes the picture e-Sevai will get for each document, so the operator can look at it.
  Future<void> _loadPreviews() async {
    for (final r in _pending) {
      if (_previews.containsKey(r.portalText)) continue;
      try {
        final bytes = await ref.read(applicationRepositoryProvider).portalDocumentPreview(
            widget.application.id, r.uploadIds, doc: r.portalText, crop: _crops[r.portalText]);
        if (!mounted) return;
        setState(() => _previews[r.portalText] = bytes);
      } on ApiException catch (e) {
        if (!mounted) return;
        setState(() {
          _previews[r.portalText] = null;
          _previewProblems[r.portalText] = e.message;
          if (e.statusCode == 409 && e.message.contains('open in the Shop Agent window')) _inAgentWindow.add(r.portalText);
        });
      }
    }
  }

  /// The operator pressed "Pay by Cash on e-Sevai": after a check, the robot picks Cash on
  /// e-Sevai's payment pages, agrees to the terms and presses Make Payment; e-Sevai's result page
  /// comes back to print.
  Future<void> _pay() async {
    final fee = RegExp(r'fee Rs\. ([\d,.]+)').firstMatch(_message ?? '')?.group(1);
    final ok = await showDialog<bool>(
      context: context,
      builder: (c) => AlertDialog(
        title: const Text('Pay on e-Sevai by Cash?'),
        content: Text('${fee == null ? 'e-Sevai shows the fee on its payment page.' : 'e-Sevai fee: Rs. $fee.'}\n\n'
            "The robot picks Cash, agrees to e-Sevai's terms and presses Make Payment. The fee is taken "
            "from the shop's e-Sevai account. This cannot be undone here."),
        actions: [
          TextButton(onPressed: () => Navigator.pop(c, false), child: const Text('Cancel')),
          FilledButton(onPressed: () => Navigator.pop(c, true), child: const Text('Pay by Cash')),
        ],
      ),
    );
    if (ok != true || !mounted) return;
    setState(() => (_working = true, _message = 'Paying on e-Sevai (Cash)…'));
    try {
      final (message, receipt) = await ref.read(applicationRepositoryProvider).payOnEsevai(widget.application.id);
      if (!mounted) return;
      setState(() => _message = message);
      await showDialog<void>(
        context: context,
        builder: (c) => Dialog(
          child: SizedBox(
            width: MediaQuery.of(c).size.width * 0.8,
            height: MediaQuery.of(c).size.height * 0.9,
            child: Column(children: [
              ListTile(title: const Text('e-Sevai after payment'), subtitle: Text(message)),
              Expanded(child: SingleChildScrollView(child: Image.memory(receipt, fit: BoxFit.fitWidth))),
              Padding(
                padding: const EdgeInsets.all(12),
                child: Row(mainAxisAlignment: MainAxisAlignment.end, children: [
                  TextButton(onPressed: () => Navigator.pop(c), child: const Text('Close')),
                  const SizedBox(width: 8),
                  FilledButton.icon(
                    onPressed: () async {
                      printImage(receipt);
                      // Printed: the application is Complete.
                      try {
                        await ref.read(applicationRepositoryProvider).printed(widget.application.id);
                      } on ApiException catch (_) {/* not paid (e-Sevai said no): stays as it is */}
                    },
                    icon: const Icon(Icons.print),
                    label: const Text('Print'),
                  ),
                ]),
              ),
            ]),
          ),
        ),
      );
      widget.onPaid?.call();
    } on ApiException catch (e) {
      if (mounted) setState(() => _message = e.message);
    } finally {
      if (mounted) setState(() => _working = false);
    }
  }

  /// A document the application does not have yet (e.g. the signed self-declaration): upload it
  /// here, then read e-Sevai's page again.
  Future<void> _uploadMissing(PortalDocumentRow r) async {
    final slot = widget.application.slots.where((s) => s.documentKey == r.slot).firstOrNull;
    if (slot == null) return;
    await widget.onUpload(slot);
    if (mounted) _check();
  }

  /// The robot presses e-Sevai's self-declaration download; the form opens here to print and sign.
  /// The signed copy is then uploaded with "Upload" on the self-declaration line.
  Future<void> _downloadDeclaration() async {
    setState(() => (_working = true, _message = 'Getting the self-declaration form from e-Sevai…'));
    try {
      final bytes = await ref.read(applicationRepositoryProvider).selfDeclarationForm(widget.application.id);
      if (!mounted) return;
      setState(() => _message = 'Self-declaration form opened: print it, have the applicant sign it, scan it and upload it here.');
      if (_isPdf(bytes)) {
        openPdf(bytes);
      } else {
        _enlarge('Self declaration', bytes);
      }
    } on ApiException catch (e) {
      if (mounted) setState(() => _message = e.message);
    } finally {
      if (mounted) setState(() => _working = false);
    }
  }

  void _check() {
    _previews.clear();
    _previewProblems.clear();
    _inAgentWindow.clear();
    _readable.clear();
    _crops.clear();
    _run(() => ref.read(applicationRepositoryProvider).portalDocuments(widget.application.id),
        'Reading the e-Sevai upload page…');
  }

  /// Opens the picture in the Shop Agent's window once more (after it was closed).
  Future<void> _openAgain(PortalDocumentRow r) async {
    setState(() {
      _previews.remove(r.portalText);
      _inAgentWindow.remove(r.portalText);
    });
    await _loadPreviews();
  }

  /// "Upload only" takes the pictures ticked Readable; "go to payment" every one (all are ticked then).
  void _upload({required bool goToPayment}) {
    final rows = goToPayment ? _pending : _pending.where((r) => _readable.contains(r.portalText)).toList();
    _run(
      () => ref.read(applicationRepositoryProvider).uploadPortalDocuments(
          widget.application.id, rows, {for (final e in _numbers.entries) e.key: e.value.text.trim()},
          goToPayment: goToPayment, crops: _crops),
      rows.isEmpty ? 'Opening e-Sevai payment…' : 'Uploading ${rows.length} document(s) to e-Sevai…',
    );
  }

  /// Places the photo's 35 x 45 frame on the whole picture, then makes the preview again.
  Future<void> _cropPhoto(PortalDocumentRow r) async {
    try {
      final whole = await ref.read(applicationRepositoryProvider)
          .portalDocumentPreview(widget.application.id, r.uploadIds, doc: r.portalText, raw: true);
      if (!mounted) return;
      final crop = await showDialog<String>(
          context: context, builder: (_) => PhotoCropDialog(bytes: whole, initial: _crops[r.portalText]));
      if (crop == null || !mounted) return;
      setState(() {
        _crops[r.portalText] = crop;
        _previews.remove(r.portalText);
        _readable.remove(r.portalText);
      });
      await _loadPreviews();
    } on ApiException catch (e) {
      if (mounted) setState(() => _message = e.message);
    }
  }

  bool _isPdf(Uint8List b) => b.length > 4 && b[0] == 0x25 && b[1] == 0x50 && b[2] == 0x44 && b[3] == 0x46;

  void _enlarge(String title, Uint8List bytes) {
    final size = MediaQuery.of(context).size;
    showDialog<void>(
      context: context,
      builder: (c) => Dialog(
        child: SizedBox(
          width: size.width * 0.85,
          height: size.height * 0.85,
          child: Column(children: [
            Padding(padding: const EdgeInsets.all(8), child: Text(title, style: Theme.of(context).textTheme.titleMedium)),
            Expanded(child: DocumentImageViewer(bytes: bytes)),
            TextButton(onPressed: () => Navigator.pop(c), child: const Text('Close')),
          ]),
        ),
      ),
    );
  }

  Widget _previewBox(PortalDocumentRow r) {
    final bytes = _previews[r.portalText];
    if (bytes == null) {
      if (!_previews.containsKey(r.portalText)) {
        return const SizedBox(width: 140, height: 100, child: Center(child: SizedBox(width: 20, height: 20, child: CircularProgressIndicator(strokeWidth: 2))));
      }
      // The file cannot be made for e-Sevai: say why, and offer to upload it again.
      return SizedBox(
        width: 260,
        child: Column(mainAxisSize: MainAxisSize.min, children: [
          Text(_previewProblems[r.portalText] ?? 'No picture.',
              style: TextStyle(fontSize: 12, color: _inAgentWindow.contains(r.portalText) ? null : Theme.of(context).colorScheme.error),
              textAlign: TextAlign.center),
          if (_inAgentWindow.contains(r.portalText))
            TextButton.icon(
              onPressed: _working ? null : () => _openAgain(r),
              icon: const Icon(Icons.open_in_new, size: 16),
              label: const Text('Open again'),
            ),
          if (r.slot != null)
            TextButton.icon(
              onPressed: _working ? null : () => _uploadMissing(r),
              icon: const Icon(Icons.upload, size: 16),
              label: const Text('Upload again'),
            ),
        ]),
      );
    }
    if (_isPdf(bytes)) {
      return SizedBox(
        width: 140,
        height: 100,
        child: Column(mainAxisAlignment: MainAxisAlignment.center, children: [
          Text('PDF, ${(bytes.length / 1024).round()} KB'),
          TextButton.icon(
            onPressed: () => openPdf(bytes),
            icon: const Icon(Icons.picture_as_pdf, size: 16),
            label: const Text('View PDF'),
          ),
        ]),
      );
    }
    return InkWell(
      onTap: () => _enlarge(r.portalText, bytes),
      child: Column(children: [
        Image.memory(bytes, width: 140, height: 100, fit: BoxFit.contain),
        Text('${(bytes.length / 1024).round()} KB - click to enlarge', style: const TextStyle(fontSize: 11)),
        if (r.slot != null && !r.portalText.toLowerCase().contains('photo'))
          TextButton(onPressed: _working ? null : () => _uploadMissing(r), child: const Text('Upload again', style: TextStyle(fontSize: 12))),
        if (r.portalText.toLowerCase().contains('photo'))
          TextButton.icon(
            onPressed: _working ? null : () => _cropPhoto(r),
            icon: const Icon(Icons.crop, size: 16),
            label: const Text('Frame 35 × 45'),
          ),
      ]),
    );
  }

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final docs = _docs;
    final pending = _pending;
    final allChecked = pending.every((r) => _readable.contains(r.portalText));
    final ticked = pending.where((r) => _readable.contains(r.portalText)).length;
    final allOnPortal = docs != null && docs.rows.isNotEmpty && docs.rows.every((r) => r.uploaded);
    return Card(
      child: Padding(
        padding: const EdgeInsets.all(12),
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Row(children: [
            const Expanded(
              child: Text('The robot takes the files uploaded at the start of this application, joins front and back into one '
                  'picture and makes it small enough for e-Sevai. Check each picture is readable and tick it. '
                  'The robot then picks each document type, types its number, uploads and opens e-Sevai payment. '
                  'You make the payment. e-Sevai takes pdf, jpeg, jpg, gif, png: a document up to 200 KB, '
                  'a photo (35 × 45 mm) up to 50 KB. Use "Frame 35 × 45" to place the photo\'s frame.'),
            ),
            const SizedBox(width: 12),
            OutlinedButton.icon(
              onPressed: _working ? null : _check,
              icon: const Icon(Icons.refresh),
              label: Text(docs == null ? 'Check documents on e-Sevai' : 'Check again'),
            ),
          ]),
          if (docs != null) ...[
            const SizedBox(height: 8),
            for (final r in docs.rows)
              Padding(
                padding: const EdgeInsets.symmetric(vertical: 6),
                child: Row(crossAxisAlignment: CrossAxisAlignment.center, children: [
                  Icon(r.uploaded ? Icons.check_circle : (r.uploadIds.isEmpty ? Icons.error_outline : Icons.upload_file),
                      color: r.uploaded ? Colors.green : (r.uploadIds.isEmpty ? theme.colorScheme.error : null)),
                  const SizedBox(width: 8),
                  Expanded(
                    flex: 3,
                    child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                      Text(r.portalText, style: theme.textTheme.titleSmall),
                      Text(r.uploaded ? 'On e-Sevai' : (r.fileNames ?? r.problem ?? ''), style: const TextStyle(fontSize: 12)),
                    ]),
                  ),
                  if (!r.uploaded && r.slot == 'self_declaration') ...[
                    OutlinedButton.icon(
                      onPressed: _working ? null : _downloadDeclaration,
                      icon: const Icon(Icons.download, size: 18),
                      label: const Text('Download form'),
                    ),
                    const SizedBox(width: 8),
                  ],
                  if (!r.uploaded && r.uploadIds.isEmpty && r.slot != null)
                    FilledButton.tonalIcon(
                      onPressed: _working ? null : () => _uploadMissing(r),
                      icon: const Icon(Icons.upload),
                      label: const Text('Upload'),
                    ),
                  if (!r.uploaded && r.uploadIds.isNotEmpty) ...[
                    _previewBox(r),
                    const SizedBox(width: 8),
                    SizedBox(
                      width: 130,
                      child: CheckboxListTile(
                        dense: true,
                        contentPadding: EdgeInsets.zero,
                        controlAffinity: ListTileControlAffinity.leading,
                        title: const Text('Readable', style: TextStyle(fontSize: 13)),
                        value: _readable.contains(r.portalText),
                        onChanged: _working || (_previews[r.portalText] == null && !_inAgentWindow.contains(r.portalText))
                            ? null
                            : (v) => setState(() => v == true ? _readable.add(r.portalText) : _readable.remove(r.portalText)),
                      ),
                    ),
                  ],
                  const SizedBox(width: 8),
                  SizedBox(
                    width: 200,
                    child: TextField(
                      controller: _numbers[r.portalText],
                      enabled: !r.uploaded && !_working,
                      decoration: const InputDecoration(labelText: 'Document No.', isDense: true),
                    ),
                  ),
                ]),
              ),
            // Documents asked for only now (the signed self declaration): upload or replace here.
            // Only those e-Sevai's list above does not already show (the self-declaration is a row there).
            for (final s in widget.application.slots.where((s) => s.stage == 'before_payment' && !docs.rows.any((r) => r.slot == s.documentKey)))
              Padding(
                padding: const EdgeInsets.symmetric(vertical: 4),
                child: Row(children: [
                  Icon(s.upload != null ? Icons.check_circle : Icons.draw_outlined, color: s.upload != null ? Colors.green : null),
                  const SizedBox(width: 8),
                  Expanded(
                    child: Text('${s.name}${s.upload != null ? ' - ${s.upload!.fileName}' : ' - not uploaded yet'}',
                        style: const TextStyle(fontSize: 13)),
                  ),
                  if (s.documentKey == 'self_declaration') ...[
                    OutlinedButton.icon(
                      onPressed: _working ? null : _downloadDeclaration,
                      icon: const Icon(Icons.download, size: 18),
                      label: const Text('Download form'),
                    ),
                    const SizedBox(width: 8),
                  ],
                  OutlinedButton.icon(
                    onPressed: _working
                        ? null
                        : () async {
                            await widget.onUpload(s);
                            if (mounted) _check();
                          },
                    icon: const Icon(Icons.upload, size: 18),
                    label: Text(s.upload != null ? 'Replace' : 'Upload'),
                  ),
                ]),
              ),
            const SizedBox(height: 8),
            Row(mainAxisAlignment: MainAxisAlignment.end, children: [
              if (pending.isNotEmpty)
                OutlinedButton.icon(
                  onPressed: _working || ticked == 0 ? null : () => _upload(goToPayment: false),
                  icon: const Icon(Icons.cloud_upload_outlined),
                  label: Text(ticked == 0 ? 'Upload only' : 'Upload $ticked only'),
                ),
              const SizedBox(width: 8),
              FilledButton.icon(
                onPressed: _working || !allChecked || (pending.isEmpty && !allOnPortal) ? null : () => _upload(goToPayment: true),
                icon: const Icon(Icons.payments_outlined),
                label: Text(pending.isEmpty ? 'Go to e-Sevai payment' : 'Upload ${pending.length} and go to payment'),
              ),
              // e-Sevai's payment page is open: the robot pays by Cash only when the operator presses this.
              if (allOnPortal) ...[
                const SizedBox(width: 8),
                FilledButton.icon(
                  style: FilledButton.styleFrom(backgroundColor: Colors.green.shade700),
                  onPressed: _working ? null : _pay,
                  icon: const Icon(Icons.currency_rupee),
                  label: const Text('Pay by Cash on e-Sevai'),
                ),
              ],
            ]),
            if (pending.isNotEmpty && !allChecked)
              const Align(
                alignment: Alignment.centerRight,
                child: Text('Tick "Readable" to upload those pictures. Payment needs every picture ticked.',
                    style: TextStyle(fontSize: 12)),
              ),
          ],
          if (_working) const Padding(padding: EdgeInsets.only(top: 8), child: LinearProgressIndicator()),
          if (_message != null) Padding(padding: const EdgeInsets.only(top: 8), child: Text(_message!)),
        ]),
      ),
    );
  }
}

class _CheckResult {
  _CheckResult(this.application, {this.readAgain = false});
  final Application application;
  final bool readAgain;
}

/// Check & correct one upload: the image, every detail read from it (editable, add or
/// clear), and the full text read from the image.
class _CheckDialog extends ConsumerStatefulWidget {
  const _CheckDialog({required this.applicationId, required this.slot, required this.image});
  final String applicationId;
  final UploadSlot slot;
  final Uint8List? image;

  @override
  ConsumerState<_CheckDialog> createState() => _CheckDialogState();
}

class _CheckDialogState extends ConsumerState<_CheckDialog> {
  /// An Aadhaar card always lists these details; one that was not read stays empty to fill in.
  static const _aadhaarDefaults = [
    'name.en', 'name.ta', 'dob', 'gender',
    'address.door', 'address.street', 'address.city', 'address.district', 'address.state', 'address.pincode',
    'address.ta.door', 'address.ta.street', 'address.ta.city', 'address.ta.district', 'address.ta.state', 'address.ta.pincode',
  ];

  late final Map<String, TextEditingController> _values = () {
    final read = {for (final f in widget.slot.upload!.fields) f.key: f.value};
    final aadhaar = widget.slot.documentKey.toLowerCase().contains('aadhaar');
    final side = widget.slot.side;
    final defaults = !aadhaar
        ? <String>[]
        : [
            for (final k in _aadhaarDefaults)
              if (side != 'Front' || !k.startsWith('address')) // the front has no address
                if (side != 'Back' || k.startsWith('address')) k,
          ];
    final keys = [...defaults, ...read.keys.where((k) => !defaults.contains(k))];
    return {for (final k in keys) k: TextEditingController(text: read[k] ?? '')};
  }();
  late final Map<String, ExtractedField> _read = {for (final f in widget.slot.upload!.fields) f.key: f};
  Map<String, String> _errors = {};
  bool _saving = false;
  final _fullAadhaar = TextEditingController();
  String? _shownAadhaar;

  bool get _isAadhaar => widget.slot.documentKey.toLowerCase().contains('aadhaar');
  /// Not read (the service's "Read (OCR)" is off, or a photo / signature): only the picture is checked.
  bool get _pictureOnly => !widget.slot.ocr;

  bool get _isRation => widget.slot.documentKey.toLowerCase().contains('ration');

  @override
  void dispose() {
    for (final c in _values.values) {
      c.dispose();
    }
    _fullAadhaar.dispose();
    super.dispose();
  }

  /// Asks why, then shows the full number once (logged on the server).
  Future<void> _showAadhaar() async {
    final reason = TextEditingController();
    final ok = await showDialog<bool>(
      context: context,
      builder: (c) => AlertDialog(
        title: const Text('Show full Aadhaar number'),
        content: TextField(controller: reason, autofocus: true, decoration: const InputDecoration(labelText: 'Reason (recorded)')),
        actions: [
          TextButton(onPressed: () => Navigator.pop(c, false), child: const Text('Cancel')),
          FilledButton(onPressed: () => Navigator.pop(c, true), child: const Text('Show')),
        ],
      ),
    );
    if (ok != true || !mounted) return;
    try {
      final n = await ref.read(applicationRepositoryProvider)
          .revealUploadAadhaar(widget.applicationId, widget.slot.upload!.id, reason.text);
      if (mounted) setState(() => _shownAadhaar = '${n.substring(0, 4)} ${n.substring(4, 8)} ${n.substring(8)}');
    } on ApiException catch (e) {
      if (mounted) showMessage(context, e.fieldErrors['reason'] ?? e.message, error: true);
    }
  }

  Future<void> _save() async {
    setState(() => (_saving = true, _errors = {}));
    try {
      // A turn is kept with Save for every document (no reading: the details stay as typed).
      if (_turned && widget.image != null) {
        await ref.read(applicationRepositoryProvider).reread(widget.applicationId, widget.slot.upload!.id, _turns, turnOnly: true, angle: _angle, crop: _crop);
      }
      final typed = _fullAadhaar.text.replaceAll(' ', '');
      final app = await ref.read(applicationRepositoryProvider).correctFields(
          widget.applicationId, widget.slot.upload!.id, {for (final e in _values.entries) e.key: e.value.text},
          aadhaarNumber: typed.isEmpty ? null : typed);
      if (mounted) Navigator.pop(context, _CheckResult(app));
    } on ApiException catch (e) {
      if (mounted) setState(() => _errors = e.fieldErrors.isEmpty ? {'_': e.message} : e.fieldErrors);
    } finally {
      if (mounted) setState(() => _saving = false);
    }
  }

  // A detail's box: Tamil details (name.ta, address.ta.*, ration members) are typed in English
  // and picked in Tamil (TamilTextField).
  static Widget _plainBox(TextEditingController c, ValueChanged<String> onChanged, InputDecoration d) =>
      TextField(controller: c, onChanged: onChanged, decoration: d);
  static Widget _tamilBox(TextEditingController c, ValueChanged<String> onChanged, InputDecoration d) =>
      TamilTextField(controller: c, onChanged: onChanged, decoration: d);

  int _turns = 0;
  double _angle = 0; // degrees more, to straighten
  Rect? _crop; // the part to keep (fractions), null = the whole picture
  bool get _turned => _turns != 0 || _angle != 0 || _crop != null;
  String get _turnText => [
        if (_crop != null) 'Cropped',
        if (_turns != 0 || _angle != 0) 'turned ${_angle == 0 ? '${_turns * 90}' : (_turns * 90 + _angle).toStringAsFixed(1)}°',
      ].join(', ');

  /// Crop and turn: the box starts where the card was found on the picture; the operator turns or
  /// straightens the picture and adjusts the box.
  Future<void> _pickCrop() async {
    final bytes = widget.image!;
    List<Rect>? found;
    try {
      found = await ref.read(applicationRepositoryProvider).findScanPieces(widget.applicationId, widget.slot.upload!.fileName, bytes);
    } catch (_) {/* no box found: the whole picture */}
    if (!mounted) return;
    final r = await showDialog<CropResult>(
        context: context, builder: (_) => CropDialog(bytes: bytes, initial: _crop, found: found, turns: _turns, angle: _angle));
    if (r == null || !mounted) return;
    setState(() => (_crop = r.crop, _turns = r.turns, _angle = r.angle));
  }

  /// The image is on the shop PC: open it in the agent's window (turn, zoom, Read again),
  /// then load the new details here.
  Widget _shopPcPanel() => Center(
        child: Padding(
          padding: const EdgeInsets.all(24),
          child: Column(mainAxisSize: MainAxisSize.min, children: [
            const Icon(Icons.computer, size: 48),
            const SizedBox(height: 12),
            const Text('This image is kept on the shop PC.', textAlign: TextAlign.center),
            const SizedBox(height: 4),
            const Text('Open it in the agent window to look at it, turn it and Read again there.',
                textAlign: TextAlign.center, style: TextStyle(fontSize: 12)),
            const SizedBox(height: 16),
            FilledButton.icon(
              onPressed: () async {
                try {
                  await ref.read(applicationRepositoryProvider).viewOnAgent(widget.applicationId, widget.slot.upload!.id);
                } catch (e) {
                  if (mounted) setState(() => _errors = {'_': '$e'});
                }
              },
              icon: const Icon(Icons.open_in_new),
              label: const Text('Open on this PC'),
            ),
            const SizedBox(height: 8),
            OutlinedButton.icon(
              onPressed: _saving ? null : _loadNewDetails,
              icon: const Icon(Icons.refresh),
              label: const Text('Load details after Read again'),
            ),
          ]),
        ),
      );

  Future<void> _loadNewDetails() async {
    try {
      final app = await ref.read(applicationRepositoryProvider).get(widget.applicationId);
      if (mounted) Navigator.pop(context, _CheckResult(app, readAgain: true));
    } catch (e) {
      if (mounted) setState(() => _errors = {'_': '$e'});
    }
  }

  /// "XXXX XXXX 2071": only the last 4 digits are shown (full display is off).
  static bool _masked(String? shown) => shown == null || shown.contains('X');

  static String _groupTitle(String? group) => switch (group) {
        'Address' => 'Address (English)',
        'Address (Tamil)' => 'Address (Tamil)',
        'Family members' => 'Family members',
        _ => 'Details',
      };

  /// Read the picture again as it is turned on screen (it is then stored that way).
  Future<void> _readAgain() async {
    setState(() => _saving = true);
    try {
      final app = await ref.read(applicationRepositoryProvider).reread(widget.applicationId, widget.slot.upload!.id, _turns, angle: _angle, crop: _crop);
      if (mounted) Navigator.pop(context, _CheckResult(app, readAgain: true));
    } catch (e) {
      if (mounted) setState(() => (_errors = {'_': '$e'}, _saving = false));
    }
  }

  @override
  Widget build(BuildContext context) {
    final up = widget.slot.upload!;
    final catalog = ref.watch(fieldCatalogProvider).value ?? <FieldInfo>[];
    final labels = {for (final f in catalog) f.key: f.label};
    final groups = {for (final f in catalog) f.key: f.group};
    final addable = [for (final f in catalog) if (!_values.containsKey(f.key)) f];
    final side = widget.slot.side == 'Single' ? '' : ' - ${widget.slot.side}';
    final size = MediaQuery.of(context).size;

    final details = ListView(padding: const EdgeInsets.all(12), children: [
      if (_isAadhaar) ...[
        Text('Full Aadhaar number', style: Theme.of(context).textTheme.titleSmall),
        const SizedBox(height: 4),
        Row(children: [
          Expanded(
            child: Text(
              _shownAadhaar ??
                  (up.fullAadhaarKnown
                      ? (_masked(up.aadhaarMasked) ? '${up.aadhaarMasked} (stored encrypted)' : up.aadhaarMasked ?? 'Stored')
                      : 'Not read from this image'),
              style: const TextStyle(fontSize: 15, fontWeight: FontWeight.w600),
            ),
          ),
          if (up.fullAadhaarKnown && _shownAadhaar == null && _masked(up.aadhaarMasked)) TextButton(onPressed: _showAadhaar, child: const Text('Show')),
        ]),
        const SizedBox(height: 6),
        TextField(
          controller: _fullAadhaar,
          keyboardType: TextInputType.number,
          // Shown as typed (plain text), so the operator can check it against the card.
          maxLength: 14,
          decoration: InputDecoration(
            counterText: '',
            labelText: up.fullAadhaarKnown ? 'Correct the full number (optional)' : 'Type the full 12-digit number',
            errorText: _errors['aadhaarNumber'],
            helperText: 'Checked with the Aadhaar check digit; saved encrypted.',
          ),
        ),
        const Divider(height: 24),
      ],
      Text('Details read', style: Theme.of(context).textTheme.titleSmall),
      const SizedBox(height: 4),
      const Text('Correct anything that is wrong. Clear a value to remove it.', style: TextStyle(fontSize: 12)),
      const SizedBox(height: 8),
      if (_values.isEmpty) const Text('Nothing was read from this file. Add the details below if they are needed.'),
      for (final (i, e) in _values.entries.indexed) ...[
        if ((_isAadhaar || _isRation) && (i == 0 || _groupTitle(groups[e.key]) != _groupTitle(groups[_values.keys.elementAt(i - 1)])))
          Padding(
            padding: const EdgeInsets.only(top: 4, bottom: 6),
            child: Text(_groupTitle(groups[e.key]),
                style: Theme.of(context).textTheme.labelLarge?.copyWith(color: Theme.of(context).colorScheme.primary)),
          ),
        Padding(
          padding: const EdgeInsets.only(bottom: 8),
          child: (isTamilField(e.key) ? _tamilBox : _plainBox)(
            e.value,
            (_) => setState(() {}),
            InputDecoration(
              labelText: labels[e.key] ?? e.key,
              errorText: _errors[e.key],
              suffixIcon: Padding(
                padding: const EdgeInsets.all(8),
                child: _read[e.key] != null && _read[e.key]!.value == e.value.text
                    ? SourceChip(source: _read[e.key]!.source, confidence: _read[e.key]!.confidence)
                    : const SourceChip(source: FieldSource.operator),
              ),
            ),
          ),
        ),
      ],
      if (addable.isNotEmpty)
        SearchSelect<String>(
          label: '+ Add a detail',
          value: null,
          items: [for (final f in addable) SelectItem(f.key, f.label)],
          onChanged: (k) {
            if (k != null) setState(() => _values[k] = TextEditingController());
          },
        ),
      const Divider(height: 24),
      Text('Text read from the image', style: Theme.of(context).textTheme.titleSmall),
      const SizedBox(height: 4),
      Container(
        padding: const EdgeInsets.all(8),
        decoration: BoxDecoration(color: const Color(0xFFF1F5F9), borderRadius: BorderRadius.circular(6)),
        child: SelectableText(
          up.ocrText?.trim().isNotEmpty == true
              ? up.ocrText!
              : (up.contentType == 'application/pdf'
                  ? 'PDF files are not read automatically.'
                  : 'Text not available for this file (not read, or uploaded before text was kept).'),
          style: const TextStyle(fontSize: 12, fontFamily: 'monospace'),
        ),
      ),
      if (_errors['_'] != null) Text(_errors['_']!, style: TextStyle(color: Theme.of(context).colorScheme.error)),
    ]);

    return Dialog(
      child: SizedBox(
        width: size.width * 0.9,
        height: size.height * 0.85,
        child: Column(children: [
          ListTile(
            title: Text('${widget.slot.name}$side'),
            subtitle: Text(up.fileName),
            trailing: IconButton(icon: const Icon(Icons.close), onPressed: () => Navigator.pop(context)),
          ),
          const Divider(height: 1),
          Expanded(
            child: Row(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
              if (widget.image != null)
                Expanded(
                  flex: 3,
                  child: DocumentImageViewer(
                    bytes: widget.image!,
                    crop: _crop,
                    turns: _turns,
                    angle: _angle,
                    onCrop: _saving ? null : _pickCrop,
                    // Turned again here: a crop was of the picture as turned before, so it goes.
                    onRotated: (t, a) => setState(() {
                      if (t != _turns || a != _angle) _crop = null;
                      _turns = t;
                      _angle = a;
                    }),
                  ),
                ),
              if (widget.image == null && up.onShopPc) Expanded(flex: 2, child: _shopPcPanel()),
              if (widget.image != null || up.onShopPc) const VerticalDivider(width: 1),
              Expanded(flex: 2, child: details),
            ]),
          ),
          const Divider(height: 1),
          Padding(
            padding: const EdgeInsets.all(12),
            child: Row(mainAxisAlignment: MainAxisAlignment.end, children: [
              if (widget.image != null) ...[
                Expanded(
                  child: Text(
                    _pictureOnly
                        ? (!_turned
                            ? 'Picture sideways, tilted or with extra around it? Turn, straighten or Crop it, then Save corrections.'
                            : '$_turnText. Save corrections keeps the picture this way.')
                        : (!_turned
                            ? 'Picture sideways, tilted or with extra around it? Turn, straighten or Crop it, then Save corrections or Read again.'
                            : '$_turnText. Save corrections keeps it this way; Read again reads it this way (typed details are kept).'),
                    style: const TextStyle(fontSize: 12),
                  ),
                ),
                if (!_pictureOnly)
                OutlinedButton.icon(
                  onPressed: _saving ? null : _readAgain,
                  icon: const Icon(Icons.document_scanner_outlined, size: 18),
                  label: const Text('Read again'),
                ),
                const SizedBox(width: 8),
              ],
              TextButton(onPressed: () => Navigator.pop(context), child: const Text('Cancel')),
              const SizedBox(width: 8),
              FilledButton(onPressed: _saving ? null : _save, child: Text(_saving ? 'Working…' : 'Save corrections')),
            ]),
          ),
        ]),
      ),
    );
  }
}

/// Asks for the applicant's mobile number (10 digits); null when cancelled.
Future<String?> askMobileNumber(BuildContext context, {String? current, required String title, required String hint}) async {
  final box = TextEditingController(text: current ?? '');
  String? error;
  final r = await showDialog<String>(
    context: context,
    builder: (c) => StatefulBuilder(
      builder: (c, set) => AlertDialog(
        title: Text(title),
        content: Column(mainAxisSize: MainAxisSize.min, crossAxisAlignment: CrossAxisAlignment.start, children: [
          Text(hint),
          const SizedBox(height: 12),
          TextField(
            controller: box,
            autofocus: true,
            keyboardType: TextInputType.phone,
            maxLength: 14,
            decoration: InputDecoration(labelText: "Applicant's mobile number", errorText: error, counterText: ''),
          ),
        ]),
        actions: [
          TextButton(onPressed: () => Navigator.pop(c), child: const Text('Cancel')),
          FilledButton(
            onPressed: () {
              var d = box.text.replaceAll(RegExp(r'\D'), '');
              if (d.length == 12 && d.startsWith('91')) d = d.substring(2);
              if (d.length == 11 && d.startsWith('0')) d = d.substring(1);
              if (d.length != 10 || d.codeUnitAt(0) < '6'.codeUnitAt(0)) {
                set(() => error = 'Enter a 10-digit mobile number.');
                return;
              }
              Navigator.pop(c, d);
            },
            child: const Text('Save'),
          ),
        ],
      ),
    ),
  );
  box.dispose();
  return r;
}
