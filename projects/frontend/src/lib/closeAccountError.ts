const MESSAGE_KEYS: Record<string, string> = {
  ACCOUNT_IN_USE: 'bank.closeAccountBlockedInUse',
  NON_ZERO_BALANCE: 'bank.closeAccountNonZeroHint',
  REPAYMENT_ACCOUNT_HAS_UNPAID_LOANS: 'bank.closeAccountBlockedActiveLoan',
  ACCOUNT_HAS_OPEN_ORDERS: 'bank.closeAccountBlockedOpenOrders',
}

/** The translation key explaining why closing a bank account was refused, if the code is a known one. */
export function closeAccountErrorKey(code: string | undefined): string | null {
  return code ? (MESSAGE_KEYS[code] ?? null) : null
}
