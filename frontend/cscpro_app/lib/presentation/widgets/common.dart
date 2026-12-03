import 'package:flutter/material.dart';

import '../../core_engine/models.dart';

/// yyyy-MM-dd -> dd/MM/yyyy for display.
String formatDate(String iso) {
  final p = iso.split('-');
  return p.length == 3 ? '${p[2]}/${p[1]}/${p[0]}' : iso;
}

class ErrorView extends StatelessWidget {
  const ErrorView({super.key, required this.message, this.onRetry});
  final String message;
  final VoidCallback? onRetry;

  @override
  Widget build(BuildContext context) => Center(
        child: Column(mainAxisSize: MainAxisSize.min, children: [
          Text(message, textAlign: TextAlign.center),
          if (onRetry != null) ...[
            const SizedBox(height: 12),
            OutlinedButton(onPressed: onRetry, child: const Text('Try again')),
          ],
        ]),
      );
}

/// Small label showing where a value came from: "Aadhaar QR", "OCR 72%", "Typed".
class SourceChip extends StatelessWidget {
  const SourceChip({super.key, required this.source, this.confidence});
  final FieldSource source;
  final double? confidence;

  @override
  Widget build(BuildContext context) {
    final (text, color) = switch (source) {
      FieldSource.aadhaarQr => ('Aadhaar QR', const Color(0xFF16A34A)),
      FieldSource.ocr => (
          'OCR ${((confidence ?? 0) * 100).round()}%',
          (confidence ?? 0) < 0.8 ? const Color(0xFFD97706) : const Color(0xFF2563EB)
        ),
      FieldSource.operator => ('Typed', const Color(0xFF64748B)),
      FieldSource.portal => ('Portal', const Color(0xFF7C3AED)),
    };
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 2),
      decoration: BoxDecoration(
        color: color.withValues(alpha: 0.1),
        borderRadius: BorderRadius.circular(10),
      ),
      child: Text(text, style: TextStyle(fontSize: 11, color: color, fontWeight: FontWeight.w600)),
    );
  }
}

void showMessage(BuildContext context, String message, {bool error = false}) {
  ScaffoldMessenger.of(context).showSnackBar(SnackBar(
    content: Text(message),
    backgroundColor: error ? Theme.of(context).colorScheme.error : null,
  ));
}
