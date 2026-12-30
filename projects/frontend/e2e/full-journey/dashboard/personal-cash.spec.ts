import { expect, test } from '@playwright/test'
import { loginAs, makePlayer, setupMockApi } from '../../helpers/mock-api'

test('dashboard shows spendable personal cash in USD, with the tax reserve apart', async ({
  page,
}) => {
  const player = makePlayer({
    onboardingCompletedAtUtc: '2026-01-01T00:00:00Z',
    personalCash: 75_000,
    personalTaxReserve: 5_000,
    companies: [],
  })
  const state = setupMockApi(page, { players: [player] })
  await loginAs(page, state, player)

  await page.goto('/dashboard')

  const card = page.locator('.person-metric-card').filter({ hasText: 'Personal cash' }).first()
  await expect(card).toContainText('$70,000')
  await expect(card).toContainText('Plus $5,000 reserved for tax')
})
