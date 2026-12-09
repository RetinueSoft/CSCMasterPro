import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../core_engine/models.dart';
import '../foundation/api_client.dart';
import '../infrastructure/repositories.dart';

/// Login state: the user's name when logged in, null otherwise.
class Session {
  const Session({this.userName, this.role});
  final String? userName;
  final String? role;
  bool get loggedIn => userName != null;
  bool get isAdmin => role == 'Admin';
}

/// The saved login, read in main() BEFORE the app starts. Restoring it later would
/// mean a loading screen first, and on the web that screen resets the address bar,
/// so a refresh or a link would always land on the dashboard.
final savedLoginProvider = Provider<String?>((ref) => null);

class SessionController extends Notifier<Session> {
  final _storage = TokenStorage();

  @override
  Session build() {
    final parts = ref.read(savedLoginProvider)?.split('\n') ?? const [];
    // token, name, role. An older saved login without the role asks to log in again.
    if (parts.length == 3) {
      ref.read(apiClientProvider).token = parts[0];
      return Session(userName: parts[1], role: parts[2]);
    }
    return const Session();
  }

  Future<void> login(String phone, String password) async {
    final (token, name, role) = await ref.read(authRepositoryProvider).login(phone, password);
    ref.read(apiClientProvider).token = token;
    await _storage.write('$token\n$name\n$role');
    state = Session(userName: name, role: role);
  }

  Future<void> logout() async {
    ref.read(apiClientProvider).token = null;
    await _storage.write(null);
    state = const Session();
  }
}

final sessionProvider = NotifierProvider<SessionController, Session>(SessionController.new);

final apiClientProvider = Provider<ApiClient>((ref) => ApiClient(
      onUnauthorized: () => Future.microtask(() => ref.read(sessionProvider.notifier).logout()),
    ));

final authRepositoryProvider = Provider((ref) => AuthRepository(ref.watch(apiClientProvider)));
final documentRepositoryProvider = Provider((ref) => DocumentRepository(ref.watch(apiClientProvider)));
final customerRepositoryProvider = Provider((ref) => CustomerRepository(ref.watch(apiClientProvider)));
final settingsRepositoryProvider = Provider((ref) => SettingsRepository(ref.watch(apiClientProvider)));
final serviceRepositoryProvider = Provider((ref) => ServiceRepository(ref.watch(apiClientProvider)));
final applicationRepositoryProvider = Provider((ref) => ApplicationRepository(ref.watch(apiClientProvider)));

final agentRepositoryProvider = Provider((ref) => AgentRepository(ref.watch(apiClientProvider)));

/// Is the Shop Agent connected? (refresh with ref.invalidate)
final agentStatusProvider = FutureProvider.autoDispose<AgentStatus>((ref) => ref.watch(agentRepositoryProvider).status());
/// The shop PCs' agents (Config > Storage).
final agentListProvider = FutureProvider.autoDispose<List<AgentSummary>>((ref) => ref.watch(agentRepositoryProvider).agents());
final portalRepositoryProvider = Provider((ref) => PortalRepository(ref.watch(apiClientProvider)));

final applicationListProvider =
    FutureProvider.autoDispose<List<ApplicationListItem>>((ref) => ref.watch(applicationRepositoryProvider).list());

/// All services, in the shop's priority order.
final serviceListProvider = FutureProvider<List<ServiceSummary>>((ref) => ref.watch(serviceRepositoryProvider).list());
final serviceProvider =
    FutureProvider.autoDispose.family<ServiceDefinition, String>((ref, key) => ref.watch(serviceRepositoryProvider).get(key));

final portalCatalogProvider = FutureProvider<List<PortalInfo>>((ref) => ref.watch(settingsRepositoryProvider).portals());
final portalAccountsProvider =
    FutureProvider.autoDispose<List<PortalAccount>>((ref) => ref.watch(settingsRepositoryProvider).portalAccounts());
final serviceActivationsProvider =
    FutureProvider.autoDispose<List<ServiceActivation>>((ref) => ref.watch(settingsRepositoryProvider).serviceActivations());
final documentOwnersProvider =
    FutureProvider<List<DocumentOwner>>((ref) => ref.watch(settingsRepositoryProvider).documentOwners());
final paymentAccountsProvider =
    FutureProvider.autoDispose<List<PaymentAccount>>((ref) => ref.watch(settingsRepositoryProvider).paymentAccounts());

/// Field keys, labels and groups, in display order (loaded once).
final fieldCatalogProvider = FutureProvider<List<FieldInfo>>((ref) => ref.watch(customerRepositoryProvider).fieldCatalog());

final customerSearchProvider = NotifierProvider<CustomerSearch, String>(CustomerSearch.new);

class CustomerSearch extends Notifier<String> {
  @override
  String build() => '';
  void set(String value) => state = value;
}

final customerListProvider = FutureProvider.autoDispose<List<CustomerListItem>>((ref) {
  final search = ref.watch(customerSearchProvider);
  return ref.watch(customerRepositoryProvider).list(search);
});

final customerProvider = FutureProvider.autoDispose.family<Customer, String>(
  (ref, id) => ref.watch(customerRepositoryProvider).get(id),
);
