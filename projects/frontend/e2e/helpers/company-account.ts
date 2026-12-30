import type { setupMockApi } from './mock-api'

/** Signs the player in and gives their `company-1` the bank account a purchase is paid from. */
export function signInWithCompanyAccount(state: ReturnType<typeof setupMockApi>, playerId: string) {
  state.currentUserId = playerId
  state.currentToken = `token-${playerId}`
  state.myBankAccounts.push({
    id: 'bank-company-1',
    accountNumber: '8000000000000001',
    currencyCode: 'EUR',
    currencySymbol: '€',
    balance: 500_000,
    companyId: 'company-1',
    companyName: 'Test Empire',
    ownerType: 'COMPANY',
    ownerDisplayName: 'Test Empire',
  })
}
