import 'package:material_ui/material_ui.dart';

import '../../core/graphql/graphql_service.dart';
import '../../l10n/generated/app_localizations.dart';

/// What to show when a share trade is refused: the reason if it is one the player can act on, else [fallback].
String tradeErrorText(BuildContext context, Object error, String fallback) {
  if (error is GraphQlException && error.code == 'SHARES_RESERVED') {
    return AppLocalizations.of(context).stockSharesReserved;
  }
  if (error is GraphQlException && error.code == 'INSUFFICIENT_FUNDS') {
    return AppLocalizations.of(context).stockInsufficientFunds;
  }
  return fallback;
}
