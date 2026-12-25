import { test, expect } from '@playwright/test'
import { setupMockApi, makePlayer } from '../../helpers/mock-api'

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
  state.currentUserId = player.id
  state.currentToken = `token-${player.id}`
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
  await page.addInitScript((token) => {
    localStorage.setItem('auth_token', token)
    localStorage.setItem('auth_expires', new Date(Date.now() + 7200000).toISOString())
  }, `token-${player.id}`)

  await page.goto('/buy-building/company-1?type=BANK')
  await page.locator('.ctx-trigger').click()
  await page.locator('.ctx-city-option', { hasText: 'Bratislava' }).click()
  await page.locator('.lot-card').first().click()

  await expect(page.locator('.capital-status-warn')).toContainText('after paying for the lot')
  await expect(page.getByRole('button', { name: /^Buy Now$/i })).toBeDisabled()
})
