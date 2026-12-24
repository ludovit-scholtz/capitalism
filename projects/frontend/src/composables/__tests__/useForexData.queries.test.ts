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
})
