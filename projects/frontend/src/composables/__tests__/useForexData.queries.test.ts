import { readFileSync } from 'node:fs'
import { fileURLToPath } from 'node:url'
import { describe, expect, it } from 'vitest'

// The forex forms fall back to the gross balance when the field is missing, so a dropped field fails silently.
describe('useForexData queries', () => {
  const source = readFileSync(fileURLToPath(new URL('../useForexData.ts', import.meta.url)), 'utf8')

  it('asks for the spendable balance wherever it asks for a balance', () => {
    const balanceSelections = source.match(/currencySymbol balance\b[^\n}]*/g) ?? []
    expect(balanceSelections).toHaveLength(5)
    for (const selection of balanceSelections) expect(selection).toContain('spendableBalance')
  })

  // Without the flag the transfer form would offer personal deposits, which the server rejects.
  it('asks which accounts are deposits wherever it loads accounts', () => {
    const accountQueries = source.match(/myBankAccounts \{[^}]*\}/g) ?? []
    expect(accountQueries).toHaveLength(3)
    for (const query of accountQueries) {
      expect(query).toContain('isDepositAccount')
      // Without it the swap form cannot tell a company deposit from a government bank account.
      expect(query).toContain('canSettleTrades')
      // Without these the transfer form offers what the server refuses.
      expect(query).toContain('canReceiveTransfer')
      expect(query).toContain('canSendTransfer')
    }
  })
})
