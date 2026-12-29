import { test, expect } from '@playwright/test'
import { setupMockApi, makePlayer, loginAs } from '../../helpers/mock-api'

test('keeps a bank purchase disabled when the capital would not survive paying for the lot', async ({
  page,
}) => {
  const player = makePlayer({
    onboardingCompletedAtUtc: '2026-01-01T00:00:00Z',
    companies: [
      {
        id: 'company-1',
        playerId: 'player-1',
        name: 'Exact Capital Group',
        cash: 10000000,
        foundedAtUtc: '2026-01-01T00:00:00Z',
        buildings: [],
      },
    ],
  })
  const state = setupMockApi(page, { players: [player] })
  state.myBankAccounts = [
    {
      id: 'company-1-exact',
      accountNumber: '4000000000000004',
      currencyCode: 'EUR',
      currencySymbol: '€',
      balance: 10_000_000, // the base capital and nothing for the lot
      companyId: 'company-1',
      companyName: 'Exact Capital Group',
      ownerType: 'COMPANY',
      ownerDisplayName: 'Exact Capital Group',
      cityId: 'city-ba',
    },
  ]
  await loginAs(page, state, player)

  await page.goto('/buy-building/company-1?type=BANK')
  await page.locator('.ctx-trigger').click()
  await page.locator('.ctx-city-option', { hasText: 'Bratislava' }).click()
  await page.locator('.lot-card').first().click()

  await expect(page.locator('.capital-status-warn')).toContainText('after paying for the lot')
  await expect(page.getByRole('button', { name: /^Buy Now$/i })).toBeDisabled()
})

test('shows what one account holds, not the sum of the accounts', async ({ page }) => {
  const player = makePlayer({
    onboardingCompletedAtUtc: '2026-01-01T00:00:00Z',
    companies: [
      {
        id: 'company-1',
        playerId: 'player-1',
        name: 'Split Group',
        cash: 9000,
        foundedAtUtc: '2026-01-01T00:00:00Z',
        buildings: [],
      },
    ],
  })
  const state = setupMockApi(page, { players: [player] })
  state.myBankAccounts = [6000, 3000].map((balance, index) => ({
    id: `company-1-${index}`,
    accountNumber: `400000000000001${index}`,
    currencyCode: 'EUR',
    currencySymbol: '€',
    balance,
    companyId: 'company-1',
    companyName: 'Split Group',
    ownerType: 'COMPANY',
    ownerDisplayName: 'Split Group',
    cityId: 'city-ba',
  }))
  await loginAs(page, state, player)

  await page.goto('/buy-building/company-1?type=FACTORY')
  await page.locator('.ctx-trigger').click()
  await page.locator('.ctx-city-option', { hasText: 'Bratislava' }).click()

  const banner = page.getByText('Split Group').last().locator('..')
  await expect(banner).toContainText('6,000')
  await expect(banner).not.toContainText('9,000')
})
