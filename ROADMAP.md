# Capitalism Roadmap

Create a fun game in the style of Capitalism II, where players experience realistic market dynamics, strategy trade-offs, and fair competitive mechanics without exploit paths.

This file lists open and proposed work, checked against the code, CI and GitHub issues on 2026-12-24. Items delivered since then are ticked with their issue; details are in `CHANGELOG.csv`, git and the issues. Product requirements live in `PRODUCT-DEFINITION.md`. Keep each task to 10-50 words. A completion percentage is fine; longer progress notes go in its issue.

## 1. Finish what is started

### Platform and quality

- [ ] **Reliable backups with a restore drill.** The daily job is paused. Before re-enabling it, store encrypted backups privately, shrink the stage game dump (about 116 GB uncompressed), alert on missed runs, and restore monthly into a scratch namespace with `scripts/recovery`.
- [ ] **Resume the weekly security audit.** The last report is `audits/security-audit-2026-W43.md`; reminders W44-W51 were closed without one. Write the current report (#702) and add a scheduled auditor run that drafts it.
- [ ] **Require CI checks on `main`.** The branch is unprotected, so builds, tests, the dependency audit and the audit-board gate can be bypassed. A repository admin has to enable required status checks.
- [ ] **500-line limit, production code (#596).** 38 production files remain on the allow-list. Next: `useBuildingDetail.ts` (4,688 lines) and `OnboardingView.vue` (2,147), then the remaining game and master frontend views and components. Flutter files are tracked below.
- [ ] **500-line limit, tests (#596).** 86 test files are on the allow-list. Split `GraphQlIntegrationTests.cs` (39,089 lines), `building-detail.spec.ts` (24,516) and `mock-api.ts` (12,287) by feature, so shards balance better and parallel work conflicts less.
- [ ] **Decide the tick performance target (#646).** Full scale takes about 16 s against a literal 1 s goal. Choose between a budget relative to the tick interval and a persistent in-memory world, and decide whether per-sale ledger rows may be aggregated.
- [x] **Profit figures disagree** (#758). Paid dividends count as a loss in the additional-company check, the ledger statement has no line for loan penalties and its yearly history leaves out interest too, foreclosure books recovered penalties as plain principal, interest added to deposits before #754 counts twice in the depositor's cash flow, a lending bank's banking cash flow leaves out what it lends and gets back, and penalties are not tax-deductible.
- [x] **Statement rows on the wrong account** (#760). Building a bank moves its base capital between two accounts with no row, a limit order's cash leaves when it is placed but its row appears when it fills, forex rows show raw codes, the mobile app hides closed accounts, and tick filters anchor to today's balance. Rows filed on the wrong account before the tick was fixed are not re-filed. A supply contract keeps shipping from a building its seller has since sold.
- [x] **Sales between companies are not revenue** (#762). Goods sold through another building's purchasing unit show on the statement but are not counted as revenue or taxed, while the buyer deducts them; decide whether they should be.
- [x] **Banks short of one currency** (#764). A bank borrows from the central bank when its cash is in another currency instead of converting it, and purging its owner drops that cash rather than converting it for the government.
- [x] **Own-bank withdrawals skip other currencies**. (#804) When an unpaid charge in one currency makes a company withdraw from its own bank, money in currencies it has no buildings, loans or contracts in is converted before the central bank lends; shortfalls under 10 USD are borrowed, so cents do not add forex rows every tick.
- [x] **Decide how deposit accounts work (#754).** A deposit is a company's money lent to a bank, moved only by transfers that move the bank's cash too. Interest is paid once, into the depositor's ordinary account. Personal deposits are retired into wallets.
- [x] **Remaining money display gaps** (#766). The onboarding founder contribution can spend money reserved for tax, the paying company's account statement does not show a voted dividend, and the mobile app and the stock trade account picker show balances without the tax reserve held back.
- [x] **Dashboard personal cash**. (#806) The dashboard and the personal ledger show the wallet in USD, and the dashboard's personal cash leaves out the tax reserve and shows it apart.
- [ ] **Personal cash leftovers.** The dashboard card counts only the USD wallet while the personal ledger adds every currency and does not refresh on a tick; the mobile ledger shows a trade's total after the @ sign; interest without a building city is labelled EUR; the web exchange list shows a company's total cash rather than the settlement account's.
- [x] **Keep tax and dividends in one currency (#756).** Income, tax and dividends are totalled at the exchange rate and each account pays in its own currency; a merger taxes only the running year. Ledger income, cost and cash-flow totals and the company statement are converted.
- [x] **Choose a limit order's account on mobile** (#768). The mobile app sends the chosen settlement account with trades and limit orders, as the web does.
- [x] **Position card for a company** (#808). While a company is acting, the card on the trade screen (web and mobile) shows the company's shares, their value and the cash of the chosen settlement account, and claiming control refreshes the mobile exchange list at once.
- [x] **Share trades sent without an account** (#770). A trade with no account uses a USD account or is refused, and orders still resting on a bank deposit are cancelled with their cash returned once their order book has a match.
- [x] **Trade at the resting order's price** (#772). A match trades at the limit of the order that was placed first.
- [x] **Idle time of a trickle-fed factory** (#774). A factory's idle clock runs since it last made or used something, so small deliveries no longer hide missing inputs from the advisor.
- [x] **Deposits used as company money (#752).** Normal payments, income and building funding leave customer deposits alone; transfers refuse fractions of a cent; founding a company cannot overdraw the wallet.
- [x] **Banks opened with the wrong capital** (#776). On startup an overpaid flat capital is returned, underpaid banks keep what they paid for, and a bank a customer had opened takes no new business until its owner pays the capital.
- [x] **Bank purchase elsewhere** (#778). Buying a bank lot opens the bank in the same step or buys nothing, and the web and mobile purchase screens show what one account can pay.
- [x] **City map purchase summary** (#810). The lot panel shows the balance of the account that pays and the referral discount, and blocks a purchase that account cannot cover. The mobile bank check uses the player's own discount, and an NPC financier buys a bank lot only when it can open the bank with it.
- [x] **Base capital and deposit leftovers** (#780). Own base capital no longer lowers the banking cash flow; emptied deposits follow rate changes; bank totals are recounted; closed banks say so; transfer forms hide refused accounts; small interest is paid once it adds up; interest still on open deposits that the bank would pay twice is returned, where statements show it.
- [x] **Actions that overlap a tick.** (#782) Player actions wait while a tick is processed, so two payments made from the same money can no longer leave an account below zero, and a conflicting change to a loan, building or lot can no longer lose the whole tick.
- [x] **Old unopened NPC banks** (#814). Startup frees the bank lots that NPC companies bought and never opened, and refunds them the price.
- [x] **Reads that write** (#812). Queries write nothing and never wait for the tick: startup and the tick keep resources and lots complete, and open forex quotes are held in memory until a swap records one.
- [x] **Rent, media and reopened accounts** (#785). A rented building takes from a deposit only what the same tick's rent does not cover; a closed account is no longer reopened just for holding a deposit (paid deposit interest or other income in that currency still opens it); and the deposit refusal of a building offer has a browser test.
- [x] **Income with no account in its currency** (#816). Before each tick pays or charges anything, a company with a building gets an open account in that city's currency, so rent and costs are no longer taken from another currency for lack of one or paid nowhere, and a building no longer pays from a closed account.
- [x] **Demolished buildings and shared accounts in the tick** (#787). Demolished and foreclosed buildings no longer run, cost, earn or count in company value, and their supply contracts and sell orders end; rent on all buildings sharing an account is counted before a deposit is drawn on; loan instalments returning to base capital is kept, since loans are paid out of it.
- [x] **Demolishing a bank** (#787). A bank with other companies' deposits, open loans or central bank debt cannot be demolished, and a demolished bank is closed for new business.
- [x] **Actions on a demolished building (#791).** Pending purchase offers are closed and the money returned (also for earlier ruins); a ruin cannot be upgraded or reconfigured and a planned change is dropped uncharged; a foreclosed bank's base capital backs what customers are still owed; stock in a ruin is left out of the city report, a ruined bank earns no banker bounty and a demolished media house does not advertise.
- [x] **Deposits at a foreclosed bank (#796).** Foreclosure, and startup for earlier ruins, pays every customer deposit back into the depositor's ordinary account and tells them.
- [x] **Small money loose ends (#793).** The mock API refuses a personal deposit; simultaneous founding requests make one company; a deferred upgrade no longer passes the trade-route check; the procurement preview judges one paying account; a buy order on a closed account returns its reserve. Cancellation fees staying off deposits is deliberate.
- [x] **Personal account ledger (#820).** Every change of a personal account balance is recorded on the account it moved, so share trades and order reserves, taxes, dividends, founder contributions, starter funding, currency and gold swaps and retired deposits all show on its statement. Wallets from before keep their founder and dividend history.
- [x] **Translated server notifications (#798).** Every notification carries translation keys, shown in en, sk and de in the web app. The Flutter app still shows the English text (see "Localize the whole app").
- [x] **Currency and reserve leftovers (#800).** A merger returns the reserve of an open dividend vote and keeps the rows it books; the ledger converts balances and per-building figures before adding them.
- [x] **Dividends bounty without a dividend (#818).** The daily bounty counts dividends paid to shareholders, so a vote that is only opened, rejected or cancelled earns nothing.
- [x] **Total assets mixes currencies (#822).** Account balances, land, buildings and stock are converted before they are added up: the ledger, drill-downs and dashboard cash show the company's currency, rankings, share prices, victory checks and admin totals a common one.
- [x] **Statement totals that miss rows.** (#802) Net income counts supply-contract sales, payments and penalties, energy sales and purchases, fuel, grid income and fines and media content; cash from operations also counts tax and other costs, and cash from investments counts construction and upgrades; what a building was bought, built, upgraded or sold for is left out of the building and city figures; government contracts are shown as part of revenue; and the city economic report leaves out sales between a company's own buildings. Spoiled and discarded goods stay out, as their price was expensed when they were bought.
- [ ] **Income the tax leaves out.** Supply-contract sales, energy sales and grid income are on the statement but not taxed, and supply-contract payments, fuel, spot energy, media content and grid fines are not deductible. Tax them as their counterparts are, or state why not.
- [ ] **Other views that keep their own lists.** The building activity chart and the away summary miss supply-contract and spot-energy rows (the chart fuel too, and it counts discarded goods), and a statement drill-down lists only the latest 200 rows without saying so.
- [ ] **Closed accounts in player actions.** An upgrade, a unit setup or a media house can still pick a closed account for a building that points at one, and the upgrade blocker takes the oldest account in the currency, closed ones and deposits included. They should choose the paying account the way the tick does.
- [ ] **Cash flow that leaves out rows.** Paid dividends, share issues, founder contributions, campaign rewards, currency conversions and share order reserves are in none of the three cash-flow sections.
- [ ] **Cash after apply with two currencies.** The building screen (web and app) subtracts the upgrade cost from the company's total cash and shows it in the building's currency; for a company with buildings in two currencies the total is in EUR. Show the cash of the paying account instead.
- [ ] **Construction fee at purchase.** The fee paid when a building is bought is taken one to one in the city's currency, while unit upgrades are converted from EUR; convert it the same way.
- [ ] **Balances added across currencies in decisions.** NPC companies still decide what to spend from a one to one sum of their accounts in different currencies.
- [ ] **Older personal statement gaps.** Wallets opened empty got a starter row, reserves of orders settling on a personal deposit were not backfilled, and the statement loads every row before paging.
- [ ] **Multi-account abuse detection.** The admin dashboard flags only cross-player loans and equity stakes of 20% or more. Add shared IP/device clusters, one-way money funnels and referral loops, with evidence links and an audit-logged "reviewed" state.

### First-week campaign

- [ ] **Announce the campaign (#666).** A master-server admin publishes the news entry (en/sk/de) for the goal strip, the advisor card and the away summary.

### Flutter app

- [ ] **Localize the whole app.** Only 3 files under `lib/features` use the ARB strings, and roughly 1,000 `Text('...')` literals are hard-coded. Move them to en/sk/de and add a test that rejects new literals. Server notifications can use the keys and arguments sent since #798.
- [ ] **Live-server verification.** Add a repeatable read-only suite against stage: real Biatec login, onboarding resume, dashboard and one building tick. Also exercise the macOS and Linux OIDC loopback, which has never been run.
- [ ] **Push notifications (FCM/APNs)** for existing `PlayerNotification` events. Needs a device-token mutation, a server-side sender that respects the alert thresholds, and an opt-out per type.
- [ ] **Split the eight files over 500 lines:** `building_detail_screen.dart`, `app_router.dart`, `onboarding_screen.dart`, `auth_screens.dart`, `buy_building_screen.dart`, and the dashboard, onboarding and city-tab screen tests.
- [ ] **Building Detail parity:** media-house brand impact, power-plant per-tick profit chart, seasonal quarter forecast, full demand drivers, vendor selection for purchase units, and named layouts.
- [ ] **Other screen parity:** rank-history chart, gender picker and name regeneration, rich news HTML, product-analytics CSV export, currency-aware dashboard cash, flag images, and creating a trade route (with failure reasons and picking a seller in another city).
- [ ] **Default company pickers from the active account** in the city bid dialog, market and contracts screens, as Loan Request and Building Market already do.

## 2. New improvements (suggested 2026-12-24)

Ordered by expected impact against effort.

- [ ] **Locked seller names.** A purchasing unit locked to another player shows only "Locked to another company". The dialog judges a lock to be from another city by it not being one of the player's companies, so a lock on another player's same-city unit (possible through the API only) is warned about wrongly.
- [ ] **Trade route orders.** A buyer's consent is their purchasing unit's vendor lock and maximum price. Give routes their own order with an accepted price, quantity and minimum quality. Room is already held for goods under way against exchange, local and manual purchases, not against supply contracts (which need a rule for their penalties and countdown); the purchasing unit's panel does not yet say how much. A manual exchange purchase should count every item in the unit against its capacity, and an idle unit with held room should say so instead of awaiting stock. A buyer who cannot pay keeps the room held until arrival unless they lift the order, and one who lifts and restores it can be over-booked. The order entity needs its own concurrency token and PostgreSQL test: room is checked under the in-process order-book lock only. Give a route to your own unit that was switched to another item its own refusal and failure text.
- [ ] **Trade route returns and costs.** Return refused goods only to a unit the seller still owns and that has room; charge shipping in the currency of the account that pays it; warn a buyer whose minimum quality a listed seller's stock misses; show each destination's free space and limit the quantity to it; list destinations only for a sales unit that holds the item; return goods of a failed route from a demolished source somewhere the seller can use them; refuse a route that a pending removal or change of the destination unit would send back; convert the cost of goods shipped between own buildings into the destination currency; let city-scoped global events affect only routes touching that city; give inventory a concurrency token, since one route per stock is ensured only within one API instance.
- [ ] **Contract shortfalls, remaining effects.** Warn at acceptance when the buyer has no account in the contract currency, put a limit on how long a contract waiting for money or a purchasing unit can sit idle (today either side can leave it waiting, and a buyer who cannot pay the cancellation fee is stuck until the seller cancels), still penalise a seller who could not have delivered anyway, end contracts when a sales unit changes what it sells, do not penalise a seller when the buyer's unit is merely full, end contracts already left pointing at a unit that is no longer a sales unit, and pay under-delivery penalties in the contract's currency, and value goods delivered to another company at what the buyer paid.
- [x] **Payments taken from deposits (#751).** A charge that cannot be avoided now withdraws from the deposit properly, and an offer that fails for this reason says so.
- [ ] **What a merger still discards.** The absorbed company's brands, research budgets, the dividends it paid and ledger history are deleted with it; decide what the successor should keep. Media houses that change hands keep promoting the old owner's other companies, and merging a long-running company loads all its ledger entries while the order book is locked. A merger tells nobody about the offers and campaigns it ends, keeps both campaigns when both companies ran one, and can leave a player owing a bank of their own. Check on PostgreSQL whether an onboarding reset can also be blocked by sales records.
- [ ] **Retention metrics.** Report day-1, day-7 and day-30 return rates and the onboarding drop-off per step in Operations, split by campaign participation, so the first-week campaign and later features can be judged on data.
- [ ] **Price what-if tool.** Shops already show a recommended price and an elasticity index. Add expected units sold, revenue and margin at a chosen price, calculated by the server's own demand model, before they save it.
- [ ] **Cash-flow forecast.** Today an alert fires only once a balance is already below a threshold. Project each company's balance from recurring costs, loan payments, contracts and recent sales, and warn before it runs out.
- [ ] **Weekly contests.** Time-boxed goals with their own leaderboard, such as best margin in one product or fastest growth from a small company, so newcomers can win without catching up with the leaders.
- [ ] **Land auctions.** The engine always keeps ordinary lots available at a set price. Add a few premium lots, such as city centre or rich deposits, sold by timed bidding, with the bid held on the bank account and released when outbid.
- [ ] **Automatic stock rules.** Purchase units already have a maximum price, and sales units a low-stock alert. Add a target stock level the unit buys towards, applicable to many buildings at once, to cut repetitive clicking in large companies.

## 3. Proposed gameplay and product features

### Retention and onboarding

- [ ] **Seasons and shard rotation.** Provision the next shard automatically when a winner ends the current one, add a cross-shard Hall of Fame on the master site, and carry over cosmetic badges and titles.
- [ ] **Sandbox mode.** A time-boxed practice shard where guests fast-forward ticks to learn price elasticity, saturation and quality without risk before real onboarding.

### Economic depth

- [ ] **Patents and licensing.** A company that leads a product's research licenses its quality to others for a per-unit royalty, creating a market for R&D.
- [ ] **Corporate bonds and futures.** Companies issue bonds on the stock exchange as an alternative to bank loans; commodity futures let manufacturers hedge the price swings of global events.
- [ ] **Insurance.** Policies against global events, power outages and forced sales, priced from event history and sold by player-owned insurers built on the bank model.
- [ ] **Regulation and fair competition.** Warnings and fines above a market-share threshold per city and product, and a city council where large local shareholders vote on the tax rate within bounds.
- [ ] **Franchise and brand licensing.** Brand owners license a brand to other companies' shops for a fee, using the existing branding and marketing-efficiency mechanics.

### Social

- [ ] **Alliances.** Shared chat channel, optional B2B pricing group (the `GROUP` sale visibility exists), an alliance leaderboard and a master-ranking bounty for alliance activity.
- [ ] **Friends, direct messages and trade offers** between players outside the public exchange, settled bank account to bank account and visible in the ledger.

### Platform and ecosystem

- [ ] **Operator observability.** Metrics and alerts for tick duration, missed ticks, failed phases and error rate per shard; today timings are visible only inside the Operations dashboard.
- [ ] **Accessibility.** Keyboard and screen-reader pass over the grid editor and the map, colour-blind-safe status palettes, and an automated accessibility check in the Playwright suite.
- [ ] **More languages.** Czech and Polish, matching the launch cities, once the Flutter app is localized.
- [ ] **Bot developer kit.** Guide with rate limits, key scopes and example operations, minimal sample bots in C# and TypeScript, and a bot filter on the leaderboard so human and bot rankings are comparable.
- [ ] **Public read-only stats API** and embeddable widgets for rankings, the endgame race and shard status, plus `/cap5-rank` and `/cap5-shard` Discord commands.

## Suggested order

1. Backups, required CI checks and the weekly audit: small tasks that protect everything else.
2. Global money accounting, the benchmark budget and abuse detection, before any new feature that moves money.
3. Retention metrics and the campaign announcement, then the price what-if tool and the cash-flow forecast.
4. Flutter localization and push notifications.
5. Weekly contests, land auctions, automatic stock rules, seasons and shard rotation, patents and alliances, then bonds, insurance and regulation.
