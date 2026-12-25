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

/**
 * Whether a company can buy a bank lot and then open the bank. The server takes the lot from the
 * largest account and the base capital from one account afterwards, so after paying for the lot a
 * single account must still hold the whole capital. Deposits are left out: they are not meant to
 * pay, although the server can still pick one (see ROADMAP).
 */
export function canBuyAndOpenBank(
  accounts: FundingAccount[],
  companyId: string,
  currencyCode: string,
  lotCost: number,
  baseCapital: number,
): boolean {
  const [largest = 0, second = 0] = accounts
    .filter(
      (a) =>
        a.ownerType === 'COMPANY' &&
        a.companyId === companyId &&
        a.currencyCode.toUpperCase() === currencyCode &&
        a.canSettleTrades !== false,
    )
    .map((a) => a.balance)
    .sort((a, b) => b - a)
  return largest >= lotCost && Math.max(largest - lotCost, second) >= baseCapital
}
