import { describe, expect, it } from 'vitest'
import en from '@/i18n/locales/en'
import {
  CREATE_TRADE_ROUTE_MUTATION,
  TRADE_ROUTE_DESTINATIONS_QUERY,
  TRADE_ROUTE_ESTIMATE_QUERY,
  TRADE_ROUTE_SELLERS_QUERY,
  TRADE_ROUTE_SOURCES_QUERY,
  createErrorKey,
  failureReasonKey,
} from '../tradeRoute'

describe('trade route documents', () => {
  it.each([
    [TRADE_ROUTE_SOURCES_QUERY, 'myTradeRouteSources'],
    [TRADE_ROUTE_DESTINATIONS_QUERY, 'tradeRouteDestinations'],
    [TRADE_ROUTE_ESTIMATE_QUERY, 'estimateTradeRoute'],
    [TRADE_ROUTE_SELLERS_QUERY, 'tradeRouteSellers'],
    [CREATE_TRADE_ROUTE_MUTATION, 'createTradeRoute'],
  ])('asks for its field with balanced brackets', (document, field) => {
    expect(document).toContain(`${field}`)
    for (const [open, close] of [
      ['{', '}'],
      ['(', ')'],
    ]) {
      expect(document.split(open!).length).toBe(document.split(close!).length)
    }
  })
})

describe('trade route messages', () => {
  it('names a translation for each server failure reason', () => {
    expect(failureReasonKey('The buyer cannot pay for this delivery.')).toBe(
      'tradeRoutes.failures.cannotPay',
    )
    expect(failureReasonKey('Destination unit full (free space=1.00, needed=2.00).')).toBe(
      'tradeRoutes.failures.unitFull',
    )
    expect(failureReasonKey('Something new.')).toBeNull()
  })

  it('translates only known error codes', () => {
    expect(createErrorKey('BUYER_NOT_ORDERING')).toBe('tradeRoutes.errors.BUYER_NOT_ORDERING')
    expect(Object.keys(en.tradeRoutes.errors)).toContain('BUYER_NOT_ORDERING')
    expect(createErrorKey('NOT_FOUND_OR_NOT_OWNED')).toBeNull()
    expect(createErrorKey(null)).toBeNull()
  })
})
