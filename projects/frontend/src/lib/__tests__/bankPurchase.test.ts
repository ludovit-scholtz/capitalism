import { describe, expect, it } from 'vitest'
import { bankBaseCapital, lotPurchaseCost, payingBalanceAfterBank, canBuyAndOpenBank, largestAccountBalance, type FundingAccount } from '../bankPurchase'

const account = (balance: number, over: Partial<FundingAccount> = {}): FundingAccount => ({
  companyId: 'c1',
  ownerType: 'COMPANY',
  currencyCode: 'CZK',
  balance,
  ...over,
})

const check = (accounts: FundingAccount[], lotCost = 100) => canBuyAndOpenBank(accounts, 'c1', 'CZK', lotCost, 1000)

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

describe('lotPurchaseCost', () => {
  it('takes the referral discount off the lot and the building, each in cents', () => {
    expect(lotPurchaseCost(100_000.55, 50_000, 0.1)).toEqual({ total: 135_000.5, discount: 15_000.05 })
  })

  it('charges the full price without a discount', () => {
    expect(lotPurchaseCost(80_000, 0, 0)).toEqual({ total: 80_000, discount: 0 })
  })
})

describe('payingBalanceAfterBank', () => {
  it('takes the base capital from the same account when it still holds the most', () => {
    expect(payingBalanceAfterBank([account(20_000_000)], 'c1', 'CZK', 150_000, 10_000_000)).toBe(9_850_000)
  })

  it('leaves the paying account its rest when another account brings the capital', () => {
    const accounts = [account(11_000_000), account(10_500_000)]
    expect(payingBalanceAfterBank(accounts, 'c1', 'CZK', 1_000_000, 10_000_000)).toBe(10_000_000)
  })
})
