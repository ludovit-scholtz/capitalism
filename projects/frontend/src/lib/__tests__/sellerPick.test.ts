import { describe, expect, it } from 'vitest'
import { dropSellerPickForItem, pickSeller, undoSellerPick, type SourcingUnit } from '../sellerPick'

const exchangeUnit = (): SourcingUnit => ({
  vendorLockCompanyId: null,
  purchaseSource: 'EXCHANGE',
  lockedCityId: 'city-pr',
})

const savedPick = (): SourcingUnit => ({
  vendorLockCompanyId: 'far',
  purchaseSource: 'LOCAL',
  lockedCityId: null,
})

describe('picking a seller in another city', () => {
  it('buys locally from the seller and remembers the earlier source', () => {
    const unit = exchangeUnit()
    const pick = pickSeller(unit, 'far', undefined, ['far'])

    expect(unit).toEqual({ vendorLockCompanyId: 'far', purchaseSource: 'LOCAL', lockedCityId: null })
    undoSellerPick(unit, pick, ['far'])
    expect(unit.purchaseSource).toBe('EXCHANGE')
    expect(unit.lockedCityId).toBe('city-pr')
  })

  it('keeps the first earlier source when the player tries a second seller', () => {
    const unit = exchangeUnit()
    const first = pickSeller(unit, 'far', undefined, ['far', 'farther'])
    const second = pickSeller(unit, 'farther', first, ['far', 'farther'])

    undoSellerPick(unit, second, ['far', 'farther'])
    expect(unit.purchaseSource).toBe('EXCHANGE')
  })

  it('leaves alone what the player chose afterwards', () => {
    const unit = exchangeUnit()
    const pick = pickSeller(unit, 'far', undefined, ['far'])
    unit.purchaseSource = 'OPTIMAL'

    undoSellerPick(unit, pick, ['far'])
    expect(unit.purchaseSource).toBe('OPTIMAL')
  })

  it.each([false, true])('does not strand a saved pick on local purchasing (clicked again: %s)', (again) => {
    const unit = savedPick()
    const pick = again ? pickSeller(unit, 'far', undefined, ['far']) : undefined

    undoSellerPick(unit, pick, ['far'])
    expect(unit.purchaseSource).toBe('OPTIMAL')
  })

  it('keeps a local lock that is not a seller in another city', () => {
    const unit = { ...savedPick(), vendorLockCompanyId: 'mine' }

    undoSellerPick(unit, undefined, ['far'])
    expect(unit.purchaseSource).toBe('LOCAL')
  })
})

describe('changing the item after a seller pick', () => {
  it.each(['far', null])('undoes a fresh pick (lock now %s)', (lock) => {
    const unit = exchangeUnit()
    const pick = pickSeller(unit, 'far', undefined, ['far'])
    unit.vendorLockCompanyId = lock

    dropSellerPickForItem(unit, pick, 'far', ['far'])
    expect(unit).toEqual({
      vendorLockCompanyId: null,
      purchaseSource: 'EXCHANGE',
      lockedCityId: 'city-pr',
    })
  })

  it('unsticks a saved pick whose item was removed', () => {
    const unit = { ...savedPick(), vendorLockCompanyId: null }

    dropSellerPickForItem(unit, undefined, 'far', ['far'])
    expect(unit.purchaseSource).toBe('OPTIMAL')
  })

  it('keeps a saved lock when the item only changes, for the dialog to warn about', () => {
    const unit = savedPick()

    dropSellerPickForItem(unit, undefined, 'far', ['far'])
    expect(unit).toEqual(savedPick())
  })
})
