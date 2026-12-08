import 'dart:async';

import 'package:flutter/material.dart';
import 'package:flutter/services.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../../application/providers.dart';

/// Is this a Tamil box? Field keys like name.ta / address.ta.street / ration.member1, or form
/// fields named ...Ta (nameTa, m2_nameTa, specifyTa).
bool isTamilField(String key) {
  final k = key.toLowerCase();
  return k.split('.').contains('ta') || k.startsWith('ration.member') || key.endsWith('Ta');
}

/// A text box for Tamil, typed in English like Google Input Tools: while a word is typed, its
/// Tamil spellings are listed under the box. 1-6 or a click picks one, Space or Enter takes the
/// first (or the one marked with the arrow keys), Esc keeps the English. "த" turns it on / off.
/// Only the word being typed is sent (through our server) to Google's input tools.
class TamilTextField extends ConsumerStatefulWidget {
  const TamilTextField({
    super.key,
    required this.controller,
    this.decoration = const InputDecoration(),
    this.enabled = true,
    this.style,
    this.onChanged,
  });

  final TextEditingController controller;
  final InputDecoration decoration;
  final bool enabled;
  final TextStyle? style;
  final ValueChanged<String>? onChanged;

  @override
  ConsumerState<TamilTextField> createState() => _TamilTextFieldState();
}

class _TamilTextFieldState extends ConsumerState<TamilTextField> {
  static bool _tamilByDefault = true; // the operator's last choice, for the next box

  late final _focus = FocusNode(onKeyEvent: _key);   // the box's own keys first (pick, Esc)
  final _link = LayerLink();
  final _overlay = OverlayPortalController();
  late bool _tamil = _tamilByDefault;
  Timer? _wait;
  List<String> _choices = [];
  int _marked = 0;
  int _wordStart = 0;
  String _word = '';

  @override
  void initState() {
    super.initState();
    _focus.addListener(() {
      if (!_focus.hasFocus) _hide();
    });
  }

  @override
  void dispose() {
    _wait?.cancel();
    _focus.dispose();
    super.dispose();
  }

  static bool _letter(int c) => (c >= 65 && c <= 90) || (c >= 97 && c <= 122);

  /// The English word just before the cursor (being typed).
  (int, String) _currentWord() {
    final v = widget.controller.value;
    final end = v.selection.isValid ? v.selection.baseOffset : v.text.length;
    var start = end;
    while (start > 0 && _letter(v.text.codeUnitAt(start - 1))) {
      start--;
    }
    return (start, v.text.substring(start, end));
  }

  void _changed(String text) {
    widget.onChanged?.call(text);
    if (!_tamil) return;
    final (start, word) = _currentWord();
    _wait?.cancel();
    if (word.isEmpty) {
      _hide();
      return;
    }
    _wait = Timer(const Duration(milliseconds: 120), () => _suggest(start, word));
  }

  Future<void> _suggest(int start, String word) async {
    try {
      final list = await ref.read(applicationRepositoryProvider).tamilSuggestions(word);
      // Still the same word being typed?
      final (nowStart, nowWord) = _currentWord();
      if (!mounted || nowStart != start || nowWord != word || !_focus.hasFocus) return;
      setState(() {
        _choices = list.isEmpty ? [word] : list;
        _marked = 0;
        _wordStart = start;
        _word = word;
      });
      _overlay.show();
    } catch (_) {
      // No suggestions (offline): the English stays as typed.
    }
  }

  void _hide() {
    _wait?.cancel();
    if (_choices.isNotEmpty) setState(() => _choices = []);
    _overlay.hide();
  }

  /// Puts the chosen spelling in place of the English word; [then] is typed after it (a space).
  void _pick(int i, {String then = ''}) {
    if (i < 0 || i >= _choices.length) return;
    final choice = _choices[i];
    final v = widget.controller.value;
    final end = (_wordStart + _word.length).clamp(0, v.text.length);
    final text = v.text.replaceRange(_wordStart, end, '$choice$then');
    widget.controller.value = TextEditingValue(
      text: text,
      selection: TextSelection.collapsed(offset: _wordStart + choice.length + then.length),
    );
    widget.onChanged?.call(text);
    _hide();
    _focus.requestFocus();
  }

  KeyEventResult _key(FocusNode _, KeyEvent e) {
    if (_choices.isEmpty || e is KeyUpEvent) return KeyEventResult.ignored;
    final k = e.logicalKey;
    final digit = const [
      LogicalKeyboardKey.digit1, LogicalKeyboardKey.digit2, LogicalKeyboardKey.digit3,
      LogicalKeyboardKey.digit4, LogicalKeyboardKey.digit5, LogicalKeyboardKey.digit6,
      LogicalKeyboardKey.digit7,
    ].indexOf(k);
    if (digit >= 0 && digit < _choices.length) {
      _pick(digit);
      return KeyEventResult.handled;
    }
    if (k == LogicalKeyboardKey.space) {
      _pick(_marked, then: ' ');
      return KeyEventResult.handled;
    }
    if (k == LogicalKeyboardKey.enter || k == LogicalKeyboardKey.numpadEnter || k == LogicalKeyboardKey.tab) {
      _pick(_marked);
      return k == LogicalKeyboardKey.tab ? KeyEventResult.ignored : KeyEventResult.handled;
    }
    if (k == LogicalKeyboardKey.arrowDown) {
      setState(() => _marked = (_marked + 1) % _choices.length);
      return KeyEventResult.handled;
    }
    if (k == LogicalKeyboardKey.arrowUp) {
      setState(() => _marked = (_marked - 1 + _choices.length) % _choices.length);
      return KeyEventResult.handled;
    }
    if (k == LogicalKeyboardKey.escape) {
      _hide();
      return KeyEventResult.handled;
    }
    return KeyEventResult.ignored;
  }

  Widget _toggle() => Tooltip(
        message: _tamil ? 'Tamil typing on: type in English, pick the Tamil word. Click to type as it is.' : 'Tamil typing off. Click to type Tamil in English letters.',
        child: InkWell(
          borderRadius: BorderRadius.circular(6),
          onTap: () => setState(() {
            _tamil = !_tamil;
            _tamilByDefault = _tamil;
            if (!_tamil) _hide();
          }),
          child: Container(
            width: 30,
            height: 26,
            margin: const EdgeInsets.symmetric(horizontal: 6),
            alignment: Alignment.center,
            decoration: BoxDecoration(
              color: _tamil ? Theme.of(context).colorScheme.primary : Colors.transparent,
              border: Border.all(color: Theme.of(context).colorScheme.primary),
              borderRadius: BorderRadius.circular(6),
            ),
            child: Text(_tamil ? 'த' : 'A',
                style: TextStyle(fontSize: 13, color: _tamil ? Theme.of(context).colorScheme.onPrimary : Theme.of(context).colorScheme.primary)),
          ),
        ),
      );

  Widget _list(BuildContext context) {
    final theme = Theme.of(context);
    return CompositedTransformFollower(
      link: _link,
      targetAnchor: Alignment.bottomLeft,
      followerAnchor: Alignment.topLeft,
      offset: const Offset(0, 2),
      child: Align(
        alignment: Alignment.topLeft,
        child: Material(
          elevation: 6,
          borderRadius: BorderRadius.circular(6),
          child: ConstrainedBox(
            constraints: const BoxConstraints(minWidth: 200, maxWidth: 320),
            child: IntrinsicWidth(
              child: Column(crossAxisAlignment: CrossAxisAlignment.stretch, mainAxisSize: MainAxisSize.min, children: [
                Padding(
                  padding: const EdgeInsets.fromLTRB(12, 8, 12, 4),
                  child: Text(_word, style: theme.textTheme.bodySmall?.copyWith(color: theme.colorScheme.primary)),
                ),
                for (var i = 0; i < _choices.length; i++)
                  InkWell(
                    onTap: () => _pick(i),
                    child: Container(
                      color: i == _marked ? theme.colorScheme.primaryContainer : null,
                      padding: const EdgeInsets.symmetric(horizontal: 12, vertical: 6),
                      child: Text('${i + 1}. ${_choices[i]}', style: const TextStyle(fontSize: 15)),
                    ),
                  ),
                const SizedBox(height: 4),
              ]),
            ),
          ),
        ),
      ),
    );
  }

  @override
  Widget build(BuildContext context) {
    final d = widget.decoration;
    return CompositedTransformTarget(
      link: _link,
      child: OverlayPortal(
        controller: _overlay,
        overlayChildBuilder: _list,
        child: TextField(
            controller: widget.controller,
            focusNode: _focus,
            enabled: widget.enabled,
            style: widget.style,
            onChanged: _changed,
            decoration: d.copyWith(
              prefixIcon: d.prefixIcon ?? _toggle(),
              prefixIconConstraints: d.prefixIcon == null ? const BoxConstraints(minWidth: 40, minHeight: 26) : null,
            ),
        ),
      ),
    );
  }
}
