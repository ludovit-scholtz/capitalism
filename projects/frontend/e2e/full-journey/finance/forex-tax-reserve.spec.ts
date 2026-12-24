import { test, expect } from '@playwright/test'
import { setupMockApi, makePlayer, loginAs } from '../../helpers/mock-api'

test('forex swap offers only the money that is not reserved for tax', async ({ page }) => {
  const player = makePlayer({ onboardingCompletedAtUtc: '2026-01-01T00:00:00Z' })
  const state = setupMockApi(page, { players: [player] })
  const wallet = (id: string, currencyCode: string, balance: number, spendableBalance: number) => ({
    id,
    accountNumber: `${id}-0001`,
    currencyCode,
    currencySymbol: currencyCode,
    balance,
    spendableBalance,
    companyId: null,
    companyName: null,
    ownerType: 'PERSON',
    ownerDisplayName: 'Player',
    cityId: 'city-ba',
  })
  state.myBankAccounts = [wallet('usd', 'USD', 1000, 850), wallet('czk', 'CZK', 0, 0)]

  await loginAs(page, state, player)
  await page.goto('/forex')

  await page.locator('#from-bank-account').selectOption('usd')
  await page.locator('#to-bank-account').selectOption('czk')
  await expect(page.locator('.field-hint').first()).toContainText('850')
  await page.locator('#swap-amount').fill('900')
  await expect(page.getByText('Insufficient balance for this swap.')).toBeVisible()
})
