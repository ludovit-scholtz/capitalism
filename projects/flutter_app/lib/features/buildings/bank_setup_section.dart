import 'package:material_ui/material_ui.dart';

import '../../core/utils/app_number_format.dart';
import 'buy_building_models.dart';

/// What a new bank needs: its base capital and the rates for its first customers.
class BankSetupSection extends StatelessWidget {
  const BankSetupSection({
    super.key,
    required this.currencyCode,
    required this.hasCapital,
    required this.largestBalance,
    required this.languageCode,
    required this.depositRateController,
    required this.lendingRateController,
  });

  final String currencyCode;
  final bool hasCapital;
  final double largestBalance;
  final String languageCode;
  final TextEditingController depositRateController;
  final TextEditingController lendingRateController;

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    String money(double amount) => AppNumberFormat.money(amount, currencyCode: currencyCode, languageCode: languageCode);
    final required = bankBaseCapitalRequired(currencyCode);
    return Padding(
      padding: const EdgeInsets.only(top: 16),
      child: Card(
        child: Padding(
          padding: const EdgeInsets.all(16),
          child: Column(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Text('🏦 Bank setup', style: theme.textTheme.titleSmall),
              const SizedBox(height: 8),
              const Text(
                'A new bank needs base capital before it can start operating, plus '
                'deposit/lending rates for its first customers.',
              ),
              const SizedBox(height: 12),
              Row(
                children: [
                  Icon(
                    hasCapital ? Icons.check_circle : Icons.warning_amber,
                    color: hasCapital ? Colors.green : theme.colorScheme.error,
                    size: 18,
                  ),
                  const SizedBox(width: 8),
                  Expanded(
                    child: Text(
                      'Base capital required in one account, after the lot: ${money(required)}'
                      '${hasCapital ? ' — sufficient' : ' — insufficient (have ${money(largestBalance)})'}',
                      key: const Key('bank-capital-check'),
                    ),
                  ),
                ],
              ),
              const SizedBox(height: 12),
              Row(
                children: [
                  Expanded(
                    child: TextField(
                      key: const Key('bank-deposit-rate'),
                      controller: depositRateController,
                      decoration: const InputDecoration(labelText: 'Deposit rate (%)'),
                      keyboardType: const TextInputType.numberWithOptions(decimal: true),
                    ),
                  ),
                  const SizedBox(width: 12),
                  Expanded(
                    child: TextField(
                      key: const Key('bank-lending-rate'),
                      controller: lendingRateController,
                      decoration: const InputDecoration(labelText: 'Lending rate (%)'),
                      keyboardType: const TextInputType.numberWithOptions(decimal: true),
                    ),
                  ),
                ],
              ),
            ],
          ),
        ),
      ),
    );
  }
}
