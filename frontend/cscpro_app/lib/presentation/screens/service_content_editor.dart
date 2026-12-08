import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../application/providers.dart';
import '../../core_engine/models.dart';
import '../../foundation/api_client.dart';
import '../widgets/common.dart';

/// Config > Services > Questions & documents: edit one service's questions and the
/// documents each answer needs (saved to the ServiceQuestions / QuestionOptions /
/// ServiceDocuments tables). The server checks the rules on save:
///  - a question must change at least one REQUIRED document, else it is not asked;
///  - every document says whose it is.
class ServiceContentEditor extends ConsumerStatefulWidget {
  const ServiceContentEditor({super.key, required this.serviceKey});
  final String serviceKey;

  @override
  ConsumerState<ServiceContentEditor> createState() => _ServiceContentEditorState();
}

class _Option {
  _Option(this.value, String label) : label = TextEditingController(text: label);
  String value; // '' for a new answer: made from the label on save
  final TextEditingController label;
}

class _Question {
  _Question(this.key, String text, this.options) : text = TextEditingController(text: text);
  String key; // '' for a new question: made from the text on save
  final TextEditingController text;
  final List<_Option> options;
}

class _Document {
  _Document(this.key, String name, String? note, this.whose, this.optional, this.when, this.whenAnswers,
      [this.frontAndBack = false, this.stage = 'start', this.ocr = false])
      : name = TextEditingController(text: name),
        note = TextEditingController(text: note ?? '');
  final String key; // '' for a new document: the server makes it
  final TextEditingController name;
  final TextEditingController note;
  String whose;
  bool optional;
  bool frontAndBack; // both sides needed: two upload slots
  String stage; // 'start' or 'before_payment' 
  bool ocr; // read (QR / OCR) when uploaded; off: kept as a picture only
  _Question? when; // null = always needed
  Set<_Option> whenAnswers;
}

class _ServiceContentEditorState extends ConsumerState<ServiceContentEditor> {
  String _title = '';
  bool _verified = false;
  final _questions = <_Question>[];
  final _documents = <_Document>[];
  Map<String, String> _errors = {};
  String? _loadError;
  bool _loading = true;
  bool _saving = false;
  bool _dirty = false;

  @override
  void initState() {
    super.initState();
    _load();
  }

  Future<void> _load() async {
    try {
      final j = await ref.read(settingsRepositoryProvider).serviceContent(widget.serviceKey);
      final questions = [
        for (final q in j['questions'])
          _Question(q['key'], q['text'], [for (final o in q['options']) _Option(o['value'], o['label'])]),
      ];
      final documents = <_Document>[];
      for (final d in j['documents']) {
        final when = questions.where((q) => q.key == d['whenQuestion']).firstOrNull;
        final answers = {for (final a in (d['whenAnswers'] as List?) ?? const []) a as String};
        documents.add(_Document(d['key'], d['name'], d['note'], d['whose'], d['optional'] ?? false, when,
            {...?when?.options.where((o) => answers.contains(o.value))}, d['frontAndBack'] ?? false, d['stage'] ?? 'start', d['reads'] ?? d['ocr'] ?? false));
      }
      setState(() {
        _title = '${j['code']}  ${j['name']}';
        _verified = j['verified'] ?? false;
        _questions.addAll(questions);
        _documents.addAll(documents);
        _loading = false;
      });
    } catch (e) {
      setState(() {
        _loadError = '$e';
        _loading = false;
      });
    }
  }

  void _changed() => setState(() => _dirty = true);

  /// Same idea as the server's slug: "Applicant's occupation?" -> "applicants_occupation".
  static String _slug(String text) {
    final s = text.toLowerCase().replaceAll(RegExp(r'[^a-z0-9]+'), '_').replaceAll(RegExp(r'^_+|_+$'), '');
    return s.isEmpty ? 'item' : (s.length > 50 ? s.substring(0, 50) : s);
  }

  static String _unique(String key, Set<String> used) {
    var k = key;
    for (var n = 2; !used.add(k); n++) {
      k = '${key}_$n';
    }
    return k;
  }

  Future<void> _save() async {
    // New questions/answers get their keys here so documents can point at them.
    final qKeys = {for (final q in _questions) if (q.key.isNotEmpty) q.key};
    for (final q in _questions.where((q) => q.key.isEmpty)) {
      q.key = _unique(_slug(q.text.text), qKeys);
    }
    for (final q in _questions) {
      final values = {for (final o in q.options) if (o.value.isNotEmpty) o.value};
      for (final o in q.options.where((o) => o.value.isEmpty && o.label.text.trim().isNotEmpty)) {
        o.value = _unique(_slug(o.label.text), values);
      }
    }
    final body = {
      'verified': _verified,
      'questions': [
        for (final q in _questions)
          {
            'key': q.key,
            'text': q.text.text,
            'options': [
              for (final o in q.options)
                if (o.label.text.trim().isNotEmpty) {'value': o.value, 'label': o.label.text},
            ],
          },
      ],
      'documents': [
        for (final d in _documents)
          {
            'key': d.key,
            'name': d.name.text,
            'note': d.note.text,
            'whose': d.whose,
            'optional': d.optional,
            'frontAndBack': d.frontAndBack,
            'stage': d.stage,
            'ocr': d.ocr,
            'whenQuestion': d.when?.key,
            'whenAnswers': [for (final o in d.whenAnswers) o.value],
          },
      ],
    };
    setState(() {
      _saving = true;
      _errors = {};
    });
    try {
      await ref.read(settingsRepositoryProvider).saveServiceContent(widget.serviceKey, body);
      if (!mounted) return;
      setState(() => _dirty = false);
      showMessage(context, 'Saved');
    } on ApiException catch (e) {
      if (!mounted) return;
      setState(() => _errors = e.fieldErrors.isEmpty ? {'_': e.message} : e.fieldErrors);
      showMessage(context, 'Not saved: fix the items marked in red.', error: true);
    } finally {
      if (mounted) setState(() => _saving = false);
    }
  }

  void _move<T>(List<T> list, int i, int by) {
    final j = i + by;
    if (j < 0 || j >= list.length) return;
    final item = list.removeAt(i);
    list.insert(j, item);
    _changed();
  }

  void _removeQuestion(_Question q) {
    _questions.remove(q);
    // Documents that depended on it become "always needed" until the admin decides.
    for (final d in _documents.where((d) => d.when == q)) {
      d.when = null;
      d.whenAnswers = {};
    }
    _changed();
  }

  @override
  Widget build(BuildContext context) {
    return PopScope(
      canPop: !_dirty,
      onPopInvokedWithResult: (didPop, _) async {
        if (didPop) return;
        final leave = await showDialog<bool>(
          context: context,
          builder: (c) => AlertDialog(
            title: const Text('Leave without saving?'),
            actions: [
              TextButton(onPressed: () => Navigator.pop(c, false), child: const Text('Stay')),
              FilledButton(onPressed: () => Navigator.pop(c, true), child: const Text('Leave')),
            ],
          ),
        );
        if (leave == true && context.mounted) Navigator.of(context).pop();
      },
      child: Scaffold(
        appBar: AppBar(
          title: Text(_title.isEmpty ? 'Questions & documents' : _title),
          actions: [
            Padding(
              padding: const EdgeInsets.only(right: 12),
              child: FilledButton.icon(
                onPressed: _loading || _saving || _loadError != null ? null : _save,
                icon: const Icon(Icons.save_outlined),
                label: Text(_saving ? 'Saving…' : 'Save'),
              ),
            ),
          ],
        ),
        body: _loading
            ? const Center(child: CircularProgressIndicator())
            : _loadError != null
                ? ErrorView(message: _loadError!)
                : _body(context),
      ),
    );
  }

  Widget _body(BuildContext context) {
    final theme = Theme.of(context);
    final owners = ref.watch(documentOwnersProvider).value ?? [];
    return ListView(padding: const EdgeInsets.all(16), children: [
      CheckboxListTile(
        contentPadding: EdgeInsets.zero,
        value: _verified,
        onChanged: (v) {
          _verified = v ?? false;
          _changed();
        },
        title: const Text('Checked against the real e-Sevai form'),
        subtitle: const Text('Leave unticked while the list is a draft.'),
      ),
      if (_errors['_'] != null) Text(_errors['_']!, style: TextStyle(color: theme.colorScheme.error)),
      const SizedBox(height: 8),
      Row(children: [
        Text('Questions', style: theme.textTheme.titleMedium),
        const SizedBox(width: 8),
        _countBadge(theme, _questions.length),
        const Spacer(),
        TextButton.icon(
          onPressed: () {
            _questions.add(_Question('', '', [_Option('', 'Yes'), _Option('', 'No')]));
            _changed();
          },
          icon: const Icon(Icons.add),
          label: const Text('Add question'),
        ),
      ]),
      const Text('Ask a question only if its answer changes which documents must be uploaded.'),
      const SizedBox(height: 8),
      if (_questions.isEmpty) const Text('No questions: every document below is always needed.'),
      if (_questions.isNotEmpty) _questionsTable(theme),
      const SizedBox(height: 20),
      Row(children: [
        Text('Documents', style: theme.textTheme.titleMedium),
        const SizedBox(width: 8),
        _countBadge(theme, _documents.length),
        const Spacer(),
        TextButton.icon(
          onPressed: () {
            _documents.add(_Document('', '', null, 'applicant', false, null, {}));
            _changed();
          },
          icon: const Icon(Icons.add),
          label: const Text('Add document'),
        ),
      ]),
      const SizedBox(height: 8),
      _documentsTable(theme, owners),
      const SizedBox(height: 40),
    ]);
  }

  Widget _countBadge(ThemeData theme, int n) => Container(
        padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 2),
        decoration: BoxDecoration(color: theme.colorScheme.surfaceContainerHighest, borderRadius: BorderRadius.circular(10)),
        child: Text('$n', style: theme.textTheme.labelSmall),
      );

  /// The bordered table both lists use: a grey header row, then the rows with lines between.
  Widget _table(ThemeData theme, List<Widget> header, List<Widget> rows, {double minWidth = 0}) {
    final head = theme.textTheme.labelSmall?.copyWith(fontWeight: FontWeight.w600, color: theme.colorScheme.onSurfaceVariant);
    return LayoutBuilder(builder: (context, box) {
      final width = box.maxWidth < minWidth ? minWidth : box.maxWidth;
      return SingleChildScrollView(
        scrollDirection: Axis.horizontal,
        child: Container(
          width: width,
          decoration: BoxDecoration(
            border: Border.all(color: theme.colorScheme.outlineVariant),
            borderRadius: BorderRadius.circular(10),
          ),
          child: Column(children: [
            Container(
              padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 10),
              decoration: BoxDecoration(
                color: theme.colorScheme.surfaceContainerHighest.withValues(alpha: 0.5),
                borderRadius: const BorderRadius.vertical(top: Radius.circular(10)),
              ),
              child: DefaultTextStyle.merge(style: head, child: Row(children: header)),
            ),
            for (final r in rows) ...[Divider(height: 1, color: theme.colorScheme.outlineVariant), r],
          ]),
        ),
      );
    });
  }

  /// The questions as a table: the question, its answers (each its own small box), order tools.
  Widget _questionsTable(ThemeData theme) => _table(
        theme,
        const [
          SizedBox(width: 28, child: Text('#')),
          Expanded(flex: 2, child: Text('Question')),
          SizedBox(width: 8),
          Expanded(flex: 5, child: Text('Answers')),
          SizedBox(width: 108, child: Text('Order', textAlign: TextAlign.right)),
        ],
        [for (var i = 0; i < _questions.length; i++) _questionRow(theme, i)],
        minWidth: 900,
      );

  Widget _questionRow(ThemeData theme, int i) {
    final q = _questions[i];
    final error = _errors['questions.$i'];
    const small = TextStyle(fontSize: 13);
    return Container(
      key: ObjectKey(q),
      color: error == null ? null : theme.colorScheme.errorContainer.withValues(alpha: 0.3),
      padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 8),
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Row(crossAxisAlignment: CrossAxisAlignment.start, children: [
          SizedBox(width: 28, child: Padding(padding: const EdgeInsets.only(top: 10), child: Text('${i + 1}', style: theme.textTheme.bodySmall))),
          Expanded(
            flex: 2,
            child: TextField(controller: q.text, style: small, decoration: _cell(hint: 'Question'), onChanged: (_) => _changed()),
          ),
          const SizedBox(width: 8),
          Expanded(
            flex: 5,
            child: Wrap(spacing: 6, runSpacing: 6, crossAxisAlignment: WrapCrossAlignment.center, children: [
              for (final o in q.options)
                // Each answer as wide as its text (so it is not cut off), between 110 and 260.
                ConstrainedBox(
                  constraints: const BoxConstraints(minWidth: 110, maxWidth: 260),
                  child: IntrinsicWidth(
                    child: TextField(
                      controller: o.label,
                      style: small,
                      onChanged: (_) => _changed(),
                      decoration: _cell(hint: 'Answer').copyWith(
                        suffixIconConstraints: const BoxConstraints(minWidth: 28, minHeight: 28),
                        suffixIcon: IconButton(
                          tooltip: 'Remove answer',
                          padding: EdgeInsets.zero,
                          icon: const Icon(Icons.close, size: 14),
                          onPressed: () {
                            q.options.remove(o);
                            for (final d in _documents) {
                              d.whenAnswers.remove(o);
                            }
                            _changed();
                          },
                        ),
                      ),
                    ),
                  ),
                ),
              TextButton.icon(
                onPressed: () {
                  q.options.add(_Option('', ''));
                  _changed();
                },
                icon: const Icon(Icons.add, size: 16),
                label: const Text('Answer'),
              ),
            ]),
          ),
          SizedBox(
            width: 108,
            child: Align(
              alignment: Alignment.topRight,
              child: _RowTools(
                onUp: () => _move(_questions, i, -1),
                onDown: () => _move(_questions, i, 1),
                onDelete: () => _removeQuestion(q),
              ),
            ),
          ),
        ]),
        if (error != null)
          Padding(
            padding: const EdgeInsets.only(left: 28, top: 4),
            child: Text(error, style: TextStyle(color: theme.colorScheme.error, fontSize: 12)),
          ),
      ]),
    );
  }

  /// The documents as one table: a row per document, its rules as small switches.
  Widget _documentsTable(ThemeData theme, List<DocumentOwner> owners) => _table(
        theme,
        const [
          SizedBox(width: 28, child: Text('#')),
          Expanded(flex: 3, child: Text('Document')),
          SizedBox(width: 8),
          SizedBox(width: 130, child: Text('Whose document')),
          SizedBox(width: 8),
          Expanded(flex: 3, child: Text('Note for the operator')),
          SizedBox(width: 8),
          SizedBox(width: 340, child: Text('Document rules')),
          SizedBox(width: 130, child: Text('Upload')),
          SizedBox(width: 8),
          SizedBox(width: 120, child: Text('Needed')),
          SizedBox(width: 108, child: Text('Order', textAlign: TextAlign.right)),
        ],
        [
          if (_documents.isEmpty) const Padding(padding: EdgeInsets.all(16), child: Text('No documents yet: press Add document.')),
          for (var i = 0; i < _documents.length; i++) _documentRow(theme, i, owners),
        ],
        minWidth: 1180,
      );

  static InputDecoration _cell({String? hint}) => InputDecoration(
        hintText: hint,
        isDense: true,
        border: const OutlineInputBorder(),
        contentPadding: const EdgeInsets.symmetric(horizontal: 8, vertical: 10),
      );

  Widget _rule(String label, IconData? icon, String tooltip, bool selected, ValueChanged<bool> onSelected) => Tooltip(
        message: tooltip,
        child: FilterChip(
          avatar: icon == null ? null : Icon(icon, size: 14),
          label: Text(label, style: const TextStyle(fontSize: 12)),
          selected: selected,
          showCheckmark: false,
          visualDensity: VisualDensity.compact,
          materialTapTargetSize: MaterialTapTargetSize.shrinkWrap,
          padding: const EdgeInsets.symmetric(horizontal: 2),
          onSelected: onSelected,
        ),
      );

  Widget _documentRow(ThemeData theme, int i, List<DocumentOwner> owners) {
    final d = _documents[i];
    final error = _errors['documents.$i'];
    const small = TextStyle(fontSize: 13);
    final ownerItems = [
      for (final o in owners) DropdownMenuItem(value: o.key, child: Text(o.label, overflow: TextOverflow.ellipsis, style: small)),
      if (owners.every((o) => o.key != d.whose)) DropdownMenuItem(value: d.whose, child: Text(d.whose, style: small)),
    ];
    return Container(
      key: ObjectKey(d),   // the lists keep their choice when rows move
      color: error == null ? null : theme.colorScheme.errorContainer.withValues(alpha: 0.3),
      padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 8),
      child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
        Row(children: [
          SizedBox(width: 28, child: Text('${i + 1}', style: theme.textTheme.bodySmall)),
          Expanded(
            flex: 3,
            child: TextField(controller: d.name, style: small, decoration: _cell(hint: 'Document name'), onChanged: (_) => _changed()),
          ),
          const SizedBox(width: 8),
          SizedBox(
            width: 130,
            child: DropdownButtonFormField<String>(
              initialValue: d.whose,
              isExpanded: true,
              decoration: _cell(),
              items: ownerItems,
              onChanged: (v) {
                d.whose = v ?? 'applicant';
                _changed();
              },
            ),
          ),
          const SizedBox(width: 8),
          Expanded(
            flex: 3,
            child: TextField(controller: d.note, style: small, decoration: _cell(hint: 'Optional operator note'), onChanged: (_) => _changed()),
          ),
          const SizedBox(width: 8),
          SizedBox(
            width: 340,
            child: Wrap(spacing: 4, runSpacing: 4, children: [
              _rule('Optional (if available)', null, 'Not required: the application can go on without it', d.optional, (v) {
                d.optional = v;
                _changed();
              }),
              _rule('Front & back', Icons.flip, 'Both sides are needed: the upload gets a Front and a Back slot', d.frontAndBack, (v) {
                d.frontAndBack = v;
                _changed();
              }),
              _rule('Read (OCR)', Icons.document_scanner_outlined,
                  'Read the details from the upload (Aadhaar QR / OCR). Off: kept as a picture only, nothing is read', d.ocr, (v) {
                d.ocr = v;
                _changed();
              }),
            ]),
          ),
          SizedBox(
            width: 130,
            child: DropdownButtonFormField<String>(
              initialValue: d.stage,
              isExpanded: true,
              decoration: _cell(),
              items: const [
                DropdownMenuItem(value: 'start', child: Text('At the start', style: small)),
                DropdownMenuItem(value: 'before_payment', child: Text('Before payment', style: small)),
              ],
              onChanged: (v) {
                d.stage = v ?? 'start';
                _changed();
              },
            ),
          ),
          const SizedBox(width: 8),
          SizedBox(
            width: 120,
            child: DropdownButtonFormField<_Question?>(
              initialValue: d.when,
              isExpanded: true,
              decoration: _cell(),
              items: [
                const DropdownMenuItem<_Question?>(value: null, child: Text('Always', style: small)),
                for (final q in _questions)
                  DropdownMenuItem<_Question?>(
                    value: q,
                    child: Text('Only when: ${q.text.text.isEmpty ? '(new question)' : q.text.text}', overflow: TextOverflow.ellipsis, style: small),
                  ),
              ],
              onChanged: (q) {
                d.when = q;
                d.whenAnswers = {};
                _changed();
              },
            ),
          ),
          SizedBox(
            width: 108,
            child: Align(
              alignment: Alignment.centerRight,
              child: _RowTools(
                onUp: () => _move(_documents, i, -1),
                onDown: () => _move(_documents, i, 1),
                onDelete: () {
                  _documents.removeAt(i);
                  _changed();
                },
              ),
            ),
          ),
        ]),
        // "Only when": which answers need it, on a line of its own under the row.
        if (d.when != null)
          Padding(
            padding: const EdgeInsets.only(left: 28, top: 6),
            child: Wrap(spacing: 6, runSpacing: 4, crossAxisAlignment: WrapCrossAlignment.center, children: [
              Text('Needed when "${d.when!.text.text}" is', style: theme.textTheme.bodySmall),
              for (final o in d.when!.options)
                _rule(o.label.text.isEmpty ? '(empty)' : o.label.text, null, 'This answer needs the document', d.whenAnswers.contains(o), (v) {
                  v ? d.whenAnswers.add(o) : d.whenAnswers.remove(o);
                  _changed();
                }),
            ]),
          ),
        if (error != null)
          Padding(
            padding: const EdgeInsets.only(left: 28, top: 4),
            child: Text(error, style: TextStyle(color: theme.colorScheme.error, fontSize: 12)),
          ),
      ]),
    );
  }
}

class _RowTools extends StatelessWidget {
  const _RowTools({required this.onUp, required this.onDown, required this.onDelete});
  final VoidCallback onUp;
  final VoidCallback onDown;
  final VoidCallback onDelete;

  @override
  Widget build(BuildContext context) => Row(mainAxisSize: MainAxisSize.min, children: [
        IconButton(tooltip: 'Move up', icon: const Icon(Icons.arrow_upward, size: 18), onPressed: onUp),
        IconButton(tooltip: 'Move down', icon: const Icon(Icons.arrow_downward, size: 18), onPressed: onDown),
        IconButton(tooltip: 'Delete', icon: const Icon(Icons.delete_outline, size: 18), onPressed: onDelete),
      ]);
}
