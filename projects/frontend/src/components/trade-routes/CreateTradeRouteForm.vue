<template>
  <form class="route-form" :aria-label="t('tradeRoutes.create.title')" @submit.prevent="submit">
    <div class="flex items-center justify-between gap-2">
      <h2 class="text-lg font-semibold text-foreground">{{ t('tradeRoutes.create.title') }}</h2>
      <button type="button" class="btn btn-ghost btn-sm" @click="refresh">
        {{ t('tradeRoutes.create.refresh') }}
      </button>
    </div>

    <p v-if="created" class="text-sm text-success" role="status">{{ t('tradeRoutes.create.created') }}</p>

    <p v-if="errorMessage" class="text-sm text-danger" role="alert">{{ errorMessage }}</p>

    <p v-if="loadFailed" class="text-sm text-danger">{{ t('tradeRoutes.create.loadFailed') }}</p>
    <p v-else-if="sourcesLoaded && sources.length === 0" class="text-sm text-muted">
      {{ t('tradeRoutes.create.noSources') }}
    </p>
    <template v-else>
      <label class="route-field">
        <span>{{ t('tradeRoutes.create.source') }}</span>
        <select v-model="sourceKey" class="form-input">
          <option value="">{{ t('tradeRoutes.create.choose') }}</option>
          <option v-for="s in sources" :key="keyOfSource(s)" :value="keyOfSource(s)">
            {{ itemLabel(s) }} ({{ formatQuantity(s.quantity) }}) · {{ s.buildingName }} {{ unitAt(s) }}, {{ s.cityName }} · {{ s.companyName }}
          </option>
        </select>
      </label>

      <label v-if="source" class="route-field">
        <span>{{ t('tradeRoutes.create.destination') }}</span>
        <select v-model="destinationUnitId" class="form-input">
          <option value="">{{ t('tradeRoutes.create.choose') }}</option>
          <option v-for="d in qualifiedDestinations" :key="d.unitId" :value="d.unitId">
            {{ d.buildingName }} {{ unitAt(d) }}, {{ d.cityName }} · {{ d.companyName }}
            <template v-if="d.maxPrice != null">
              · ≤ {{ formatRouteMoney(d.maxPrice, d.currencyCode) }}
            </template>
          </option>
        </select>
      </label>
      <p v-if="source && destinationsLoaded && qualifiedDestinations.length === 0" class="text-sm text-muted">
        {{
          destinations.length === 0
            ? t('tradeRoutes.create.noDestinations')
            : t('tradeRoutes.create.qualityTooLow')
        }}
      </p>

      <template v-if="destination">
        <p v-if="!destination.isOwn && destination.maxPrice != null" class="text-sm text-muted">
          {{ t('tradeRoutes.create.buyerLimits', {
            price: formatRouteMoney(destination.maxPrice, destination.currencyCode),
            quality: Math.round((destination.minQuality ?? 0) * 100),
          }) }}
        </p>
        <label class="route-field">
          <span>{{ t('tradeRoutes.quantity') }}</span>
          <input v-model.number="quantity" class="form-input" type="number" min="0" step="any" required />
        </label>
        <label class="route-field">
          <span>{{ t('tradeRoutes.create.price', { currency: destination.currencyCode }) }}</span>
          <input v-model.number="price" class="form-input" type="number" min="0" step="any" required />
        </label>
        <p v-if="estimate && source" class="text-sm text-muted">
          {{ t('tradeRoutes.create.estimate', {
            cost: formatRouteMoney(estimate.totalShippingCost, source!.currencyCode),
            ticks: estimate.transitTicks,
          }) }}
        </p>
      </template>

      <div>
        <button type="submit" class="btn btn-primary" :disabled="!canSubmit">
          {{ t('tradeRoutes.createRoute') }}
        </button>
      </div>
    </template>
  </form>
</template>

<script setup lang="ts">
import { computed, nextTick, onMounted, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { gqlRequest } from '@/lib/graphql'
import {
  CREATE_TRADE_ROUTE_MUTATION,
  TRADE_ROUTE_DESTINATIONS_QUERY,
  TRADE_ROUTE_ESTIMATE_QUERY,
  TRADE_ROUTE_SOURCES_QUERY,
  createErrorKey,
  formatRouteMoney,
  type TradeRouteDestination,
  type TradeRouteSource,
} from '@/lib/tradeRoute'
import { getLocalizedProductName, getLocalizedResourceName } from '@/lib/catalogPresentation'

const emit = defineEmits<{ created: [] }>()

const { t, locale } = useI18n()

const sources = ref<TradeRouteSource[]>([])
const sourcesLoaded = ref(false)
const loadFailed = ref(false)
const destinations = ref<TradeRouteDestination[]>([])
const destinationsLoaded = ref(false)
const sourceKey = ref('')
const destinationUnitId = ref('')
const quantity = ref<number | ''>('')
const price = ref<number | ''>('')
const estimate = ref<{ transitTicks: number; totalShippingCost: number } | null>(null)
const errorMessage = ref('')
const created = ref(false)
const saving = ref(false)

const unitAt = (unit: { gridX: number; gridY: number }) =>
  t('tradeRoutes.create.unitAt', { column: unit.gridX + 1, row: unit.gridY + 1 })
const itemLabel = (s: TradeRouteSource) => {
  const item = { name: s.itemName, slug: s.itemSlug }
  return s.productTypeId
    ? getLocalizedProductName(item, locale.value)
    : getLocalizedResourceName(item, locale.value)
}
// Rounded down, so that typing the figure shown never asks for more than the unit holds.
const formatQuantity = (value: number) =>
  new Intl.NumberFormat(locale.value, { maximumFractionDigits: 4 }).format(
    Math.floor(Number((value * 10_000).toFixed(6))) / 10_000,
  )
const keyOfSource = (s: TradeRouteSource) => `${s.unitId}:${s.productTypeId ?? s.resourceTypeId}`
const source = computed(() => sources.value.find((s) => keyOfSource(s) === sourceKey.value) ?? null)
// A buyer whose minimum quality the goods miss would refuse the route.
const qualifiedDestinations = computed(() =>
  destinations.value.filter((d) => (d.minQuality ?? 0) <= (source.value?.quality ?? 0)),
)
const destination = computed(
  () => destinations.value.find((d) => d.unitId === destinationUnitId.value) ?? null,
)
const canSubmit = computed(
  () =>
    !saving.value &&
    !!source.value &&
    !!destination.value &&
    typeof quantity.value === 'number' &&
    quantity.value > 0 &&
    typeof price.value === 'number' &&
    price.value >= 0,
)

async function loadSources() {
  loadFailed.value = false
  try {
    const data = await gqlRequest<{ myTradeRouteSources: TradeRouteSource[] }>(
      TRADE_ROUTE_SOURCES_QUERY,
    )
    sources.value = data.myTradeRouteSources ?? []
  } catch {
    loadFailed.value = true
  } finally {
    sourcesLoaded.value = true
  }
}

let latestDestinations = 0

async function loadDestinations() {
  const request = ++latestDestinations
  const from = source.value
  if (!from) return
  try {
    const data = await gqlRequest<{ tradeRouteDestinations: TradeRouteDestination[] }>(
      TRADE_ROUTE_DESTINATIONS_QUERY,
      {
        sourceBuildingUnitId: from.unitId,
        productTypeId: from.productTypeId,
        resourceTypeId: from.resourceTypeId,
      },
    )
    if (request !== latestDestinations) return
    destinations.value = data.tradeRouteDestinations ?? []
    destinationsLoaded.value = true
    if (!qualifiedDestinations.value.some((d) => d.unitId === destinationUnitId.value)) {
      destinationUnitId.value = ''
    }
  } catch {
    if (request === latestDestinations) errorMessage.value = t('tradeRoutes.create.destinationsFailed')
  }
}

watch(sourceKey, () => {
  destinationUnitId.value = ''
  destinations.value = []
  destinationsLoaded.value = false
  quantity.value = ''
  void loadDestinations()
})

/** Goods are produced and orders placed while the page is open. */
async function refresh() {
  errorMessage.value = ''
  await loadSources()
  if (!source.value) sourceKey.value = ''
  else await loadDestinations()
}

/** Stock and buyers' orders move with every tick: show what holds now, then why the route was refused. */
async function showRefusal(message: string) {
  await refresh()
  // After the watchers have cleared whatever no longer applies, which also clears an older message.
  await nextTick()
  errorMessage.value = message
}

// A price is in the destination's currency, so it never carries over to another destination.
watch(destinationUnitId, () => {
  price.value = ''
})

let latestEstimate = 0

watch([destinationUnitId, quantity], async () => {
  const request = ++latestEstimate
  estimate.value = null
  const from = source.value
  const to = destination.value
  if (!from || !to || typeof quantity.value !== 'number' || quantity.value <= 0) return
  try {
    const data = await gqlRequest<{
      estimateTradeRoute: { transitTicks: number; totalShippingCost: number }
    }>(TRADE_ROUTE_ESTIMATE_QUERY, {
      sourceBuildingId: from.buildingId,
      destinationBuildingId: to.buildingId,
      productTypeId: from.productTypeId,
      resourceTypeId: from.resourceTypeId,
      quantity: quantity.value,
    })
    if (request === latestEstimate) estimate.value = data.estimateTradeRoute
  } catch {
    // The estimate is a preview; creating the route reports its own error.
  }
})

watch([sourceKey, destinationUnitId, quantity, price], () => {
  errorMessage.value = ''
  created.value = false
})

async function submit() {
  const from = source.value
  const to = destination.value
  if (!canSubmit.value || !from || !to) return
  saving.value = true
  try {
    const data = await gqlRequest<{
      createTradeRoute: { isSuccess: boolean; errorCode: string | null; errorMessage: string | null }
    }>(CREATE_TRADE_ROUTE_MUTATION, {
      input: {
        companyId: from.companyId,
        sourceBuildingId: from.buildingId,
        sourceBuildingUnitId: from.unitId,
        destinationBuildingId: to.buildingId,
        destinationBuildingUnitId: to.unitId,
        productTypeId: from.productTypeId,
        resourceTypeId: from.resourceTypeId,
        quantity: quantity.value,
        pricePerUnit: price.value,
      },
    })
    const result = data.createTradeRoute
    if (!result.isSuccess) {
      const key = createErrorKey(result.errorCode)
      await showRefusal(key ? t(key) : t('tradeRoutes.create.failed'))
      return
    }
    quantity.value = ''
    sourceKey.value = ''
    await loadSources()
    created.value = true
    emit('created')
  } catch {
    errorMessage.value = t('tradeRoutes.create.failed')
  } finally {
    saving.value = false
  }
}

onMounted(loadSources)
</script>

<style scoped>
.route-form {
  display: flex;
  flex-direction: column;
  gap: 1rem;
  padding: 1rem 1.5rem;
  background: var(--color-surface);
  border: 1px solid var(--color-divider);
  border-radius: 8px;
}

.route-field {
  display: flex;
  flex-direction: column;
  gap: 0.25rem;
  font-size: 0.875rem;
  color: var(--color-text-secondary);
}
</style>
