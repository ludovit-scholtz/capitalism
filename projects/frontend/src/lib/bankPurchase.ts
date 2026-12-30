/** The base capital a bank needs in a city's currency; mirrors the server's table. */
export function bankBaseCapital(currencyCode: string): number {
  const scaled: Record<string, number> = {
    CZK: 240_000_000,
    GBP: 8_600_000,
    CNY: 72_000_000,
    INR: 835_000_000,
  }
  return scaled[currencyCode] ?? 10_000_000
}

export interface FundingAccount {
  companyId: string | null
  ownerType: string
  currencyCode: string
  balance: number
  canSettleTrades?: boolean
}

/** The company's accounts in a currency that can pay, largest first. Deposits are left out. */
function payingBalances(accounts: FundingAccount[], companyId: string, currencyCode: string) {
  return accounts
    .filter(
      (a) =>
        a.ownerType === 'COMPANY' &&
        a.companyId === companyId &&
        a.currencyCode.toUpperCase() === currencyCode &&
        a.canSettleTrades !== false,
    )
    .map((a) => a.balance)
    .sort((a, b) => b - a)
}

/** What a purchase can spend: the server charges one account, not the sum of them. */
export function largestAccountBalance(
  accounts: FundingAccount[],
  companyId: string | undefined,
  currencyCode: string,
): number {
  return companyId ? (payingBalances(accounts, companyId, currencyCode)[0] ?? 0) : 0
}

/**
 * Whether a company can buy a bank lot, which opens the bank in the same step. The server takes the
 * lot from the largest account and then the base capital from one account.
 */
export function canBuyAndOpenBank(
  accounts: FundingAccount[],
  companyId: string,
  currencyCode: string,
  lotCost: number,
  baseCapital: number,
): boolean {
  const [largest = 0, second = 0] = payingBalances(accounts, companyId, currencyCode)
  return largest >= lotCost && Math.max(toCents(largest - lotCost), second) >= baseCapital
}

const toCents = (value: number) => Math.round(value * 100) / 100

/**
 * What the account that pays for a bank lot holds afterwards. The base capital comes from the same
 * account unless another one then holds more.
 */
export function payingBalanceAfterBank(
  accounts: FundingAccount[],
  companyId: string,
  currencyCode: string,
  lotCost: number,
  baseCapital: number,
): number {
  const [largest = 0, second = 0] = payingBalances(accounts, companyId, currencyCode)
  const left = toCents(largest - lotCost)
  return left >= second ? toCents(left - baseCapital) : left
}

/** The server's price of a lot with its building: the discount applies to each part, in cents. */
export function lotPurchaseCost(lotPrice: number, constructionCost: number, discountRate: number) {
  const off = (value: number) => Math.round(value * (1 - discountRate) * 100) / 100
  const total = off(lotPrice) + off(constructionCost)
  return { total: toCents(total), discount: toCents(lotPrice + constructionCost - total) }
}
