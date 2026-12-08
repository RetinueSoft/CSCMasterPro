import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../application/providers.dart';
import '../../core_engine/models.dart';
import '../../foundation/api_client.dart';
import '../../infrastructure/repositories.dart';
import '../widgets/search_select.dart';
import '../widgets/tamil_text_field.dart';

/// e-Sevai's CAN registration form, checked in the app first. The values come from the
/// application (uploads and Check & correct), the lists are e-Sevai's own choices. Then:
/// Fill e-Sevai and send OTP > type the OTP > "Confirm OTP and Register" (the operator's
/// go-ahead: the robot confirms the OTP and presses Register).
///
/// With [serviceForm] the same dialog shows the service's application form (e.g. REV-101):
/// details e-Sevai already has are shown read-only; Fill e-Sevai > "Submit on e-Sevai"
/// (the operator's go-ahead for e-Sevai's Submit).
class CanRegistrationDialog extends ConsumerStatefulWidget {
  const CanRegistrationDialog(
      {super.key, required this.applicationId, required this.form, this.serviceForm = false, this.title});
  final String applicationId;
  final PortalForm form;
  final bool serviceForm;
  final String? title;

  @override
  ConsumerState<CanRegistrationDialog> createState() => _CanRegistrationDialogState();
}

class _CanRegistrationDialogState extends ConsumerState<CanRegistrationDialog> {
  late final List<PortalFormField> _fields = widget.form.fields;
  late final Map<String, List<FormOption>> _options = {
    for (final f in widget.form.fields) if (f.options != null) f.name: f.options!,
  };
  late final Map<String, String> _values = {
    for (final f in widget.form.fields) if (f.value != null) f.name: f.value!,
  };
  late final Map<String, TextEditingController> _text = {
    for (final f in widget.form.fields)
      if (f.kind == 'text' || f.kind == 'digits') f.name: TextEditingController(text: f.value ?? ''),
  };
  /// Family members (income certificate): fields named m1_..., m2_...; only the members in use are shown.
  late final Set<int> _active = {
    for (final f in widget.form.fields)
      if (_memberOf(f) case final n? when (f.value ?? '').isNotEmpty && f.value != 'false') n,
    if (!widget.form.fields.any((f) => _memberOf(f) != null && (f.value ?? '').isNotEmpty)) 1,
  };
  final _otp = TextEditingController();
  late String _stage = widget.form.stage;
  late String _message = widget.form.message;
  String? _canNumber;
  bool _busy = false;
  String? _busyField;

  @override
  void dispose() {
    for (final c in _text.values) {
      c.dispose();
    }
    _otp.dispose();
    super.dispose();
  }

  static int? _memberOf(PortalFormField f) {
    final m = RegExp(r'^m(\d+)_').firstMatch(f.name);
    return m == null ? null : int.parse(m.group(1)!);
  }

  List<int> get _slots => ({for (final f in _fields) if (_memberOf(f) != null) _memberOf(f)!}.toList()..sort());

  /// Takes a member out: its boxes are emptied and it is not sent to e-Sevai.
  void _removeMember(int n) => setState(() {
        for (final f in _fields.where((f) => _memberOf(f) == n)) {
          _text[f.name]?.clear();
          _values.remove(f.name);
        }
        _active.remove(n);
      });

  void _addMember() => setState(() {
        final next = _slots.where((n) => !_active.contains(n)).firstOrNull;
        if (next != null) _active.add(next);
      });

  Widget _memberCard(int n, double width) {
    final fields = _fields.where((f) => _memberOf(f) == n).toList();
    // Usable while the robot only picks a list on e-Sevai (so the cursor stays in the box just
    // picked and Tab goes on); not while the whole form is being filled.
    final editable = _stage == 'edit' && (!_busy || _busyField != null);
    return Card(
      margin: const EdgeInsets.only(top: 12),
      child: Padding(
        padding: const EdgeInsets.all(12),
        child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
          Row(children: [
            Expanded(child: Text('Family member $n', style: Theme.of(context).textTheme.titleSmall)),
            TextButton.icon(
              onPressed: editable ? () => _removeMember(n) : null,
              icon: const Icon(Icons.delete_outline, size: 18),
              label: const Text('Remove'),
            ),
          ]),
          Wrap(spacing: 16, runSpacing: 12, children: [
            for (final f in fields)
              if (_shown(f)) SizedBox(width: f.kind == 'check' ? width * 2 : width, child: _field(f)),
          ]),
        ]),
      ),
    );
  }

  ApplicationRepository get _repo => ref.read(applicationRepositoryProvider);

  Future<void> _run(Future<void> Function() action) async {
    setState(() => _busy = true);
    try {
      await action();
    } on ApiException catch (e) {
      if (mounted) setState(() => _message = e.message);
    } catch (e) {
      if (mounted) setState(() => _message = '$e');
    } finally {
      if (mounted) setState(() => (_busy = false, _busyField = null));
    }
  }

  /// A list changed: pick it on e-Sevai and take the lists after it as e-Sevai has them now.
  Future<void> _choose(PortalFormField f, String value) async {
    // A family member's list shares e-Sevai's boxes with the other members: just keep the choice here.
    if (_memberOf(f) != null) {
      setState(() => _values[f.name] = value);
      return;
    }
    setState(() => (_values[f.name] = value, _busyField = f.name));
    await _run(() async {
      final lists = widget.serviceForm
          ? await _repo.chooseServiceFormOption(widget.applicationId, f.name, value)
          : await _repo.chooseCanOption(widget.applicationId, f.name, value);
      if (!mounted) return;
      setState(() {
        for (final l in lists) {
          _options[l.name] = l.options ?? [];
          final kept = _values[l.name];
          if (kept != null && !(l.options ?? []).any((o) => o.value == kept)) _values.remove(l.name);
          // e-Sevai now holds every list as picked (and copied: the father's community and
          // caste go to the mother's and the requested ones), so take its values.
          if (l.value != null && l.value!.isNotEmpty && l.name != f.name) _values[l.name] = l.value!;
        }
      });
    });
  }

  Map<String, String> _collect() => {
        for (final f in _fields)
          f.name: _text[f.name]?.text.trim() ?? _values[f.name] ?? '',
      };

  List<String> get _missing => [
        for (final f in _fields)
          if (f.required && !f.readOnly && _shown(f) && (_collect()[f.name] ?? '').isEmpty) f.label,
      ];

  /// A field the portal shows only for a certain choice of another field.
  bool _shown(PortalFormField f) {
    if (_memberOf(f) case final n? when !_active.contains(n)) return false;
    final rule = f.shownWhen;
    if (rule == null || !rule.contains('=')) return true;
    final field = rule.substring(0, rule.indexOf('='));
    final text = rule.substring(rule.indexOf('=') + 1).toLowerCase();
    final picked = _values[field];
    final option = (_options[field] ?? []).where((o) => o.value == picked).firstOrNull;
    return option != null && option.text.toLowerCase().startsWith(text);
  }

  /// CAN: fill and send the OTP. Service form: "Fill and Submit on e-Sevai" — the operator has
  /// checked the details, so the robot fills the form and presses e-Sevai's Submit.
  Future<void> _fill() => _run(() async {
        final r = widget.serviceForm
            ? await _repo.fillServiceForm(widget.applicationId, _collect())
            : await _repo.fillCanRegistration(widget.applicationId, _collect());
        if (!mounted) return;
        setState(() => (_stage = r.stage, _message = r.message));
        if (!widget.serviceForm || r.stage != 'submit') return;   // could not fill: stay on the details
        setState(() => _message = 'Filled. Submitting on e-Sevai…');
        await _afterSubmit(await _repo.submitServiceForm(widget.applicationId));
      });

  /// The operator typed the OTP and pressed "Confirm OTP and Register": that is the
  /// go-ahead for e-Sevai's Register, so the robot confirms the OTP and registers.
  Future<void> _confirmOtp() => _run(() async {
        final r = await _repo.confirmCanOtp(widget.applicationId, _otp.text.trim());
        if (!mounted) return;
        setState(() => (_stage = r.stage, _message = r.message));
        if (r.stage != 'register') {
          _otp.clear();   // wrong OTP: stay on the OTP step, for the right one
          return;
        }
        setState(() => _message = 'OTP confirmed. Registering the CAN on e-Sevai…');
        final reg = await _repo.submitCanRegistration(widget.applicationId);
        if (reg.stage == 'otp') _otp.clear();   // e-Sevai did not take the OTP after all
        await _afterRegister(reg);
      });

  /// Wrong or expired OTP: a new one from e-Sevai (the operator pressed Send OTP again).
  Future<void> _resendOtp() => _run(() async {
        final r = await _repo.resendCanOtp(widget.applicationId);
        if (!mounted) return;
        _otp.clear();
        setState(() => (_stage = r.stage, _message = r.message));
      });

  Future<void> _register() => _run(() async => widget.serviceForm
      ? _afterSubmit(await _repo.submitServiceForm(widget.applicationId))
      : _afterRegister(await _repo.submitCanRegistration(widget.applicationId)));

  /// Service form submitted on e-Sevai: say so and close (next: documents and payment).
  Future<void> _afterSubmit(PortalForm r) async {
    if (!mounted) return;
    setState(() => (_stage = r.stage, _message = r.message));
    if (r.stage != 'done') return;
    await showDialog<void>(
      context: context,
      builder: (c) => AlertDialog(
        icon: const Icon(Icons.verified, color: Colors.green, size: 40),
        title: const Text('Submitted on e-Sevai'),
        content: Text('${r.message}\n\nNext on e-Sevai: upload the documents, then payment.'),
        actions: [FilledButton(onPressed: () => Navigator.pop(c), child: const Text('OK'))],
      ),
    );
    if (mounted) Navigator.pop(context, 'submitted');
  }

  /// Registered: say so, close this form and go on (search the CAN and use it).
  /// "Already registered": show e-Sevai's message and offer that CAN. Other errors stay here.
  Future<void> _afterRegister(PortalForm r) async {
    if (!mounted) return;
    setState(() => (_stage = r.stage, _message = r.message, _canNumber = r.canNumber));
    if (r.stage != 'done') return;
    await showDialog<void>(
      context: context,
      builder: (c) => AlertDialog(
        icon: const Icon(Icons.verified, color: Colors.green, size: 40),
        title: const Text('CAN registered'),
        content: Text(r.canNumber == null
            ? 'The CAN was registered on e-Sevai. Next: search the CAN and use it.'
            : 'CAN ${r.canNumber} was registered on e-Sevai. Next: it is searched and used for this application.'),
        actions: [FilledButton(onPressed: () => Navigator.pop(c), child: const Text('OK'))],
      ),
    );
    if (mounted) Navigator.pop(context, r.canNumber ?? '');
  }

  Future<void> _pickDate(PortalFormField f) async {
    final current = DateTime.tryParse(_values[f.name] ?? '') ?? DateTime(1990);
    final picked = await showDatePicker(
      context: context,
      initialDate: current,
      firstDate: DateTime(1900),
      lastDate: DateTime.now(),
    );
    if (picked != null) {
      setState(() => _values[f.name] =
          '${picked.year.toString().padLeft(4, '0')}-${picked.month.toString().padLeft(2, '0')}-${picked.day.toString().padLeft(2, '0')}');
    }
  }

  Widget _field(PortalFormField f) {
    if (f.readOnly) {
      return TextFormField(
        initialValue: f.value ?? '',
        enabled: false,
        decoration: InputDecoration(labelText: f.label, isDense: true, helperText: _stage == 'review' ? null : 'From the CAN on e-Sevai'),
      );
    }
    // Usable while the robot only picks a list on e-Sevai (so the cursor stays in the box just
    // picked and Tab goes on); not while the whole form is being filled.
    final editable = _stage == 'edit' && (!_busy || _busyField != null);
    final empty = f.required && (_collect()[f.name] ?? '').isEmpty;
    final decoration = InputDecoration(
      labelText: f.required ? '${f.label} *' : f.label,
      errorText: empty ? 'Needed' : null,
      isDense: true,
    );
    switch (f.kind) {
      case 'select':
        final options = _options[f.name] ?? [];
        final value = options.any((o) => o.value == _values[f.name]) ? _values[f.name] : null;
        return SearchSelect<String>(
          items: [for (final o in options) SelectItem(o.value, o.text)],
          value: value,
          label: f.required ? '${f.label} *' : f.label,
          errorText: empty ? 'Needed' : null,
          helperText: options.isEmpty ? 'No choices from e-Sevai yet (pick the list above first)' : null,
          suffix: _busyField == f.name
              ? const SizedBox(width: 16, height: 16, child: CircularProgressIndicator(strokeWidth: 2))
              : null,
          onChanged: editable && options.isNotEmpty ? (v) => v == null ? null : _choose(f, v) : null,
        );
      case 'radio':
        final options = _options[f.name] ?? [];
        return InputDecorator(
          decoration: decoration,
          child: Wrap(spacing: 8, children: [
            for (final o in options)
              ChoiceChip(
                label: Text(o.text),
                selected: _values[f.name] == o.value,
                onSelected: editable ? (_) => _choose(f, o.value) : null,
              ),
          ]),
        );
      case 'date':
        final v = _values[f.name];
        final shown = v == null || v.length < 10 ? '' : '${v.substring(8, 10)}/${v.substring(5, 7)}/${v.substring(0, 4)}';
        return InkWell(
          onTap: editable ? () => _pickDate(f) : null,
          child: InputDecorator(decoration: decoration.copyWith(suffixIcon: const Icon(Icons.calendar_month)), child: Text(shown)),
        );
      case 'check':
        return CheckboxListTile(
          dense: true,
          contentPadding: EdgeInsets.zero,
          controlAffinity: ListTileControlAffinity.leading,
          title: Text(f.label),
          value: _values[f.name] == 'true',
          onChanged: editable ? (v) => setState(() => _values[f.name] = v == true ? 'true' : 'false') : null,
        );
      default:
        // Tamil boxes (nameTa, streetTa, m2_nameTa ...): typed in English, picked in Tamil.
        if (f.kind == 'text' && isTamilField(f.name)) {
          return TamilTextField(
            controller: _text[f.name]!,
            enabled: editable,
            decoration: decoration,
            onChanged: (_) => setState(() {}),
          );
        }
        return TextField(
          controller: _text[f.name],
          enabled: editable,
          keyboardType: f.kind == 'digits' ? TextInputType.number : TextInputType.text,
          decoration: decoration,
          onChanged: (_) => setState(() {}),
        );
    }
  }

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final size = MediaQuery.of(context).size;
    final missing = _missing;
    return Dialog(
      child: SizedBox(
        width: size.width * 0.85,
        height: size.height * 0.9,
        child: Column(children: [
          ListTile(
            title: Text(widget.title ?? 'Register a new CAN on e-Sevai'),
            subtitle: const Text('Check every detail. Lists are e-Sevai\'s own choices.'),
            trailing: IconButton(
              icon: const Icon(Icons.close),
              onPressed: _busy ? null : () => Navigator.pop(context),
            ),
          ),
          const Divider(height: 1),
          Expanded(
            child: LayoutBuilder(
              builder: (context, box) {
                final columns = box.maxWidth > 900 ? 3 : box.maxWidth > 600 ? 2 : 1;
                final width = (box.maxWidth - 32 - (columns - 1) * 16) / columns;
                return SingleChildScrollView(
                  padding: const EdgeInsets.all(16),
                  child: Column(crossAxisAlignment: CrossAxisAlignment.start, children: [
                    Wrap(spacing: 16, runSpacing: 12, children: [
                      for (final f in _fields)
                        if (_memberOf(f) == null && _shown(f))
                          SizedBox(width: f.kind == 'check' || f.kind == 'radio' ? box.maxWidth - 32 : width, child: _field(f)),
                    ]),
                    for (final n in _slots.where(_active.contains)) _memberCard(n, width),
                    if (_slots.isNotEmpty && _active.length < _slots.length)
                      Padding(
                        padding: const EdgeInsets.only(top: 12),
                        child: OutlinedButton.icon(
                          onPressed: _stage == 'edit' && !_busy ? _addMember : null,
                          icon: const Icon(Icons.person_add_alt),
                          label: const Text('Add family member'),
                        ),
                      ),
                  ]),
                );
              },
            ),
          ),
          const Divider(height: 1),
          Padding(
            padding: const EdgeInsets.all(12),
            child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, children: [
              if (_message.isNotEmpty)
                Padding(
                  padding: const EdgeInsets.only(bottom: 8),
                  child: Text(_message,
                      style: TextStyle(
                          color: _stage == 'done'
                              ? Colors.green.shade800
                              : _stage == 'exists' || _stage == 'register' || _message.contains('did not accept')
                                  ? theme.colorScheme.error
                                  : theme.colorScheme.onSurface)),
                ),
              Row(mainAxisAlignment: MainAxisAlignment.end, children: [
                if (_busy) const Padding(padding: EdgeInsets.only(right: 12), child: SizedBox(width: 18, height: 18, child: CircularProgressIndicator(strokeWidth: 2))),
                if (_stage == 'edit') ...[
                  if (missing.isNotEmpty)
                    Expanded(child: Text('Still needed: ${missing.join(', ')}', style: TextStyle(color: theme.colorScheme.error, fontSize: 12))),
                  FilledButton.icon(
                    onPressed: _busy || missing.isNotEmpty ? null : _fill,
                    icon: const Icon(Icons.send_to_mobile),
                    label: Text(widget.serviceForm ? 'Fill and Submit on e-Sevai' : 'Fill e-Sevai and send OTP'),
                  ),
                ],
                if (_stage == 'otp') ...[
                  SizedBox(
                    width: 180,
                    child: TextField(
                      controller: _otp,
                      keyboardType: TextInputType.number,
                      decoration: const InputDecoration(labelText: 'OTP from the applicant', isDense: true),
                      onChanged: (_) => setState(() {}),
                      onSubmitted: (_) => _confirmOtp(),
                    ),
                  ),
                  const SizedBox(width: 12),
                  TextButton(onPressed: _busy ? null : () => setState(() => _stage = 'edit'), child: const Text('Change details')),
                  const SizedBox(width: 8),
                  OutlinedButton.icon(
                    onPressed: _busy ? null : _resendOtp,
                    icon: const Icon(Icons.sms_outlined, size: 18),
                    label: const Text('Send OTP again'),
                  ),
                  const SizedBox(width: 8),
                  FilledButton(
                    onPressed: _busy || _otp.text.trim().isEmpty ? null : _confirmOtp,
                    child: const Text('Confirm OTP and Register'),
                  ),
                ],
                if (_stage == 'review')
                  FilledButton.icon(
                    style: FilledButton.styleFrom(backgroundColor: Colors.green.shade700),
                    onPressed: _busy ? null : _register,
                    icon: const Icon(Icons.send),
                    label: const Text('Correct: Submit on e-Sevai'),
                  ),
                if (_stage == 'submit') ...[
                  TextButton(onPressed: _busy ? null : () => setState(() => _stage = 'edit'), child: const Text('Change details')),
                  const SizedBox(width: 8),
                  FilledButton.icon(
                    style: FilledButton.styleFrom(backgroundColor: Colors.green.shade700),
                    onPressed: _busy ? null : _register,
                    icon: const Icon(Icons.send),
                    label: const Text('Submit again'),
                  ),
                ],
                if (_stage == 'register')
                  FilledButton.icon(
                    style: FilledButton.styleFrom(backgroundColor: Colors.green.shade700),
                    onPressed: _busy ? null : _register,
                    icon: const Icon(Icons.how_to_reg),
                    label: const Text('Register again'),
                  ),
                if (_stage == 'exists' && _canNumber != null)
                  FilledButton.icon(
                    onPressed: () => Navigator.pop(context, _canNumber),
                    icon: const Icon(Icons.check),
                    label: Text('Use CAN $_canNumber'),
                  ),
                if (_stage == 'done')
                  FilledButton(onPressed: () => Navigator.pop(context, _canNumber ?? ''), child: const Text('Close')),
              ]),
            ]),
          ),
        ]),
      ),
    );
  }
}
