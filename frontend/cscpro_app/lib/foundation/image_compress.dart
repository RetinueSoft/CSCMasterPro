import 'dart:js_interop';
import 'dart:typed_data';

/// What [compressToTarget] made: a JPEG as sharp as the wanted file size allows.
class CompressedImage {
  CompressedImage(this.bytes, this.width, this.height, this.quality, this.metTarget, this.originalWidth, this.originalHeight);
  final Uint8List bytes;
  final int width;
  final int height;
  final double quality; // JPEG quality used (0.5 .. 0.92)
  final bool metTarget; // false: even the smallest size tried was bigger than wanted
  final int originalWidth;
  final int originalHeight;
  int get size => bytes.length;
  bool get resized => width != originalWidth || height != originalHeight;
}

extension type _Result._(JSObject _) implements JSObject {
  external JSUint8Array get bytes;
  external int get width;
  external int get height;
  external double get quality;
  external bool get met;
  external int get originalWidth;
  external int get originalHeight;
}

@JS('cscImage.compress')
external JSPromise<_Result> _compress(JSUint8Array bytes, JSNumber target);

/// A picture (PNG or JPEG bytes) as a JPEG of about [targetBytes]: the size is kept and the quality lowered
/// first (never below a readable 0.5); only when that is not enough the picture is made smaller (this is what
/// chat apps do). Works in the browser, on this PC; nothing is sent anywhere.
Future<CompressedImage> compressToTarget(Uint8List picture, int targetBytes) async {
  final r = await _compress(picture.toJS, targetBytes.toJS).toDart;
  return CompressedImage(r.bytes.toDart, r.width, r.height, r.quality, r.met, r.originalWidth, r.originalHeight);
}
