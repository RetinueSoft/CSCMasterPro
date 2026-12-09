
import 'package:flutter_riverpod/flutter_riverpod.dart';

import '../application/providers.dart';
import '../foundation/api_client.dart';

/// The Shop Agent installer the server offers (Config > Storage > Download), admin only.
class AgentInstallerInfo {
  AgentInstallerInfo(this.available, this.fileName, this.version, this.sizeBytes);
  factory AgentInstallerInfo.fromJson(Map<String, dynamic> j) =>
      AgentInstallerInfo(j['available'] ?? false, j['fileName'] ?? 'CSCMasterPro.Agent-Setup.exe', j['version'], j['sizeBytes'] ?? 0);

  final bool available;
  final String fileName;
  final String? version;
  final int sizeBytes;

  String get sizeLabel => '${(sizeBytes / (1024 * 1024)).toStringAsFixed(0)} MB';
}

class AgentInstallerRepository {
  AgentInstallerRepository(this._api);
  final ApiClient _api;

  Future<AgentInstallerInfo> info() =>
      _api.call((d) => d.get('/api/agent/installer/info'), (data) => AgentInstallerInfo.fromJson(data));

  /// A short-lived link the browser downloads the installer by (streamed to disk, resumable).
  Future<String> downloadLink() => _api.call(
      (d) => d.post('/api/agent/installer/ticket'),
      (data) => '$apiBaseUrl/api/agent/installer/file?ticket=${data['ticket']}');
}

final agentInstallerRepositoryProvider = Provider((ref) => AgentInstallerRepository(ref.watch(apiClientProvider)));

final agentInstallerInfoProvider =
    FutureProvider.autoDispose<AgentInstallerInfo>((ref) => ref.watch(agentInstallerRepositoryProvider).info());

/// What the person installing the agent pastes: the server address and the key in one line
/// (the agent's InstallerKey reads it). [apiBaseUrl] is this page's own address on the server.
String installerKey(String key) => '$apiBaseUrl#$key';
