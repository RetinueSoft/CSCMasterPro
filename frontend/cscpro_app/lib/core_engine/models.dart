// Domain models, mirroring the backend DTOs (CSCMasterPro.Domain/Dtos).

enum FieldSource { aadhaarQr, ocr, operator, portal }

FieldSource _source(String? s) => switch (s) {
      'AadhaarQr' => FieldSource.aadhaarQr,
      'Ocr' => FieldSource.ocr,
      'Portal' => FieldSource.portal,
      _ => FieldSource.operator,
    };

String sourceToJson(FieldSource s) => switch (s) {
      FieldSource.aadhaarQr => 'AadhaarQr',
      FieldSource.ocr => 'Ocr',
      FieldSource.operator => 'Operator',
      FieldSource.portal => 'Portal',
    };

String documentTypeLabel(String type) => switch (type) {
      'AadhaarCard' => 'Aadhaar',
      'PanCard' => 'PAN card',
      'VoterId' => 'Voter ID',
      'RationCard' => 'Ration card',
      'Unknown' => 'Not recognised',
      _ => type,
    };

class FieldInfo {
  FieldInfo(this.key, this.label, this.group);
  factory FieldInfo.fromJson(Map<String, dynamic> j) => FieldInfo(j['key'], j['label'], j['group']);
  final String key;
  final String label;
  final String group;
}

class ExtractedField {
  ExtractedField(this.key, this.value, this.source, this.confidence);
  factory ExtractedField.fromJson(Map<String, dynamic> j) =>
      ExtractedField(j['key'], j['value'], _source(j['source']), (j['confidence'] as num).toDouble());
  final String key;
  final String value;
  final FieldSource source;
  final double confidence;
}

class ScanResult {
  ScanResult({
    required this.fileName,
    required this.scanId,
    required this.documentType,
    required this.qrFound,
    required this.qrSignatureValid,
    required this.aadhaarMasked,
    required this.fullAadhaarRead,
    required this.fields,
    required this.warnings,
    required this.ocrText,
  });

  factory ScanResult.fromJson(String fileName, Map<String, dynamic> j) => ScanResult(
        fileName: fileName,
        scanId: j['scanId'],
        documentType: j['documentType'],
        qrFound: j['qrFound'],
        qrSignatureValid: j['qrSignatureValid'],
        aadhaarMasked: j['aadhaarMasked'],
        fullAadhaarRead: j['fullAadhaarRead'] ?? false,
        fields: [for (final f in j['fields']) ExtractedField.fromJson(f)],
        warnings: [for (final w in j['warnings']) w as String],
        ocrText: j['ocrText'],
      );

  final String fileName;
  final String? scanId;
  final String documentType;
  final bool qrFound;
  final bool? qrSignatureValid;
  final String? aadhaarMasked;
  final bool fullAadhaarRead;
  final List<ExtractedField> fields;
  final List<String> warnings;
  final String? ocrText;
}

class CustomerListItem {
  CustomerListItem(this.id, this.displayName, this.mobile, this.dateOfBirth, this.aadhaarMasked);
  factory CustomerListItem.fromJson(Map<String, dynamic> j) =>
      CustomerListItem(j['id'], j['displayName'], j['mobile'], j['dateOfBirth'], j['aadhaarMasked']);
  final String id;
  final String displayName;
  final String? mobile;
  final String? dateOfBirth;
  final String? aadhaarMasked;
}

class CustomerField {
  CustomerField(this.key, this.value, this.source, this.sourceDocumentId, this.confidence);
  factory CustomerField.fromJson(Map<String, dynamic> j) => CustomerField(
      j['key'], j['value'], _source(j['source']), j['sourceDocumentId'], (j['confidence'] as num?)?.toDouble());
  final String key;
  final String value;
  final FieldSource source;
  final String? sourceDocumentId;
  final double? confidence;
}

class CustomerDocument {
  CustomerDocument(this.id, this.type, this.fileName, this.contentType, this.numberMasked, this.uploadedAt, this.deleteAfter);
  factory CustomerDocument.fromJson(Map<String, dynamic> j) => CustomerDocument(
        j['id'],
        j['type'],
        j['originalFileName'],
        j['contentType'],
        j['documentNumberMasked'],
        DateTime.parse(j['uploadedAt']).toLocal(),
        j['deleteAfter'] == null ? null : DateTime.parse(j['deleteAfter']).toLocal(),
      );
  final String id;
  final String type;
  final String fileName;
  final String contentType;
  final String? numberMasked;
  final DateTime uploadedAt;
  final DateTime? deleteAfter;
}

class Customer {
  Customer(this.id, this.displayName, this.mobile, this.dateOfBirth, this.aadhaarMasked, this.hasFullAadhaar,
      this.fields, this.documents);
  factory Customer.fromJson(Map<String, dynamic> j) => Customer(
        j['id'],
        j['displayName'],
        j['mobile'],
        j['dateOfBirth'],
        j['aadhaarMasked'],
        j['hasFullAadhaar'],
        [for (final f in j['fields']) CustomerField.fromJson(f)],
        [for (final d in j['documents']) CustomerDocument.fromJson(d)],
      );
  final String id;
  final String displayName;
  final String? mobile;
  final String? dateOfBirth;
  final String? aadhaarMasked;
  final bool hasFullAadhaar;
  final List<CustomerField> fields;
  final List<CustomerDocument> documents;

  String? value(String key) => fields.where((f) => f.key == key).firstOrNull?.value;
}

/// One field sent in a save request.
class FieldValue {
  FieldValue(this.key, this.value, this.source, this.sourceDocumentId, this.confidence);
  final String key;
  final String value;
  final FieldSource source;
  final String? sourceDocumentId;
  final double? confidence;

  Map<String, dynamic> toJson() => {
        'key': key,
        'value': value,
        'source': sourceToJson(source),
        'sourceDocumentId': sourceDocumentId,
        'confidence': confidence,
      };
}

// ---------- Config page ----------

class PortalInfo {
  PortalInfo(this.key, this.name, this.defaultLoginUrl);
  factory PortalInfo.fromJson(Map<String, dynamic> j) => PortalInfo(j['key'], j['name'], j['defaultLoginUrl']);
  final String key;
  final String name;
  final String defaultLoginUrl;
}

/// A saved portal login. The password itself never comes back from the server.
class PortalAccount {
  PortalAccount(this.id, this.portalKey, this.label, this.loginUrl, this.userName, this.hasPassword, this.notes, this.isActive);
  factory PortalAccount.fromJson(Map<String, dynamic> j) => PortalAccount(
      j['id'], j['portalKey'], j['label'], j['loginUrl'], j['userName'], j['hasPassword'], j['notes'], j['isActive']);
  final String id;
  final String portalKey;
  final String label;
  final String loginUrl;
  final String userName;
  final bool hasPassword;
  final String? notes;
  final bool isActive;
}

const paymentMethods = {
  'NetBanking': 'Net banking (bank account)',
  'Upi': 'UPI',
  'PortalWallet': 'Portal wallet',
  'Cash': 'Cash at counter',
};

/// A fee-payment account. Only the masked account number comes back.
class PaymentAccount {
  PaymentAccount(this.id, this.label, this.method, this.bankName, this.accountHolder, this.accountNumberMasked, this.ifsc,
      this.netBankingUserIdMasked, this.upiId, this.walletPortalKey, this.isDefault, this.isActive, this.notes);
  factory PaymentAccount.fromJson(Map<String, dynamic> j) => PaymentAccount(
      j['id'],
      j['label'],
      j['method'],
      j['bankName'],
      j['accountHolder'],
      j['accountNumberMasked'],
      j['ifsc'],
      j['netBankingUserIdMasked'],
      j['upiId'],
      j['walletPortalKey'],
      j['isDefault'],
      j['isActive'],
      j['notes']);
  final String id;
  final String label;
  final String method;
  final String? bankName;
  final String? accountHolder;
  final String? accountNumberMasked;
  final String? ifsc;
  final String? netBankingUserIdMasked;
  final String? upiId;
  final String? walletPortalKey;
  final bool isDefault;
  final bool isActive;
  final String? notes;
}

// ---------- Services ----------

class ServiceSummary {
  ServiceSummary(this.key, this.code, this.name, this.category, this.description, this.departmentCharge,
      this.serviceCharge, this.chargeNote, this.questionCount, this.alwaysNeededDocuments, this.verified);
  factory ServiceSummary.fromJson(Map<String, dynamic> j) => ServiceSummary(
      j['key'],
      j['code'],
      j['name'],
      j['category'],
      j['description'],
      (j['departmentCharge'] as num?)?.toDouble(),
      (j['serviceCharge'] as num?)?.toDouble(),
      j['chargeNote'],
      j['questionCount'],
      j['alwaysNeededDocuments'],
      j['verified']);
  final String key;
  final String code;
  final String name;
  final String category;
  final String description;
  final double? departmentCharge;
  final double? serviceCharge;
  final String? chargeNote;
  final int questionCount;
  final int alwaysNeededDocuments;
  final bool verified;
}

class AnswerOption {
  AnswerOption(this.value, this.label);
  final String value;
  final String label;
}

class ServiceQuestion {
  ServiceQuestion(this.key, this.text, this.options);
  factory ServiceQuestion.fromJson(Map<String, dynamic> j) => ServiceQuestion(
      j['key'], j['text'], [for (final o in j['options']) AnswerOption(o['value'], o['label'])]);
  final String key;
  final String text;
  final List<AnswerOption> options;
}

class DocumentRequirement {
  DocumentRequirement(this.key, this.name, this.note, this.optional, this.whenQuestion, this.whose, this.whoseLabel,
      [this.whenAnswers = const [], this.frontAndBack = false, this.stage = 'start', this.stageLabel = 'At the start']);
  factory DocumentRequirement.fromJson(Map<String, dynamic> j) => DocumentRequirement(j['key'], j['name'], j['note'],
      j['optional'] ?? false, j['whenQuestion'], j['whose'] ?? 'applicant', j['whoseLabel'] ?? 'Applicant',
      [for (final a in (j['whenAnswers'] as List?) ?? const []) a as String], j['frontAndBack'] ?? false,
      j['stage'] ?? 'start', j['stageLabel'] ?? 'At the start');
  final List<String> whenAnswers;

  /// Both sides are needed (two upload slots).
  final bool frontAndBack;

  /// When it is uploaded: 'start' or 'before_payment' (e.g. the signed self declaration).
  final String stage;
  final String stageLabel;
  final String key;
  final String name;
  final String? note;
  final bool optional;
  final String? whenQuestion;

  /// Whose document it is (applicant, family, husband, deceased, ...).
  final String whose;
  final String whoseLabel;
}

class ServiceDefinition {
  ServiceDefinition(this.summary, this.questions, this.documents);
  factory ServiceDefinition.fromJson(Map<String, dynamic> j) => ServiceDefinition(
        ServiceSummary.fromJson({...j, 'questionCount': 0, 'alwaysNeededDocuments': 0}),
        [for (final q in j['questions']) ServiceQuestion.fromJson(q)],
        [for (final d in j['documents']) DocumentRequirement.fromJson(d)],
      );
  final ServiceSummary summary;
  final List<ServiceQuestion> questions;
  final List<DocumentRequirement> documents;
}

class RequirementsResult {
  RequirementsResult(this.documents, this.unansweredQuestions);
  factory RequirementsResult.fromJson(Map<String, dynamic> j) => RequirementsResult(
      [for (final d in j['documents']) DocumentRequirement.fromJson(d)],
      [for (final q in j['unansweredQuestions']) q as String]);
  final List<DocumentRequirement> documents;
  final List<String> unansweredQuestions;
}

/// Row on the Config page's Services tab.
class ServiceActivation {
  ServiceActivation(this.key, this.code, this.name, this.category, this.isActive, this.isVerified, this.questionCount,
      this.documentCount);
  factory ServiceActivation.fromJson(Map<String, dynamic> j) => ServiceActivation(j['key'], j['code'], j['name'],
      j['category'], j['isActive'], j['isVerified'] ?? false, j['questionCount'] ?? 0, j['documentCount'] ?? 0);
  final String key;
  final String code;
  final String name;
  final String category;
  final bool isActive;
  final bool isVerified;
  final int questionCount;
  final int documentCount;
}

class DocumentOwner {
  DocumentOwner(this.key, this.label);
  final String key;
  final String label;
}

// ---------- Applications and upload ----------

class UploadedDocument {
  UploadedDocument(this.id, this.fileName, this.contentType, this.detectedType, this.aadhaarMasked, this.fields,
      this.warnings, this.uploadedAt, [this.ocrText, this.fullAadhaarKnown = false, this.onShopPc = false]);
  factory UploadedDocument.fromJson(Map<String, dynamic> j) => UploadedDocument(
        j['id'],
        j['fileName'],
        j['contentType'],
        j['detectedType'],
        j['aadhaarMasked'],
        [for (final f in j['fields']) ExtractedField.fromJson(f)],
        [for (final w in j['warnings']) w as String],
        DateTime.parse(j['uploadedAt']).toLocal(),
        j['ocrText'],
        j['fullAadhaarKnown'] ?? false,
        j['onShopPc'] ?? false,
      );

  /// The image is kept by the Shop Agent on the shop PC; it opens in the agent's window.
  final bool onShopPc;

  /// The full Aadhaar number is stored (encrypted) for this upload.
  final bool fullAadhaarKnown;

  /// Text read from the image (Aadhaar numbers masked); null when not read.
  final String? ocrText;
  final String id;
  final String fileName;
  final String contentType;
  final String detectedType;
  final String? aadhaarMasked;
  final List<ExtractedField> fields;
  final List<String> warnings;
  final DateTime uploadedAt;
}

/// One upload slot: a document, or one side (Front / Back) of a two-sided one.
class UploadSlot {
  UploadSlot(this.documentKey, this.side, this.name, this.note, this.whose, this.whoseLabel, this.optional, this.upload,
      [this.stage = 'start', this.ocr = true]);
  factory UploadSlot.fromJson(Map<String, dynamic> j) => UploadSlot(j['documentKey'], j['side'], j['name'], j['note'],
      j['whose'], j['whoseLabel'], j['optional'], j['upload'] == null ? null : UploadedDocument.fromJson(j['upload']),
      j['stage'] ?? 'start', j['ocr'] ?? true);
  /// Read (OCR) when uploaded; off: a picture only (nothing to check but the picture).
  final bool ocr;
  final String stage; // start / before_payment
  final String documentKey;
  final String side; // Single / Front / Back
  final String name;
  final String? note;
  final String whose;
  final String whoseLabel;
  final bool optional;
  final UploadedDocument? upload;
}

class Application {
  Application(this.id, this.serviceKey, this.serviceCode, this.serviceName, this.status, this.slots, this.requiredSlots,
      this.requiredUploaded, this.aadhaarMasked, this.fullAadhaarKnown, this.canNumber, this.shopPcFolders, this.hasPortalForm,
      [this.documentsCompleted = false, this.alreadyApplied = false, this.portalStage = 'None', this.mobile, this.folderName]);
  factory Application.fromJson(Map<String, dynamic> j) => Application(j['id'], j['serviceKey'], j['serviceCode'],
      j['serviceName'], j['status'], [for (final s in j['slots']) UploadSlot.fromJson(s)], j['requiredSlots'],
      j['requiredUploaded'], j['aadhaarMasked'], j['fullAadhaarKnown'] ?? false, j['canNumber'],
      [for (final f in j['shopPcFolders'] ?? []) (path: f['path'] as String, pc: f['pc'] as String?)], j['hasPortalForm'] ?? false,
      j['documentsCompleted'] ?? false, j['alreadyApplied'] ?? false, j['portalStage'] ?? 'None', j['mobile'], j['folderName']);
  /// The application's folder name ("2026-12-05_PRT_3f2a9c1d"): the same on the server and in the Shop Agent's folder.
  final String? folderName;
  /// The applicant's mobile number (given at step 1, or the CAN's from e-Sevai).
  final String? mobile;
  /// How far it has got on e-Sevai (see portalStageLabel).
  final String portalStage;
  /// e-Sevai said this service was already applied for with this CAN: open the saved application.
  final bool alreadyApplied;
  /// The operator pressed Complete on the documents step.
  final bool documentsCompleted;

  /// From the uploaded Aadhaar; the full number never comes to the screen.
  final String? aadhaarMasked;
  final bool fullAadhaarKnown;

  /// The CAN picked in the CAN step.
  final String? canNumber;

  /// Where shop PCs keep the full pictures of the uploads, with the PC's name.
  final List<({String path, String? pc})> shopPcFolders;

  /// The robot can fill this service's application form on the portal (after the CAN).
  final bool hasPortalForm;
  final String id;
  final String serviceKey;
  final String serviceCode;
  final String serviceName;
  final String status;
  final List<UploadSlot> slots;
  final int requiredSlots;
  final int requiredUploaded;
}

class ApplicationListItem {
  ApplicationListItem(this.id, this.serviceCode, this.serviceName, this.status, this.requiredSlots, this.requiredUploaded,
      this.createdAt, [this.portalStage = 'None', this.applicantName, this.mobile, this.pcName]);
  factory ApplicationListItem.fromJson(Map<String, dynamic> j) => ApplicationListItem(j['id'], j['serviceCode'],
      j['serviceName'], j['status'], j['requiredSlots'], j['requiredUploaded'], DateTime.parse(j['createdAt']).toLocal(),
      j['portalStage'] ?? 'None', j['applicantName'], j['mobile'], j['pcName']);
  /// The shop PC (agent key name) the application was started on.
  final String? pcName;
  final String? mobile;
  /// How far it has got on e-Sevai (see portalStageLabel).
  final String portalStage;
  final String? applicantName;
  final String id;
  final String serviceCode;
  final String serviceName;
  final String status;
  final int requiredSlots;
  final int requiredUploaded;
  final DateTime createdAt;
}

/// The application's progress on e-Sevai, in order.
const portalStages = ['None', 'CanRegistered', 'ServiceApplied', 'DocumentsUploaded', 'PaymentMade', 'Complete'];

String portalStageLabel(String s) => switch (s) {
      'None' => 'Not started on e-Sevai',
      'CanRegistered' => 'CAN registered',
      'ServiceApplied' => 'Service applied',
      'DocumentsUploaded' => 'Documents uploaded',
      'PaymentMade' => 'Payment made',
      'Complete' => 'Complete',
      _ => s,
    };

String applicationStatusLabel(String s) => switch (s) {
      'Draft' => 'Uploading documents',
      'DocumentsReady' => 'Documents ready',
      'Filling' => 'Filling the portal',
      'WaitingForOperator' => 'Waiting for operator',
      'Submitted' => 'Submitted',
      'Delivered' => 'Delivered',
      'Billed' => 'Billed',
      'Cancelled' => 'Cancelled',
      _ => s,
    };

/// The portal robot's state (login).
class RobotStatus {
  RobotStatus(this.state, this.message, this.captchaVersion, this.visible, [this.openServiceCode, this.waitingForOtp = false, this.alreadyApplied = false]);
  factory RobotStatus.fromJson(Map<String, dynamic> j) => RobotStatus(
      j['state'], j['message'], j['captchaVersion'], j['visible'] ?? false, j['openServiceCode'], j['waitingForOtp'] ?? false, j['alreadyApplied'] ?? false);

  /// The portal sent the citizen an OTP (picking a CAN); the operator types it in the app.
  final bool waitingForOtp;

  /// e-Sevai says this service was already applied for with the CAN: the saved application is opened.
  final bool alreadyApplied;

  /// The service whose form the robot has open on the portal (e.g. REV-103).
  final String? openServiceCode;
  final String state; // NotStarted / Opening / WaitingForCaptcha / CheckingCaptcha / LoggedIn / Failed / Closed
  final String message;

  /// Changes every time a new CAPTCHA picture is ready; null when there is none.
  final int? captchaVersion;

  /// The robot browser window is visible on the PC (Show browser).
  final bool visible;
}

// ---------- CAN step ----------

/// One CAN found for the Aadhaar, with the portal's own columns.
class CanRow {
  CanRow(this.index, this.cells, this.canNumber);
  factory CanRow.fromJson(Map<String, dynamic> j) =>
      CanRow(j['index'], [for (final c in j['cells']) c as String], j['canNumber']);
  final int index;
  final List<String> cells;
  final String? canNumber;
}

class CanSearchResult {
  CanSearchResult(this.message, this.headers, this.rows, this.noRecord);
  factory CanSearchResult.fromJson(Map<String, dynamic> j) => CanSearchResult(j['message'],
      [for (final h in j['headers']) h as String], [for (final r in j['rows']) CanRow.fromJson(r)], j['noRecord']);
  final String message;
  final List<String> headers;
  final List<CanRow> rows;
  final bool noRecord;
}

/// The Shop Agent on the shop PC (connected to the server or not).
/// One shop PC's agent in Config > Storage (each PC has its own key, folder and robot).
class AgentSummary {
  AgentSummary(this.id, this.name, this.machine, this.online, this.folder, this.version, this.hasEdge, this.legacy, this.revoked);
  factory AgentSummary.fromJson(Map<String, dynamic> j) => AgentSummary(j['id'], j['name'] ?? '', j['machine'], j['online'] ?? false,
      j['folder'], j['version'], j['hasEdge'] ?? false, j['legacy'] ?? false, j['revoked'] ?? false);
  final String id;
  final String name;
  final String? machine;
  final bool online;
  final String? folder;
  final String? version;
  final bool hasEdge;
  final bool legacy;
  final bool revoked;
}

class AgentStatus {
  AgentStatus(this.online, this.machineName, this.folder, this.folderWritable, this.version, [this.label, this.hasEdge = false]);
  factory AgentStatus.fromJson(Map<String, dynamic> j) =>
      AgentStatus(j['online'] ?? false, j['machineName'], j['folder'], j['folderWritable'] ?? false, j['version'], j['label'], j['hasEdge'] ?? false);
  final String? label;
  final bool hasEdge;
  final bool online;
  final String? machineName;
  final String? folder;
  final bool folderWritable;
  final String? version;
}

/// A portal form shown in the app (CAN registration): fields with the portal's own choices.
/// stage: edit > otp > register > done.
class PortalForm {
  PortalForm(this.fields, this.stage, this.message, this.canNumber, [this.savedHeaders = const [], this.savedRows = const []]);
  factory PortalForm.fromJson(Map<String, dynamic> j) => PortalForm(
      [for (final f in j['fields'] ?? []) PortalFormField.fromJson(f)], j['stage'], j['message'] ?? '', j['canNumber'],
      [for (final h in j['savedHeaders'] ?? []) h as String],
      [for (final r in j['savedRows'] ?? []) CanRow(r['index'], [for (final c in r['cells']) c as String], null)]);
  /// Stage "pick-saved": e-Sevai's saved applications to pick one from (index = row in e-Sevai's list).
  final List<String> savedHeaders;
  final List<CanRow> savedRows;
  final List<PortalFormField> fields;
  final String stage;
  final String message;
  final String? canNumber;
}

class PortalFormField {
  PortalFormField(this.name, this.label, this.kind, this.value, this.options, this.required,
      [this.readOnly = false, this.shownWhen]);
  factory PortalFormField.fromJson(Map<String, dynamic> j) => PortalFormField(
        j['name'],
        j['label'],
        j['kind'],
        j['value'],
        j['options'] == null ? null : [for (final o in j['options']) FormOption(o['value'], o['text'])],
        j['required'] ?? false,
        j['readOnly'] ?? false,
        j['shownWhen'],
      );

  /// "field=Text": shown only while that field's chosen option starts with Text (e.g. the
  /// certificate number when "family member has a certificate" is Yes).
  final String? shownWhen;

  /// Shown for checking only (the portal has it, e.g. from the CAN).
  final bool readOnly;
  final String name;
  final String label;
  final String kind; // text, digits, select, date, check
  final String? value;
  final List<FormOption>? options;
  final bool required;
}

class FormOption {
  FormOption(this.value, this.text);
  final String value;
  final String text;
}

/// Step 5: e-Sevai's document types and the application's files for them.
class PortalDocuments {
  PortalDocuments(this.rows, this.message);
  factory PortalDocuments.fromJson(Map<String, dynamic> j) =>
      PortalDocuments([for (final r in j['rows']) PortalDocumentRow.fromJson(r)], j['message'] ?? '');
  final List<PortalDocumentRow> rows;
  final String message;
}

class PortalDocumentRow {
  PortalDocumentRow(this.portalText, this.slot, this.uploadIds, this.fileNames, this.documentNumber, this.uploaded, this.problem);
  factory PortalDocumentRow.fromJson(Map<String, dynamic> j) => PortalDocumentRow(j['portalText'], j['slot'],
      [for (final id in j['uploadIds']) id as String], j['fileNames'], j['documentNumber'], j['uploaded'] ?? false, j['problem']);
  final String portalText;
  final String? slot;
  final List<String> uploadIds;
  final String? fileNames;
  final String? documentNumber;
  final bool uploaded;
  final String? problem;
}
