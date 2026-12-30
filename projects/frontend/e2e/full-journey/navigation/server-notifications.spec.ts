import { expect, test } from '@playwright/test'
import { loginAs, makePlayer, setupMockApi } from '../../helpers/mock-api'

test('shows a server notification in the chosen language with formatted arguments', async ({ page }) => {
  const player = makePlayer()
  player.onboardingCompletedAtUtc = new Date().toISOString()
  const state = setupMockApi(page, {
    players: [player],
    playerNotifications: [
      {
        id: 'notif-shipment',
        type: 'SHIPMENT_ARRIVED',
        title: 'Shipment arrived',
        message: 'Acme delivered 1234.5 Wood to Depot.',
        titleKey: 'serverNotifications.shipmentDelivered.title',
        bodyKey: 'serverNotifications.shipmentDelivered.body',
        bodyParamsJson: JSON.stringify({
          seller: 'Acme',
          quantity: 1234.5,
          item: { resource: 'wood', name: 'Wood' },
          destination: 'Depot',
        }),
        isRead: false,
        createdAtTick: 5,
        createdAtUtc: new Date().toISOString(),
      },
    ],
  })
  await loginAs(page, state, player)
  await page.addInitScript(() => localStorage.setItem('app_locale', 'de'))

  await page.goto('/notifications')

  await expect(page.getByText('Acme hat 1.234,5 × Holz nach Depot geliefert.').first()).toBeVisible()
})
