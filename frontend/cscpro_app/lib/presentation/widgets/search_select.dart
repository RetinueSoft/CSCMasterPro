import 'package:flutter/material.dart';

/// One choice of a [SearchSelect].
class SelectItem<T> {
  const SelectItem(this.value, this.label);
  final T value;
  final String label;
}

/// A dropdown that can be searched: type in the box to filter the list (any part of the text,
/// case ignored), pick with the mouse or the arrow keys and Enter. Fills its width.
/// It keeps the cursor after a pick (and when its choices or value change from outside), so
/// Tab goes on to the next box.
class SearchSelect<T> extends StatefulWidget {
  const SearchSelect({
    super.key,
    required this.items,
    required this.value,
    required this.onChanged,
    this.label,
    this.hint,
    this.helperText,
    this.errorText,
    this.dense = true,
    this.suffix,
  });

  final List<SelectItem<T>> items;
  final T? value;

  /// Null: the list cannot be changed (shown greyed).
  final ValueChanged<T?>? onChanged;
  final String? label;
  final String? hint;
  final String? helperText;
  final String? errorText;
  final bool dense;

  /// Shown at the right in place of the arrow (e.g. a "loading" spinner).
  final Widget? suffix;

  @override
  State<SearchSelect<T>> createState() => _SearchSelectState<T>();
}

class _SearchSelectState<T> extends State<SearchSelect<T>> {
  final _text = TextEditingController();
  final _focus = FocusNode();

  String _labelOf(T? value) => widget.items.where((i) => i.value == value).firstOrNull?.label ?? '';

  @override
  void initState() {
    super.initState();
    _text.text = _labelOf(widget.value);
  }

  @override
  void didUpdateWidget(SearchSelect<T> old) {
    super.didUpdateWidget(old);
    // The value or the choices changed from outside: show the chosen one (unless the operator is
    // typing a search in it right now).
    final label = _labelOf(widget.value);
    final typing = _focus.hasFocus && _text.text != _labelOf(old.value);
    if (!typing && _text.text != label) _text.text = label;
  }

  @override
  void dispose() {
    _text.dispose();
    _focus.dispose();
    super.dispose();
  }

  @override
  Widget build(BuildContext context) {
    final w = widget;
    final selected = w.items.where((i) => i.value == w.value).firstOrNull;
    return DropdownMenu<T>(
      controller: _text,
      focusNode: _focus,
      initialSelection: selected?.value,
      enabled: w.onChanged != null,
      enableFilter: true,
      requestFocusOnTap: true,
      expandedInsets: EdgeInsets.zero,
      menuHeight: 360,
      label: w.label == null ? null : Text(w.label!, overflow: TextOverflow.ellipsis),
      hintText: w.hint ?? (w.items.isEmpty ? null : 'Type to search'),
      helperText: w.helperText,
      errorText: w.errorText,
      trailingIcon: w.suffix,
      textStyle: w.dense ? const TextStyle(fontSize: 14) : null,
      inputDecorationTheme: InputDecorationTheme(
        isDense: w.dense,
        border: const OutlineInputBorder(),
        contentPadding: w.dense ? const EdgeInsets.symmetric(horizontal: 12, vertical: 10) : null,
      ),
      dropdownMenuEntries: [
        for (final i in w.items) DropdownMenuEntry<T>(value: i.value, label: i.label),
      ],
      onSelected: (v) {
        w.onChanged?.call(v);
        // Stay in this box after the pick: Tab goes on to the next one.
        if (mounted) _focus.requestFocus();
      },
    );
  }
}
