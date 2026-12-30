// Ported from `projects/frontend/src/views/StockTradingView.vue`, including
// the price-history chart (via the shared `SparklineChart` widget instead of
// a charting package dependency — same precedent as the web's own
// list-based fallbacks elsewhere) and the position summary panel (avg buy
// price, unrealized P&L, available cash), computed client-side exactly like
// `projects/frontend/src/lib/stockTrading.ts`'s `computeStockPositionSummary`
// (see `StockPositionSummary.compute` in `stock_models.dart`).

import 'package:material_ui/material_ui.dart';
import 'package:provider/provider.dart';

import '../../core/auth/auth_state.dart';
import '../../core/context/account_context_state.dart';
import '../../core/graphql/graphql_service.dart';
import '../../core/i18n/locale_state.dart';
import '../../core/utils/game_time.dart';
import '../../core/widgets/sparkline_chart.dart';
import '../../l10n/generated/app_localizations.dart';
import '../../core/utils/app_number_format.dart';
import 'stock_models.dart';
import 'stock_service.dart';
import 'trade_error_text.dart';

class StockTradingScreen extends StatefulWidget {
  const StockTradingScreen({
    super.key,
    required this.companyId,
    GraphQlService? graphQlService,
    StockService? stockService,
  }) : _injectedGraphQlService = graphQlService,
       _injectedStockService = stockService;

  final String companyId;
  final GraphQlService? _injectedGraphQlService;
  final StockService? _injectedStockService;

  @override
  State<StockTradingScreen> createState() => _StockTradingScreenState();
}

class _StockTradingScreenState extends State<StockTradingScreen> {
  late final StockService _service;
  late final GraphQlService _graphQlService;

  bool _loading = true;
  String? _error;
  StockListing? _listing;
  OrderBook? _orderBook;
  List<StockTradeRecord> _tradeHistory = const [];
  CompanyShareholders? _shareholders;
  List<OpenOrder> _openOrders = const [];
  List<StockPriceHistoryPoint> _priceHistory = const [];
  PersonAccountStockSummary? _personAccount;
  List<Map<String, String>> _accounts = const [];
  String? _chosenAccountId;
  bool _accountsFailed = false;
  String? _actingKey;
  int _accountRequest = 0;
  int _appliedRequest = 0;

  final _quantityController = TextEditingController(text: '1');
  final _limitPriceController = TextEditingController();
  String _limitSide = 'BUY';
  bool _submitting = false;

  @override
  void initState() {
    super.initState();
    final auth = context.read<AuthState>();
    _graphQlService = widget._injectedGraphQlService ?? GraphQlService(auth);
    _service = widget._injectedStockService ?? StockService(_graphQlService);
    _load();
  }

  @override
  void didChangeDependencies() {
    super.didChangeDependencies();
    final acting = Provider.of<AccountContextState?>(context);
    final key = '${acting?.activeAccount?.activeAccountType}:${acting?.activeCompanyId}';
    final changed = _actingKey != null && key != _actingKey;
    _actingKey = key;
    if (changed) _reloadAccounts();
  }

  Future<void> _reloadAccounts() async {
    final request = ++_accountRequest;
    List<Map<String, String>>? accounts;
    try {
      accounts = await _service.fetchMyBankAccounts();
    } catch (_) {
      // Recorded as a failed load below.
    }
    if (mounted) setState(() => _takeAccounts(request, accounts));
  }

  /// Null is a failed load: the list from before stays. A list is used unless a newer one already has been.
  void _takeAccounts(int request, List<Map<String, String>>? accounts) {
    if (accounts == null) {
      if (request == _accountRequest) _accountsFailed = true;
      return;
    }
    if (request < _appliedRequest) return;
    _appliedRequest = request;
    _accountsFailed = false;
    _accounts = accounts;
    // Pinned, so that a changed balance order does not move the choice to another account.
    _chosenAccountId = offeredAccountId(_settlementAccounts, _chosenAccountId);
  }

  @override
  void dispose() {
    _quantityController.dispose();
    _limitPriceController.dispose();
    super.dispose();
  }

  Future<void> _load() async {
    setState(() {
      _loading = true;
      _error = null;
    });
    try {
      final listings = await _service.fetchListings();
      final listing = listings.where((l) => l.companyId == widget.companyId).firstOrNull;
      if (listing == null) {
        if (mounted) {
          setState(() {
            _error = 'This company is not publicly traded.';
            _loading = false;
          });
        }
        return;
      }
      final request = ++_accountRequest;
      final results = await Future.wait([
        _service.fetchOrderBook(listing.stockSymbol),
        _service.fetchTradeHistory(listing.stockSymbol),
        _service.fetchShareholders(widget.companyId),
        _service.fetchMyOpenOrders(),
        _service.fetchPriceHistory(widget.companyId),
        _service.fetchPersonAccountStockSummary(),
        // Null marks a failed load: the last list is kept.
        _service.fetchMyBankAccounts().then<List<Map<String, String>>?>((list) => list).catchError((_) => null),
      ]);
      if (!mounted) return;
      setState(() {
        _listing = listing;
        _orderBook = results[0] as OrderBook;
        _tradeHistory = results[1] as List<StockTradeRecord>;
        _shareholders = results[2] as CompanyShareholders;
        _openOrders = (results[3] as List<OpenOrder>).where((o) => o.stockSymbol == listing.stockSymbol).toList();
        _priceHistory = results[4] as List<StockPriceHistoryPoint>;
        _personAccount = results[5] as PersonAccountStockSummary;
        _takeAccounts(request, results[6] as List<Map<String, String>>?);
        _loading = false;
      });
    } catch (_) {
      if (!mounted) return;
      setState(() {
        _error = 'Could not load this stock. Please try again.';
        _loading = false;
      });
    }
  }

  /// The accounts of whoever is acting now.
  List<Map<String, String>> get _settlementAccounts => offeredAccounts(_accounts, context.read<AccountContextState?>());

  String? get _selectedAccountId => offeredAccountId(_settlementAccounts, _chosenAccountId);

  Future<void> _refreshActing() => refreshActingContext(context.read<AccountContextState?>(), _graphQlService);

  /// After a refused trade: who is acting and what the accounts hold may both have changed.
  Future<void> _catchUp() async {
    await _refreshActing();
    if (mounted) await _reloadAccounts();
  }

  Future<void> _marketTrade(bool buy) async {
    final listing = _listing;
    if (listing == null) return;
    final shareCount = double.tryParse(_quantityController.text) ?? 0;
    if (shareCount <= 0) return;
    _chosenAccountId = _selectedAccountId;
    setState(() => _submitting = true);
    try {
      if (buy) {
        await _service.buyShares(companyId: listing.companyId, shareCount: shareCount, bankAccountId: _selectedAccountId);
      } else {
        await _service.sellShares(companyId: listing.companyId, shareCount: shareCount, bankAccountId: _selectedAccountId);
      }
      await _load();
    } catch (error) {
      if (mounted) {
        final message = tradeErrorText(context, error, 'Trade failed. Please try again.');
        ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(message)));
        await _catchUp();
      }
    } finally {
      if (mounted) setState(() => _submitting = false);
    }
  }

  Future<void> _placeLimitOrder() async {
    final listing = _listing;
    if (listing == null) return;
    final price = double.tryParse(_limitPriceController.text);
    final quantity = int.tryParse(_quantityController.text);
    if (price == null || quantity == null) return;
    _chosenAccountId = _selectedAccountId;
    setState(() => _submitting = true);
    try {
      await _service.placeLimitOrder(
        stockSymbol: listing.stockSymbol,
        side: _limitSide,
        limitPrice: price,
        quantity: quantity,
        bankAccountId: _selectedAccountId,
      );
      await _load();
    } catch (error) {
      if (mounted) {
        final message = tradeErrorText(context, error, 'Could not place the order.');
        ScaffoldMessenger.of(context).showSnackBar(SnackBar(content: Text(message)));
        await _catchUp();
      }
    } finally {
      if (mounted) setState(() => _submitting = false);
    }
  }

  Future<void> _cancelOrder(OpenOrder order) async {
    try {
      await _service.cancelLimitOrder(order.id);
      await _load();
    } catch (_) {
      if (mounted) {
        ScaffoldMessenger.of(context).showSnackBar(const SnackBar(content: Text('Could not cancel the order.')));
      }
    }
  }

  @override
  Widget build(BuildContext context) {
    if (_loading) {
      return const Center(child: CircularProgressIndicator());
    }
    if (_error != null) {
      return Center(
        child: Padding(
          padding: const EdgeInsets.all(24),
          child: Column(
            mainAxisSize: MainAxisSize.min,
            children: [
              Text(_error!),
              const SizedBox(height: 12),
              OutlinedButton(onPressed: _load, child: const Text('Try again')),
            ],
          ),
        ),
      );
    }

    final listing = _listing!;
    final theme = Theme.of(context);
    final orderBook = _orderBook!;
    final languageCode = context.watch<LocaleState>().languageCode;
    context.watch<AccountContextState?>();
    final settlementAccounts = _settlementAccounts;
    final noAccount = settlementAccounts.isEmpty;

    return RefreshIndicator(
      onRefresh: () async {
        await _refreshActing();
        if (mounted) await _load();
      },
      child: ListView(
        padding: const EdgeInsets.all(24),
        children: [
          Text('${listing.companyName} (${listing.stockSymbol})', style: theme.textTheme.headlineSmall),
          Text('${listing.sharePrice.toStringAsFixed(2)} · ${listing.dailyChangePercent.toStringAsFixed(1)}%', style: theme.textTheme.titleMedium),
          if (_priceHistory.length >= 2) ...[
            const SizedBox(height: 12),
            SparklineChart(
              key: const Key('stock-price-history-chart'),
              values: _priceHistory.map((p) => p.price).toList(),
              color: listing.dailyChangePercent >= 0 ? Colors.green : Colors.red,
            ),
          ],
          const SizedBox(height: 16),
          _buildPositionCard(theme, listing),
          if (settlementAccounts.isNotEmpty) ...[
            const SizedBox(height: 12),
            DropdownButtonFormField<String>(
              key: ValueKey('settlement-account-$_selectedAccountId'),
              initialValue: _selectedAccountId,
              isExpanded: true,
              decoration: InputDecoration(labelText: AppLocalizations.of(context).stockSettlementAccount),
              items: [
                for (final account in settlementAccounts)
                  DropdownMenuItem(
                    value: account['id'],
                    child: Text(settlementAccountLabel(account, languageCode), overflow: TextOverflow.ellipsis),
                  ),
              ],
              onChanged: (value) => setState(() => _chosenAccountId = value),
            ),
          ],
          if (noAccount) ...[
            const SizedBox(height: 12),
            Text(
              _accountsFailed ? AppLocalizations.of(context).stockAccountsLoadFailed : AppLocalizations.of(context).stockNoSettlementAccount,
              style: TextStyle(color: theme.colorScheme.error),
            ),
          ],
          const SizedBox(height: 12),
          Card(
            child: Padding(
              padding: const EdgeInsets.all(16),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text('Market order', style: theme.textTheme.titleSmall),
                  const SizedBox(height: 8),
                  TextField(controller: _quantityController, decoration: const InputDecoration(labelText: 'Shares'), keyboardType: TextInputType.number),
                  const SizedBox(height: 8),
                  Row(
                    children: [
                      Expanded(child: FilledButton(onPressed: _submitting || noAccount ? null : () => _marketTrade(true), child: const Text('Buy'))),
                      const SizedBox(width: 8),
                      Expanded(child: OutlinedButton(onPressed: _submitting || noAccount ? null : () => _marketTrade(false), child: const Text('Sell'))),
                    ],
                  ),
                ],
              ),
            ),
          ),
          const SizedBox(height: 12),
          Card(
            child: Padding(
              padding: const EdgeInsets.all(16),
              child: Column(
                crossAxisAlignment: CrossAxisAlignment.start,
                children: [
                  Text('Limit order', style: theme.textTheme.titleSmall),
                  const SizedBox(height: 8),
                  Row(
                    children: [
                      Expanded(child: ChoiceChip(label: const Text('Buy'), selected: _limitSide == 'BUY', onSelected: (_) => setState(() => _limitSide = 'BUY'))),
                      const SizedBox(width: 8),
                      Expanded(child: ChoiceChip(label: const Text('Sell'), selected: _limitSide == 'SELL', onSelected: (_) => setState(() => _limitSide = 'SELL'))),
                    ],
                  ),
                  const SizedBox(height: 8),
                  TextField(controller: _limitPriceController, decoration: const InputDecoration(labelText: 'Limit price'), keyboardType: const TextInputType.numberWithOptions(decimal: true)),
                  const SizedBox(height: 8),
                  FilledButton(onPressed: _submitting || noAccount ? null : _placeLimitOrder, child: const Text('Place order')),
                ],
              ),
            ),
          ),
          if (_openOrders.isNotEmpty) ...[
            const SizedBox(height: 16),
            Text('Your open orders', style: theme.textTheme.titleMedium),
            for (final order in _openOrders)
              ListTile(
                title: Text('${order.side} ${order.remainingQuantity.toStringAsFixed(0)} @ ${order.limitPrice.toStringAsFixed(2)}'),
                trailing: TextButton(onPressed: () => _cancelOrder(order), child: const Text('Cancel')),
              ),
          ],
          const SizedBox(height: 16),
          Text('Order book', style: theme.textTheme.titleMedium),
          Row(
            crossAxisAlignment: CrossAxisAlignment.start,
            children: [
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    const Text('Bids'),
                    for (final level in orderBook.bids.take(5)) Text('${level.price.toStringAsFixed(2)} × ${level.totalQuantity.toStringAsFixed(0)}'),
                  ],
                ),
              ),
              Expanded(
                child: Column(
                  crossAxisAlignment: CrossAxisAlignment.start,
                  children: [
                    const Text('Asks'),
                    for (final level in orderBook.asks.take(5)) Text('${level.price.toStringAsFixed(2)} × ${level.totalQuantity.toStringAsFixed(0)}'),
                  ],
                ),
              ),
            ],
          ),
          const SizedBox(height: 16),
          Text('Recent trades', style: theme.textTheme.titleMedium),
          if (_tradeHistory.isEmpty)
            const Text('No trades yet.')
          else
            for (final trade in _tradeHistory.take(10))
              Tooltip(
                message: 'Tick ${trade.executedAtTick}',
                child: Text(
                  '${trade.price.toStringAsFixed(2)} × ${trade.quantity.toStringAsFixed(0)} '
                  '(${formatGameTickTime(trade.executedAtTick, languageCode)})',
                ),
              ),
          const SizedBox(height: 16),
          Text('Shareholders', style: theme.textTheme.titleMedium),
          if (_shareholders != null)
            for (final holder in _shareholders!.shareholders)
              ListTile(
                dense: true,
                title: Text(holder.holderName),
                trailing: Text('${(holder.ownershipRatio * 100).toStringAsFixed(1)}%'),
              ),
        ],
      ),
    );
  }

  /// The position of whoever is acting: a company's own shares and cash, not those of the person behind it.
  Widget _buildPositionCard(ThemeData theme, StockListing listing) {
    final acting = context.read<AccountContextState?>();
    final companyId = (acting?.isCompanyMode ?? false) ? acting!.activeCompanyId : null;
    final personAccount = _personAccount;
    final held = _shareholders?.shareholders.where((h) => h.holderCompanyId == companyId).firstOrNull;
    // A company's buy prices are not kept in the person's trade history, so it has no cost basis to show.
    final position = companyId == null
        ? StockPositionSummary.compute(
            companyId: listing.companyId,
            currentSharePrice: listing.sharePrice,
            shareholdings: personAccount?.shareholdings ?? const [],
            stockTrades: personAccount?.stockTrades ?? const [],
          )
        : StockPositionSummary(
            sharesOwned: held?.shareCount ?? 0,
            marketValue: (held?.shareCount ?? 0) * listing.sharePrice,
            averageBuyPrice: null,
            unrealizedPnl: null,
          );
    final unrealizedPnl = position.unrealizedPnl;
    // A company pays from the chosen account; the person's figure leaves out the tax reserve.
    final cash = companyId == null
        ? personAccount?.availableCash
        : double.tryParse(_settlementAccounts.where((a) => a['id'] == _selectedAccountId).firstOrNull?['balance'] ?? '');
    final languageCode = context.watch<LocaleState>().languageCode;
    String usd(double amount) => AppNumberFormat.money(amount, currencyCode: 'USD', languageCode: languageCode);

    return Card(
      key: const Key('stock-position-card'),
      child: Padding(
        padding: const EdgeInsets.all(16),
        child: Column(
          crossAxisAlignment: CrossAxisAlignment.start,
          children: [
            Text(companyId == null ? 'Your position' : "Your company's position", style: theme.textTheme.titleSmall),
            const SizedBox(height: 8),
            Text('Shares owned: ${position.sharesOwned.toStringAsFixed(0)}'),
            Text('Market value: ${usd(position.marketValue)}'),
            if (position.averageBuyPrice != null) Text('Average buy price: ${usd(position.averageBuyPrice!)}'),
            if (unrealizedPnl != null)
              Text(
                'Unrealized P&L: ${unrealizedPnl >= 0 ? '+' : ''}${usd(unrealizedPnl)}',
                style: TextStyle(color: unrealizedPnl >= 0 ? Colors.green : Colors.red),
              ),
            if (cash != null) Text('Available cash: ${usd(cash)}'),
          ],
        ),
      ),
    );
  }
}
