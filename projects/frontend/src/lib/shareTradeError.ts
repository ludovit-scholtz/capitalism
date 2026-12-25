import { GraphQLError } from '@/lib/graphql'

const MESSAGE_KEYS: Record<string, string> = {
  INVALID_CLIENT_OVERRIDE: 'stockExchange.actionFailed',
  SHARES_RESERVED: 'stockExchange.sharesReserved',
  FORBIDDEN: 'stockExchange.settlementAccountUnavailable',
  BANK_ACCOUNT_CLOSED: 'stockExchange.settlementAccountUnavailable',
  INVALID_SETTLEMENT_ACCOUNT: 'stockExchange.settlementAccountUnavailable',
  INVALID_SETTLEMENT_CURRENCY: 'stockExchange.settlementAccountUnavailable',
}

/** What to show when buying or selling shares failed: the translated reason if the code is known, else the server's text. */
export function shareTradeErrorMessage(err: unknown, t: (key: string) => string): string {
  const key = err instanceof GraphQLError && err.code ? MESSAGE_KEYS[err.code] : undefined
  if (key) return t(key)
  return err instanceof Error ? err.message : t('stockExchange.actionFailed')
}
