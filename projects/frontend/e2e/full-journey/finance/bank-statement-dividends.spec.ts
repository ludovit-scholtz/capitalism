import { test, expect } from '@playwright/test'
import { setupMockApi, makePlayer, loginAs } from '../../helpers/mock-api'

test('dividend rows show whether the money was received or paid', async ({ page }) => {
  const player = makePlayer({ onboardingCompletedAtUtc: '2026-01-01T00:00:00Z' })
  player.companies.push({
    id: 'holding-co',
    playerId: player.id,
    name: 'Holding Co',
    cash: 600,
    foundedAtUtc: '2026-01-01T00:00:00Z',
    buildings: [],
  })
  const state = setupMockApi(page, { players: [player] })
  state.myBankAccounts = [
    {
      id: 'holding-account',
      accountNumber: '5555000011113333',
      currencyCode: 'USD',
      currencySymbol: '$',
      balance: 600,
      companyId: 'holding-co',
      companyName: 'Holding Co',
      ownerType: 'COMPANY',
      ownerDisplayName: 'Holding Co',
      cityId: 'city-ba',
    },
  ]
  const row = (id: string, description: string, amount: number) => ({
    id,
    recordedAtTick: 120,
    recordedAtUtc: '2026-01-05T00:00:00Z',
    description,
    category: 'DIVIDEND',
    amount,
    runningBalance: 600,
    buildingId: null,
    buildingName: null,
  })
  state.bankStatementRows['holding-co'] = [
    row('dividend-in', 'Dividend from Subsidiary', 100),
    row('dividend-out', 'Dividend to shareholders', -40),
    { ...row('goods', 'Sale: raw material', 25), category: 'GOODS_SALE' },
    { ...row('forex', 'USD bought', 10), category: 'FOREX_SWAP_IN' },
    { ...row('founder-in', 'Founder money received', 900), category: 'FOUNDER_CONTRIBUTION' },
    { ...row('founder-out', 'Founder money paid', -900), category: 'FOUNDER_CONTRIBUTION' },
  ]

  await loginAs(page, state, player)
  await page.goto('/bank-statement/holding-account')

  const received = page.getByRole('row', { name: /Dividend from Subsidiary/ })
  await expect(received).toContainText('+')
  await expect(received).not.toContainText('−')
  const paid = page.getByRole('row', { name: /Dividend to shareholders/ })
  await expect(paid).toContainText('−')
  await expect(paid).not.toContainText('+')
  const sale = page.getByRole('row', { name: /Sale: raw material/ })
  await expect(sale).toContainText('Goods Sale')
  await expect(sale).toContainText('+')
  await expect(page.getByRole('row', { name: /USD bought/ })).toContainText(
    'Currency exchange, received',
  )
  await expect(page.getByRole('row', { name: /Founder money received/ })).toContainText('+')
  await expect(page.getByRole('row', { name: /Founder money paid/ })).not.toContainText('+')
})
