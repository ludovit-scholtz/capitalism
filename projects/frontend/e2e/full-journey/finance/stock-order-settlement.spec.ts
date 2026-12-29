import { test, expect } from '@playwright/test'
import { setupMockApi, makePlayer, loginAs } from '../../helpers/mock-api'

test('a limit order settles from the account chosen on the trade desk', async ({ page }) => {
  const player = makePlayer({ onboardingCompletedAtUtc: '2026-01-01T00:00:00Z' })
  const rival = makePlayer({
    id: 'player-listed',
    email: 'listed@test.com',
    companies: [
      {
        id: 'company-listed',
        playerId: 'player-listed',
        name: 'Listed Corp',
        cash: 500_000,
        totalSharesIssued: 10_000,
        dividendPayoutRatio: 0.2,
        foundedAtUtc: '2026-01-01T00:00:00Z',
        buildings: [],
      },
    ],
  })
  player.activeAccountType = 'PERSON'
  player.activeCompanyId = null
  const state = setupMockApi(page, { players: [player, rival] })
  const account = (id: string, accountNumber: string) => ({
    id,
    accountNumber,
    currencyCode: 'USD',
    currencySymbol: '$',
    balance: 1_000,
    companyId: null,
    companyName: null,
    ownerType: 'PERSON' as const,
    ownerDisplayName: player.displayName,
    cityId: 'city-ba',
  })
  state.myBankAccounts = [
    account('usd-first', '5555000011110001'),
    // 300 of it is reserved for tax, so only 700 is offered.
    { ...account('usd-second', '5555000011110002'), spendableBalance: 700 },
  ]

  await loginAs(page, state, player)
  await page.goto('/stock/trade/company-listed')
  await expect(page.locator('option[value="usd-second"]')).toContainText('$700')
  await page.getByLabel('Settlement account (USD)').selectOption('usd-second')
  await page.getByLabel('Limit price').fill('12.5')
  await page.getByLabel('Order quantity').fill('5')
  const placed = page.waitForRequest((request) =>
    Boolean(request.postData()?.includes('placeLimitOrder')),
  )
  await page.getByRole('button', { name: 'Place limit order' }).click()

  expect((await placed).postDataJSON().variables.input.bankAccountId).toBe('usd-second')
  await expect(page.getByText('Orders settle from the settlement account')).toBeVisible()
})
