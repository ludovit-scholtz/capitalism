import { expect, test, type Page } from '@playwright/test'
import { makePlayer, restoreMockSession, setupMockApi } from '../../helpers/mock-api'

/** A company with a lot of money on the books but only `balance` in the account that pays. */
async function openSalesShopPurchase(page: Page, balance: number, discountRate = 0) {
  const player = makePlayer({
    onboardingCompletedAtUtc: '2026-01-01T00:00:00Z',
    companies: [
      {
        id: 'company-1',
        playerId: 'player-1',
        name: 'Test Empire',
        cash: 900_000,
        foundedAtUtc: '2026-01-01T00:00:00Z',
        buildings: [],
      },
    ],
  })
  const state = setupMockApi(page, { players: [player] })
  player.activeAccountType = 'COMPANY'
  player.activeCompanyId = 'company-1'
  state.currentUserId = player.id
  state.currentToken = `token-${player.id}`
  state.myBankAccounts.push({
    id: 'bank-company-1',
    accountNumber: '8000000000000001',
    currencyCode: 'EUR',
    currencySymbol: '€',
    balance,
    companyId: 'company-1',
    companyName: 'Test Empire',
    ownerType: 'COMPANY',
    ownerDisplayName: 'Test Empire',
  })
  await page.route('**/graphql', (route) =>
    route.request().postData()?.includes('myReferralProgram')
      ? route.fulfill({
          json: {
            data: { myReferralProgram: { discountRate, hasPurchaseDiscount: discountRate > 0 } },
          },
        })
      : route.fallback(),
  )
  await restoreMockSession(page, `token-${player.id}`)

  await page.goto('/city/city-ba/buildings')
  await page.getByRole('button', { name: /List View/i }).click()
  await page.getByRole('button', { name: /High Street Retail Space/i }).click()
  await page.getByRole('button', { name: /Purchase Lot/i }).click()
  await page
    .locator('.building-type-card')
    .filter({ hasText: /Sales Shop/i })
    .click()
}

test('shows the paying account and allows an affordable purchase', async ({ page }) => {
  await openSalesShopPurchase(page, 600_000)

  await expect(page.getByTestId('available-cash')).toContainText('600,000')
  await expect(page.getByRole('button', { name: /Confirm Purchase/i })).toBeEnabled()
})

test('warns and blocks a purchase the paying account cannot cover', async ({ page }) => {
  await openSalesShopPurchase(page, 100)

  await expect(page.getByRole('alert')).toContainText('Not enough money in your EUR account')
  await expect(page.getByRole('button', { name: /Confirm Purchase/i })).toBeDisabled()
})

test('takes the referral discount off before judging the balance', async ({ page }) => {
  await openSalesShopPurchase(page, 600_000, 0.1)

  await expect(page.getByTestId('referral-discount')).toBeVisible()
  await expect(page.getByRole('button', { name: /Confirm Purchase/i })).toBeEnabled()
})
