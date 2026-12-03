import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../../application/providers.dart';
import '../../core_engine/models.dart';
import '../../foundation/api_client.dart';
import '../widgets/common.dart';

/// Config page (admin only): government portal logins and fee-payment accounts.
/// Passwords and account numbers are write-only: saved encrypted, never shown again.
class SettingsScreen extends ConsumerWidget {
  const SettingsScreen({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    return DefaultTabController(
      length: 3,
      child: Scaffold(
        appBar: AppBar(
          title: const Text('Config'),
          bottom: const TabBar(tabs: [
            Tab(icon: Icon(Icons.apps_outlined), text: 'Services'),
            Tab(icon: Icon(Icons.vpn_key_outlined), text: 'Portal logins'),
            Tab(icon: Icon(Icons.account_balance_outlined), text: 'Payment accounts'),
          ]),
        ),
        body: const TabBarView(children: [_ServicesTab(), _PortalAccountsTab(), _PaymentAccountsTab()]),
      ),
    );
  }
}

// ---------------- Services on/off ----------------

/// Which services the shop offers now. Only active ones show on the dashboard.
/// (Admin for now; becomes a super admin permission later.)
class _ServicesTab extends ConsumerStatefulWidget {
  const _ServicesTab();

  @override
  ConsumerState<_ServicesTab> createState() => _ServicesTabState();
}

class _ServicesTabState extends ConsumerState<_ServicesTab> {
  final _busy = <String>{};

  Future<void> _set(List<ServiceActivation> services, bool isActive) async {
    setState(() => _busy.addAll(services.map((s) => s.key)));
    try {
      for (final s in services) {
        await ref.read(settingsRepositoryProvider).setServiceActive(s.key, isActive);
      }
    } catch (e) {
      if (mounted) showMessage(context, '$e', error: true);
    } finally {
      ref.invalidate(serviceActivationsProvider);
      ref.invalidate(serviceListProvider);   // dashboard
      if (mounted) setState(() => _busy.clear());
    }
  }

  @override
  Widget build(BuildContext context) {
    final services = ref.watch(serviceActivationsProvider);
    return services.when(
      loading: () => const Center(child: CircularProgressIndicator()),
      error: (e, _) => ErrorView(message: '$e', onRetry: () => ref.invalidate(serviceActivationsProvider)),
      data: (list) {
        final active = list.where((s) => s.isActive).length;
        return Padding(
          padding: const EdgeInsets.all(16),
          child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
            Row(children: [
              Expanded(
                child: Text('Switch on the services this shop offers. Only active services show on the dashboard. '
                    '$active of ${list.length} active.'),
              ),
              const SizedBox(width: 16),
              OutlinedButton(
                onPressed: _busy.isNotEmpty || active == 0 ? null : () => _set(list.where((s) => s.isActive).toList(), false),
                child: const Text('Turn all off'),
              ),
              const SizedBox(width: 8),
              FilledButton(
                onPressed: _busy.isNotEmpty || active == list.length ? null : () => _set(list.where((s) => !s.isActive).toList(), true),
                child: const Text('Turn all on'),
              ),
            ]),
            const SizedBox(height: 16),
            Expanded(
              child: Card(
                child: ListView.separated(
                  itemCount: list.length,
                  separatorBuilder: (_, _) => const Divider(height: 1),
                  itemBuilder: (_, i) {
                    final s = list[i];
                    return ListTile(
                      leading: SizedBox(width: 72, child: Text(s.code, style: const TextStyle(fontWeight: FontWeight.w600))),
                      title: Row(children: [
                        Flexible(child: Text(s.name)),
                        const SizedBox(width: 8),
                        s.isVerified
                            ? const Chip(
                                label: Text('Checked', style: TextStyle(fontSize: 11)),
                                avatar: Icon(Icons.verified, size: 14, color: Colors.green),
                                visualDensity: VisualDensity.compact)
                            : Chip(
                                label: Text('Draft', style: TextStyle(fontSize: 11, color: Colors.orange.shade800)),
                                visualDensity: VisualDensity.compact),
                      ]),
                      subtitle: Text('${s.category}  ·  ${s.questionCount} question(s), ${s.documentCount} document(s)'),
                      trailing: Row(mainAxisSize: MainAxisSize.min, children: [
                        OutlinedButton.icon(
                          onPressed: () => context
                              .push('/settings/services/${s.key}')
                              .then((_) => ref.invalidate(serviceActivationsProvider)),
                          icon: const Icon(Icons.edit_note, size: 18),
                          label: const Text('Questions & documents'),
                        ),
                        const SizedBox(width: 12),
                        Switch(value: s.isActive, onChanged: _busy.contains(s.key) ? null : (v) => _set([s], v)),
                      ]),
                    );
                  },
                ),
              ),
            ),
          ]),
        );
      },
    );
  }
}

// ---------------- Portal logins ----------------

class _PortalAccountsTab extends ConsumerWidget {
  const _PortalAccountsTab();

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final accounts = ref.watch(portalAccountsProvider);
    final portals = ref.watch(portalCatalogProvider).value ?? [];
    String portalName(String key) => portals.where((p) => p.key == key).firstOrNull?.name ?? key;

    return _TabBody(
      intro: 'The user ID and password the robot uses to log in to each government site. '
          'Passwords are stored encrypted on this PC and are never shown again; each use is logged. '
          'CAPTCHA and OTP are always typed by the operator.',
      addLabel: 'Add portal login',
      onAdd: () => _editPortal(context, ref, null),
      child: accounts.when(
        loading: () => const Center(child: CircularProgressIndicator()),
        error: (e, _) => ErrorView(message: '$e', onRetry: () => ref.invalidate(portalAccountsProvider)),
        data: (list) => list.isEmpty
            ? const _Empty('No portal logins yet.')
            : Card(
                child: Column(children: [
                  for (final a in list)
                    ListTile(
                      leading: Icon(Icons.public, color: a.isActive ? null : Colors.grey),
                      title: Text('${a.label}${a.isActive ? '' : '  (inactive)'}'),
                      subtitle: Text('${portalName(a.portalKey)}  ·  User ID: ${a.userName}  ·  '
                          '${a.hasPassword ? 'Password saved' : 'No password'}\n${a.loginUrl}'),
                      isThreeLine: true,
                      trailing: _RowActions(
                        onEdit: () => _editPortal(context, ref, a),
                        onDelete: () => _confirmDelete(context, 'Delete the login "${a.label}"?', () async {
                          await ref.read(settingsRepositoryProvider).deletePortalAccount(a.id);
                          ref.invalidate(portalAccountsProvider);
                        }),
                      ),
                    ),
                ]),
              ),
      ),
    );
  }

  Future<void> _editPortal(BuildContext context, WidgetRef ref, PortalAccount? existing) async {
    final portals = await ref.read(portalCatalogProvider.future);
    if (!context.mounted) return;
    final saved = await showDialog<bool>(
      context: context,
      builder: (_) => _PortalAccountDialog(existing: existing, portals: portals),
    );
    if (saved == true) ref.invalidate(portalAccountsProvider);
  }
}

class _PortalAccountDialog extends ConsumerStatefulWidget {
  const _PortalAccountDialog({required this.existing, required this.portals});
  final PortalAccount? existing;
  final List<PortalInfo> portals;

  @override
  ConsumerState<_PortalAccountDialog> createState() => _PortalAccountDialogState();
}

class _PortalAccountDialogState extends ConsumerState<_PortalAccountDialog> {
  late String _portalKey = widget.existing?.portalKey ?? widget.portals.first.key;
  late final _label = TextEditingController(text: widget.existing?.label ?? widget.portals.first.name);
  late final _url = TextEditingController(text: widget.existing?.loginUrl ?? widget.portals.first.defaultLoginUrl);
  late final _user = TextEditingController(text: widget.existing?.userName);
  final _password = TextEditingController();
  late final _notes = TextEditingController(text: widget.existing?.notes);
  late bool _active = widget.existing?.isActive ?? true;
  bool _showPassword = false;
  bool _saving = false;
  Map<String, String> _errors = {};

  Future<void> _save() async {
    setState(() {
      _saving = true;
      _errors = {};
    });
    try {
      await ref.read(settingsRepositoryProvider).savePortalAccount(widget.existing?.id, {
        'portalKey': _portalKey,
        'label': _label.text,
        'loginUrl': _url.text.trim(),
        'userName': _user.text,
        'password': _password.text,
        'notes': _notes.text,
        'isActive': _active,
      });
      if (mounted) Navigator.pop(context, true);
    } on ApiException catch (e) {
      setState(() => _errors = e.fieldErrors.isEmpty ? {'_': e.message} : e.fieldErrors);
    } finally {
      if (mounted) setState(() => _saving = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final editing = widget.existing != null;
    return AlertDialog(
      title: Text(editing ? 'Edit portal login' : 'Add portal login'),
      content: SizedBox(
        width: 460,
        child: SingleChildScrollView(
          child: Column(mainAxisSize: MainAxisSize.min, children: [
            DropdownButtonFormField<String>(
              initialValue: _portalKey,
              decoration: InputDecoration(labelText: 'Portal', errorText: _errors['portalKey']),
              items: [for (final p in widget.portals) DropdownMenuItem(value: p.key, child: Text(p.name))],
              onChanged: (key) => setState(() {
                final p = widget.portals.firstWhere((x) => x.key == key);
                // Fill the defaults only while the operator has not typed their own.
                if (_url.text.isEmpty || widget.portals.any((x) => x.defaultLoginUrl == _url.text)) _url.text = p.defaultLoginUrl;
                if (_label.text.isEmpty || widget.portals.any((x) => x.name == _label.text)) _label.text = p.name;
                _portalKey = p.key;
              }),
            ),
            const SizedBox(height: 12),
            TextField(controller: _label, decoration: InputDecoration(labelText: 'Name for this login', errorText: _errors['label'])),
            const SizedBox(height: 12),
            TextField(
              controller: _url,
              decoration: InputDecoration(labelText: 'Login page address (https://…)', errorText: _errors['loginUrl']),
            ),
            const SizedBox(height: 12),
            TextField(controller: _user, decoration: InputDecoration(labelText: 'User ID', errorText: _errors['userName'])),
            const SizedBox(height: 12),
            TextField(
              controller: _password,
              obscureText: !_showPassword,
              decoration: InputDecoration(
                labelText: 'Password',
                errorText: _errors['password'],
                helperText: editing && widget.existing!.hasPassword
                    ? 'A password is saved. Leave empty to keep it; type to replace it.'
                    : 'Stored encrypted on this PC.',
                suffixIcon: IconButton(
                  tooltip: _showPassword ? 'Hide' : 'Show what I typed',
                  icon: Icon(_showPassword ? Icons.visibility_off : Icons.visibility),
                  onPressed: () => setState(() => _showPassword = !_showPassword),
                ),
              ),
            ),
            const SizedBox(height: 12),
            TextField(controller: _notes, decoration: const InputDecoration(labelText: 'Notes (optional)'), maxLines: 2),
            SwitchListTile(
              contentPadding: EdgeInsets.zero,
              title: const Text('Active'),
              value: _active,
              onChanged: (v) => setState(() => _active = v),
            ),
            if (_errors['_'] != null) Text(_errors['_']!, style: TextStyle(color: Theme.of(context).colorScheme.error)),
          ]),
        ),
      ),
      actions: [
        TextButton(onPressed: () => Navigator.pop(context, false), child: const Text('Cancel')),
        FilledButton(onPressed: _saving ? null : _save, child: Text(_saving ? 'Saving…' : 'Save')),
      ],
    );
  }
}

// ---------------- Payment accounts ----------------

class _PaymentAccountsTab extends ConsumerWidget {
  const _PaymentAccountsTab();

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    final accounts = ref.watch(paymentAccountsProvider);
    return _TabBody(
      intro: 'Accounts used to pay government fees. The account number and net banking login user ID are stored '
          'encrypted and shown masked. Card numbers, CVV, bank login passwords and OTPs are not stored: '
          'the operator types the password and OTP on the bank\'s page.',
      addLabel: 'Add payment account',
      onAdd: () => _editPayment(context, ref, null),
      child: accounts.when(
        loading: () => const Center(child: CircularProgressIndicator()),
        error: (e, _) => ErrorView(message: '$e', onRetry: () => ref.invalidate(paymentAccountsProvider)),
        data: (list) => list.isEmpty
            ? const _Empty('No payment accounts yet.')
            : Card(
                child: Column(children: [
                  for (final a in list)
                    ListTile(
                      leading: Icon(
                        a.method == 'Upi' ? Icons.qr_code_2 : a.method == 'PortalWallet' ? Icons.account_balance_wallet_outlined : Icons.account_balance_outlined,
                        color: a.isActive ? null : Colors.grey,
                      ),
                      title: Text('${a.label}${a.isDefault ? '  ·  Default' : ''}${a.isActive ? '' : '  (inactive)'}'),
                      subtitle: Text([
                        paymentMethods[a.method] ?? a.method,
                        if (a.bankName != null) a.bankName!,
                        if (a.accountNumberMasked != null) 'A/c ${a.accountNumberMasked}',
                        if (a.ifsc != null) 'IFSC ${a.ifsc}',
                        if (a.netBankingUserIdMasked != null) 'Login: ${a.netBankingUserIdMasked}',
                        if (a.upiId != null) a.upiId!,
                        if (a.walletPortalKey != null) 'Wallet: ${a.walletPortalKey}',
                      ].join('  ·  ')),
                      trailing: _RowActions(
                        onEdit: () => _editPayment(context, ref, a),
                        onDelete: () => _confirmDelete(context, 'Delete the payment account "${a.label}"?', () async {
                          await ref.read(settingsRepositoryProvider).deletePaymentAccount(a.id);
                          ref.invalidate(paymentAccountsProvider);
                        }),
                      ),
                    ),
                ]),
              ),
      ),
    );
  }

  Future<void> _editPayment(BuildContext context, WidgetRef ref, PaymentAccount? existing) async {
    final portals = await ref.read(portalCatalogProvider.future);
    if (!context.mounted) return;
    final saved = await showDialog<bool>(
      context: context,
      builder: (_) => _PaymentAccountDialog(existing: existing, portals: portals),
    );
    if (saved == true) ref.invalidate(paymentAccountsProvider);
  }
}

class _PaymentAccountDialog extends ConsumerStatefulWidget {
  const _PaymentAccountDialog({required this.existing, required this.portals});
  final PaymentAccount? existing;
  final List<PortalInfo> portals;

  @override
  ConsumerState<_PaymentAccountDialog> createState() => _PaymentAccountDialogState();
}

class _PaymentAccountDialogState extends ConsumerState<_PaymentAccountDialog> {
  late String _method = widget.existing?.method ?? 'NetBanking';
  late final _label = TextEditingController(text: widget.existing?.label);
  late final _bank = TextEditingController(text: widget.existing?.bankName);
  late final _holder = TextEditingController(text: widget.existing?.accountHolder);
  final _accountNumber = TextEditingController();
  late final _ifsc = TextEditingController(text: widget.existing?.ifsc);
  final _netBankingUserId = TextEditingController();
  late final _upi = TextEditingController(text: widget.existing?.upiId);
  late String? _walletPortal = widget.existing?.walletPortalKey;
  late final _notes = TextEditingController(text: widget.existing?.notes);
  late bool _default = widget.existing?.isDefault ?? false;
  late bool _active = widget.existing?.isActive ?? true;
  bool _saving = false;
  Map<String, String> _errors = {};

  Future<void> _save() async {
    setState(() {
      _saving = true;
      _errors = {};
    });
    try {
      await ref.read(settingsRepositoryProvider).savePaymentAccount(widget.existing?.id, {
        'label': _label.text,
        'method': _method,
        'bankName': _bank.text,
        'accountHolder': _holder.text,
        'accountNumber': _accountNumber.text,
        'ifsc': _ifsc.text,
        'netBankingUserId': _netBankingUserId.text,
        'upiId': _upi.text,
        'walletPortalKey': _method == 'PortalWallet' ? _walletPortal : null,
        'isDefault': _default,
        'isActive': _active,
        'notes': _notes.text,
      });
      if (mounted) Navigator.pop(context, true);
    } on ApiException catch (e) {
      setState(() => _errors = e.fieldErrors.isEmpty ? {'_': e.message} : e.fieldErrors);
    } finally {
      if (mounted) setState(() => _saving = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final bank = _method == 'NetBanking';
    final masked = widget.existing?.accountNumberMasked;
    return AlertDialog(
      title: Text(widget.existing == null ? 'Add payment account' : 'Edit payment account'),
      content: SizedBox(
        width: 460,
        child: SingleChildScrollView(
          child: Column(mainAxisSize: MainAxisSize.min, children: [
            TextField(controller: _label, decoration: InputDecoration(labelText: 'Name (e.g. SBI current a/c)', errorText: _errors['label'])),
            const SizedBox(height: 12),
            DropdownButtonFormField<String>(
              initialValue: _method,
              decoration: const InputDecoration(labelText: 'How fees are paid'),
              items: [for (final e in paymentMethods.entries) DropdownMenuItem(value: e.key, child: Text(e.value))],
              onChanged: (v) => setState(() => _method = v!),
            ),
            if (bank || _method == 'Upi') ...[
              const SizedBox(height: 12),
              TextField(controller: _bank, decoration: const InputDecoration(labelText: 'Bank name')),
              const SizedBox(height: 12),
              TextField(controller: _holder, decoration: const InputDecoration(labelText: 'Account holder name')),
            ],
            if (bank) ...[
              const SizedBox(height: 12),
              TextField(
                controller: _accountNumber,
                keyboardType: TextInputType.number,
                obscureText: true,
                decoration: InputDecoration(
                  labelText: 'Account number',
                  errorText: _errors['accountNumber'],
                  helperText: masked != null ? 'Saved: $masked. Leave empty to keep it.' : 'Stored encrypted; shown masked.',
                ),
              ),
              const SizedBox(height: 12),
              TextField(
                controller: _ifsc,
                textCapitalization: TextCapitalization.characters,
                decoration: InputDecoration(labelText: 'IFSC', errorText: _errors['ifsc']),
              ),
              const SizedBox(height: 12),
              TextField(
                controller: _netBankingUserId,
                decoration: InputDecoration(
                  labelText: 'Net banking login user ID',
                  errorText: _errors['netBankingUserId'],
                  helperText: widget.existing?.netBankingUserIdMasked != null
                      ? 'Saved: ${widget.existing!.netBankingUserIdMasked}. Leave empty to keep it.'
                      : 'Stored encrypted. The robot types it on the bank login page; '
                          'the operator types the password and OTP.',
                  helperMaxLines: 2,
                ),
              ),
            ],
            if (_method == 'Upi') ...[
              const SizedBox(height: 12),
              TextField(controller: _upi, decoration: InputDecoration(labelText: 'UPI ID (name@bank)', errorText: _errors['upiId'])),
            ],
            if (_method == 'PortalWallet') ...[
              const SizedBox(height: 12),
              DropdownButtonFormField<String>(
                initialValue: _walletPortal,
                decoration: InputDecoration(labelText: 'Wallet on portal', errorText: _errors['walletPortalKey']),
                items: [for (final p in widget.portals) DropdownMenuItem(value: p.key, child: Text(p.name))],
                onChanged: (v) => setState(() => _walletPortal = v),
              ),
            ],
            const SizedBox(height: 12),
            TextField(controller: _notes, decoration: const InputDecoration(labelText: 'Notes (optional)'), maxLines: 2),
            SwitchListTile(
              contentPadding: EdgeInsets.zero,
              title: const Text('Default for fee payment'),
              value: _default,
              onChanged: (v) => setState(() => _default = v),
            ),
            SwitchListTile(
              contentPadding: EdgeInsets.zero,
              title: const Text('Active'),
              value: _active,
              onChanged: (v) => setState(() => _active = v),
            ),
            if (_errors['_'] != null) Text(_errors['_']!, style: TextStyle(color: Theme.of(context).colorScheme.error)),
          ]),
        ),
      ),
      actions: [
        TextButton(onPressed: () => Navigator.pop(context, false), child: const Text('Cancel')),
        FilledButton(onPressed: _saving ? null : _save, child: Text(_saving ? 'Saving…' : 'Save')),
      ],
    );
  }
}

// ---------------- shared ----------------

class _TabBody extends StatelessWidget {
  const _TabBody({required this.intro, required this.addLabel, required this.onAdd, required this.child});
  final String intro;
  final String addLabel;
  final VoidCallback onAdd;
  final Widget child;

  @override
  Widget build(BuildContext context) => Padding(
        padding: const EdgeInsets.all(16),
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Row(children: [
            Expanded(child: Text(intro)),
            const SizedBox(width: 16),
            FilledButton.icon(onPressed: onAdd, icon: const Icon(Icons.add), label: Text(addLabel)),
          ]),
          const SizedBox(height: 16),
          Expanded(child: SingleChildScrollView(child: child)),
        ]),
      );
}

class _Empty extends StatelessWidget {
  const _Empty(this.text);
  final String text;
  @override
  Widget build(BuildContext context) => Padding(padding: const EdgeInsets.all(24), child: Center(child: Text(text)));
}

class _RowActions extends StatelessWidget {
  const _RowActions({required this.onEdit, required this.onDelete});
  final VoidCallback onEdit;
  final VoidCallback onDelete;
  @override
  Widget build(BuildContext context) => Row(mainAxisSize: MainAxisSize.min, children: [
        IconButton(tooltip: 'Edit', icon: const Icon(Icons.edit_outlined), onPressed: onEdit),
        IconButton(tooltip: 'Delete', icon: const Icon(Icons.delete_outline), onPressed: onDelete),
      ]);
}

Future<void> _confirmDelete(BuildContext context, String question, Future<void> Function() delete) async {
  final ok = await showDialog<bool>(
    context: context,
    builder: (context) => AlertDialog(
      title: Text(question),
      actions: [
        TextButton(onPressed: () => Navigator.pop(context, false), child: const Text('Cancel')),
        FilledButton(onPressed: () => Navigator.pop(context, true), child: const Text('Delete')),
      ],
    ),
  );
  if (ok != true) return;
  try {
    await delete();
  } catch (e) {
    if (context.mounted) showMessage(context, '$e', error: true);
  }
}
