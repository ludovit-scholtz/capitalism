import { describe, expect, it } from 'vitest'
import type { PlayerBankAccountSummary } from '@/types'
import {
  getTransferDestinations,
  getVisibleBankTransferValidationMessage,
  resetBankTransferDraftAfterSuccess,
} from '@/lib/bankTransferForm'

describe('bankTransferForm', () => {
  it('shows validation error only after submit attempt', () => {
    expect(getVisibleBankTransferValidationMessage('Enter a positive amount.', false)).toBeNull()
    expect(getVisibleBankTransferValidationMessage('Enter a positive amount.', true)).toBe(
      'Enter a positive amount.',
    )
  })

  it('returns null when there is no validation issue', () => {
    expect(getVisibleBankTransferValidationMessage(null, true)).toBeNull()
  })

  it('resets draft state after successful transfer', () => {
    expect(resetBankTransferDraftAfterSuccess()).toEqual({
      amount: null,
      description: '',
      submitAttempted: false,
    })
  })
})

describe('getTransferDestinations', () => {
  const account = (id: string, extra: Partial<PlayerBankAccountSummary> = {}) =>
    ({ id, currencyCode: 'EUR', ownerType: 'PERSON', isDepositAccount: false, ...extra }) as PlayerBankAccountSummary

  it('offers other wallets and company deposits in the same currency, not personal deposits', () => {
    const accounts = [
      account('from', { isDepositAccount: true }),
      account('wallet'),
      account('deposit', { isDepositAccount: true }),
      account('company-deposit', { ownerType: 'COMPANY', isDepositAccount: true }),
      account('usd', { currencyCode: 'USD' }),
    ]

    const ids = getTransferDestinations(accounts, accounts[0]).map((a) => a.id)

    expect(ids).toEqual(['wallet', 'company-deposit'])
  })

  it('offers nothing before a source is chosen', () => {
    expect(getTransferDestinations([account('a')], undefined)).toEqual([])
  })
})

describe('getTransferDestinations and refusing accounts', () => {
  it('leaves out accounts the server would not take money into', () => {
    const account = (id: string, canReceiveTransfer?: boolean) =>
      ({ id, currencyCode: 'EUR', ownerType: 'COMPANY', canReceiveTransfer }) as PlayerBankAccountSummary
    const accounts = [account('from'), account('ok', true), account('unknown'), account('capital', false)]

    expect(getTransferDestinations(accounts, accounts[0]).map((a) => a.id)).toEqual(['ok', 'unknown'])
  })
})
