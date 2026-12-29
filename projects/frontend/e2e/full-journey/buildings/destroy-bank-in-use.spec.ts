import { test, expect } from '@playwright/test'
import { setupMockApi, makePlayer, loginAs } from '../../helpers/mock-api'

test('demolishing a bank in use says what to settle first', async ({ page }) => {
  const player = makePlayer({
    onboardingCompletedAtUtc: '2026-01-01T00:00:00Z',
    companies: [
      {
        id: 'co-1',
        playerId: 'player-1',
        name: 'Lender',
        cash: 500000,
        foundedAtUtc: '2026-01-01T00:00:00Z',
        buildings: [
          {
            id: 'bank-1',
            companyId: 'co-1',
            cityId: 'city-ba',
            type: 'BANK',
            name: 'Old Bank',
            latitude: 48.15,
            longitude: 17.11,
            level: 1,
            powerConsumption: 1,
            isForSale: false,
            builtAtUtc: '2026-01-01T00:00:00Z',
            pendingConfiguration: null,
            units: [],
          },
        ],
      },
    ],
  })
  const state = setupMockApi(page, { players: [player] })
  // Registered after the mock API, so it answers the demolition first and passes everything else on.
  await page.route('**/graphql', async (route) => {
    if (!route.request().postDataJSON()?.query?.includes('destroyBuilding(')) {
      return route.fallback()
    }
    await route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        errors: [{ message: 'Refused.', extensions: { code: 'BANK_IN_USE' } }],
      }),
    })
  })
  await loginAs(page, state, player)
  await page.goto('/building/bank-1/sell')

  await page.getByRole('button', { name: /Destroy Building/ }).click()
  await page.locator('.confirm-destroy-btn').click()

  await expect(page.getByText(/Settle them before demolishing it/)).toBeVisible()
})
