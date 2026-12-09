import 'package:cscpro_app/presentation/widgets/piece_edit_dialog.dart';
import 'package:flutter_test/flutter_test.dart';

void main() {
  test('plain colours are the identity', () {
    const m = ColourFix();
    expect(m.isPlain, isTrue);
    expect(m.matrix, [1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 1, 0]);
  });

  test('saturation 0 makes the three colour rows equal (black and white)', () {
    final m = const ColourFix(saturation: 0).matrix;
    expect(m.sublist(0, 3), m.sublist(5, 8));
    expect(m.sublist(0, 3), m.sublist(10, 13));
  });

  test('contrast keeps mid grey and brightness adds to it', () {
    final m = const ColourFix(contrast: 2, brightness: 10).matrix;
    // red out for grey 128: 2 * 128 + (128 * (1 - 2) + 10) = 138
    expect(m[0] * 128 + m[1] * 128 + m[2] * 128 + m[4], closeTo(138, 0.001));
  });
}
