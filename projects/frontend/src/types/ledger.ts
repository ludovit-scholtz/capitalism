import type { BuildingLedgerSummary } from './building'

/** Company financial ledger summary */
export interface CompanyLedgerSummary {
  companyId: string
  companyName: string
  gameYear: number
  isCurrentGameYear: boolean
  currentCash: number
  /** ISO 4217 code for the company's primary operating currency. */
  primaryCurrencyCode: string
  /** Display symbol for the primary currency (e.g. "€", "Kč"). */
  primaryCurrencySymbol: string
  /** True when the company has buildings in multiple cities with different currencies. */
  hasMixedCurrencies: boolean
  totalRevenue: number
  totalGovernmentContractRevenue?: number
  totalMediaHouseIncome: number
  totalOtherIncome?: number
  totalRentIncome: number
  totalPropertyMaintenance: number
  totalPurchasingCosts: number
  totalShippingCosts: number
  totalLaborCosts: number
  totalEnergyCosts: number
  totalMarketingCosts: number
  totalTaxPaid: number
  totalOtherCosts: number
  taxableIncome: number
  estimatedIncomeTax: number
  netIncome: number
  // Banking income/expense
  totalDepositInterestReceived: number
  totalDepositInterestPaid: number
  totalLoanInterestIncome: number
  totalLoanInterestExpense: number
  totalLoanPenalties: number
  propertyValue: number
  propertyAppreciation: number
  buildingValue: number
  inventoryValue: number
  totalDepositsPlaced: number
  totalAssets: number
  totalPropertyPurchases: number
  totalStockPurchaseCashOut: number
  totalStockSaleCashIn: number
  cashFromOperations: number
  cashFromInvestments: number
  cashFromBanking: number
  firstRecordedTick: number
  lastRecordedTick: number
  incomeTaxDueAtTick: number
  incomeTaxDueGameTimeUtc: string
  incomeTaxDueGameYear: number
  isIncomeTaxSettled: boolean
  buildingSummaries: BuildingLedgerSummary[]
  history: CompanyLedgerHistoryYear[]
}

export interface CompanyLedgerHistoryYear {
  gameYear: number
  isCurrentGameYear: boolean
  totalRevenue: number
  totalLaborCosts: number
  totalEnergyCosts: number
  netIncome: number
  totalTaxPaid: number
  taxableIncome: number
  estimatedIncomeTax: number
  firstRecordedTick: number
  lastRecordedTick: number
}

export interface CityRevenueTrendPoint {
  tick: number
  revenue: number
}

export interface CompanyCityFinancialSummary {
  cityId: string
  cityName: string
  currencyCode: string
  currencySymbol: string
  revenue: number
  costs: number
  profit: number
  revenueTrend: CityRevenueTrendPoint[]
}

export interface LedgerEntryResult {
  id: string
  category: string
  description: string
  amount: number
  recordedAtTick: number
  buildingId: string | null
  buildingName: string | null
  buildingType: string | null
  buildingUnitId: string | null
  productTypeId: string | null
  productName: string | null
  resourceTypeId: string | null
  resourceName: string | null
  currencyCode: string
  currencySymbol: string
  eventTag?: string | null
  eventDescription?: string | null
}
