/**
 * What picking a seller in another city does to a purchasing unit's sourcing, and how it is undone.
 *
 * The exchange ignores the vendor lock, so the pick sets the unit to LOCAL to keep its space for the seller's goods.
 * Leaving the pick must never strand the unit on LOCAL purchasing without that seller.
 */

export interface SourcingUnit {
  vendorLockCompanyId: string | null
  purchaseSource: string | null
  lockedCityId: string | null
}

export interface SellerPick {
  seller: string
  source: string | null
  lockedCityId: string | null
  /** Made over a saved pick: the source from before it is not known, and `source` is only the fallback. */
  earlierUnknown?: boolean
}

/** Whether the unit is still as the pick left it, so that nothing the player chose since gets undone. */
function pickStands(unit: SourcingUnit, pick: SellerPick): boolean {
  return unit.vendorLockCompanyId === pick.seller && unit.purchaseSource === 'LOCAL'
}

/**
 * Whether the unit is set to LOCAL for a company the vendor list cannot lock, as a saved pick leaves it. This does not
 * depend on the seller still being listed, so a unit whose seller stopped offering is not stranded either.
 */
function holdsSavedPick(unit: SourcingUnit, listedCompanyIds: readonly string[]): boolean {
  return !!unit.vendorLockCompanyId && !listedCompanyIds.includes(unit.vendorLockCompanyId) && unit.purchaseSource === 'LOCAL'
}

/** Sets the unit up for a seller and returns what to remember for undoing it. */
export function pickSeller(unit: SourcingUnit, seller: string, earlier: SellerPick | undefined, listedCompanyIds: readonly string[]): SellerPick {
  let original: Pick<SellerPick, 'source' | 'lockedCityId' | 'earlierUnknown'>
  if (earlier && pickStands(unit, earlier)) {
    original = earlier
  } else if (holdsSavedPick(unit, listedCompanyIds)) {
    // What the unit bought from before the saved pick is not known: any source.
    original = { source: 'OPTIMAL', lockedCityId: null, earlierUnknown: true }
  } else {
    original = { source: unit.purchaseSource, lockedCityId: unit.lockedCityId }
  }
  const pick: SellerPick = {
    seller,
    source: original.source,
    lockedCityId: original.lockedCityId,
    ...(original.earlierUnknown && { earlierUnknown: true }),
  }
  unit.vendorLockCompanyId = seller
  unit.purchaseSource = 'LOCAL'
  unit.lockedCityId = null
  return pick
}

/**
 * Gives the unit its earlier sourcing back before the player drops the seller; the caller then sets `nextLock`. With the
 * earlier source unknown, another vendor keeps LOCAL (the exchange would ignore its lock) and only automatic sourcing
 * opens the unit to every source.
 */
export function undoSellerPick(unit: SourcingUnit, pick: SellerPick | undefined, listedCompanyIds: readonly string[], nextLock: string | null = null): void {
  if (pick && pickStands(unit, pick)) {
    if (pick.earlierUnknown && nextLock) return
    unit.purchaseSource = pick.source
    unit.lockedCityId = pick.lockedCityId
  } else if (!nextLock && holdsSavedPick(unit, listedCompanyIds)) {
    unit.purchaseSource = 'OPTIMAL'
  }
}

/**
 * The unit's item changed or was removed: a seller picked for the old item is not kept. Removing the item has
 * already cleared the lock, so a cleared lock counts as the pick's own.
 */
export function dropSellerPickForItem(unit: SourcingUnit, pick: SellerPick | undefined, previousLock: string | null, listedCompanyIds: readonly string[]): void {
  const before = { ...unit, vendorLockCompanyId: unit.vendorLockCompanyId ?? previousLock }
  const ownPick = !!pick && pickStands(before, pick)
  // A saved lock survives a change of item, where the dialog warns about it, but not the item's removal.
  const savedAndCleared = !unit.vendorLockCompanyId && holdsSavedPick(before, listedCompanyIds)
  if (!ownPick && !savedAndCleared) return
  undoSellerPick(before, pick, listedCompanyIds)
  unit.vendorLockCompanyId = null
  unit.purchaseSource = before.purchaseSource
  unit.lockedCityId = before.lockedCityId
}
