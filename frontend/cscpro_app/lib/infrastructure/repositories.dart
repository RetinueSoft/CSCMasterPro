import 'dart:typed_data';

import 'package:dio/dio.dart';

import '../core_engine/models.dart';
import '../foundation/api_client.dart';

class AuthRepository {
  AuthRepository(this._api);
  final ApiClient _api;

  /// Returns the access token, the user's name and role (Admin / Operator).
  Future<(String token, String name, String role)> login(String phone, String password) => _api.call(
        (d) => d.post('/api/auth/login', data: {'phone': phone, 'password': password}),
        (data) => (data['accessToken'] as String, data['user']['name'] as String, data['user']['role'] as String),
      );
}

class DocumentRepository {
  DocumentRepository(this._api);
  final ApiClient _api;

  Future<ScanResult> scanImage(String fileName, Uint8List bytes) => _api.call(
        (d) => d.post('/api/documents/scan',
            data: FormData.fromMap({'file': MultipartFile.fromBytes(bytes, filename: fileName)})),
        (data) => ScanResult.fromJson(fileName, data),
      );

  Future<ScanResult> scanQrText(String text) => _api.call(
        (d) => d.post('/api/documents/aadhaar-qr', data: {'qrText': text}),
        (data) => ScanResult.fromJson('QR scanner', data),
      );
}

class CustomerRepository {
  CustomerRepository(this._api);
  final ApiClient _api;

  Future<List<FieldInfo>> fieldCatalog() =>
      _api.call((d) => d.get('/api/fields'), (data) => [for (final f in data) FieldInfo.fromJson(f)]);

  Future<List<CustomerListItem>> list(String search) => _api.call(
        (d) => d.get('/api/customers', queryParameters: {if (search.isNotEmpty) 'search': search}),
        (data) => [for (final c in data) CustomerListItem.fromJson(c)],
      );

  Future<Customer> get(String id) => _api.call((d) => d.get('/api/customers/$id'), (data) => Customer.fromJson(data));

  Future<Customer> save(String? id, List<FieldValue> fields, List<String> scanIds) {
    final body = {'fields': [for (final f in fields) f.toJson()], 'scanIds': scanIds};
    return _api.call(
      (d) => id == null ? d.post('/api/customers', data: body) : d.put('/api/customers/$id', data: body),
      (data) => Customer.fromJson(data),
    );
  }

  Future<String> revealAadhaar(String id, String reason) => _api.call(
        (d) => d.post('/api/customers/$id/aadhaar/reveal', data: {'reason': reason}),
        (data) => data['aadhaarNumber'] as String,
      );

  Future<Uint8List> documentFile(String customerId, String documentId) => _api.call(
        (d) => d.get('/api/customers/$customerId/documents/$documentId/file',
            options: Options(responseType: ResponseType.bytes)),
        (data) => Uint8List.fromList(data as List<int>),
      );

  Future<void> deleteDocument(String customerId, String documentId) =>
      _api.call((d) => d.delete('/api/customers/$customerId/documents/$documentId'), (_) {});
}

/// Config page (admin only on the server).
class SettingsRepository {
  SettingsRepository(this._api);
  final ApiClient _api;

  Future<List<PortalInfo>> portals() =>
      _api.call((d) => d.get('/api/settings/portals'), (data) => [for (final p in data) PortalInfo.fromJson(p)]);

  Future<List<PortalAccount>> portalAccounts() => _api.call(
      (d) => d.get('/api/settings/portal-accounts'), (data) => [for (final a in data) PortalAccount.fromJson(a)]);

  /// [body] password: empty keeps the saved one.
  Future<void> savePortalAccount(String? id, Map<String, dynamic> body) => _api.call(
      (d) => id == null
          ? d.post('/api/settings/portal-accounts', data: body)
          : d.put('/api/settings/portal-accounts/$id', data: body),
      (_) {});

  Future<void> deletePortalAccount(String id) => _api.call((d) => d.delete('/api/settings/portal-accounts/$id'), (_) {});

  Future<List<PaymentAccount>> paymentAccounts() => _api.call(
      (d) => d.get('/api/settings/payment-accounts'), (data) => [for (final a in data) PaymentAccount.fromJson(a)]);

  /// [body] accountNumber: empty keeps the saved one.
  Future<void> savePaymentAccount(String? id, Map<String, dynamic> body) => _api.call(
      (d) => id == null
          ? d.post('/api/settings/payment-accounts', data: body)
          : d.put('/api/settings/payment-accounts/$id', data: body),
      (_) {});

  Future<void> deletePaymentAccount(String id) => _api.call((d) => d.delete('/api/settings/payment-accounts/$id'), (_) {});

  /// Every service with its on/off switch.
  Future<List<ServiceActivation>> serviceActivations() => _api.call(
      (d) => d.get('/api/settings/services'), (data) => [for (final s in data) ServiceActivation.fromJson(s)]);

  /// Editor: questions and documents of one service (raw JSON, edited by the screen).
  Future<Map<String, dynamic>> serviceContent(String key) =>
      _api.call((d) => d.get('/api/settings/services/$key/content'), (data) => Map<String, dynamic>.from(data));

  /// Replaces the service's questions and documents. Field errors come back as
  /// questions.N / documents.N.
  Future<void> saveServiceContent(String key, Map<String, dynamic> body) =>
      _api.call((d) => d.put('/api/settings/services/$key/content', data: body), (_) {});

  Future<List<DocumentOwner>> documentOwners() => _api.call((d) => d.get('/api/settings/document-owners'),
      (data) => [for (final o in data) DocumentOwner(o['key'], o['label'])]);

  Future<void> setServiceActive(String key, bool isActive) =>
      _api.call((d) => d.put('/api/settings/services/$key', data: {'isActive': isActive}), (_) {});
}

class ServiceRepository {
  ServiceRepository(this._api);
  final ApiClient _api;

  Future<List<ServiceSummary>> list() =>
      _api.call((d) => d.get('/api/services'), (data) => [for (final s in data) ServiceSummary.fromJson(s)]);

  Future<ServiceDefinition> get(String key) =>
      _api.call((d) => d.get('/api/services/$key'), (data) => ServiceDefinition.fromJson(data));

  /// The documents needed for these answers (decided on the server).
  Future<RequirementsResult> requirements(String key, Map<String, String> answers) => _api.call(
      (d) => d.post('/api/services/$key/requirements', data: {'answers': answers}),
      (data) => RequirementsResult.fromJson(data));
}
