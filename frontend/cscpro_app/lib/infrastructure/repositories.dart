import 'dart:convert';
import 'dart:typed_data';
import 'dart:ui' show Rect;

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

class ApplicationRepository {
  ApplicationRepository(this._api);
  final ApiClient _api;

  Future<List<ApplicationListItem>> list() => _api.call(
      (d) => d.get('/api/applications'), (data) => [for (final a in data) ApplicationListItem.fromJson(a)]);

  Future<Application> create(String serviceKey, Map<String, String> answers) => _api.call(
      (d) => d.post('/api/applications', data: {'serviceKey': serviceKey, 'answers': answers}),
      (data) => Application.fromJson(data));

  Future<Application> get(String id) =>
      _api.call((d) => d.get('/api/applications/$id'), (data) => Application.fromJson(data));

  Future<Application> upload(String id, UploadSlot slot, String fileName, Uint8List bytes) => _api.call(
      (d) => d.post('/api/applications/$id/documents/${slot.documentKey}/${slot.side}',
          data: FormData.fromMap({'file': MultipartFile.fromBytes(bytes, filename: fileName)})),
      (data) => Application.fromJson(data));

  /// Deletes the application with its uploads (after the operator confirmed twice).
  Future<void> deleteApplication(String id) => _api.call((d) => d.delete('/api/applications/$id'), (_) {});

  /// The e-Sevai status set by hand (a step done outside the app); [note] says why.
  Future<Application> setStage(String id, String stage, String note) => _api.call(
      (d) => d.put('/api/applications/$id/stage', data: {'stage': stage, 'note': note}), (data) => Application.fromJson(data));

  /// The acknowledgement after payment was printed: the application is Complete.
  Future<Application> printed(String id) => _api.call(
      (d) => d.post('/api/applications/$id/stage/printed'), (data) => Application.fromJson(data));

  /// Step 1 done: all documents uploaded and checked; the operator pressed Complete.
  Future<Application> completeDocuments(String id) => _api.call(
      (d) => d.post('/api/applications/$id/documents/complete'), (data) => Application.fromJson(data));

  /// The applicant's mobile number, given or corrected by the operator.
  Future<Application> setMobile(String id, String mobile) => _api.call(
      (d) => d.put('/api/applications/$id/mobile', data: {'mobile': mobile}), (data) => Application.fromJson(data));

  /// The operator pressed "Pay by Cash on e-Sevai": e-Sevai's message and its result page (PNG) to print.
  Future<(String, Uint8List)> payOnEsevai(String id) => _api.call(
      (d) => d.post('/api/applications/$id/portal-documents/pay', options: Options(receiveTimeout: const Duration(minutes: 3))),
      (data) => (data['message'] as String, base64Decode(data['receipt'] as String)));

  /// English-to-Tamil typing: Tamil spellings for the word being typed (the last one: as typed).
  Future<List<String>> tamilSuggestions(String word) => _api.call(
      (d) => d.get('/api/typing/tamil', queryParameters: {'text': word}),
      (data) => [for (final s in data as List) s as String]);

  /// A scanned page with several proofs: where the cards are on it (fractions of the page).
  Future<List<Rect>> findScanPieces(String id, String fileName, Uint8List bytes) => _api.call(
      (d) => d.post('/api/applications/$id/scan-page/find',
          data: FormData.fromMap({'file': MultipartFile.fromBytes(bytes, filename: fileName)})),
      (data) => [
            for (final b in data as List)
              Rect.fromLTWH((b['x'] as num).toDouble(), (b['y'] as num).toDouble(), (b['w'] as num).toDouble(), (b['h'] as num).toDouble()),
          ]);

  /// Cuts the pieces out of the scanned page and saves each in its document slot.
  Future<Application> splitScanPage(String id, String fileName, Uint8List bytes, List<Map<String, dynamic>> pieces) => _api.call(
      (d) => d.post('/api/applications/$id/scan-page/split',
          data: FormData.fromMap({'file': MultipartFile.fromBytes(bytes, filename: fileName), 'pieces': jsonEncode(pieces)}),
          options: Options(receiveTimeout: const Duration(minutes: 3))),
      (data) => Application.fromJson(data));

  /// The operator names this application's folder on the shop PC (Print); empty = the automatic name.
  /// mode: null = set it (refused when another application has the name), 'check', 'replace' (take the name over) or
  /// 'number' (the name or the first free "name 2", "name 3" ...; [exclude] = folders already on the shop PC).
  Future<Application> setFolderName(String id, String name, {String? mode, List<String> exclude = const []}) => _api.call(
      (d) => d.put('/api/applications/$id/folder-name', data: {'name': name, 'mode': mode, 'exclude': exclude}),
      (data) => Application.fromJson(data));

  /// Print services: the pieces cut out of the scanned page and turned, as pictures (nothing is saved).
  Future<List<Uint8List>> cutScanPieces(String id, String fileName, Uint8List bytes, List<Map<String, dynamic>> pieces) => _api.call(
      (d) => d.post('/api/applications/$id/scan-page/cut',
          data: FormData.fromMap({'file': MultipartFile.fromBytes(bytes, filename: fileName), 'pieces': jsonEncode(pieces)}),
          options: Options(receiveTimeout: const Duration(minutes: 3))),
      (data) => [for (final p in data['pieces'] as List) base64Decode(p as String)]);

  /// Upload through the Shop Agent: the file dialog opens on the shop PC and the image
  /// stays there. Waits while the operator picks the file (up to 5 minutes).
  Future<Application> uploadViaAgent(String id, UploadSlot slot) => _api.call(
      (d) => d.post('/api/applications/$id/agent/upload',
          data: {'documentKey': slot.documentKey, 'side': slot.side},
          options: Options(receiveTimeout: const Duration(minutes: 6))),
      (data) => Application.fromJson(data));

  /// Opens an upload kept on the shop PC in the agent's viewer window.
  Future<void> viewOnAgent(String id, String uploadId) => _api.call(
      (d) => d.post('/api/applications/$id/files/$uploadId/agent/view'), (_) {});

  Future<Application> remove(String id, UploadSlot slot) => _api.call(
      (d) => d.delete('/api/applications/$id/documents/${slot.documentKey}/${slot.side}'),
      (data) => Application.fromJson(data));

  /// The operator's corrections to what was read from one upload (empty value = remove).
  /// [aadhaarNumber]: for Aadhaar uploads, the full number typed (null = unchanged).
  Future<Application> correctFields(String id, String uploadId, Map<String, String> fields, {String? aadhaarNumber}) =>
      _api.call(
          (d) => d.put('/api/applications/$id/files/$uploadId/fields', data: {
                'fields': [for (final e in fields.entries) {'key': e.key, 'value': e.value}],
                'aadhaarNumber': aadhaarNumber,
              }),
          (data) => Application.fromJson(data));

  /// Read one upload again, turned as shown (quarter turns clockwise); stored upright.
  /// [angle]: degrees more (either way) to straighten a tilted picture.
  /// [crop]: the part to keep, as fractions of the picture after it is turned.
  Future<Application> reread(String id, String uploadId, int quarterTurns, {bool turnOnly = false, double angle = 0, Rect? crop}) => _api.call(
      (d) => d.post('/api/applications/$id/files/$uploadId/reread', data: {
            'quarterTurns': quarterTurns,
            'turnOnly': turnOnly,
            'angle': angle,
            if (crop != null) ...{'cropX': crop.left, 'cropY': crop.top, 'cropW': crop.width, 'cropH': crop.height},
          }),
      (data) => Application.fromJson(data));

  /// Shows the full Aadhaar of one upload once (reason required; logged).
  Future<String> revealUploadAadhaar(String id, String uploadId, String reason) => _api.call(
      (d) => d.post('/api/applications/$id/files/$uploadId/aadhaar/reveal', data: {'reason': reason}),
      (data) => data['aadhaarNumber'] as String);

  /// CAN step: search by Aadhaar (empty = the number read from the uploaded Aadhaar).
  Future<CanSearchResult> searchCan(String id, String? aadhaar) => _api.call(
      (d) => d.post('/api/applications/$id/can/search', data: {'aadhaar': aadhaar}),
      (data) => CanSearchResult.fromJson(data));

  Future<RobotStatus> selectCan(String id, int index) => _api.call(
      (d) => d.post('/api/applications/$id/can/select', data: {'index': index}), (data) => RobotStatus.fromJson(data));

  /// The citizen's OTP for the picked CAN.
  Future<RobotStatus> confirmSelectOtp(String id, String otp) => _api.call(
      (d) => d.post('/api/applications/$id/can/select/otp', data: {'otp': otp}), (data) => RobotStatus.fromJson(data));

  /// Opens e-Sevai's CAN registration form; returns its fields with the portal's choices and
  /// the values from the application (reading every list takes a while).
  Future<PortalForm> openCanRegistration(String id) => _api.call(
      (d) => d.post('/api/applications/$id/can/register', options: Options(receiveTimeout: const Duration(minutes: 3))),
      (data) => PortalForm.fromJson(data));

  /// A list changed in the app: the lists after it, as the portal has them now.
  Future<List<PortalFormField>> chooseCanOption(String id, String field, String value) => _api.call(
      (d) => d.post('/api/applications/$id/can/register/choose', data: {'field': field, 'value': value}),
      (data) => [for (final f in data) PortalFormField.fromJson(f)]);

  /// Fill e-Sevai with the checked details and send the OTP.
  Future<PortalForm> fillCanRegistration(String id, Map<String, String> values) => _api.call(
      (d) => d.post('/api/applications/$id/can/register/fill',
          data: {'values': values}, options: Options(receiveTimeout: const Duration(minutes: 3))),
      (data) => PortalForm.fromJson(data));

  /// Wrong or expired OTP: e-Sevai's Generate OTP is pressed again.
  Future<PortalForm> resendCanOtp(String id) => _api.call(
      (d) => d.post('/api/applications/$id/can/register/otp/resend', options: Options(receiveTimeout: const Duration(minutes: 2))),
      (data) => PortalForm.fromJson(data));

  Future<PortalForm> confirmCanOtp(String id, String otp) => _api.call(
      (d) => d.post('/api/applications/$id/can/register/otp', data: {'otp': otp}), (data) => PortalForm.fromJson(data));

  /// The service's application form on e-Sevai (after the CAN): its fields and lists.
  Future<PortalForm> openServiceForm(String id) => _api.call(
      (d) => d.post('/api/applications/$id/service-form', options: Options(receiveTimeout: const Duration(minutes: 3))),
      (data) => PortalForm.fromJson(data));

  /// The saved application on e-Sevai (the service was already applied for with the CAN), as it is.
  /// [row]: the saved application picked in the app (after stage "pick-saved").
  Future<PortalForm> openSavedApplication(String id, {int? row}) => _api.call(
      (d) => d.post('/api/applications/$id/service-form/saved',
          queryParameters: {'row': ?row}, options: Options(receiveTimeout: const Duration(minutes: 3))),
      (data) => PortalForm.fromJson(data));

  Future<List<PortalFormField>> chooseServiceFormOption(String id, String field, String value) => _api.call(
      (d) => d.post('/api/applications/$id/service-form/choose', data: {'field': field, 'value': value}),
      (data) => [for (final f in data) PortalFormField.fromJson(f)]);

  Future<PortalForm> fillServiceForm(String id, Map<String, String> values) => _api.call(
      (d) => d.post('/api/applications/$id/service-form/fill',
          data: {'values': values}, options: Options(receiveTimeout: const Duration(minutes: 3))),
      (data) => PortalForm.fromJson(data));

  /// Step 5: e-Sevai's document types and the application's files for them.
  Future<PortalDocuments> portalDocuments(String id) => _api.call(
      (d) => d.get('/api/applications/$id/portal-documents'), (data) => PortalDocuments.fromJson(data));

  /// The file as it will go to e-Sevai (joined, made small), to check it is readable.
  /// [raw]: the whole picture (to place a photo's frame); [crop]: the photo's frame "x,y,w,h".
  Future<Uint8List> portalDocumentPreview(String id, List<String> uploadIds,
          {String? doc, String? crop, bool raw = false}) => _api.call(
      (d) => d.get('/api/applications/$id/portal-documents/preview',
          queryParameters: {'ids': uploadIds.join(','), 'doc': ?doc, 'crop': ?crop, if (raw) 'raw': true}, options: Options(responseType: ResponseType.bytes)),
      (data) => Uint8List.fromList(data as List<int>));

  /// e-Sevai's self-declaration form (the robot presses its download link), to print and sign.
  Future<Uint8List> selfDeclarationForm(String id) => _api.call(
      (d) => d.get('/api/applications/$id/portal-documents/self-declaration',
          options: Options(responseType: ResponseType.bytes, receiveTimeout: const Duration(minutes: 1))),
      (data) => Uint8List.fromList(data as List<int>));

  /// Uploads the documents to e-Sevai (each takes a while); [goToPayment] then opens e-Sevai's payment page.
  Future<PortalDocuments> uploadPortalDocuments(String id, List<PortalDocumentRow> rows, Map<String, String> numbers,
          {bool goToPayment = false, Map<String, String> crops = const {}}) => _api.call(
      (d) => d.post('/api/applications/$id/portal-documents/upload',
          data: {
            'items': [
              for (final r in rows) {'portalText': r.portalText, 'uploadIds': r.uploadIds, 'documentNumber': numbers[r.portalText] ?? '', 'crop': crops[r.portalText]}
            ],
            'goToPayment': goToPayment,
          },
          options: Options(receiveTimeout: const Duration(minutes: 6))),
      (data) => PortalDocuments.fromJson(data));

  /// The operator pressed "Submit on e-Sevai".
  Future<PortalForm> submitServiceForm(String id) => _api.call(
      (d) => d.post('/api/applications/$id/service-form/submit', options: Options(receiveTimeout: const Duration(minutes: 2))),
      (data) => PortalForm.fromJson(data));

  /// The operator pressed "Register on e-Sevai".
  Future<PortalForm> submitCanRegistration(String id) => _api.call(
      (d) => d.post('/api/applications/$id/can/register/submit'), (data) => PortalForm.fromJson(data));

  Future<Uint8List> file(String id, String uploadId) => _api.call(
      (d) => d.get('/api/applications/$id/files/$uploadId', options: Options(responseType: ResponseType.bytes)),
      (data) => Uint8List.fromList(data as List<int>));
}

class PortalRepository {
  PortalRepository(this._api);
  final ApiClient _api;

  /// Opens the portal login in a browser window on the shop PC; the operator types the CAPTCHA.
  /// [fresh]: close the robot's e-Sevai window and log in again in a new one.
  Future<RobotStatus> login(String portalKey, {bool fresh = false}) => _api.call(
      (d) => d.post('/api/portals/$portalKey/login', queryParameters: {if (fresh) 'fresh': true}), (data) => RobotStatus.fromJson(data));

  Future<RobotStatus> session(String portalKey) =>
      _api.call((d) => d.get('/api/portals/$portalKey/session'), (data) => RobotStatus.fromJson(data));

  /// The CAPTCHA picture from the hidden browser.
  Future<Uint8List> captcha(String portalKey) => _api.call(
      (d) => d.get('/api/portals/$portalKey/captcha', options: Options(responseType: ResponseType.bytes)),
      (data) => Uint8List.fromList(data as List<int>));

  /// What the operator read from the picture; the robot puts it in and presses Login.
  Future<RobotStatus> submitCaptcha(String portalKey, String text) => _api.call(
      (d) => d.post('/api/portals/$portalKey/captcha', data: {'text': text}), (data) => RobotStatus.fromJson(data));

  Future<RobotStatus> newCaptcha(String portalKey) =>
      _api.call((d) => d.post('/api/portals/$portalKey/captcha/new'), (data) => RobotStatus.fromJson(data));

  /// A picture of what the hidden browser shows now.
  /// Records the fields of the form on the robot's page (admin); returns the file it wrote.
  Future<String> recordForm(String portalKey) =>
      _api.call((d) => d.post('/api/portals/$portalKey/record/form'), (data) => data as String);

  Future<Uint8List> screen(String portalKey) => _api.call(
      (d) => d.get('/api/portals/$portalKey/screen', options: Options(responseType: ResponseType.bytes)),
      (data) => Uint8List.fromList(data as List<int>));

  /// Robot browser: hidden (default) or a visible window for testing. Used from the next login.
  Future<bool> robotHidden() => _api.call((d) => d.get('/api/portals/robot-mode'), (data) => data['hidden'] as bool);

  Future<bool> setRobotHidden(bool hidden) => _api.call(
      (d) => d.put('/api/portals/robot-mode', data: {'hidden': hidden}), (data) => data['hidden'] as bool);

  /// After login: open this service's (blank) form on the portal.
  Future<RobotStatus> openService(String portalKey, String serviceKey) => _api.call(
      (d) => d.post('/api/portals/$portalKey/open-service', data: {'serviceKey': serviceKey}),
      (data) => RobotStatus.fromJson(data));

  /// Reopen the robot's page in a visible window on the PC.
  Future<RobotStatus> show(String portalKey) =>
      _api.call((d) => d.post('/api/portals/$portalKey/show'), (data) => RobotStatus.fromJson(data));
}

/// The Shop Agent: status, its key and its folder (Config > Storage).
class AgentRepository {
  AgentRepository(this._api);
  final ApiClient _api;

  Future<AgentStatus> status() => _api.call((d) => d.get('/api/agent/status'), (data) => AgentStatus.fromJson(data));

  /// Every shop PC's agent of this shop (each has its own key, folder and robot).
  Future<List<AgentSummary>> agents() =>
      _api.call((d) => d.get('/api/agent/agents'), (data) => [for (final a in data as List) AgentSummary.fromJson(a)]);

  /// A key of its own for one more shop PC, shown once (admin): the installer key is address + this key.
  Future<String> createAgent(String name) =>
      _api.call((d) => d.post('/api/agent/agents', data: {'name': name}), (data) => data['key'] as String);

  Future<void> renameAgent(String id, String name) =>
      _api.call((d) => d.put('/api/agent/agents/$id', data: {'name': name}), (_) {});

  /// This PC's key stops working at once (admin); the other PCs are not touched.
  Future<void> revokeAgent(String id) => _api.call((d) => d.delete('/api/agent/agents/$id'), (_) {});

  /// Removes a revoked PC's key for good (admin).
  Future<void> deleteAgent(String id) => _api.call((d) => d.delete('/api/agent/agents/$id/permanent'), (_) {});

  /// A new shared key for all PCs, shown once (admin).
  Future<String> createKey() => _api.call((d) => d.post('/api/agent/key'), (data) => data['key'] as String);

  /// The images folder of one shop PC (saved on that PC's own agent, so it must be online).
  Future<void> setAgentFolder(String id, String folder) =>
      _api.call((d) => d.put('/api/agent/agents/$id/folder', data: {'folder': folder}), (_) {});

  Future<AgentStatus> setFolder(String folder) =>
      _api.call((d) => d.put('/api/agent/folder', data: {'folder': folder}), (data) => AgentStatus.fromJson(data));
}
