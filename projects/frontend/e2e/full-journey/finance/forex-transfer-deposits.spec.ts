import { test, expect } from '@playwright/test'
import { setupMockApi, makePlayer, loginAs } from '../../helpers/mock-api'

test('transfer does not offer a personal deposit as a destination', async ({ page }) => {
  const player = makePlayer()
  player.activeAccountType = 'PERSON'
  player.activeCompanyId = null
  const state = setupMockApi(page, { players: [player] })
  const account = (id: string, accountNumber: string, bankBuildingId: string | null) => ({
    id,
    accountNumber,
    currencyCode: 'EUR',
    currencySymbol: '€',
    balance: 500,
    companyId: null,
    companyName: null,
    alertMinBalanceThreshold: null,
    ownerType: 'PERSON' as const,
    ownerDisplayName: player.displayName,
    bankBuildingId,
  })
  state.myBankAccounts = [account('wallet', '3000000000000001', null), account('deposit', '3000000000000002', 'bank-1')]
  await loginAs(page, state, player)
  await page.goto('/forex')
  await expect(page.locator('#from-bank-account option[value="wallet"]')).toHaveCount(1)
  await expect(page.locator('#from-bank-account option[value="deposit"]')).toHaveCount(0)
  await page.getByRole('tab', { name: 'Transfer' }).click()

  await page.locator('#bank-transfer-from').selectOption('deposit')
  await expect(page.locator('#bank-transfer-to option[value="wallet"]')).toHaveCount(1)

  await page.locator('#bank-transfer-from').selectOption('wallet')
  await expect(page.locator('#bank-transfer-to option[value="deposit"]')).toHaveCount(0)
})
