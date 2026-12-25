import { describe, expect, it } from 'vitest'
import de from '@/i18n/locales/de'
import en from '@/i18n/locales/en'
import sk from '@/i18n/locales/sk'
import { closeAccountErrorKey } from '../closeAccountError'

describe('closeAccountErrorKey', () => {
  it.each([
    'ACCOUNT_IN_USE',
    'NON_ZERO_BALANCE',
    'REPAYMENT_ACCOUNT_HAS_UNPAID_LOANS',
    'ACCOUNT_HAS_OPEN_ORDERS',
  ])('has a message in every language for %s', (code) => {
    const name = closeAccountErrorKey(code)!.replace('bank.', '')
    for (const locale of [en, sk, de]) {
      expect((locale.bank as Record<string, unknown>)[name]).toBeTruthy()
    }
  })

  it('leaves unknown or missing codes to the server message', () => {
    expect(closeAccountErrorKey('SOMETHING_ELSE')).toBeNull()
    expect(closeAccountErrorKey(undefined)).toBeNull()
  })
})
