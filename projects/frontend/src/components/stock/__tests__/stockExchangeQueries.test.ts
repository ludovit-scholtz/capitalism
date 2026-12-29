import { describe, expect, it } from 'vitest'
import { MY_BANK_ACCOUNTS_QUERY } from '@/components/stock/stockExchangeQueries'

describe('stock exchange account query', () => {
  // Without the flag the settlement pickers would offer personal deposits, which the server rejects.
  it('asks which accounts are deposits', () => {
    expect(MY_BANK_ACCOUNTS_QUERY).toMatch(/myBankAccounts \{[^}]*isDepositAccount[^}]*\}/)
    expect(MY_BANK_ACCOUNTS_QUERY).toMatch(/myBankAccounts \{[^}]*canSettleTrades[^}]*\}/)
    // The pickers show what can be spent, without the money reserved for tax.
    expect(MY_BANK_ACCOUNTS_QUERY).toMatch(/myBankAccounts \{[^}]*spendableBalance[^}]*\}/)
  })
})
