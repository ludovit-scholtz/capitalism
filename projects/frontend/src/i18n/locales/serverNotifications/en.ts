// Server notification texts, keyed by the NotificationText key the game API sends.
export default {
  bankNeedsCapital: {
    title: 'Bank needs its base capital',
    body: '{bank} was opened without its base capital, so it takes no new deposits or loans until you pay it. Existing customers keep their money.',
  },
  buildingForeclosed: {
    title: 'Building foreclosed and destroyed',
    body: "'{building}' was unsold for 3 game days after loan default. The property has been destroyed. Debt payout: {debtPaid} {debtCurrency}. Surplus returned: {surplus} {currency}.",
  },
  cityUnlocked: {
    title: '🎉 {city} is now unlocked!',
    body: 'You can now expand {company} into {city}.',
  },
  constructionCompleted: {
    title: 'Construction completed',
    body: '{building} is now operational.',
  },
  dividendReceived: {
    title: 'Dividend payout settled',
    body: '{company} paid {amount} {currency} to your personal account ({perShare} {currency} per share).',
  },
  dividendReceivedByCompany: {
    title: 'Dividend payout settled',
    body: '{owner} received {amount} {currency} from {company} dividend vote.',
  },
  dividendRejected: {
    title: 'Dividend proposal rejected',
    body: '{company} dividend proposal was rejected by shareholder vote.',
  },
  dividendPolicyApproved: {
    title: 'Dividend policy approved',
    body: '{company} dividend policy was updated to {percent}%.',
  },
  dividendPolicyExpired: {
    title: 'Dividend policy vote closed',
    body: '{company} dividend policy proposal expired without majority approval.',
  },
  dividendCancelledByMerger: {
    title: 'Dividend vote cancelled',
    body: '{company} was merged into another company, so its dividend vote was cancelled.',
  },
  dividendApproved: {
    title: 'Dividend proposal approved',
    body: '{company} dividend proposal was approved and settled at tick {tick}.',
  },
  dividendOpened: {
    title: 'Dividend proposal opened',
    body: '{company} proposed a dividend of {perShare} {currency} per share. Voting closes at tick {tick}.',
  },
  recessionWarning: {
    title: 'Recession warning',
    body: 'A recession is expected soon (ticks left: {ticks}). Consider reducing risk and preserving liquidity.',
  },
  commodityShockUp: {
    title: 'Commodity shock: {resource}',
    body: '{resource} prices are spiking due to supply tension.',
  },
  commodityShockDown: {
    title: 'Commodity shock: {resource}',
    body: '{resource} prices are easing due to temporary oversupply.',
  },
  contractAwarded: {
    title: 'Government contract awarded',
    body: "Your company won '{contract}' at {price} {currency} per unit.",
  },
  contractDeadline: {
    title: 'Government contract deadline approaching',
    body: "Contract '{contract}' deadline is at tick {tick}.",
  },
  loanPaymentMissed: {
    title: 'Loan payment missed',
    body: 'You have a missed payment at {bank}. {amount} {currency} overdue. Building {building} will be seized if unresolved (ticks left: {ticks}).',
  },
  loanDefault: {
    title: 'Loan default',
    body: '{company} defaulted on the loan at {bank}. Collateral at {building} is now in foreclosure.',
  },
  productionHaltedInputs: {
    title: 'Production halted',
    body: '{building} cannot manufacture {product} due to missing inputs.',
  },
  productionHaltedPower: {
    title: 'Production halted',
    body: '{building} is offline because the grid has no power left for it. Add generating capacity to resume operations.',
  },
  mineLowReserve: {
    title: 'Mine Reserve Warning: {resource}',
    body: 'Your mine {building} has fallen below 20% remaining deposit. Remaining: {percent}%.\nPlan replacement lots soon.',
  },
  mineDepleting: {
    title: 'Mine depleting: {resource}',
    body: 'Your mine {building} dropped below 15% reserves ({percent}% remaining).',
  },
  mineCritical: {
    title: 'Mine Critical Reserve: {resource}',
    body: 'Your mine {building} has fallen below 5% remaining deposit. Remaining: {percent}%.\nProduction efficiency is now critically reduced.',
  },
  mineDepleted: {
    title: 'Mine Depleted: {resource}',
    body: 'Your {resource} mine in {building} has been fully extracted. Consider purchasing a new mining lot to maintain production.',
  },
  lowBalance: {
    title: 'Low bank balance',
    body: 'Account {account} dropped to {balance} {currency} (threshold {threshold} {currency}).',
  },
  lowInventory: {
    title: 'Public sales inventory is low',
    body: '{building} has only {quantity} units in PUBLIC_SALES inventory (threshold {threshold}).',
  },
  loanDueSoon: {
    title: 'Loan repayment due soon',
    body: '{company} has a scheduled repayment coming (ticks left: {ticks}).',
  },
  priceSpike: {
    title: 'Market price spike',
    body: '{product} selling price in {city} rose by more than 30% in the last tick.',
  },
  oversupply: {
    title: 'Oversupply warning',
    body: '{product} demand satisfaction in {city} dropped below 30%.',
  },
  b2bSale: {
    title: 'B2B sale fulfilled',
    body: '{buyer} bought {quantity} {item} from {building}.',
  },
  mineReplenished: {
    title: 'Mine Replenished: {resource}',
    body: 'A secondary {resource} deposit has been discovered in {lot} ({city}). {amount} tonnes are now available for extraction.',
  },
  firstDeliverySeller: {
    title: 'First supply contract delivery completed',
    body: '{buyer} received the first scheduled shipment.',
  },
  firstDeliveryBuyer: {
    title: 'First supply contract delivery completed',
    body: '{seller} delivered the first scheduled shipment.',
  },
  contractFulfilled: {
    title: 'Supply contract fulfilled',
    body: 'A supply contract reached its final delivery tick.',
  },
  penaltyPaid: {
    title: 'Supply contract penalty applied',
    body: 'Penalty applied for under-delivery: {amount} {currency}.',
  },
  penaltyReceived: {
    title: 'Supply contract penalty applied',
    body: 'Penalty credit received: {amount} {currency}.',
  },
  contractWaitingFunds: {
    title: 'Supply contract waiting',
    body: '{buyer} cannot pay a full delivery from {seller} in {currency}. Nothing ships and the contract does not count down until that changes.',
  },
  contractWaitingUnit: {
    title: 'Supply contract waiting',
    body: '{buyer} has no purchasing unit for the delivery from {seller}. Nothing ships and the contract does not count down until that changes.',
  },
  contractSourceGone: {
    title: 'Supply contract ended',
    body: 'The building that supplied {buyer} from {seller} no longer stands. The contract ended without a penalty.',
  },
  shipmentSent: {
    title: 'Shipment arrived',
    body: 'Shipment arrived at {destination}: {quantity} {item} from {source}.',
  },
  shipmentDelivered: {
    title: 'Shipment arrived',
    body: '{seller} delivered {quantity} {item} to {destination}.',
  },
  logisticsCost: {
    title: 'Logistics cost warning',
    body: 'Shipping cost reached {percent}% of sale price on shipment to {destination}.',
  },
  governmentContractCompleted: {
    title: 'Government contract completed',
    body: "Contract '{contract}' has been fulfilled. Revenue credited: {revenue} {currency}.",
  },
  buildingDestroyed: {
    title: 'Building destroyed',
    body: "'{building}' was destroyed. {refund} {currency} was credited to your account.",
  },
  takeover: {
    title: 'Takeover alert',
    body: '{player} reached {percent}% ownership in {company}.',
  },
  supplyProposed: {
    title: 'Supply contract proposed',
    body: '{seller} proposed a long-term supply contract.',
  },
  supplyCounter: {
    title: 'Supply contract counter proposal',
    body: 'A counter proposal was submitted for your supply contract.',
  },
  supplyAccepted: {
    title: 'Supply contract accepted',
    body: '{company} accepted your supply contract.',
  },
  supplyRejected: {
    title: 'Supply contract rejected',
    body: 'A supply contract offer was rejected.',
  },
  upgradeApplied: {
    title: 'Building upgrade applied',
    body: '{building} applied {changes} pending layout change(s).',
  },
  offerClosed: {
    title: 'Your offer was closed',
    body: "'{building}' was demolished. Your offer of {price} {currency} is closed and the money is back in your account.",
  },
  supplierMerged: {
    title: 'Your supplier was merged',
    body: '{company} was merged into another company. Purchasing units locked to it can no longer buy from it (those that also use the global exchange still buy there); choose a new supplier.',
  },
  depositReturned: {
    title: 'Deposit returned',
    body: '{bank} was closed. Your deposit of {amount} {currency} is in account {account}.',
  },
  advertisingStopped: {
    title: 'Advertising stopped',
    body: '{mediaHouse} no longer stands, so your campaigns booked with it are stopped and cost nothing. Choose another media house.',
  },
  offerOwnerLeft: {
    title: 'Offer rejected',
    body: 'Your offer for {building} was cancelled because its owner left the game. Your money was returned.',
  },
  supplyUnitGone: {
    title: 'Supply contract ended',
    body: '{seller} no longer has the sales unit behind its supply contract with {buyer}, so the contract was cancelled.',
  },
  offerSoldElsewhere: {
    title: 'Your offer was not accepted',
    body: 'Your offer of {price} {currency} for {building} was not accepted (building sold to another buyer).',
  },
  buildingSold: {
    title: 'Building sold',
    body: 'Your building {building} was sold to {buyer} for {price} {currency}.',
  },
  buildingSoldWithDebt: {
    title: 'Building sold',
    body: 'Your building {building} was sold to {buyer} for {price} {currency}. Debt settlement: {debt} {debtCurrency}. Net proceeds: {proceeds} {currency}.',
  },
  offerAccepted: {
    title: 'Offer accepted!',
    body: 'Your offer of {price} {currency} for {building} was accepted. Building transferred to {buyer}.',
  },
  offerRejected: {
    title: 'Offer rejected',
    body: 'Your offer of {price} {currency} for {building} was rejected by the seller.',
  },
  offerReceived: {
    title: 'New offer on your building',
    body: '{buyer} offered {price} {currency} for {building}.',
  },
  achievementUnlocked: {
    title: 'Achievement Unlocked!',
    body: 'You earned the "{badge}" badge. {condition}',
  },
  orderAccountClosed: {
    title: 'Stock order cancelled',
    body: 'The account of your {symbol} order is closed. It was cancelled and its cash returned to account {account}.',
  },
  orderOnDeposit: {
    title: 'Stock order cancelled',
    body: 'Your {symbol} order settled on a bank deposit, which cannot trade. It was cancelled.',
  },
  orderOnDepositReturned: {
    title: 'Stock order cancelled',
    body: 'Your {symbol} order settled on a bank deposit, which cannot trade. It was cancelled and its cash returned.',
  },
  orderAtClosedBank: {
    title: 'Stock order cancelled',
    body: '{bank} was closed. Your {symbol} order settled on a deposit there and was cancelled.',
  },
  badge: {
    FIRST_MILLION: 'First Million',
    MONOPOLIST: 'Monopolist',
    MASTER_TRADER: 'Master Trader',
    POWER_MAGNATE: 'Power Magnate',
    CITY_PIONEER: 'City Pioneer',
    EXPORT_CHAMPION: 'Export Champion',
    INDUSTRY_LEADER: 'Industry Leader',
    MARKET_DOMINATOR: 'Market Dominator',
    RANK_CLIMBER: 'Rank Climber',
    LEGENDARY_TYCOON: 'Legendary Tycoon',
    FIRST_B2B_TRADE: 'First B2B Trade',
    LOAN_MASTER: 'Loan Master',
    MEDIA_MOGUL: 'Media Mogul',
    BANK_BARON: 'Bank Baron',
    MARKET_DOMINATOR_V2: 'Market Dominator',
    TOP_RANK: 'Top Rank',
    WEALTH_MILESTONE: 'Wealth Milestone',
  },
  badgeCondition: {
    FIRST_MILLION: 'Accumulate $1,000,000 USD in total wealth.',
    MONOPOLIST: 'Own buildings in all three cities simultaneously.',
    MASTER_TRADER: 'Complete 100 exchange trades.',
    POWER_MAGNATE: 'Own a power plant that supplies 10+ buildings.',
    CITY_PIONEER: 'Be the first player to place a building in any city.',
    EXPORT_CHAMPION: 'Sell 10,000 units of products across all companies.',
    INDUSTRY_LEADER: 'Reach leaderboard rank #1 in any single city by revenue.',
    MARKET_DOMINATOR: 'Hold >50% market share in any product in any city for 10 consecutive ticks.',
    RANK_CLIMBER: 'Improve leaderboard rank by 10+ positions in a single tax year.',
    LEGENDARY_TYCOON: 'Accumulate $100,000,000 USD in total wealth.',
    FIRST_B2B_TRADE: 'Complete your first B2B wholesale trade.',
    LOAN_MASTER: 'Complete a lender bounty by maintaining active loan business.',
    MEDIA_MOGUL: 'Complete a media-owner bounty with an active Media House.',
    BANK_BARON: 'Complete a banker bounty with external deposits.',
    MARKET_DOMINATOR_V2: 'Complete a company-master bounty by dominating company rankings.',
    TOP_RANK: 'Reach global leaderboard rank #1.',
    WEALTH_MILESTONE: 'Reach $1,000,000 USD total personal wealth.',
  },
}
