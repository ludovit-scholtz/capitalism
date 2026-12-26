/** GraphQL documents and pure helpers of the trade route screens. */

export const TRADE_ROUTE_SOURCES_QUERY = `
  query MyTradeRouteSources {
    myTradeRouteSources {
      companyId companyName buildingId buildingName cityName currencyCode unitId gridX gridY
      productTypeId resourceTypeId itemName itemSlug quantity quality
    }
  }
`

export const TRADE_ROUTE_DESTINATIONS_QUERY = `
  query TradeRouteDestinations($sourceBuildingUnitId: UUID!, $productTypeId: UUID, $resourceTypeId: UUID) {
    tradeRouteDestinations(
      sourceBuildingUnitId: $sourceBuildingUnitId
      productTypeId: $productTypeId
      resourceTypeId: $resourceTypeId
    ) {
      buildingId unitId gridX gridY buildingName companyName cityName currencyCode isOwn maxPrice minQuality
    }
  }
`

export const TRADE_ROUTE_ESTIMATE_QUERY = `
  query EstimateTradeRoute(
    $sourceBuildingId: UUID!
    $destinationBuildingId: UUID!
    $productTypeId: UUID
    $resourceTypeId: UUID
    $quantity: Decimal!
  ) {
    estimateTradeRoute(
      sourceBuildingId: $sourceBuildingId
      destinationBuildingId: $destinationBuildingId
      productTypeId: $productTypeId
      resourceTypeId: $resourceTypeId
      quantity: $quantity
    ) {
      transitTicks totalShippingCost
    }
  }
`

export const CREATE_TRADE_ROUTE_MUTATION = `
  mutation CreateTradeRoute($input: CreateTradeRouteInput!) {
    createTradeRoute(input: $input) { isSuccess errorCode errorMessage }
  }
`

export const TRADE_ROUTE_SELLERS_QUERY = `
  query TradeRouteSellers($destinationBuildingId: UUID!, $productTypeId: UUID, $resourceTypeId: UUID) {
    tradeRouteSellers(
      destinationBuildingId: $destinationBuildingId
      productTypeId: $productTypeId
      resourceTypeId: $resourceTypeId
    ) {
      companyId companyName buildingId buildingName cityName currencyCode minPrice minPriceInDestinationCurrency destinationCurrencyCode transitTicks
    }
  }
`

export interface TradeRouteSource {
  companyId: string
  companyName: string
  buildingId: string
  buildingName: string
  cityName: string
  currencyCode: string
  unitId: string
  gridX: number
  gridY: number
  productTypeId: string | null
  resourceTypeId: string | null
  itemName: string
  itemSlug: string
  quantity: number
  quality: number
}

export interface TradeRouteDestination {
  buildingId: string
  unitId: string
  gridX: number
  gridY: number
  buildingName: string
  companyName: string
  cityName: string
  currencyCode: string
  isOwn: boolean
  maxPrice: number | null
  minQuality: number | null
}

export interface TradeRouteSeller {
  companyId: string
  companyName: string
  buildingId: string
  buildingName: string
  cityName: string
  currencyCode: string
  minPrice: number | null
  minPriceInDestinationCurrency: number | null
  destinationCurrencyCode: string
  transitTicks: number
}

/** The server words failure reasons in English; these prefixes name the translation. */
const FAILURE_PREFIXES: [string, string][] = [
  ['Source building not found', 'sourceGone'],
  ['Destination building not found', 'destinationGone'],
  ['Destination building suspended', 'destinationSuspended'],
  ['No units found', 'unitUnavailable'],
  ['Destination unit unavailable', 'unitUnavailable'],
  ['The buyer no longer orders', 'notOrdering'],
  ['The buyer cannot pay', 'cannotPay'],
  ['Destination unit full', 'unitFull'],
]

/** Translation key of a failed route's reason, or null for a reason the client does not know. */
export function failureReasonKey(reason: string): string | null {
  const match = FAILURE_PREFIXES.find(([prefix]) => reason.startsWith(prefix))
  return match ? `tradeRoutes.failures.${match[1]}` : null
}

const ERROR_CODES = [
  'BUILDING_NOT_FOUND',
  'BUILDING_SUSPENDED',
  'INVALID_SOURCE_UNIT',
  'INVALID_DEST_UNIT',
  'DESTINATION_SUSPENDED',
  'DESTINATION_FULL',
  'DESTINATION_UPGRADING',
  'SAME_CITY',
  'INVALID_PRICE',
  'INVALID_QUANTITY',
  'INSUFFICIENT_INVENTORY',
  'BUYER_NOT_ORDERING',
]

export function createErrorKey(code: string | null): string | null {
  return code && ERROR_CODES.includes(code) ? `tradeRoutes.errors.${code}` : null
}

export function formatRouteMoney(value: number, currency: string): string {
  return new Intl.NumberFormat(undefined, { style: 'currency', currency }).format(value)
}
