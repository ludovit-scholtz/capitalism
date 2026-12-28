import { test, expect } from '@playwright/test'
import { setupMockApi, makePlayer, loginAs } from '../../helpers/mock-api'

test('offers bank deposits to companies only', async ({ page }) => {
  const player = makePlayer({ onboardingCompletedAtUtc: '2026-01-01T00:00:00Z' })
  player.activeAccountType = 'PERSON'
  const state = setupMockApi(page, { players: [player] })
  state.allBanks = [
    {
      bankBuildingId: 'b1',
      bankBuildingName: 'Alpha Bank',
      cityId: 'city-ba',
      cityName: 'Bratislava',
      lenderCompanyId: 'company-b1',
      lenderCompanyName: 'Alpha Bank Corp',
      depositInterestRatePercent: 5,
      lendingInterestRatePercent: 10,
      totalDeposits: 10_000_000,
      lendableCapacity: 1_000_000,
      outstandingLoanPrincipal: 0,
      availableLendingCapacity: 1_000_000,
      baseCapitalDeposited: true,
    },
  ]
  await loginAs(page, state, player)
  await page.goto('/loans')
  await page.getByRole('tab', { name: 'Accounts' }).click()

  await expect(page.getByText('Bank deposits are for companies.')).toBeVisible()
  await expect(page.locator('.bank-card').first()).toBeVisible()
  await expect(page.locator('.bank-deposit-btn')).toHaveCount(0)
  await expect(page.locator('.bank-card').getByRole('link', { name: 'Login' })).toHaveCount(0)
})
