import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../application/providers.dart';
import '../../core_engine/models.dart';
import '../widgets/common.dart';
import 'services_screen.dart' show chargeText;

/// After Proceed: answer the service's questions; the documents needed for those
/// answers are listed (decided by the server). Next step of the flow: upload each
/// document into its slot.
class ServiceScreen extends ConsumerStatefulWidget {
  const ServiceScreen({super.key, required this.serviceKey});
  final String serviceKey;

  @override
  ConsumerState<ServiceScreen> createState() => _ServiceScreenState();
}

class _ServiceScreenState extends ConsumerState<ServiceScreen> {
  final _answers = <String, String>{};
  RequirementsResult? _requirements;
  String? _error;
  bool _loading = false;
  bool _starting = false;

  /// Creates the application with these answers and opens its upload screen.
  Future<void> _start() async {
    setState(() => _starting = true);
    try {
      final app = await ref.read(applicationRepositoryProvider).create(widget.serviceKey, _answers);
      if (mounted) context.pushReplacement('/applications/${app.id}');
    } catch (e) {
      if (mounted) showMessage(context, '$e', error: true);
    } finally {
      if (mounted) setState(() => _starting = false);
    }
  }

  @override
  void initState() {
    super.initState();
    // The Print service has no documents or questions to show: open its application (the print screen) at once.
    if (widget.serviceKey == 'PRT') {
      WidgetsBinding.instance.addPostFrameCallback((_) {
        if (mounted) _start();
      });
    } else {
      _refresh();
    }
  }

  Future<void> _refresh() async {
    setState(() => _loading = true);
    try {
      final r = await ref.read(serviceRepositoryProvider).requirements(widget.serviceKey, _answers);
      if (mounted) setState(() => (_requirements = r, _error = null));
    } catch (e) {
      if (mounted) setState(() => _error = '$e');
    } finally {
      if (mounted) setState(() => _loading = false);
    }
  }

  void _answer(String question, String value) {
    setState(() => _answers[question] = value);
    _refresh();
  }

  @override
  Widget build(BuildContext context) {
    if (widget.serviceKey == 'PRT') {
      return Scaffold(
        appBar: AppBar(title: const Text('Print')),
        body: const Center(child: CircularProgressIndicator()),
      );
    }
    final service = ref.watch(serviceProvider(widget.serviceKey));
    return Scaffold(
      appBar: AppBar(title: Text(service.value?.summary.name ?? 'Service')),
      body: service.when(
        loading: () => const Center(child: CircularProgressIndicator()),
        error: (e, _) => ErrorView(message: '$e', onRetry: () => ref.invalidate(serviceProvider(widget.serviceKey))),
        data: (def) => _body(context, def),
      ),
    );
  }

  Widget _body(BuildContext context, ServiceDefinition def) {
    final theme = Theme.of(context);
    final s = def.summary;
    final r = _requirements;
    final allAnswered = r != null && r.unansweredQuestions.isEmpty;
    return ListView(padding: const EdgeInsets.all(16), children: [
      Card(
        child: Padding(
          padding: const EdgeInsets.all(16),
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Text('${s.code}  ·  ${s.category}', style: theme.textTheme.bodySmall),
            const SizedBox(height: 4),
            Text(s.name, style: theme.textTheme.headlineSmall),
            const SizedBox(height: 4),
            Text(s.description),
            const SizedBox(height: 8),
            Text('Charges: ${chargeText(s)}${s.chargeNote != null ? '  (${s.chargeNote})' : ''}', style: theme.textTheme.bodySmall),
            if (!s.verified)
              Padding(
                padding: const EdgeInsets.only(top: 8),
                child: Text(
                  'Draft list: check these questions and documents against the e-Sevai form.',
                  style: TextStyle(fontSize: 12, color: Colors.orange.shade800),
                ),
              ),
          ]),
        ),
      ),
      if (def.questions.isNotEmpty) ...[
        const SizedBox(height: 16),
        Text('1. Answer these first', style: theme.textTheme.titleMedium),
        const SizedBox(height: 8),
        Card(
          // stretch: each question starts at the left edge instead of being centred.
          child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
            for (final q in def.questions)
              Padding(
                padding: const EdgeInsets.all(12),
                child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                  Text(q.text, style: theme.textTheme.bodyLarge),
                  // Why it is asked: the documents that depend on this answer.
                  Text(
                    'Decides: ${def.documents.where((d) => d.whenQuestion == q.key).map((d) => d.name).join(', ')}',
                    style: theme.textTheme.bodySmall,
                  ),
                  const SizedBox(height: 8),
                  Wrap(spacing: 8, runSpacing: 8, children: [
                    for (final o in q.options)
                      ChoiceChip(
                        label: Text(o.label),
                        selected: _answers[q.key] == o.value,
                        onSelected: (_) => _answer(q.key, o.value),
                      ),
                  ]),
                ]),
              ),
          ]),
        ),
      ],
      const SizedBox(height: 16),
      Row(children: [
        Text('${def.questions.isEmpty ? '1' : '2'}. Documents needed', style: theme.textTheme.titleMedium),
        if (_loading) const Padding(padding: EdgeInsets.only(left: 12), child: SizedBox(width: 14, height: 14, child: CircularProgressIndicator(strokeWidth: 2))),
      ]),
      const SizedBox(height: 8),
      if (_error != null) Text(_error!, style: TextStyle(color: theme.colorScheme.error)),
      if (r != null)
        Card(
          child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
            // Grouped by whose document it is, in the order they first appear.
            for (final whose in {for (final d in r.documents) d.whose}) ...[
              Padding(
                padding: const EdgeInsets.fromLTRB(16, 12, 16, 0),
                child: Row(children: [
                  Icon(Icons.person_outline, size: 18, color: theme.colorScheme.primary),
                  const SizedBox(width: 6),
                  Text(r.documents.firstWhere((d) => d.whose == whose).whoseLabel,
                      style: theme.textTheme.titleSmall?.copyWith(color: theme.colorScheme.primary)),
                ]),
              ),
              for (final d in r.documents.where((d) => d.whose == whose))
                ListTile(
                  leading: Icon(d.optional ? Icons.description_outlined : Icons.description,
                      color: d.optional ? Colors.grey : theme.colorScheme.primary),
                  title: Text(d.name + (d.optional ? '  (if available)' : '')),
                  subtitle: d.note == null && !d.frontAndBack && d.stage == 'start'
                      ? null
                      : Text([
                          if (d.stage == 'before_payment') 'Asked before payment',
                          if (d.frontAndBack) 'Front and back',
                          if (d.note != null) d.note!,
                        ].join('  ·  ')),
                  trailing: d.frontAndBack ? const Tooltip(message: 'Both sides needed', child: Icon(Icons.flip)) : null,
                ),
            ],
            if (!allAnswered)
              const ListTile(
                leading: Icon(Icons.help_outline),
                title: Text('Answer the questions above: more documents may be needed.'),
              ),
          ]),
        ),
      const SizedBox(height: 16),
      Align(
        alignment: Alignment.centerRight,
        child: Tooltip(
          message: allAnswered ? 'Start the application and upload each document' : 'Answer the questions first',
          child: FilledButton.icon(
            onPressed: !allAnswered || _starting ? null : _start,
            icon: const Icon(Icons.upload_file),
            label: Text(_starting ? 'Starting…' : 'Upload documents'),
          ),
        ),
      ),
    ]);
  }
}
