import 'package:flutter/material.dart';
import 'package:flutter_riverpod/flutter_riverpod.dart';
import 'package:go_router/go_router.dart';

import '../application/providers.dart';
import 'screens/application_screen.dart';
import 'screens/applications_screen.dart';
import 'screens/customer_screen.dart';
import 'screens/customers_screen.dart';
import 'screens/login_screen.dart';
import 'screens/review_screen.dart';
import 'screens/service_screen.dart';
import 'screens/services_screen.dart';
import 'screens/service_content_editor.dart';
import 'screens/settings_screen.dart';

final _routerProvider = Provider<GoRouter>((ref) {
  final refresh = ValueNotifier(0);
  ref.listen(sessionProvider, (_, _) => refresh.value++);
  return GoRouter(
    initialLocation: '/services',
    refreshListenable: refresh,
    redirect: (context, state) {
      final session = ref.read(sessionProvider);
      final atLogin = state.matchedLocation == '/login';
      // Not logged in: go to login, remembering the page that was asked for.
      if (!session.loggedIn) {
        return atLogin ? null : '/login?from=${Uri.encodeComponent(state.uri.toString())}';
      }
      // Just logged in: back to that page (only paths inside this app).
      if (atLogin) {
        final from = state.uri.queryParameters['from'];
        return from != null && from.startsWith('/') && !from.startsWith('//') ? from : '/services';
      }
      return null;
    },
    routes: [
      GoRoute(path: '/login', builder: (_, _) => const LoginScreen()),
      GoRoute(path: '/services', builder: (_, _) => const ServicesScreen()),
      GoRoute(path: '/services/:key', builder: (_, s) => ServiceScreen(serviceKey: s.pathParameters['key']!)),
      GoRoute(path: '/customers', builder: (_, _) => const CustomersScreen()),
      GoRoute(path: '/applications', builder: (_, _) => const ApplicationsScreen()),
      GoRoute(path: '/applications/:id', builder: (_, s) => ApplicationScreen(id: s.pathParameters['id']!)),
      GoRoute(path: '/settings', builder: (_, _) => const SettingsScreen()),
      GoRoute(
        path: '/settings/services/:key',
        builder: (_, s) => ServiceContentEditor(serviceKey: s.pathParameters['key']!),
      ),
      GoRoute(path: '/customers/new', builder: (_, _) => const ReviewScreen()),
      GoRoute(
        path: '/customers/:id',
        builder: (_, s) => CustomerScreen(id: s.pathParameters['id']!),
      ),
      GoRoute(
        path: '/customers/:id/edit',
        builder: (_, s) => ReviewScreen(customerId: s.pathParameters['id']),
      ),
    ],
  );
});

class CscProApp extends ConsumerWidget {
  const CscProApp({super.key});

  @override
  Widget build(BuildContext context, WidgetRef ref) {
    return MaterialApp.router(
      title: 'CSCMasterPro',
      debugShowCheckedModeBanner: false,
      theme: ThemeData(
        colorSchemeSeed: const Color(0xFF2563EB),
        scaffoldBackgroundColor: const Color(0xFFF8FAFC),
        inputDecorationTheme: const InputDecorationTheme(border: OutlineInputBorder(), isDense: true),
        cardTheme: const CardThemeData(color: Colors.white, elevation: 0, margin: EdgeInsets.zero),
      ),
      routerConfig: ref.watch(_routerProvider),
    );
  }
}
