import { test, expect } from '@playwright/test'
import { setupMockApi, makePlayer, loginAs } from '../../helpers/mock-api'
import { mockTradeRouteScreens } from '../../helpers/mock-api-trade-routes'

const links = {
  linkUp: false,
  linkDown: false,
  linkLeft: false,
  linkRight: false,
  linkUpLeft: false,
  linkUpRight: false,
  linkDownLeft: false,
  linkDownRight: false,
}

// Unseen tutorial tooltips appear after a moment and would cover the dialog.
const seenTooltips = ['FIRST_BUILDING_DETAIL_VISIT', 'FIRST_GRID_EDITOR_OPEN', 'TOOLTIP_BUILDING_DETAIL_SHOWN', 'TOOLTIP_DASHBOARD_SHOWN', 'TOOLTIP_GRID_EDITOR_SHOWN'].map((milestone) => ({
  milestone,
  isCompleted: true,
  completedAtUtc: '2026-01-01T00:00:00Z',
  bountyAwarded: false,
  bountyAwardedAtUtc: null,
  bountyPoints: null,
}))

test('a buyer picks a seller in another city in the purchasing unit', async ({ page }) => {
  const player = makePlayer()
  player.onboardingCompletedAtUtc = '2026-01-01T00:00:00Z'
  player.companies.push({
    id: 'company-buyer',
    playerId: player.id,
    name: 'Buyer Co',
    cash: 500000,
    foundedAtUtc: '2026-01-01T00:00:00Z',
    buildings: [
      {
        id: 'building-buyer',
        companyId: 'company-buyer',
        cityId: 'city-ba',
        type: 'FACTORY',
        name: 'Buyer Factory',
        latitude: 48.15,
        longitude: 17.11,
        level: 1,
        powerConsumption: 2,
        isForSale: false,
        builtAtUtc: '2026-01-01T00:00:00Z',
        pendingConfiguration: null,
        units: [
          {
            id: 'buyer-purchase',
            buildingId: 'building-buyer',
            unitType: 'PURCHASE',
            gridX: 0,
            gridY: 0,
            level: 1,
            ...links,
            resourceTypeId: 'res-wood',
            purchaseSource: 'EXCHANGE',
          },
        ],
      },
    ],
  })
  const state = setupMockApi(page, { players: [player] })
  state.tutorialProgress = seenTooltips
  await mockTradeRouteScreens(page, {
    sellers: [
      {
        companyId: 'company-far',
        companyName: 'Far Timber',
        buildingId: 'building-far',
        buildingName: 'Far Sawmill',
        cityName: 'Prague',
        currencyCode: 'CZK',
        minPrice: 200,
        minPriceInDestinationCurrency: 8,
        destinationCurrencyCode: 'EUR',
        transitTicks: 2,
      },
    ],
  })
  await loginAs(page, state, player)
  await page.goto('/building/building-buyer')
  await page.getByRole('button', { name: 'Edit Building' }).click()
  await page
    .locator('.grid-section')
    .filter({ has: page.getByRole('heading', { name: 'Planned Upgrade' }) })
    .locator('.unit-row .grid-cell')
    .first()
    .click()
  await page.getByRole('button', { name: /product and vendor/i }).click()
  const dialog = page.getByRole('dialog', { name: 'Choose product and vendor' })

  const seller = dialog.getByRole('button', { name: /Far Timber/ })
  await seller.click()

  await expect(seller).toContainText('≈')
  await expect(seller).toHaveAttribute('aria-pressed', 'true')
  await expect(dialog.getByRole('alert')).toContainText('Set a maximum price')
  // Choosing automatic sourcing again gives the unit its earlier source back.
  await dialog.getByRole('button', { name: /Auto-select best source/ }).click()
  await expect(seller).toHaveAttribute('aria-pressed', 'false')
  await seller.click()
  await dialog.getByRole('button', { name: 'Done' }).click()
  await expect(page.getByText('Locked to another company').first()).toBeVisible()
})

test('removing the item after a seller pick gives the unit its earlier source back', async ({ page }) => {
  const player = makePlayer()
  player.onboardingCompletedAtUtc = '2026-01-01T00:00:00Z'
  player.companies.push({
    id: 'company-buyer',
    playerId: player.id,
    name: 'Buyer Co',
    cash: 500000,
    foundedAtUtc: '2026-01-01T00:00:00Z',
    buildings: [
      {
        id: 'building-buyer',
        companyId: 'company-buyer',
        cityId: 'city-ba',
        type: 'FACTORY',
        name: 'Buyer Factory',
        latitude: 48.15,
        longitude: 17.11,
        level: 1,
        powerConsumption: 2,
        isForSale: false,
        builtAtUtc: '2026-01-01T00:00:00Z',
        pendingConfiguration: null,
        units: [
          {
            id: 'buyer-purchase',
            buildingId: 'building-buyer',
            unitType: 'PURCHASE',
            gridX: 0,
            gridY: 0,
            level: 1,
            ...links,
            resourceTypeId: 'res-wood',
            purchaseSource: 'EXCHANGE',
          },
        ],
      },
    ],
  })
  const state = setupMockApi(page, { players: [player] })
  state.tutorialProgress = seenTooltips
  await mockTradeRouteScreens(page, {
    sellers: [
      {
        companyId: 'company-far',
        companyName: 'Far Timber',
        buildingId: 'building-far',
        buildingName: 'Far Sawmill',
        cityName: 'Prague',
        currencyCode: 'CZK',
        minPrice: 200,
        minPriceInDestinationCurrency: 8,
        destinationCurrencyCode: 'EUR',
        transitTicks: 2,
      },
    ],
  })
  await loginAs(page, state, player)
  await page.goto('/building/building-buyer')
  await page.getByRole('button', { name: 'Edit Building' }).click()
  await page
    .locator('.grid-section')
    .filter({ has: page.getByRole('heading', { name: 'Planned Upgrade' }) })
    .locator('.unit-row .grid-cell')
    .first()
    .click()
  await page.getByRole('button', { name: /product and vendor/i }).click()
  const dialog = page.getByRole('dialog', { name: 'Choose product and vendor' })

  const stored = page.waitForRequest((request) => (request.postData() ?? '').includes('storeBuildingConfiguration('))

  await dialog.getByRole('button', { name: /Far Timber/ }).click()
  await dialog.getByRole('button', { name: '×' }).click()
  await dialog.getByRole('button', { name: 'Done' }).click()
  await page.getByRole('button', { name: 'Store Upgrade' }).click()

  const units = (await stored).postDataJSON().variables.input.units
  expect(units[0]).toMatchObject({ purchaseSource: 'EXCHANGE', vendorLockCompanyId: null })
})

test('choosing automatic after a saved seller pick does not leave the unit local', async ({ page }) => {
  const player = makePlayer()
  player.onboardingCompletedAtUtc = '2026-01-01T00:00:00Z'
  player.companies.push({
    id: 'company-buyer',
    playerId: player.id,
    name: 'Buyer Co',
    cash: 500000,
    foundedAtUtc: '2026-01-01T00:00:00Z',
    buildings: [
      {
        id: 'building-buyer',
        companyId: 'company-buyer',
        cityId: 'city-ba',
        type: 'FACTORY',
        name: 'Buyer Factory',
        latitude: 48.15,
        longitude: 17.11,
        level: 1,
        powerConsumption: 2,
        isForSale: false,
        builtAtUtc: '2026-01-01T00:00:00Z',
        pendingConfiguration: null,
        units: [
          {
            id: 'buyer-purchase',
            buildingId: 'building-buyer',
            unitType: 'PURCHASE',
            gridX: 0,
            gridY: 0,
            level: 1,
            ...links,
            resourceTypeId: 'res-wood',
            purchaseSource: 'LOCAL',
            vendorLockCompanyId: 'company-far',
          },
        ],
      },
    ],
  })
  const state = setupMockApi(page, { players: [player] })
  state.tutorialProgress = seenTooltips
  await mockTradeRouteScreens(page, {
    sellers: [
      {
        companyId: 'company-far',
        companyName: 'Far Timber',
        buildingId: 'building-far',
        buildingName: 'Far Sawmill',
        cityName: 'Prague',
        currencyCode: 'CZK',
        minPrice: 200,
        minPriceInDestinationCurrency: 8,
        destinationCurrencyCode: 'EUR',
        transitTicks: 2,
      },
    ],
  })
  await loginAs(page, state, player)
  await page.goto('/building/building-buyer')
  await page.getByRole('button', { name: 'Edit Building' }).click()
  await page
    .locator('.grid-section')
    .filter({ has: page.getByRole('heading', { name: 'Planned Upgrade' }) })
    .locator('.unit-row .grid-cell')
    .first()
    .click()
  await page.getByRole('button', { name: /product and vendor/i }).click()
  const dialog = page.getByRole('dialog', { name: 'Choose product and vendor' })

  const stored = page.waitForRequest((request) => (request.postData() ?? '').includes('storeBuildingConfiguration('))

  await dialog.getByRole('button', { name: /Auto-select best source/ }).click()
  await dialog.getByRole('button', { name: 'Done' }).click()
  await page.getByRole('button', { name: 'Store Upgrade' }).click()

  const units = (await stored).postDataJSON().variables.input.units
  expect(units[0]).toMatchObject({ purchaseSource: 'OPTIMAL', vendorLockCompanyId: null })
})
