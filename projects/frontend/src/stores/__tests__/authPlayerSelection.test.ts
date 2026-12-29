import { readFileSync } from 'node:fs'
import { describe, expect, it } from 'vitest'

describe('player query', () => {
  // The account switcher holds the tax reserve back from personal cash (#766).
  it('asks for the tax reserve with the personal cash', () => {
    const source = readFileSync('src/stores/auth.ts', 'utf8')
    expect(source).toMatch(/personalCash\s+personalTaxReserve/)
  })
})
