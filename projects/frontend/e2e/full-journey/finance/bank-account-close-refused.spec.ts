import { test, expect } from '@playwright/test'
import { setupMockApi, makePlayer, loginAs } from '../../helpers/mock-api'

const COMPANY_ID = 'close-refused-company'

test('explains why an account with open stock orders cannot be closed', async ({ page }) => {
  const player = makePlayer({ onboardingCompletedAtUtc: '2026-01-01T00:00:00Z' })
  player.companies.push({
    id: COMPANY_ID,
    playerId: player.id,
    name: 'Orders Corp',
    cash: 0,
    foundedAtUtc: '2026-01-01T00:00:00Z',
    buildings: [],
  })
  const state = setupMockApi(page, { players: [player] })
  state.myBankAccounts = [
    {
      id: 'acc-with-order',
      accountNumber: '1111222233334444',
      currencyCode: 'USD',
      currencySymbol: '$',
      balance: 0,
      companyId: COMPANY_ID,
      companyName: 'Orders Corp',
      bankBuildingId: null,
      cityId: 'city-ba',
    },
  ]
  await page.route('**/graphql', async (route) => {
    const query: string = JSON.parse(route.request().postData() ?? '{}')?.query ?? ''
    if (!query.includes('closeCompanyBankAccount')) {
      return route.fallback()
    }
    return route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        errors: [{ message: 'server text', extensions: { code: 'ACCOUNT_HAS_OPEN_ORDERS' } }],
      }),
    })
  })

  await loginAs(page, state, player)
  await page.goto('/loans')
  await page.getByRole('tab', { name: 'Accounts' }).click()
  const card = page.locator('[data-testid="bank-account-row"]').first()
  page.once('dialog', (dialog) => dialog.accept())
  await card.getByRole('button', { name: 'Close Account' }).click()

  await expect(card.locator('.close-account-error')).toHaveText(
    'This account has open stock orders. Cancel them before closing it.',
  )
})
