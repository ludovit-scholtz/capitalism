import { test, expect } from '@playwright/test'
import { setupMockApi, makePlayer, loginAs } from '../../helpers/mock-api'

/** The transfer form offers only the accounts the server will move money from and into. */
test('leaves out locked capital and accounts that take no money', async ({ page }) => {
  const player = makePlayer({ onboardingCompletedAtUtc: '2026-01-01T00:00:00Z' })
  const account = (
    index: number,
    flags: { canSendTransfer?: boolean; canReceiveTransfer?: boolean },
  ) => ({
    id: `account-${index}`,
    accountNumber: `500000000000000${index}`,
    currencyCode: 'EUR',
    currencySymbol: '€',
    balance: 1000,
    companyId: null,
    companyName: null,
    ownerType: 'PERSON',
    ownerDisplayName: player.displayName,
    ...flags,
  })
  const state = setupMockApi(page, { players: [player] })
  state.myBankAccounts = [
    account(1, {}),
    account(2, {}),
    account(3, { canSendTransfer: false, canReceiveTransfer: false }),
  ]
  await loginAs(page, state, player)

  await page.goto('/forex')
  await page.getByRole('tab', { name: 'Transfer' }).click()

  await expect(page.locator('#bank-transfer-from option', { hasText: '0001' })).toHaveCount(1)
  await expect(page.locator('#bank-transfer-from option', { hasText: '0003' })).toHaveCount(0)
  await page.locator('#bank-transfer-from').selectOption('account-1')
  await expect(page.locator('#bank-transfer-to option', { hasText: '0002' })).toHaveCount(1)
  await expect(page.locator('#bank-transfer-to option', { hasText: '0003' })).toHaveCount(0)
})
