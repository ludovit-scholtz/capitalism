import { test, expect } from '@playwright/test'
import { setupMockApi, makePlayer, loginAs } from '../../helpers/mock-api'

test('offering money that sits in a deposit says to withdraw it first', async ({ page }) => {
  const player = makePlayer({
    onboardingCompletedAtUtc: '2026-01-01T00:00:00Z',
    activeAccountType: 'COMPANY',
    activeCompanyId: 'co-1',
    companies: [
      {
        id: 'co-1',
        playerId: 'player-1',
        name: 'My Corp',
        cash: 1000000,
        foundedAtUtc: '2026-01-01T00:00:00Z',
        buildings: [],
      },
    ],
  })
  const state = setupMockApi(page, {
    players: [player],
    buildingMarketListings: [
      {
        pendingOfferCount: 0,
        building: {
          id: 'bldg-1',
          name: 'Iron Mine Alpha',
          type: 'MINE',
          isForSale: true,
          askingPrice: 500000,
          level: 2,
          city: { id: 'city-ba', name: 'Bratislava', currencyCode: 'EUR', countryCode: 'SK' },
          company: { id: 'co-seller', name: 'Seller Corp', player: { displayName: 'Alice' } },
        },
      },
    ],
  })
  // Registered after the mock API, so it answers the offer first and passes everything else on.
  await page.route('**/graphql', async (route) => {
    if (!route.request().postDataJSON()?.query?.includes('makeOfferOnBuilding')) {
      return route.fallback()
    }
    await route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({
        errors: [{ message: 'Refused.', extensions: { code: 'FUNDS_IN_DEPOSIT' } }],
      }),
    })
  })
  await loginAs(page, state, player)
  await page.goto('/buildings/market')

  await page.getByRole('button', { name: 'Make Offer' }).click()
  await page.getByRole('button', { name: 'Submit Offer' }).click()

  await expect(page.getByText('Your money is in a bank deposit. Withdraw it first, then make the offer.')).toBeVisible()
})
