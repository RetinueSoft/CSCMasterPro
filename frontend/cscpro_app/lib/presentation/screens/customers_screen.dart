import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../application/providers.dart';
import '../widgets/common.dart';

class CustomersScreen extends ConsumerStatefulWidget {
  const CustomersScreen({super.key});

  @override
  ConsumerState<CustomersScreen> createState() => _CustomersScreenState();
}

class _CustomersScreenState extends ConsumerState<CustomersScreen> {
  Timer? _debounce;

  @override
  void dispose() {
    _debounce?.cancel();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final customers = ref.watch(customerListProvider);
    return Scaffold(
      appBar: AppBar(
        title: const Text('Customers'),

      ),
      floatingActionButton: FloatingActionButton.extended(
        onPressed: () => context.push('/customers/new').then((_) => ref.invalidate(customerListProvider)),
        icon: const Icon(Icons.document_scanner_outlined),
        label: const Text('New customer from documents'),
      ),
      body: Padding(
        padding: const EdgeInsets.all(16),
        child: Column(
          children: [
            TextField(
              decoration: const InputDecoration(
                prefixIcon: Icon(Icons.search),
                hintText: 'Search by name, mobile or last 4 digits of Aadhaar',
              ),
              onChanged: (v) {
                _debounce?.cancel();
                _debounce = Timer(const Duration(milliseconds: 300),
                    () => ref.read(customerSearchProvider.notifier).set(v.trim()));
              },
            ),
            const SizedBox(height: 12),
            Expanded(
              child: customers.when(
                loading: () => const Center(child: CircularProgressIndicator()),
                error: (e, _) => ErrorView(message: '$e', onRetry: () => ref.invalidate(customerListProvider)),
                data: (list) => list.isEmpty
                    ? const Center(child: Text('No customers yet. Scan an Aadhaar card to add the first one.'))
                    : Card(
                        child: ListView.separated(
                          itemCount: list.length,
                          separatorBuilder: (_, _) => const Divider(height: 1),
                          itemBuilder: (_, i) {
                            final c = list[i];
                            return ListTile(
                              leading: CircleAvatar(child: Text(c.displayName.isEmpty ? '?' : c.displayName[0])),
                              title: Text(c.displayName),
                              subtitle: Text([
                                if (c.mobile != null) c.mobile!,
                                if (c.dateOfBirth != null) 'DOB ${formatDate(c.dateOfBirth!)}',
                                if (c.aadhaarMasked != null) c.aadhaarMasked!,
                              ].join('  ·  ')),
                              trailing: const Icon(Icons.chevron_right),
                              onTap: () => context.push('/customers/${c.id}').then((_) => ref.invalidate(customerListProvider)),
                            );
                          },
                        ),
                      ),
              ),
            ),
          ],
        ),
      ),
    );
  }
}
