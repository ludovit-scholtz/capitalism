import type { Page } from '@playwright/test'

export interface TradeRouteScreenData {
  sources?: unknown[]
  destinations?: unknown[]
  sellers?: unknown[]
  createError?: { errorCode: string; errorMessage: string }
}

export interface TradeRouteScreenMock {
  created: Record<string, unknown>[]
}

/**
 * Serves the trade route screens' operations on top of `setupMockApi` (the most recently registered Playwright route runs
 * first). Matches whole field names, since several operations contain "TradeRoute". Call after `setupMockApi`.
 */
export async function mockTradeRouteScreens(
  page: Page,
  data: TradeRouteScreenData,
): Promise<TradeRouteScreenMock> {
  const mock: TradeRouteScreenMock = { created: [] }
  await page.route('**/graphql', async (route) => {
    const body = route.request().postDataJSON() as {
      query?: string
      variables?: { input?: Record<string, unknown> }
    } | null
    const query = body?.query ?? ''
    let response: Record<string, unknown> | null = null
    if (/\bmyTradeRouteSources\b/.test(query)) {
      response = { myTradeRouteSources: data.sources ?? [] }
    } else if (/\btradeRouteDestinations\s*\(/.test(query)) {
      response = { tradeRouteDestinations: data.destinations ?? [] }
    } else if (/\btradeRouteSellers\s*\(/.test(query)) {
      response = { tradeRouteSellers: data.sellers ?? [] }
    } else if (/\bestimateTradeRoute\s*\(/.test(query)) {
      response = { estimateTradeRoute: { transitTicks: 2, totalShippingCost: 12.5 } }
    } else if (/\bcreateTradeRoute\s*\(/.test(query)) {
      mock.created.push(body?.variables?.input ?? {})
      response = {
        createTradeRoute: data.createError
          ? { isSuccess: false, ...data.createError }
          : { isSuccess: true, errorCode: null, errorMessage: null },
      }
    }

    if (!response) {
      await route.fallback()
      return
    }
    await route.fulfill({
      status: 200,
      contentType: 'application/json',
      body: JSON.stringify({ data: response }),
    })
  })
  return mock
}
