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

/// Opens a picture (e.g. e-Sevai's acknowledgement) in a new tab and the browser's Print.
void printImage(Uint8List png) {
  final blob = _Blob([png.toJS].toJS, {'type': 'image/png'}.jsify() as JSObject);
  final url = _createObjectUrl(blob);
  final html = '<html><head><title>e-Sevai acknowledgement</title></head>'
      '<body style="margin:0"><img src="$url" style="width:100%" onload="window.print()"></body></html>';
  final page = _Blob([html.toJS].toJS, {'type': 'text/html'}.jsify() as JSObject);
  _windowOpen(_createObjectUrl(page), '_blank');
}
