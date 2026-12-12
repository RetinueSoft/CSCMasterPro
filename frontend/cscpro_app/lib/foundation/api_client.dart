import 'dart:typed_data';
import 'dart:convert';
import 'package:dio/dio.dart';
import 'package:shared_preferences/shared_preferences.dart';

/// Where the API is. On a shop PC it runs locally (backend Program.cs). On the server the web
/// app is built with `--dart-define=API_URL=origin`: the same address the app was opened from,
/// whose nginx forwards /api/ to the API (deploy/nginx.conf).
const _apiUrl = String.fromEnvironment('API_URL', defaultValue: 'http://localhost:5080');
final apiBaseUrl = _apiUrl == 'origin' ? Uri.base.origin : _apiUrl;
const _apiIsLocal = _apiUrl != 'origin';

/// An API error with the server's message and per-field messages.
class ApiException implements Exception {
  ApiException(this.message, {this.statusCode, this.fieldErrors = const {}});

  final String message;
  final int? statusCode;
  final Map<String, String> fieldErrors;

  @override
  String toString() => message;
}

/// Keeps the login token between app starts.
class TokenStorage {
  static const _key = 'cscpro.token';

  Future<String?> read() async => (await SharedPreferences.getInstance()).getString(_key);

  Future<void> write(String? token) async {
    final prefs = await SharedPreferences.getInstance();
    token == null ? await prefs.remove(_key) : await prefs.setString(_key, token);
  }
}

/// The Shop Agent running on this PC, found at http://127.0.0.1:47821..47825/whoami (answers only this PC's
/// browser, and only the server's own page). null when none runs here (not a shop PC, or the agent is closed).
class LocalAgent {
  LocalAgent(this.id, this.label, [this.port = 47821, this.version = '']);
  final String id;
  final String label;
  final int port;
  final String version;

  /// Agent 0.2.6 and later keeps application uploads sent by this browser (and says where).
  bool get keepsUploads {
    final v = [for (final p in version.split('.')) int.tryParse(p) ?? 0, 0, 0, 0];
    return v[0] * 1000000 + v[1] * 1000 + v[2] >= 2006;
  }

  /// Saves the full picture or PDF of an upload in the application's [folder] on this PC: its path
  /// there, or null (older agent, or it could not be written).
  Future<String?> keepUpload(String folder, String file, Uint8List bytes) async {
    if (!keepsUploads) return null;
    try {
      final r = await Dio().post('http://127.0.0.1:$port/save',
          queryParameters: {'folder': folder, 'file': file},
          data: bytes,
          options: Options(contentType: 'application/octet-stream', sendTimeout: const Duration(seconds: 30)));
      return r.data is Map ? r.data['path'] as String? : null;
    } catch (_) {
      return null;
    }
  }

  static LocalAgent? _found;
  static DateTime _lastTry = DateTime.fromMillisecondsSinceEpoch(0);
  static Future<LocalAgent?>? _running;

  /// Looks again at most every 15 seconds while none is found (the agent may be started later).
  static Future<LocalAgent?> find({bool refresh = false}) {
    if (refresh) _found = null;
    if (_found != null) return Future.value(_found);
    if (DateTime.now().difference(_lastTry) < const Duration(seconds: 15) && !refresh) return Future.value(null);
    return _running ??= _discover().whenComplete(() => _running = null);
  }

  /// Saves a picture (JPEG or PNG bytes) as [file] in the application's [folder] inside this PC's images folder.
  /// The picture goes to the agent on this PC only (127.0.0.1), never to the server.
  Future<bool> savePicture(String folder, String file, Uint8List bytes) async {
    try {
      await Dio().post('http://127.0.0.1:$port/save',
          queryParameters: {'folder': folder, 'file': file},
          data: bytes,
          options: Options(contentType: 'application/octet-stream', sendTimeout: const Duration(seconds: 30)));
      return true;
    } catch (_) {
      return false;
    }
  }

  /// Renames the application's folder on this PC (its pictures stay in it). 'moved', 'missing' (nothing to move),
  /// 'exists' (the new name is already a folder on this PC), 'old' (this PC's agent is an older version that cannot
  /// rename folders) or 'error'.
  Future<(String, String?)> renameFolder(String from, String to, {bool replace = false}) async {
    try {
      final r = await Dio().post('http://127.0.0.1:$port/rename',
          queryParameters: {'from': from, 'to': to, if (replace) 'replace': 'true'}, options: Options(validateStatus: (_) => true));
      if (r.statusCode == 404 || r.statusCode == 405) return ('old', null); // an older agent that cannot rename folders
      if (r.statusCode == 409) return ('exists', (r.data is Map ? r.data['error'] : null) as String?);
      if (r.statusCode == 200 && r.data is Map) return ((r.data['result'] ?? 'error') as String, null);
      return ('error', null);
    } catch (_) {
      return ('error', null);
    }
  }

  /// Is there a folder with this name in this PC's images folder (and how many files are in it)? null: no answer
  /// (an older agent, or not running).
  Future<(bool, int)?> folderInfo(String name) async {
    try {
      final r = await Dio().get('http://127.0.0.1:$port/exists', queryParameters: {'folder': name});
      if (r.data is Map && r.data['exists'] != null) return (r.data['exists'] as bool, (r.data['files'] ?? 0) as int);
    } catch (_) {}
    return null;
  }

  Future<void> deletePicture(String folder, String file) async {
    try {
      await Dio().post('http://127.0.0.1:$port/delete', queryParameters: {'folder': folder, 'file': file});
    } catch (_) {}
  }

  static Future<LocalAgent?> _discover() async {
    _lastTry = DateTime.now();
    final probe = Dio(BaseOptions(connectTimeout: const Duration(seconds: 1), receiveTimeout: const Duration(seconds: 2)));
    for (var port = 47821; port <= 47825; port++) {
      try {
        final r = await probe.get('http://127.0.0.1:$port/whoami');
        if (r.data is Map && r.data['agentId'] != null) {
          return _found = LocalAgent(r.data['agentId'] as String, (r.data['label'] ?? '') as String, port, (r.data['version'] ?? '') as String);
        }
      } catch (_) {/* nothing on this port */}
    }
    return null;
  }
}

/// Dio with the JWT header and one error shape. [onUnauthorized] runs on a 401
/// (expired login) so the app can go back to the login screen.
class ApiClient {
  ApiClient({required this.onUnauthorized})
      : dio = Dio(BaseOptions(
          baseUrl: apiBaseUrl,
          // No connect timeout: in the browser it runs until the server's first answer, and
          // robot steps (reading e-Sevai's lists) take longer than that. A server that is not
          // running is refused at once anyway.
          // OCR on a large photo can take a while.
          receiveTimeout: const Duration(seconds: 90),
        )) {
    dio.interceptors.add(InterceptorsWrapper(onRequest: (options, handler) async {
      if (token != null) options.headers['Authorization'] = 'Bearer $token';
      // Which Shop Agent is on THIS PC: uploads, viewing and the e-Sevai robot go to that agent only.
      final agent = await LocalAgent.find();
      if (agent != null) options.headers['X-Agent-Id'] = agent.id;
      handler.next(options);
    }));
  }

  final Dio dio;
  final void Function() onUnauthorized;
  String? token;

  Future<T> call<T>(Future<Response<dynamic>> Function(Dio dio) request, T Function(dynamic data) map) async {
    try {
      final response = await request(dio);
      return map(response.data);
    } on DioException catch (e) {
      throw _toApiException(e);
    }
  }

  ApiException _toApiException(DioException e) {
    final status = e.response?.statusCode;
    if (status == 401) {
      onUnauthorized();
      return ApiException('Your login has expired. Please log in again.', statusCode: 401);
    }
    var data = e.response?.data;
    // A download asked as bytes carries its error as JSON bytes: read it.
    if (data is List<int>) {
      try {
        data = jsonDecode(utf8.decode(data));
      } catch (_) {/* not JSON */}
    }
    if (data is Map) {
      final fieldErrors = <String, String>{};
      final raw = data['fieldErrors'];
      if (raw is Map) raw.forEach((k, v) => fieldErrors['$k'] = '$v');
      final message = data['error'] as String? ??
          (fieldErrors.isNotEmpty ? 'Please correct the highlighted fields.' : 'Request failed ($status).');
      return ApiException(message, statusCode: status, fieldErrors: fieldErrors);
    }
    if (e.type == DioExceptionType.receiveTimeout || e.type == DioExceptionType.sendTimeout) {
      return ApiException('The server is taking too long (e-Sevai may be slow). Try again.');
    }
    if (e.type == DioExceptionType.connectionError || e.type == DioExceptionType.connectionTimeout) {
      return ApiException(_apiIsLocal
          ? 'CSCMasterPro server is not running on this PC ($apiBaseUrl).'
          : 'Cannot reach the CSCMasterPro server ($apiBaseUrl). Check the internet connection.');
    }
    return ApiException(e.message ?? 'Request failed.', statusCode: status);
  }
}
