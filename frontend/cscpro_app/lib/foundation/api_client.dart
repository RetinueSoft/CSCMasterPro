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
    dio.interceptors.add(InterceptorsWrapper(onRequest: (options, handler) {
      if (token != null) options.headers['Authorization'] = 'Bearer $token';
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
