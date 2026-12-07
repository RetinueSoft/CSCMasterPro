import 'dart:js_interop';
import 'dart:typed_data';

@JS('Blob')
extension type _Blob._(JSObject _) implements JSObject {
  external _Blob(JSArray<JSAny> parts, JSObject options);
}

@JS('URL.createObjectURL')
external String _createObjectUrl(JSObject blob);

@JS('window.open')
external void _windowOpen(String url, String target);

/// Opens a PDF in a new browser tab (the web app runs in the browser).
void openPdf(Uint8List bytes) {
  final blob = _Blob([bytes.toJS].toJS, {'type': 'application/pdf'}.jsify() as JSObject);
  _windowOpen(_createObjectUrl(blob), '_blank');
}
