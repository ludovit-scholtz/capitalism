import { expect, test } from '@playwright/test'
import { loginAs, makePlayer, setupMockApi } from '../../helpers/mock-api'

test('the exchange buy window does not offer a bank deposit', async ({ page }) => {
  const player = makePlayer({ onboardingCompletedAtUtc: '2026-01-01T00:00:00Z' })
  const state = setupMockApi(page, { players: [player] })
  const account = {
    currencyCode: 'EUR',
    currencySymbol: '€',
    companyId: 'company-1',
    companyName: 'Traders',
    ownerType: 'COMPANY' as const,
    ownerDisplayName: 'Traders',
  }
  state.myBankAccounts = [
    { ...account, id: 'deposit', accountNumber: '1111', balance: 9000, canSettleTrades: false },
    { ...account, id: 'ordinary', accountNumber: '2222', balance: 100, canSettleTrades: true },
  ]

  await loginAs(page, state, player)
  await page.goto('/exchange')
  await page.locator('.buy-btn').first().click()

  const select = page.getByRole('dialog').locator('#buy-bank-account')
  await expect(select).toHaveValue('ordinary')
  await expect(select.locator('option[value="deposit"]')).toHaveCount(0)
})
