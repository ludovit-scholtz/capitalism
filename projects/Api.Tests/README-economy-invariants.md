# Economy invariant suite

`EconomyInvariantTests` drives the real `TickProcessor` plus seeded random player actions
(`transferFunds`, supply-contract propose/accept/reject/cancel, `executeForexSwap` between a company's accounts in two currencies, the building sale flow `setBuildingForSale` -> `makeOfferOnBuilding` -> `acceptBuildingOffer`, direct bank loans `acceptLoan` with collateral, and `buyShares`/`sellShares` through a company's USD settlement account or with a player's personal account) over several players and asserts, every 10 steps
and at the end (`EconomyInvariantChecker`):

1. **No negative balances** on non-government bank accounts.
2. **Building ownership** - every building has exactly one existing owning company.
3. **Matched ledger** - each ledger row naming a bank account points at an existing account of the same company.
4. **Conservation** - per company, the change in total bank balances (plus cash reserved by its open stock buy orders) since the baseline equals the sum of its
   new ledger rows (no money appears or vanishes without a bank-statement row).

Run: `dotnet test projects/Api.Tests --filter FullyQualifiedName~EconomyInvariantTests`.
Add a seed to the `[InlineData]` list to widen coverage. A failure prints `seed`, `step`, `tick` and the offending
entity ids; re-run that single seed to reproduce. The action sequence is fully determined by `new Random(seed)`; tick-phase internals (NPC phases, `Random.Shared` account numbers, wall-clock timestamps) are not seeded, so a rare failure may need a few re-runs. A scripted propose/accept/buyer-cancel, one forex swap, one building sale, one loan and a company and a personal stock buy+sell run first in every seed (each asserts success), so those money paths are always covered. After the random steps 14 more ticks run so the short (6-tick) loans reach their payments, due dates and repayment, with the invariants re-checked after every tick. The seeded NPC companies run in every tick and are covered by the per-company conservation check, but they take no part in the random actions.
The `Checker_Detects*` tests prove each invariant fails on a deliberately corrupted state.

`SellingADefaultedLoansCollateral_SettlesTheLienAndKeepsInvariants` covers the collateral-sale interaction (#607): a borrower sells the pledged building of a defaulted loan, the lien is settled from the proceeds and the invariants are checked. An Active or Overdue lien blocks the sale with `BUILDING_LOCKED_AS_COLLATERAL` before settlement runs, so only a defaulted lien reaches the settlement code.

Money outside company accounts is covered too (#607):

5. **Personal conservation** - per player and currency, the change in open-wallet balances equals share sales minus purchases plus dividends from the records (the generator trades shares with personal accounts). Deposit and closed accounts must keep their balance, no personal account may vanish, and a player has at most one open wallet per currency. Cash reserved by open stock buy orders counts as its owner's money, and only an open buy order may hold any. Gold swaps are explained from their trade records. A company deposit account counts towards its owner's balance; opening and withdrawing write a row on both accounts, so they net to zero. Founder contributions, personal forex, gold pool liquidity, personal bank deposits and their interest, and the year-end personal tax leave no record the checker can read, so a scripted test passes the amounts it expects as `unrecordedPersonalChanges`; the random run performs none of them. `EconomyInvariantTests.Flows.cs` covers founding companies, gold pool liquidity, deposits at a government bank and an account purge. A purge is the one flow that moves company money without a statement row, stated as `unrecordedCompanyChanges`.
6. **Government accounts** - no generated action pays or charges one, so none may change.
7. **Owned accounts** - every account belongs to a company, a player or the government.

`GameYearBoundary_SettlesTaxAndDividendsAndKeepsInvariants` crosses a game-year boundary with company income, dividend payouts and a personal share-sale tax reserve, so company tax, dividends and personal tax are exercised.

`LimitOrdersAndPersonalForex_KeepInvariants` trades limit orders between a person and a company (full and partial fills, an open reservation, a cancellation) and swaps a player's own currencies.

There is deliberately no single minted-minus-burned total: sales, share trades with the public float and forex create and destroy money by design and have no mint register, so conservation is checked per owner against that owner's records.
