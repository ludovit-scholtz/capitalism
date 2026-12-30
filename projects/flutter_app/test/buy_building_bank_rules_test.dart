import 'package:capitalism_app/features/buildings/buy_building_models.dart';
import 'package:flutter_test/flutter_test.dart';

void main() {
  test('the lot comes out of one account and the capital out of one', () {
    expect(canBuyAndOpenBank([20000000], 500000, 10000000), isTrue);
    expect(canBuyAndOpenBank([10000000, 9000000], 500000, 10000000), isFalse);
    expect(canBuyAndOpenBank([10000000, 600000], 500000, 10000000), isFalse);
    expect(canBuyAndOpenBank([10000000, 10000000], 500000, 10000000), isTrue);
    expect(canBuyAndOpenBank(const [], 0, 10000000), isFalse);
  });

  test('the lot cost allows for construction and only the discount the player has', () {
    expect(bankLotCost(500000, 0), 550000);
    expect(bankLotCost(500000, 0.1), 495000);
    expect(bankLotCost(null, 0.1), 0);
  });
}
