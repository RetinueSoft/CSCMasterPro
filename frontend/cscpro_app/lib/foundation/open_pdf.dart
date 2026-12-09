import 'dart:js_interop';
import 'dart:typed_data';

import 'print_layout.dart' show paperCss, paperMm;

@JS('Blob')
extension type _Blob._(JSObject _) implements JSObject {
  external _Blob(JSArray<JSAny> parts, JSObject options);
}

@JS('URL.createObjectURL')
external String _createObjectUrl(JSObject blob);

@JS('window.open')
external void _windowOpen(String url, String target);

@JS('window.open')
external JSAny? _windowOpenWith(String url, String target, String features);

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

/// Opens sheet pictures (one per page, in order) in a new tab and the browser's Print, with the paper
/// size set so each picture fills one page. Each picture sits in a box a hair smaller than the paper (and clips
/// what overflows): a box exactly as tall as the page, or taller by rounding, makes the browser print an empty
/// page after every page.
void printSheets(List<Uint8List> pages, String paper) {
  final (w, h) = paperMm(paper);
  final urls = [
    for (final png in pages) _createObjectUrl(_Blob([png.toJS].toJS, {'type': 'image/png'}.jsify() as JSObject)),
  ];
  final sheets = urls.map((u) => '<div class="sheet"><img src="$u" onload="loaded()"></div>').join();
  final html = '<html><head><title>Print sheet</title><style>'
      '@page { size: ${paperCss(paper)}; margin: 0 }'
      'html, body { margin: 0; padding: 0; background: #fff }'
      '* { -webkit-print-color-adjust: exact; print-color-adjust: exact }'
      '.sheet { width: ${w}mm; height: ${(h - 1.5).toStringAsFixed(1)}mm; overflow: hidden; margin: 0; padding: 0; '
      'page-break-after: always; break-after: page; page-break-inside: avoid; break-inside: avoid }'
      '.sheet:last-child { page-break-after: auto; break-after: auto }'
      'img { display: block; width: ${w}mm; height: ${h}mm }'
      '</style></head><body>$sheets'
      '<script>var n=${urls.length};function loaded(){if(--n===0)setTimeout(function(){window.print()},300)}</script>'
      '</body></html>';
  final page = _Blob([html.toJS].toJS, {'type': 'text/html'}.jsify() as JSObject);
  // 'noopener': the print window gets a process of its own, so drawing its big pictures and the print preview
  // does not hold up this app's page (and closing it leaves the app as it was).
  _windowOpenWith(_createObjectUrl(page), '_blank', 'noopener');
}
