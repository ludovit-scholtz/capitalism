import { describe, expect, it } from 'vitest'
import { BANK_INFO_QUERY } from '../bankManagementQueries'

describe('BANK_INFO_QUERY', () => {
  it('selects what the closed bank view reads', () => {
    for (const field of ['baseCapitalDeposited', 'hasCustomerDeposits', 'centralBankDebt']) {
      expect(BANK_INFO_QUERY).toContain(field)
    }
  })
})
