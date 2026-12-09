import 'dart:js_interop';
import 'dart:typed_data';

@JS('Blob')
extension type _Blob._(JSObject _) implements JSObject {
  external _Blob(JSArray<JSAny> parts, JSObject options);
}

@JS('URL.createObjectURL')
external String _createObjectUrl(JSObject blob);

@JS('URL.revokeObjectURL')
external void _revokeObjectUrl(String url);

@JS('document.createElement')
external _Anchor _createElement(String tag);

extension type _Anchor._(JSObject _) implements JSObject {
  external set href(String value);
  external set download(String value);
  external void click();
}

/// Saves bytes as a file through the browser's download (the web app runs in the browser).
void saveFile(Uint8List bytes, String fileName, {String mimeType = 'application/octet-stream'}) {
  final url = _createObjectUrl(_Blob([bytes.toJS].toJS, {'type': mimeType}.jsify() as JSObject));
  final a = _createElement('a')
    ..href = url
    ..download = fileName;
  a.click();
  Future.delayed(const Duration(seconds: 30), () => _revokeObjectUrl(url));
}

/// Starts a browser download of [url] (the browser streams it to disk, with its own progress bar).
void openDownload(String url, String fileName) {
  final a = _createElement('a')
    ..href = url
    ..download = fileName;
  a.click();
}
