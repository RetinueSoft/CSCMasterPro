import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../application/providers.dart';
import '../widgets/common.dart';
import '../widgets/stage_chip.dart';

/// Recent applications, to continue uploading or (next) fill the portal.
class ApplicationsScreen extends ConsumerWidget {
  const ApplicationsScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final apps = ref.watch(applicationListProvider);
    return Scaffold(
      appBar: AppBar(title: const Text('Applications')),
      body: apps.when(
        loading: () => const Center(child: CircularProgressIndicator()),
        error: (e, _) => ErrorView(message: '$e', onRetry: () => ref.invalidate(applicationListProvider)),
        data: (list) => list.isEmpty
            ? const Center(child: Text('No applications yet. Pick a service on the dashboard and press Proceed.'))
            : ListView(padding: const EdgeInsets.all(16), children: [
                Card(
                  child: Column(children: [
                    for (final a in list)
                      ListTile(
                        leading: SizedBox(width: 72, child: Text(a.serviceCode, style: const TextStyle(fontWeight: FontWeight.w600))),
                        title: Text(a.applicantName == null ? a.serviceName : '${a.serviceName}  ·  ${a.applicantName}'),
                        subtitle: Text('${a.pcName == null ? '' : '🖥 ${a.pcName}  ·  '}${a.mobile == null ? '' : '📱 ${a.mobile}  ·  '}${a.requiredUploaded} of ${a.requiredSlots} uploads  ·  '
                            'started ${a.createdAt.day.toString().padLeft(2, '0')}/${a.createdAt.month.toString().padLeft(2, '0')}/${a.createdAt.year}'),
                        trailing: Row(mainAxisSize: MainAxisSize.min, children: [
                          StageChip(stage: a.portalStage),
                          const SizedBox(width: 8),
                          const Icon(Icons.chevron_right),
                        ]),
                        onTap: () => context.push('/applications/${a.id}').then((_) => ref.invalidate(applicationListProvider)),
                      ),
                  ]),
                ),
              ]),
      ),
    );
  }
}
