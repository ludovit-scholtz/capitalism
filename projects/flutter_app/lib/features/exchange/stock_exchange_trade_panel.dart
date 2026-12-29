// Inline per-row buy/sell trade panel for the Stock Exchange listing list —
// ported from the expandable row in
// `projects/frontend/src/components/stock/StockMarketListingRow.vue` so
// buying/selling a stock doesn't require navigating to the separate Stock
// Trading screen (`/stock/trade/:companyId`, still linked from the row for
// the fuller price-history/shareholders/order-book view). Trimmed from the
// web: no company/person context banner — that lives on the full trade
// screen this panel complements.

import 'package:material_ui/material_ui.dart';
import 'package:provider/provider.dart';

import '../../core/auth/auth_state.dart';
import '../../core/context/account_context_state.dart';
import '../../core/graphql/graphql_service.dart';
import '../../core/i18n/locale_state.dart';
import '../../l10n/generated/app_localizations.dart';

import 'stock_models.dart';
import 'stock_service.dart';
import 'trade_error_text.dart';

class StockExchangeTradePanel extends StatefulWidget {
  const StockExchangeTradePanel({super.key, required this.listing, required this.stockService});

  final StockListing listing;
  final StockService stockService;

  @override
  State<StockExchangeTradePanel> createState() => _StockExchangeTradePanelState();
}

class _StockExchangeTradePanelState extends State<StockExchangeTradePanel> {
  bool _expanded = false;
  bool _accountsLoading = false;
  List<Map<String, String>> _bankAccounts = const [];
  String? _chosenAccountId;
  bool _accountsFailed = false;
  final _quantityController = TextEditingController(text: '1');
  bool _submitting = false;
  String? _feedback;
  bool _feedbackIsError = false;

  @override
  void dispose() {
    _quantityController.dispose();
    super.dispose();
  }

  double get _quantity => double.tryParse(_quantityController.text) ?? 0;

  String? _actingKey;

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    final acting = Provider.of<AccountContextState?>(context);
    final key = '${acting?.activeAccount?.activeAccountType}:${acting?.activeCompanyId}';
    final changed = _actingKey != null && key != _actingKey;
    _actingKey = key;
    // A company claimed just now has accounts that the list fetched before does not hold.
    if (changed && _expanded) {
      _accountsLoading = true;
      _loadAccounts();
    }
  }

  Future<void> _toggleExpanded() async {
    final expanding = !_expanded;
    setState(() => _expanded = expanding);
    // Fetched on every opening, so that the balances shown are current.
    if (expanding && !_accountsLoading) {
      setState(() => _accountsLoading = true);
      await _loadAccounts();
    }
  }

  int _accountRequest = 0;
  int _appliedRequest = 0;

  Future<void> _loadAccounts() async {
    final request = ++_accountRequest;
    try {
      final accounts = await widget.stockService.fetchMyBankAccounts();
      // A list is used unless a newer one already has been.
      if (!mounted || request < _appliedRequest) return;
      _appliedRequest = request;
      setState(() {
        _bankAccounts = accounts;
        _accountsFailed = false;
        if (request == _accountRequest) _accountsLoading = false;
        // Pinned, so that a changed balance order does not move the choice to another account.
        _chosenAccountId = offeredAccountId(_settlementAccounts, _chosenAccountId);
      });
    } catch (_) {
      // Without an account to offer, trading is blocked: see build.
      if (mounted && request == _accountRequest) {
        setState(() {
          _accountsFailed = true;
          _accountsLoading = false;
        });
      }
    }
  }

  /// The accounts of whoever is acting now.
  List<Map<String, String>> get _settlementAccounts => offeredAccounts(_bankAccounts, context.read<AccountContextState?>());

  Future<void> _trade({required bool isBuy}) async {
    if (_quantity <= 0 || _submitting) return;
    setState(() {
      _submitting = true;
      _feedback = null;
    });
    final accountId = offeredAccountId(_settlementAccounts, _chosenAccountId);
    _chosenAccountId = accountId;
    try {
      if (isBuy) {
        await widget.stockService.buyShares(
          companyId: widget.listing.companyId,
          shareCount: _quantity,
          bankAccountId: accountId,
        );
      } else {
        await widget.stockService.sellShares(
          companyId: widget.listing.companyId,
          shareCount: _quantity,
          bankAccountId: accountId,
        );
      }
      if (mounted) {
        setState(() {
          _feedback = isBuy
              ? 'Bought ${_quantity.toStringAsFixed(0)} shares of ${widget.listing.stockSymbol}.'
              : 'Sold ${_quantity.toStringAsFixed(0)} shares of ${widget.listing.stockSymbol}.';
          _feedbackIsError = false;
        });
        await _loadAccounts();
      }
    } catch (error) {
      if (mounted) {
        setState(() {
          _feedback = tradeErrorText(context, error, 'Could not complete this trade.');
          _feedbackIsError = true;
        });
        // Who is acting and what the accounts hold may both have changed.
        final auth = context.read<AuthState?>();
        if (auth != null) await refreshActingContext(context.read<AccountContextState?>(), GraphQlService(auth));
        if (mounted) await _loadAccounts();
      }
    } finally {
      if (mounted) setState(() => _submitting = false);
    }
  }

  @override
  Widget build(BuildContext context) {
    final theme = Theme.of(context);
    final listing = widget.listing;
    final estimatedBuyCost = _quantity * listing.askPrice;
    final estimatedSellProceeds = _quantity * listing.bidPrice;
    context.watch<AccountContextState?>();
    final languageCode = context.watch<LocaleState?>()?.languageCode ?? 'en';
    final accounts = _settlementAccounts;
    final selectedId = offeredAccountId(accounts, _chosenAccountId);
    final noAccount = accounts.isEmpty;

    return Column(
      crossAxisAlignment: CrossAxisAlignment.start,
      children: [
        Padding(
          padding: EdgeInsets.fromLTRB(12, 0, 12, _expanded ? 0 : 12),
          child: Align(
            alignment: Alignment.centerLeft,
            child: TextButton(
              key: ValueKey('trade-toggle-${listing.companyId}'),
              onPressed: _toggleExpanded,
              child: Text(_expanded ? 'Close trade' : 'Trade'),
            ),
          ),
        ),
        if (_expanded)
          Padding(
            padding: const EdgeInsets.fromLTRB(12, 0, 12, 12),
            child: Column(
              crossAxisAlignment: CrossAxisAlignment.start,
              children: [
                Row(
                  children: [
                    Text('Ask: ${listing.askPrice.toStringAsFixed(2)}', style: theme.textTheme.bodySmall?.copyWith(color: Colors.red)),
                    const SizedBox(width: 16),
                    Text('Bid: ${listing.bidPrice.toStringAsFixed(2)}', style: theme.textTheme.bodySmall?.copyWith(color: Colors.green)),
                  ],
                ),
                const SizedBox(height: 8),
                if (_accountsLoading)
                  const Padding(padding: EdgeInsets.symmetric(vertical: 4), child: LinearProgressIndicator())
                else if (noAccount)
                  Text(
                    _accountsFailed ? AppLocalizations.of(context).stockAccountsLoadFailed : AppLocalizations.of(context).stockNoSettlementAccount,
                    style: theme.textTheme.bodySmall?.copyWith(color: theme.colorScheme.error),
                  )
                else if (accounts.isNotEmpty)
                  DropdownButtonFormField<String>(
                    key: ValueKey('trade-account-${listing.companyId}-$selectedId'),
                    initialValue: selectedId,
                    isExpanded: true,
                    decoration: InputDecoration(labelText: AppLocalizations.of(context).stockSettlementAccount),
                    items: [
                      for (final account in accounts)
                        DropdownMenuItem(
                          value: account['id'],
                          child: Text(settlementAccountLabel(account, languageCode), overflow: TextOverflow.ellipsis),
                        ),
                    ],
                    onChanged: (value) => setState(() => _chosenAccountId = value),
                  ),
                const SizedBox(height: 8),
                TextField(
                  key: ValueKey('trade-quantity-${listing.companyId}'),
                  controller: _quantityController,
                  decoration: const InputDecoration(labelText: 'Quantity'),
                  keyboardType: const TextInputType.numberWithOptions(decimal: true),
                  onChanged: (_) => setState(() {}),
                ),
                const SizedBox(height: 8),
                Row(
                  children: [
                    Expanded(
                      child: FilledButton(
                        key: ValueKey('trade-buy-${listing.companyId}'),
                        onPressed: _submitting || _accountsLoading || noAccount ? null : () => _trade(isBuy: true),
                        child: Text('Buy at ${listing.askPrice.toStringAsFixed(2)}'),
                      ),
                    ),
                    const SizedBox(width: 8),
                    Expanded(
                      child: OutlinedButton(
                        key: ValueKey('trade-sell-${listing.companyId}'),
                        onPressed: _submitting || _accountsLoading || noAccount ? null : () => _trade(isBuy: false),
                        child: Text('Sell at ${listing.bidPrice.toStringAsFixed(2)}'),
                      ),
                    ),
                  ],
                ),
                const SizedBox(height: 4),
                Text(
                  'Est. cost: ${estimatedBuyCost.toStringAsFixed(2)} · Est. proceeds: ${estimatedSellProceeds.toStringAsFixed(2)}',
                  style: theme.textTheme.bodySmall,
                ),
                if (_feedback != null)
                  Padding(
                    padding: const EdgeInsets.only(top: 8),
                    child: Text(
                      _feedback!,
                      style: theme.textTheme.bodySmall?.copyWith(color: _feedbackIsError ? theme.colorScheme.error : Colors.green),
                    ),
                  ),
              ],
            ),
          ),
      ],
    );
  }
}
