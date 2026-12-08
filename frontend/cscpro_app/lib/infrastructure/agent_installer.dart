import 'dart:typed_data';

import 'package:dio/dio.dart';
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

  Future<Uint8List> download() => _api.call(
      (d) => d.get('/api/agent/installer',
          options: Options(responseType: ResponseType.bytes, receiveTimeout: const Duration(minutes: 10))),
      (data) => Uint8List.fromList(data as List<int>));
}

final agentInstallerRepositoryProvider = Provider((ref) => AgentInstallerRepository(ref.watch(apiClientProvider)));

final agentInstallerInfoProvider =
    FutureProvider.autoDispose<AgentInstallerInfo>((ref) => ref.watch(agentInstallerRepositoryProvider).info());

/// What the person installing the agent pastes: the server address and the key in one line
/// (the agent's InstallerKey reads it). [apiBaseUrl] is this page's own address on the server.
String installerKey(String key) => '$apiBaseUrl#$key';
