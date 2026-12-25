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
 * single account must still hold the whole capital. Deposits cannot pay either.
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
