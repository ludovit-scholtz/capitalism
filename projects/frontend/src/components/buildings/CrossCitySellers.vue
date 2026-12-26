<template>
  <div class="cross-sellers mt-4 border-t border-divider pt-3">
    <h4 class="font-semibold text-foreground">{{ t('tradeRoutes.sellers.title') }}</h4>
    <p class="mt-1 text-sm text-muted">{{ t('tradeRoutes.sellers.help') }}</p>

    <p v-if="loading" class="mt-2 text-sm text-muted">{{ t('common.loading') }}</p>
    <p v-else-if="failed" class="mt-2 text-sm text-danger">{{ t('tradeRoutes.sellers.loadFailed') }}</p>
    <p v-else-if="sellers.length === 0" class="mt-2 text-sm text-muted">
      {{ t('tradeRoutes.sellers.empty') }}
    </p>
    <div v-else class="mt-2 grid gap-2">
      <button
        v-for="seller in sellers"
        :key="`${seller.companyId}-${seller.buildingId}`"
        type="button"
        class="cross-seller grid w-full gap-0.5 rounded-xl border border-divider bg-card p-3 text-left transition-colors hover:border-primary/40 hover:bg-primary/5"
        :class="{ 'border-primary bg-primary/10': selectedCompanyId === seller.companyId }"
        :aria-pressed="selectedCompanyId === seller.companyId"
        @click="emit('select', seller.companyId)"
      >
        <strong>{{ seller.companyName }}</strong>
        <span class="text-sm text-muted">{{ seller.buildingName }}, {{ seller.cityName }}</span>
        <span class="text-xs text-muted">
          <template v-if="seller.minPrice != null">
            {{ t('tradeRoutes.sellers.minPrice', { price: formatRouteMoney(seller.minPrice, seller.currencyCode) }) }}
            <template
              v-if="seller.minPriceInDestinationCurrency != null && seller.currencyCode !== seller.destinationCurrencyCode"
            >
              (≈ {{ formatRouteMoney(seller.minPriceInDestinationCurrency, seller.destinationCurrencyCode) }})
            </template>
            ·
          </template>
          {{ t('tradeRoutes.sellers.transit', { ticks: seller.transitTicks }) }}
        </span>
      </button>
    </div>

    <p v-if="selectedIsListed && maxPrice == null" class="mt-2 text-sm text-warning" role="alert">
      {{ t('tradeRoutes.sellers.needMaxPrice') }}
    </p>
    <p v-if="selectedIsListed && purchaseSource === 'EXCHANGE'" class="mt-2 text-sm text-warning" role="alert">
      {{ t('tradeRoutes.sellers.exchangeOnly') }}
    </p>
    <p v-if="lockedElsewhere" class="mt-2 text-sm text-warning" role="alert">
      {{ t('tradeRoutes.sellers.lockedElsewhere') }}
    </p>
  </div>
</template>

<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { gqlRequest } from '@/lib/graphql'
import { TRADE_ROUTE_SELLERS_QUERY, formatRouteMoney, type TradeRouteSeller } from '@/lib/tradeRoute'

const props = defineProps<{
  destinationBuildingId: string
  itemKind: 'product' | 'resource'
  itemId: string
  selectedCompanyId: string | null
  maxPrice: number | null
  purchaseSource: string | null
  listedCompanyIds: string[]
}>()
const emit = defineEmits<{ select: [companyId: string]; listed: [companyIds: string[]] }>()

const { t } = useI18n()
const sellers = ref<TradeRouteSeller[]>([])
const loading = ref(false)
const failed = ref(false)
const selectedIsListed = computed(() =>
  sellers.value.some((seller) => seller.companyId === props.selectedCompanyId),
)

/** A saved lock can outlive the item it was chosen for. */
const lockedElsewhere = computed(
  () =>
    !loading.value &&
    !failed.value &&
    !!props.selectedCompanyId &&
    !props.listedCompanyIds.includes(props.selectedCompanyId) &&
    !selectedIsListed.value,
)

let latest = 0

watch(
  () => [props.destinationBuildingId, props.itemKind, props.itemId] as const,
  async ([destinationBuildingId, itemKind, itemId]) => {
    const request = ++latest
    loading.value = true
    failed.value = false
    sellers.value = []
    try {
      const data = await gqlRequest<{ tradeRouteSellers: TradeRouteSeller[] }>(
        TRADE_ROUTE_SELLERS_QUERY,
        {
          destinationBuildingId,
          productTypeId: itemKind === 'product' ? itemId : null,
          resourceTypeId: itemKind === 'resource' ? itemId : null,
        },
      )
      if (request !== latest) return
      sellers.value = data.tradeRouteSellers ?? []
      emit('listed', sellers.value.map((seller) => seller.companyId))
    } catch {
      if (request === latest) failed.value = true
    } finally {
      if (request === latest) loading.value = false
    }
  },
  { immediate: true },
)
</script>
