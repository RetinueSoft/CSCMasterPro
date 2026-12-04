import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';

import 'application/providers.dart';
import 'foundation/api_client.dart';
import 'presentation/app.dart';

Future<void> main() async {
  WidgetsFlutterBinding.ensureInitialized();
  // Read the saved login first, so the app opens straight on the page in the address bar.
  final saved = await TokenStorage().read();
  runApp(ProviderScope(
    overrides: [savedLoginProvider.overrideWithValue(saved)],
    child: const CscProApp(),
  ));
}
