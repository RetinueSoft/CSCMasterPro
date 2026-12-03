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
      [this.whenAnswers = const [], this.frontAndBack = false]);
  factory DocumentRequirement.fromJson(Map<String, dynamic> j) => DocumentRequirement(j['key'], j['name'], j['note'],
      j['optional'] ?? false, j['whenQuestion'], j['whose'] ?? 'applicant', j['whoseLabel'] ?? 'Applicant',
      [for (final a in (j['whenAnswers'] as List?) ?? const []) a as String], j['frontAndBack'] ?? false);
  final List<String> whenAnswers;

  /// Both sides are needed (two upload slots).
  final bool frontAndBack;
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
