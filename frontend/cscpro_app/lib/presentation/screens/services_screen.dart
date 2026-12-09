import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../application/providers.dart';
import '../../core_engine/models.dart';
import '../widgets/common.dart';

/// Home page: every service the shop offers, in the shop's priority order, each with
/// Proceed. Customers and Config are buttons in the top bar.
class ServicesScreen extends ConsumerStatefulWidget {
  const ServicesScreen({super.key});

  @override
  ConsumerState<ServicesScreen> createState() => _ServicesScreenState();
}

class _ServicesScreenState extends ConsumerState<ServicesScreen> {
  String _search = '';
  String? _category;

  @override
  Widget build(BuildContext context) {
    final services = ref.watch(serviceListProvider);
    final session = ref.watch(sessionProvider);
    return Scaffold(
      appBar: AppBar(
        title: const Text('Services'),
        actions: [
          TextButton.icon(
            onPressed: () => context.push('/applications'),
            icon: const Icon(Icons.assignment_outlined),
            label: const Text('Applications'),
          ),
          TextButton.icon(
            onPressed: () => context.push('/customers'),
            icon: const Icon(Icons.people_outline),
            label: const Text('Customers'),
          ),
          if (session.isAdmin)
            IconButton(
              tooltip: 'Config: portal logins and payment accounts',
              icon: const Icon(Icons.settings_outlined),
              onPressed: () => context.push('/settings').then((_) => ref.invalidate(serviceListProvider)),
            ),
          const SizedBox(width: 8),
          Center(child: Text(session.userName ?? '')),
          IconButton(
            tooltip: 'Log out',
            icon: const Icon(Icons.logout),
            onPressed: () => ref.read(sessionProvider.notifier).logout(),
          ),
        ],
      ),
      body: services.when(
        loading: () => const Center(child: CircularProgressIndicator()),
        error: (e, _) => ErrorView(message: '$e', onRetry: () => ref.invalidate(serviceListProvider)),
        data: (all) {
          if (all.isEmpty) {
            return Center(
              child: Column(mainAxisSize: MainAxisSize.min, children: [
                const Icon(Icons.apps_outlined, size: 48),
                const SizedBox(height: 12),
                const Text('No services are active yet.'),
                const SizedBox(height: 4),
                Text(session.isAdmin
                    ? 'Turn them on in Config > Services.'
                    : 'Ask the admin to turn on the services this shop offers.'),
                if (session.isAdmin) ...[
                  const SizedBox(height: 12),
                  FilledButton.icon(
                    onPressed: () => context.push('/settings').then((_) => ref.invalidate(serviceListProvider)),
                    icon: const Icon(Icons.settings_outlined),
                    label: const Text('Open Config'),
                  ),
                ],
              ]),
            );
          }
          final categories = {for (final s in all) s.category}.toList();
          final q = _search.toLowerCase();
          final shown = [
            for (final s in all)
              if ((_category == null || s.category == _category) &&
                  (q.isEmpty || s.name.toLowerCase().contains(q) || s.code.toLowerCase().contains(q)))
                s,
          ];
          return Padding(
            padding: const EdgeInsets.all(16),
            child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
              TextField(
                decoration: const InputDecoration(
                  prefixIcon: Icon(Icons.search),
                  hintText: 'Search service by name or code (e.g. income, REV-103)',
                ),
                onChanged: (v) => setState(() => _search = v.trim()),
              ),
              const SizedBox(height: 12),
              Wrap(spacing: 8, children: [
                ChoiceChip(label: Text('All (${all.length})'), selected: _category == null, onSelected: (_) => setState(() => _category = null)),
                for (final c in categories)
                  ChoiceChip(
                    label: Text('$c (${all.where((s) => s.category == c).length})'),
                    selected: _category == c,
                    onSelected: (_) => setState(() => _category = c),
                  ),
              ]),
              const SizedBox(height: 16),
              Expanded(
                child: shown.isEmpty
                    ? const Center(child: Text('No service matches.'))
                    : GridView.builder(
                        gridDelegate: const SliverGridDelegateWithMaxCrossAxisExtent(
                          maxCrossAxisExtent: 380,
                          mainAxisExtent: 190,
                          crossAxisSpacing: 12,
                          mainAxisSpacing: 12,
                        ),
                        itemCount: shown.length,
                        itemBuilder: (_, i) => _ServiceCard(service: shown[i]),
                      ),
              ),
            ]),
          );
        },
      ),
    );
  }
}

class _ServiceCard extends StatelessWidget {
  const _ServiceCard({required this.service});
  final ServiceSummary service;

  @override
  Widget build(BuildContext context) {
    final s = service;
    final theme = Theme.of(context);
    return Card(
      clipBehavior: Clip.antiAlias,
      child: InkWell(
        onTap: () => context.push('/services/${s.key}'),
        child: Padding(
          padding: const EdgeInsets.all(14),
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Row(children: [
              Container(
                padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 2),
                decoration: BoxDecoration(
                  color: theme.colorScheme.primary.withValues(alpha: 0.1),
                  borderRadius: BorderRadius.circular(6),
                ),
                child: Text(s.code, style: TextStyle(fontSize: 12, fontWeight: FontWeight.w600, color: theme.colorScheme.primary)),
              ),
              const SizedBox(width: 8),
              Expanded(child: Text(s.category, style: theme.textTheme.bodySmall, overflow: TextOverflow.ellipsis)),
              Text(chargeText(s), style: theme.textTheme.bodySmall),
            ]),
            const SizedBox(height: 8),
            Text(s.name, style: theme.textTheme.titleMedium, maxLines: 2, overflow: TextOverflow.ellipsis),
            const SizedBox(height: 4),
            Expanded(
              child: Text(s.description, style: theme.textTheme.bodySmall, maxLines: 2, overflow: TextOverflow.ellipsis),
            ),
            Row(children: [
              Expanded(
                child: Text(
                  s.key == 'PRT'
                      ? 'Cards, photos, documents'
                      : '${s.alwaysNeededDocuments} documents${s.questionCount > 0 ? ' + ${s.questionCount} question(s)' : ''}',
                  style: theme.textTheme.bodySmall,
                ),
              ),
              FilledButton(onPressed: () => context.push('/services/${s.key}'), child: const Text('Proceed')),
            ]),
          ]),
        ),
      ),
    );
  }
}

/// "₹60" service charge, plus department fee when there is one.
String chargeText(ServiceSummary s) {
  String rupees(double v) => '₹${v == v.roundToDouble() ? v.toInt() : v}';
  final parts = [
    if (s.serviceCharge != null) rupees(s.serviceCharge!),
    if ((s.departmentCharge ?? 0) > 0) '+ fee ${rupees(s.departmentCharge!)}',
  ];
  return parts.join(' ');
}
