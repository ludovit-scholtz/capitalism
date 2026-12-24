import { onMounted, onUnmounted, ref, watch, type Ref } from 'vue'
import { gqlRequest } from '@/lib/graphql'
import {
  AWAY_SUMMARY_QUERY,
  LAST_SEEN_TICK_KEY,
  SHOWN_THIS_SESSION_KEY,
  hasNotableChange,
  parseLastSeenTick,
  shouldFetchAwaySummary,
  type AwaySummary,
} from '@/lib/awaySummary'

/** An unclosed summary is offered again on return to the dashboard only this long; later its figures are old news. */
export const SUMMARY_RESUME_MS = 5 * 60_000

export interface AwaySummaryDependencies {
  now?: () => number
  readLastSeenTick: () => number | null
  readShown: () => boolean
  markShown: () => void
  fetchSummary: (sinceTick: number) => Promise<AwaySummary>
}

/** The decision logic with injected storage and network, so it is testable without a browser. */
export function createAwaySummaryController(deps: AwaySummaryDependencies) {
  const summary = ref<AwaySummary | null>(null)
  const open = ref(false)
  const now = deps.now ?? Date.now
  let openedAt = 0
  let generation = 0

  /** Call with every tick the dashboard sees; the first qualifying call of a session may open the summary. */
  async function onTick(tick: number): Promise<void> {
    const lastSeenTick = deps.readLastSeenTick()
    const shouldFetch = shouldFetchAwaySummary({ lastSeenTick, currentTick: tick, shownThisSession: deps.readShown() })
    if (!shouldFetch || lastSeenTick === null) return

    // Marked before the request so ticks arriving meanwhile cannot ask again.
    deps.markShown()
    const startedIn = generation
    try {
      const result = await deps.fetchSummary(lastSeenTick)
      if (startedIn !== generation) return // signed out meanwhile
      summary.value = result
      open.value = hasNotableChange(result)
      openedAt = now()
    } catch {
      // The summary is a convenience; a failed read just means no modal this session.
    }
  }

  function close() {
    open.value = false
  }

  /** Drops the figures too: a view still holding this controller must show nothing. */
  function reset() {
    generation++
    open.value = false
    summary.value = null
  }

  /** Call when the dashboard appears again. */
  function resume() {
    if (open.value && now() - openedAt > SUMMARY_RESUME_MS) close()
  }

  return { summary, open, onTick, close, reset, resume }
}

/**
 * Remembers the tick the player last saw when they leave: the recorder only writes when asked (tab hidden or page unloading),
 * never while they are playing, so "last seen" means "the end of the previous visit".
 */
export function createLastSeenRecorder(deps: { getTick: () => number | null | undefined; writeLastSeenTick: (tick: number) => void }) {
  function onLeave(): void {
    const tick = deps.getTick()
    if (typeof tick === 'number') deps.writeLastSeenTick(tick)
  }

  return { onLeave }
}

function readStorage(storage: () => Storage, key: string): string | null {
  try {
    return storage().getItem(key)
  } catch {
    return null
  }
}

function writeStorage(storage: () => Storage, key: string, value: string): void {
  try {
    storage().setItem(key, value)
  } catch {
    // Storage can be unavailable (private windows); the summary then simply does not appear.
  }
}

/**
 * The tick this visit started from, read from storage once and then only replaced when the player leaves. Reading storage at
 * decision time would mix an earlier tab-hide of the same visit into "away", so the dashboard asks this snapshot instead.
 */
let visitStartTick: number | null | undefined

function visitStartLastSeenTick(): number | null {
  if (visitStartTick === undefined) visitStartTick = parseLastSeenTick(readStorage(() => localStorage, LAST_SEEN_TICK_KEY))
  return visitStartTick
}

/**
 * Installs the app-wide recorder of the last tick this browser saw (local storage: a per-browser convenience, never trusted for
 * anything economic). Call once, from the app root.
 */
export function useLastSeenTickRecorder(currentTick: Ref<number | null | undefined>) {
  visitStartLastSeenTick() // snapshot before this visit can overwrite the stored value
  const recorder = createLastSeenRecorder({
    getTick: () => currentTick.value,
    writeLastSeenTick: (tick) => {
      visitStartTick = tick
      writeStorage(() => localStorage, LAST_SEEN_TICK_KEY, String(tick))
    },
  })
  const onVisibilityChange = () => {
    if (document.visibilityState === 'hidden') recorder.onLeave()
  }

  onMounted(() => {
    document.addEventListener('visibilitychange', onVisibilityChange)
    window.addEventListener('pagehide', recorder.onLeave)
  })
  onUnmounted(() => {
    document.removeEventListener('visibilitychange', onVisibilityChange)
    window.removeEventListener('pagehide', recorder.onLeave)
  })
}

/**
 * Keeps one controller alive while the dashboard comes and goes, so a summary the player has not closed (they followed one of
 * its shop links) is still there on return. Another player signing in on the same tab starts with a fresh one.
 */
export function createControllerCache<T>(create: () => T) {
  let cached: { owner: string | undefined; value: T } | null = null

  // An owner that is not loaded yet is nobody in particular: the first known id claims the value.
  const get = (owner: string | undefined): T => {
    if (!cached || (owner && cached.owner && cached.owner !== owner)) cached = { owner, value: create() }
    cached.owner ??= owner
    return cached.value
  }
  const clear = () => {
    cached = null
  }

  const peek = () => cached?.value

  return Object.assign(get, { clear, peek })
}

const controllerFor = createControllerCache(() =>
  createAwaySummaryController({
    readLastSeenTick: visitStartLastSeenTick,
    readShown: () => readStorage(() => sessionStorage, SHOWN_THIS_SESSION_KEY) === '1',
    markShown: () => writeStorage(() => sessionStorage, SHOWN_THIS_SESSION_KEY, '1'),
    fetchSummary: async (sinceTick) => (await gqlRequest<{ awaySummary: AwaySummary }>(AWAY_SUMMARY_QUERY, { sinceTick })).awaySummary,
  }),
)

/** Call on sign-out, so the next player on this tab cannot be shown the previous one's summary. */
export function forgetAwaySummary() {
  controllerFor.peek()?.reset()
  controllerFor.clear()
}

/** Opens the summary once per session when the player comes back after a while. */
export function useAwaySummary(currentTick: Ref<number | null | undefined>, playerId: () => string | undefined) {
  const controller = controllerFor(playerId())
  controller.resume()
  watch(playerId, (id) => void controllerFor(id))

  watch(
    currentTick,
    (tick) => {
      if (typeof tick === 'number') void controller.onTick(tick)
    },
    { immediate: true },
  )

  return controller
}
