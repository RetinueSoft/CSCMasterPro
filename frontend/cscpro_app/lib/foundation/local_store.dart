import 'dart:js_interop';

/// A small store in this browser (IndexedDB, see web/index.html): what the Print service prepared stays on
/// this PC, not on the server. Values are strings.
@JS('cscStore.get')
external JSPromise<JSAny?> _get(JSString key);

@JS('cscStore.set')
external JSPromise<JSAny?> _set(JSString key, JSString value);

@JS('cscStore.del')
external JSPromise<JSAny?> _del(JSString key);

Future<String?> localGet(String key) async {
  try {
    final v = await _get(key.toJS).toDart;
    return v == null ? null : (v as JSString).toDart;
  } catch (_) {
    return null;
  }
}

Future<void> localSet(String key, String value) async {
  try {
    await _set(key.toJS, value.toJS).toDart;
  } catch (_) {
    // The browser may refuse (private window, no space): the work is still on the screen.
  }
}

Future<void> localDelete(String key) async {
  try {
    await _del(key.toJS).toDart;
  } catch (_) {}
}
