import { test, expect } from '@playwright/test'
import { setupMockApi, makePlayer, loginAs } from '../../helpers/mock-api'

test('a deposit account statement names the transfers into it', async ({ page }) => {
  const player = makePlayer({ onboardingCompletedAtUtc: '2026-01-01T00:00:00Z' })
  player.companies.push({
    id: 'saving-co',
    playerId: player.id,
    name: 'Saving Co',
    cash: 500,
    foundedAtUtc: '2026-01-01T00:00:00Z',
    buildings: [],
  })
  const state = setupMockApi(page, { players: [player] })
  state.myBankAccounts = [
    {
      id: 'deposit-account',
      accountNumber: '5555000022224444',
      currencyCode: 'USD',
      currencySymbol: '$',
      balance: 500,
      companyId: 'saving-co',
      companyName: 'Saving Co',
      ownerType: 'COMPANY',
      ownerDisplayName: 'Saving Co',
      cityId: 'city-ba',
      isClosed: true,
    },
  ]
  state.myBankAccounts.push({
    ...state.myBankAccounts[0],
    id: 'open-account',
    accountNumber: '5555000099998888',
    balance: 0,
    isClosed: false,
  })
  state.bankStatementRows['saving-co'] = [
    {
      id: 'deposit-in',
      recordedAtTick: 120,
      recordedAtUtc: '2026-01-05T00:00:00Z',
      description: 'Deposit opened at City Bank',
      category: 'BANK_ACCOUNT_TRANSFER_IN',
      amount: 500,
      runningBalance: 500,
      buildingId: null,
      buildingName: null,
    },
  ]

  await loginAs(page, state, player)
  await page.goto('/bank-statement/saving-co')
  await expect(page).toHaveURL(/open-account/)
  await page.goto('/bank-statement/deposit-account')

  // A closed account stays selectable so that its history can still be read.
  await expect(page.getByRole('option', { name: /Closed/ })).toHaveCount(1)
  const row = page.getByRole('row', { name: /Deposit opened at City Bank/ })
  await expect(row).toContainText('Transfer In')
  await expect(row).toContainText('+')

  const fromTick = page.getByRole('spinbutton').first()
  await fromTick.fill('5')
  await page.getByRole('button', { name: 'Clear filter' }).click()
  await expect(fromTick).toHaveValue('')
})

test('loan and merger rows are marked by the direction of the money', async ({ page }) => {
  const player = makePlayer({ onboardingCompletedAtUtc: '2026-01-01T00:00:00Z' })
  player.companies.push({
    id: 'lending-co',
    playerId: player.id,
    name: 'Lending Co',
    cash: 500,
    foundedAtUtc: '2026-01-01T00:00:00Z',
    buildings: [],
  })
  const state = setupMockApi(page, { players: [player] })
  state.myBankAccounts = [
    {
      id: 'lending-account',
      accountNumber: '5555000033336666',
      currencyCode: 'USD',
      currencySymbol: '$',
      balance: 500,
      companyId: 'lending-co',
      companyName: 'Lending Co',
      ownerType: 'COMPANY',
      ownerDisplayName: 'Lending Co',
      cityId: 'city-ba',
    },
  ]
  const row = (id: string, description: string, category: string, amount: number) => ({
    id,
    recordedAtTick: 120,
    recordedAtUtc: '2026-01-05T00:00:00Z',
    description,
    category,
    amount,
    runningBalance: 500,
    buildingId: null,
    buildingName: null,
  })
  state.bankStatementRows['lending-co'] = [
    row('lent', 'Loan to a borrower', 'LOAN_ORIGINATION', -100),
    row('borrowed', 'Loan from a bank', 'LOAN_ORIGINATION', 300),
    row('merged', 'Balances from a merger', 'MERGER_BALANCE', 200),
  ]

  await loginAs(page, state, player)
  await page.goto('/bank-statement/lending-account')

  await expect(page.getByRole('row', { name: /Loan to a borrower/ })).toContainText('−')
  await expect(page.getByRole('row', { name: /Loan from a bank/ })).toContainText('+')
  const merged = page.getByRole('row', { name: /Balances from a merger/ })
  await expect(merged).toContainText('Merger Balance')
  await expect(merged).toContainText('+')
})
