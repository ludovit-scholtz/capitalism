import { test, expect } from '@playwright/test'
import { setupMockApi, makePlayer, loginAs, type MockBankInfo } from '../../helpers/mock-api'

/** A bank that takes no new business keeps its rate control while customers still have money in it. */
for (const totalDeposits of [5_000, 0]) {
  test(`closed bank holding ${totalDeposits} of deposits ${totalDeposits ? 'shows' : 'hides'} the rate control`, async ({ page }) => {
    const player = makePlayer({ onboardingCompletedAtUtc: '2026-01-01T00:00:00Z' })
    player.companies.push({
      id: 'lender-company-1',
      playerId: player.id,
      name: 'Lending Corp',
      cash: 500_000,
      foundedAtUtc: '2026-01-01T00:00:00Z',
      buildings: [],
    })
    player.activeAccountType = 'COMPANY'
    player.activeCompanyId = 'lender-company-1'
    const bank: MockBankInfo & { hasCustomerDeposits: boolean } = {
      bankBuildingId: 'bank-building-1',
      bankBuildingName: 'City Bank',
      cityId: 'city-ba',
      cityName: 'Bratislava',
      lenderCompanyId: 'lender-company-1',
      lenderCompanyName: 'Lending Corp',
      depositInterestRatePercent: 3,
      lendingInterestRatePercent: 8,
      totalDeposits,
      hasCustomerDeposits: totalDeposits > 0,
      lendableCapacity: 0,
      outstandingLoanPrincipal: 0,
      availableLendingCapacity: 0,
      baseCapitalDeposited: false,
      centralBankDebt: 0,
      centralBankInterestRatePercent: 2,
      reserveRequirement: 0,
      availableCash: 500_000,
      reserveShortfall: 0,
      liquidityStatus: 'HEALTHY',
      cityCurrencyCode: 'EUR',
      cityCurrencySymbol: '€',
      baseCapitalRequirement: 10_000_000,
    }
    const state = setupMockApi(page, { players: [player], allBanks: [bank] })
    await loginAs(page, state, player)

    await page.goto('/bank/bank-building-1')

    await expect(page.getByRole('heading', { name: 'Base Capital Deposit Required' })).toBeVisible()
    await expect(page.locator('.drate-panel')).toHaveCount(totalDeposits ? 1 : 0)
    await expect(page.locator('.depositors-section')).toHaveCount(totalDeposits ? 1 : 0)
    if (totalDeposits) {
      // The mutation returns only the rate fields; the page must stay the owner's view.
      await page.route('**/graphql', async (route) => {
        if (!route.request().postData()?.includes('UpdateBankDepositRate')) return route.fallback()
        const updateBankDepositRate = { bankBuildingId: bank.bankBuildingId }
        await route.fulfill({ json: { data: { updateBankDepositRate } } })
      })
      await page.getByRole('button', { name: 'Adjust Deposit Rate' }).click()
      await page.locator('#new-deposit-rate').fill('1')
      await page.locator('#new-deposit-rate').press('Enter')
      const saved = page.waitForResponse((response) =>
        Boolean(response.request().postData()?.includes('UpdateBankDepositRate')),
      )
      await page.locator('.drate-panel').getByRole('button', { name: /confirm/i }).click()
      await saved
      await expect(page.locator('.depositors-section')).toBeVisible()
    }
  })
}

test('tells a visitor why a closed bank offers no account', async ({ page }) => {
  const player = makePlayer({ onboardingCompletedAtUtc: '2026-01-01T00:00:00Z' })
  player.companies.push({
    id: 'visitor-company',
    playerId: player.id,
    name: 'Visitor Co',
    cash: 500_000,
    foundedAtUtc: '2026-01-01T00:00:00Z',
    buildings: [],
  })
  player.activeAccountType = 'COMPANY'
  player.activeCompanyId = 'visitor-company'
  const state = setupMockApi(page, {
    players: [player],
    allBanks: [
      {
        bankBuildingId: 'bank-building-1',
        bankBuildingName: 'City Bank',
        cityId: 'city-ba',
        cityName: 'Bratislava',
        lenderCompanyId: 'someone-else',
        lenderCompanyName: 'Other Corp',
        depositInterestRatePercent: 3,
        lendingInterestRatePercent: 8,
        totalDeposits: 0,
        lendableCapacity: 0,
        outstandingLoanPrincipal: 0,
        availableLendingCapacity: 0,
        baseCapitalDeposited: false,
        centralBankDebt: 0,
        centralBankInterestRatePercent: 2,
        reserveRequirement: 0,
        availableCash: 0,
        reserveShortfall: 0,
        liquidityStatus: 'HEALTHY',
        cityCurrencyCode: 'EUR',
        cityCurrencySymbol: '€',
        baseCapitalRequirement: 10_000_000,
      },
    ],
  })
  await loginAs(page, state, player)

  await page.goto('/bank/bank-building-1')

  await expect(page.getByText('This bank is not taking new accounts or loans')).toBeVisible()
  await expect(page.getByRole('button', { name: 'Open account' })).toHaveCount(0)
})
