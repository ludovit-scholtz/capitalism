import { GraphQLError } from '@/lib/graphql'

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

/** What to show when closing an account failed: the translated reason if the code is known, else the server's text. */
export function closeAccountErrorMessage(err: unknown, t: (key: string) => string): string {
  const key = closeAccountErrorKey(err instanceof GraphQLError ? err.code : undefined)
  return key ? t(key) : err instanceof Error ? err.message : String(err)
}
