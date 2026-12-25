import { test, expect } from '@playwright/test'
import { setupMockApi, makePlayer, loginAs } from '../../helpers/mock-api'

test('selling shares that open orders offer is refused with the reason', async ({ page }) => {
  const player = makePlayer({
    onboardingCompletedAtUtc: '2026-01-01T00:00:00Z',
    companies: [
      {
        id: 'company-offered',
        playerId: 'player-1',
        name: 'Offered Corp',
        cash: 500_000,
        totalSharesIssued: 10_000,
        dividendPayoutRatio: 0.25,
        foundedAtUtc: '2026-01-01T00:00:00Z',
        buildings: [],
      },
    ],
  })
  const state = setupMockApi(page, { players: [player] })
  state.shareholdings = [{ companyId: 'company-offered', ownerPlayerId: 'player-1', ownerCompanyId: null, shareCount: 2000 }]
  player.activeAccountType = 'PERSON'
  player.activeCompanyId = null
  state.myBankAccounts = [
    {
      id: 'person-usd',
      accountNumber: '5555000044447777',
      currencyCode: 'USD',
      currencySymbol: '$',
      balance: 1000,
      companyId: null,
      companyName: null,
      ownerType: 'PERSON',
      ownerDisplayName: player.displayName,
      cityId: 'city-ba',
    },
  ]
  await page.route('**/graphql', async (route) => {
    if (!route.request().postData()?.includes('sellShares')) return route.fallback()
    return route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({ errors: [{ message: 'raw server text', extensions: { code: 'SHARES_RESERVED' } }] }),
    })
  })
  await loginAs(page, state, player)
  await page.goto('/stock-exchange')

  await page.locator('tr.listing-row', { hasText: 'Offered Corp' }).getByRole('button', { name: 'Trade' }).click()
  await page.getByLabel(/Share quantity Offered Corp/).fill('500')
  await page.getByRole('button', { name: /Sell @ / }).click()

  await expect(page.getByText('offered in your open sell orders')).toBeVisible()
})
