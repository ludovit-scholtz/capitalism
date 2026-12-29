import type { PlayerBankAccountSummary } from '@/types'

export interface BankTransferDraftState {
  amount: number | null
  description: string
  submitAttempted: boolean
}

export function getVisibleBankTransferValidationMessage(
  validationMessage: string | null,
  submitAttempted: boolean,
): string | null {
  if (!submitAttempted) return null
  return validationMessage
}

export function resetBankTransferDraftAfterSuccess(): BankTransferDraftState {
  return {
    amount: null,
    description: '',
    submitAttempted: false,
  }
}

/** A deposit the player holds personally. Money can be moved out of it, never into it. */
export function isPersonalDeposit(account: PlayerBankAccountSummary): boolean {
  return account.ownerType === 'PERSON' && account.isDepositAccount
}

/**
 * Accounts money can be moved to: another account in the same currency.
 */
export function getTransferDestinations(
  accounts: PlayerBankAccountSummary[],
  from: PlayerBankAccountSummary | undefined,
): PlayerBankAccountSummary[] {
  if (!from) return []
  return accounts.filter(
    (account) =>
      account.id !== from.id &&
      account.currencyCode === from.currencyCode &&
      !isPersonalDeposit(account) &&
      account.canReceiveTransfer !== false,
  )
}
