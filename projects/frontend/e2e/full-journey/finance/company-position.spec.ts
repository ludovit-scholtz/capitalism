import { expect, test } from '@playwright/test'
import { makePlayer, restoreMockSession, setupMockApi } from '../../helpers/mock-api'

const company = (id: string, playerId: string, name: string) => ({
  id,
  playerId,
  name,
  cash: 700000,
  totalSharesIssued: 10000,
  dividendPayoutRatio: 0.2,
  foundedAtUtc: '2026-01-01T00:00:00Z',
  foundedAtTick: 1,
  buildings: [],
})

test('the trade desk shows the position of the company that is acting', async ({ page }) => {
  const player = makePlayer({ companies: [company('company-home', 'player-1', 'Home Holdings')] })
  const rival = makePlayer({
    id: 'player-desk',
    email: 'desk@test.com',
    companies: [company('company-desk', 'player-desk', 'Desk Corp')],
  })
  const state = setupMockApi(page, {
    players: [player, rival],
    shareholdings: [
      { companyId: 'company-desk', ownerPlayerId: null, ownerCompanyId: 'company-home', shareCount: 2500 },
    ],
  })
  player.activeAccountType = 'COMPANY'
  player.activeCompanyId = 'company-home'
  state.currentUserId = player.id
  state.currentToken = `token-${player.id}`
  state.myBankAccounts.push({
    id: 'bank-home-usd',
    accountNumber: '8000000000000001',
    currencyCode: 'USD',
    currencySymbol: '$',
    balance: 1234,
    companyId: 'company-home',
    companyName: 'Home Holdings',
    ownerType: 'COMPANY',
    ownerDisplayName: 'Home Holdings',
  })

  await restoreMockSession(page, `token-${player.id}`)
  await page.goto('/stock/trade/company-desk')

  const card = page.locator('article', {
    has: page.getByRole('heading', { name: "Your company's position" }),
  })
  await expect(card).toContainText('2,500')
  await expect(card).toContainText('1,234')
  await expect(card).not.toContainText('700,000')
})
