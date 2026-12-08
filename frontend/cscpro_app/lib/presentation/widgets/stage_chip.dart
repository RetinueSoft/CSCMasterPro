import 'package:flutter/material.dart';

import '../../core_engine/models.dart';

/// The application's e-Sevai status as a small coloured chip.
class StageChip extends StatelessWidget {
  const StageChip({super.key, required this.stage});
  final String stage;

  @override
  Widget build(BuildContext context) {
    final (color, icon) = switch (stage) {
      'Complete' => (Colors.green.shade700, Icons.verified),
      'PaymentMade' => (Colors.teal.shade700, Icons.currency_rupee),
      'DocumentsUploaded' => (Colors.indigo, Icons.cloud_done_outlined),
      'ServiceApplied' => (Colors.blue.shade700, Icons.assignment_turned_in_outlined),
      'CanRegistered' => (Colors.orange.shade800, Icons.badge_outlined),
      _ => (Colors.grey.shade600, Icons.hourglass_empty),
    };
    return Container(
      padding: const EdgeInsets.symmetric(horizontal: 8, vertical: 3),
      decoration: BoxDecoration(
        color: color.withValues(alpha: 0.1),
        border: Border.all(color: color.withValues(alpha: 0.5)),
        borderRadius: BorderRadius.circular(12),
      ),
      child: Row(mainAxisSize: MainAxisSize.min, children: [
        Icon(icon, size: 14, color: color),
        const SizedBox(width: 4),
        Text(portalStageLabel(stage), style: TextStyle(fontSize: 12, color: color, fontWeight: FontWeight.w600)),
      ]),
    );
  }
}
