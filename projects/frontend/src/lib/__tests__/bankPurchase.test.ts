import { describe, expect, it } from 'vitest'
import { bankBaseCapital, canBuyAndOpenBank, largestAccountBalance, type FundingAccount } from '../bankPurchase'

const account = (balance: number, over: Partial<FundingAccount> = {}): FundingAccount => ({
  companyId: 'c1',
  ownerType: 'COMPANY',
  currencyCode: 'CZK',
  balance,
  ...over,
})

const check = (accounts: FundingAccount[], lotCost = 100) =>
  canBuyAndOpenBank(accounts, 'c1', 'CZK', lotCost, 1000)

describe('bankBaseCapital', () => {
  it('scales the capital to the currency', () => {
    expect(bankBaseCapital('EUR')).toBe(10_000_000)
    expect(bankBaseCapital('CZK')).toBe(240_000_000)
    expect(bankBaseCapital('GBP')).toBe(8_600_000)
  })
})

describe('canBuyAndOpenBank', () => {
  it('needs the lot on top of the capital', () => {
    expect(check([account(1000)])).toBe(false)
    expect(check([account(1100)])).toBe(true)
  })

  it('needs the capital in a single account', () => {
    expect(check([account(900), account(900)])).toBe(false)
    expect(check([account(1050), account(1000)])).toBe(true)
  })

  it('ignores deposits, other currencies and other owners', () => {
    expect(check([account(5000, { canSettleTrades: false })])).toBe(false)
    expect(check([account(5000, { currencyCode: 'EUR' })])).toBe(false)
    expect(check([account(5000, { companyId: 'c2' })])).toBe(false)
    expect(check([account(5000, { ownerType: 'PERSON' })])).toBe(false)
  })

  it('checks the capital alone before a lot is chosen', () => {
    expect(check([account(1000)], 0)).toBe(true)
    expect(check([], 0)).toBe(false)
  })
})

describe('largestAccountBalance', () => {
  const account = (balance: number, extra: object = {}) => ({
    companyId: 'c1',
    ownerType: 'COMPANY',
    currencyCode: 'EUR',
    balance,
    ...extra,
  })

  it('offers one account, never the sum, and no deposit', () => {
    const accounts = [account(3), account(5), account(9, { canSettleTrades: false })]
    expect(largestAccountBalance(accounts, 'c1', 'EUR')).toBe(5)
    expect(largestAccountBalance(accounts, undefined, 'EUR')).toBe(0)
  })
})
