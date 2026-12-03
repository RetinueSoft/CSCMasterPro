import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../application/providers.dart';
import '../../core_engine/models.dart';
import '../widgets/common.dart';

class CustomerScreen extends ConsumerWidget {
  const CustomerScreen({super.key, required this.id});
  final String id;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final customer = ref.watch(customerProvider(id));
    final catalog = ref.watch(fieldCatalogProvider).value ?? [];
    return Scaffold(
      appBar: AppBar(
        title: Text(customer.value?.displayName ?? 'Customer'),
        actions: [
          Padding(
            padding: const EdgeInsets.only(right: 12),
            child: FilledButton.tonalIcon(
              onPressed: customer.hasValue
                  ? () => context.push('/customers/$id/edit').then((_) => ref.invalidate(customerProvider(id)))
                  : null,
              icon: const Icon(Icons.edit_outlined),
              label: const Text('Edit / add documents'),
            ),
          ),
        ],
      ),
      body: customer.when(
        loading: () => const Center(child: CircularProgressIndicator()),
        error: (e, _) => ErrorView(message: '$e', onRetry: () => ref.invalidate(customerProvider(id))),
        data: (c) => ListView(padding: const EdgeInsets.all(16), children: [
          _Header(customer: c),
          const SizedBox(height: 16),
          for (final group in {for (final f in catalog) f.group}) ..._group(context, c, catalog, group),
          const SizedBox(height: 16),
          Text('Documents', style: Theme.of(context).textTheme.titleMedium),
          const SizedBox(height: 8),
          Card(
            child: c.documents.isEmpty
                ? const Padding(padding: EdgeInsets.all(16), child: Text('No document images stored.'))
                : Column(children: [for (final d in c.documents) _DocumentTile(customerId: c.id, document: d)]),
          ),
        ]),
      ),
    );
  }

  List<Widget> _group(BuildContext context, Customer c, List<FieldInfo> catalog, String group) {
    final rows = [
      for (final info in catalog.where((f) => f.group == group))
        if (c.fields.where((f) => f.key == info.key).firstOrNull case final field?) (info, field),
    ];
    if (rows.isEmpty) return [];
    return [
      Padding(
        padding: const EdgeInsets.only(top: 8, bottom: 8),
        child: Text(group, style: Theme.of(context).textTheme.titleMedium),
      ),
      Card(
        child: Column(children: [
          for (final (info, field) in rows)
            ListTile(
              dense: true,
              title: Text(info.label, style: Theme.of(context).textTheme.bodySmall),
              subtitle: SelectableText(
                info.key == 'dob' ? formatDate(field.value) : field.value,
                style: Theme.of(context).textTheme.bodyLarge,
              ),
              trailing: SourceChip(source: field.source, confidence: field.confidence),
            ),
        ]),
      ),
    ];
  }
}

class _Header extends ConsumerWidget {
  const _Header({required this.customer});
  final Customer customer;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    return Card(
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Row(children: [
          CircleAvatar(radius: 28, child: Text(customer.displayName.isEmpty ? '?' : customer.displayName[0])),
          const SizedBox(width: 16),
          Expanded(
            child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              Text(customer.displayName, style: Theme.of(context).textTheme.titleLarge),
              Text([
                if (customer.mobile != null) customer.mobile!,
                if (customer.dateOfBirth != null) 'DOB ${formatDate(customer.dateOfBirth!)}',
              ].join('  ·  ')),
            ]),
          ),
          if (customer.aadhaarMasked != null) ...[
            Text(customer.aadhaarMasked!, style: Theme.of(context).textTheme.titleMedium),
            if (customer.hasFullAadhaar)
              TextButton(onPressed: () => _reveal(context, ref), child: const Text('Show full number')),
          ],
        ]),
      ),
    );
  }

  /// Asks why, shows the number (each reveal is logged on the server), copy button.
  Future<void> _reveal(BuildContext context, WidgetRef ref) async {
    final reason = TextEditingController();
    final ok = await showDialog<bool>(
      context: context,
      builder: (context) => AlertDialog(
        title: const Text('Show full Aadhaar number'),
        content: SizedBox(
          width: 380,
          child: Column(mainAxisSize: MainAxisSize.min, children: [
            const Text('This is recorded with your name. What form needs it?'),
            const SizedBox(height: 12),
            TextField(controller: reason, autofocus: true, decoration: const InputDecoration(labelText: 'Reason')),
          ]),
        ),
        actions: [
          TextButton(onPressed: () => Navigator.pop(context, false), child: const Text('Cancel')),
          FilledButton(onPressed: () => Navigator.pop(context, true), child: const Text('Show')),
        ],
      ),
    );
    if (ok != true || !context.mounted) return;
    try {
      final number = await ref.read(customerRepositoryProvider).revealAadhaar(customer.id, reason.text);
      if (!context.mounted) return;
      final spaced = '${number.substring(0, 4)} ${number.substring(4, 8)} ${number.substring(8)}';
      await showDialog<void>(
        context: context,
        builder: (context) => AlertDialog(
          title: const Text('Aadhaar number'),
          content: SelectableText(spaced, style: Theme.of(context).textTheme.headlineSmall),
          actions: [
            TextButton(
              onPressed: () {
                Clipboard.setData(ClipboardData(text: number));
                Navigator.pop(context);
              },
              child: const Text('Copy and close'),
            ),
            FilledButton(onPressed: () => Navigator.pop(context), child: const Text('Close')),
          ],
        ),
      );
    } catch (e) {
      if (context.mounted) showMessage(context, '$e', error: true);
    }
  }
}

class _DocumentTile extends ConsumerWidget {
  const _DocumentTile({required this.customerId, required this.document});
  final String customerId;
  final CustomerDocument document;

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final d = document;
    final deleteOn = d.deleteAfter == null ? '' : '  ·  deleted on ${_date(d.deleteAfter!)}';
    return ListTile(
      leading: const Icon(Icons.image_outlined),
      title: Text('${documentTypeLabel(d.type)}${d.numberMasked != null ? '  ·  ${d.numberMasked}' : ''}'),
      subtitle: Text('${d.fileName}  ·  added ${_date(d.uploadedAt)}$deleteOn'),
      trailing: Row(mainAxisSize: MainAxisSize.min, children: [
        IconButton(tooltip: 'View', icon: const Icon(Icons.visibility_outlined), onPressed: () => _view(context, ref)),
        IconButton(tooltip: 'Delete', icon: const Icon(Icons.delete_outline), onPressed: () => _delete(context, ref)),
      ]),
    );
  }

  static String _date(DateTime d) => '${d.day.toString().padLeft(2, '0')}/${d.month.toString().padLeft(2, '0')}/${d.year}';

  Future<void> _view(BuildContext context, WidgetRef ref) async {
    try {
      final bytes = await ref.read(customerRepositoryProvider).documentFile(customerId, document.id);
      if (!context.mounted) return;
      await showDialog<void>(
        context: context,
        builder: (context) => Dialog(
          child: Column(mainAxisSize: MainAxisSize.min, children: [
            Flexible(child: InteractiveViewer(child: Image.memory(bytes, fit: BoxFit.contain))),
            TextButton(onPressed: () => Navigator.pop(context), child: const Text('Close')),
          ]),
        ),
      );
    } catch (e) {
      if (context.mounted) showMessage(context, '$e', error: true);
    }
  }

  Future<void> _delete(BuildContext context, WidgetRef ref) async {
    final ok = await showDialog<bool>(
      context: context,
      builder: (context) => AlertDialog(
        title: const Text('Delete document image?'),
        content: const Text('The image is deleted from this PC. The details already saved stay.'),
        actions: [
          TextButton(onPressed: () => Navigator.pop(context, false), child: const Text('Cancel')),
          FilledButton(onPressed: () => Navigator.pop(context, true), child: const Text('Delete')),
        ],
      ),
    );
    if (ok != true) return;
    try {
      await ref.read(customerRepositoryProvider).deleteDocument(customerId, document.id);
      ref.invalidate(customerProvider(customerId));
    } catch (e) {
      if (context.mounted) showMessage(context, '$e', error: true);
    }
  }
}
