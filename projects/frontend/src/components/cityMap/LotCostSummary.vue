<script setup lang="ts">
import { computed, onMounted, ref, watch, watchEffect } from 'vue'
import { useI18n } from 'vue-i18n'
import { useReferralPurchaseDiscount } from '@/composables/useReferralPurchaseDiscount'
import { bankBaseCapital, canBuyAndOpenBank, largestAccountBalance, lotPurchaseCost, payingBalanceAfterBank, type FundingAccount } from '@/lib/bankPurchase'
import { constructionCostForType, constructionTicksForType } from '@/lib/cityMapHelpers'
import { formatMoney } from '@/lib/currencyFormat'
import { formatTickDuration } from '@/lib/gameTime'
import { gqlRequest } from '@/lib/graphql'

const props = defineProps<{
  lotPrice: number
  buildingType: string
  companyId: string | null
  currencyCode: string
  /** Changes when the balances may have: a new tick or a refused purchase. */
  refreshKey: string
}>()

const emit = defineEmits<{ 'update:affordable': [affordable: boolean] }>()

const { t, locale } = useI18n()
const discount = useReferralPurchaseDiscount()
// Null until loaded: an unknown balance never blocks a purchase, the server still checks it.
const accounts = ref<FundingAccount[] | null>(null)

let latestLoad = 0
async function loadAccounts() {
  const load = ++latestLoad
  try {
    const data = await gqlRequest<{ myBankAccounts: FundingAccount[] }>('{ myBankAccounts { id currencyCode balance companyId ownerType canSettleTrades } }')
    // A slower, older answer must not replace a newer one.
    if (load === latestLoad) accounts.value = data.myBankAccounts ?? null
  } catch {
    // The last known balances stay; the server checks the purchase anyway.
  }
}

onMounted(loadAccounts)
watch(() => [props.companyId, props.refreshKey], loadAccounts)

const constructionCost = computed(() => (props.buildingType ? constructionCostForType(props.buildingType) : 0))
const cost = computed(() => lotPurchaseCost(props.lotPrice, constructionCost.value, discount.value ?? 0))
const available = computed(() => (accounts.value && props.companyId ? largestAccountBalance(accounts.value, props.companyId, props.currencyCode) : null))
const baseCapital = computed(() => bankBaseCapital(props.currencyCode))
const afterLot = computed(() => (available.value === null ? null : Math.round((available.value - cost.value.total) * 100) / 100))
const remaining = computed(() => {
  if (props.buildingType !== 'BANK' || !accounts.value || !props.companyId) return afterLot.value
  return payingBalanceAfterBank(accounts.value, props.companyId, props.currencyCode, cost.value.total, baseCapital.value)
})

const shortfall = computed<'funds' | 'bankCapital' | null>(() => {
  // Without the player's discount a shortfall cannot be judged, so the server decides.
  if (discount.value === null) return null
  if (!accounts.value || !props.companyId || afterLot.value === null) return null
  if (afterLot.value < 0) return 'funds'
  if (props.buildingType !== 'BANK') return null
  return canBuyAndOpenBank(accounts.value, props.companyId, props.currencyCode, cost.value.total, baseCapital.value) ? null : 'bankCapital'
})

watchEffect(() => emit('update:affordable', shortfall.value === null))

function money(value: number): string {
  return formatMoney(value, props.currencyCode, locale.value)
}
</script>

<template>
  <div class="purchase-cost-summary" aria-label="Purchase cost summary">
    <div class="cost-row">
      <span class="cost-label">{{ t('cityMap.costLotPrice') }}</span><span class="cost-value cost-debit">{{ money(lotPrice) }}</span>
    </div>
    <div v-if="buildingType" class="cost-row">
      <span class="cost-label">{{ t('cityMap.costConstruction') }}</span><span class="cost-value cost-debit">{{ money(constructionCost) }}</span>
    </div>
    <div v-if="cost.discount > 0" class="cost-row" data-testid="referral-discount">
      <span class="cost-label">{{ t('cityMap.costReferralDiscount') }}</span><span class="cost-value cost-positive">−{{ money(cost.discount) }}</span>
    </div>
    <div v-if="buildingType === 'BANK'" class="cost-row" data-testid="base-capital">
      <span class="cost-label">{{ t('cityMap.costBaseCapital') }}</span><span class="cost-value cost-debit">{{ money(baseCapital) }}</span>
    </div>
    <div v-if="buildingType" class="cost-row construction-time-row">
      <span class="cost-label">{{ t('cityMap.constructionTime') }}</span><span class="cost-value construction-ticks" :title="constructionTicksForType(buildingType) + ' ticks'">
        {{
          t('cityMap.constructionTicks', {
            time: formatTickDuration(constructionTicksForType(buildingType), locale),
          })
        }}
      </span>
    </div>
    <div v-if="available !== null" class="cost-row" data-testid="available-cash">
      <span class="cost-label">{{ t('cityMap.costCurrentCash') }}</span><span class="cost-value">{{ money(available) }}</span>
    </div>
    <div v-if="remaining !== null" class="cost-row cost-row-result">
      <span class="cost-label">{{ t('cityMap.costRemainingCash') }}</span><span class="cost-value" :class="remaining < 0 ? 'cost-negative' : 'cost-positive'">
        {{ money(remaining) }}
      </span>
    </div>
    <p v-if="shortfall === 'funds'" class="cost-warning" role="alert">
      {{ t('cityMap.costNotEnough', { currency: currencyCode }) }}
    </p>
    <p v-else-if="shortfall === 'bankCapital'" class="cost-warning" role="alert">
      {{ t('cityMap.costNotEnoughForBank', { amount: money(baseCapital) }) }}
    </p>
  </div>
</template>

<style scoped>
.purchase-cost-summary {
  background: var(--color-surface-secondary, rgba(0, 0, 0, 0.04));
  border-radius: 8px;
  padding: 0.75rem;
  margin-bottom: 0.75rem;
  display: flex;
  flex-direction: column;
  gap: 0.375rem;
}
.cost-row {
  display: flex;
  justify-content: space-between;
  align-items: center;
  font-size: 0.85rem;
}
.cost-row-result {
  border-top: 1px solid var(--color-border);
  padding-top: 0.375rem;
  margin-top: 0.125rem;
  font-weight: 600;
}
.cost-label {
  color: var(--color-text-muted);
}
.cost-value {
  font-weight: 500;
}
.cost-debit {
  color: #f87171;
}
.cost-positive {
  color: #34d399;
}
.cost-negative,
.cost-warning {
  color: #ef4444;
}
.cost-warning {
  font-size: 0.8rem;
}
</style>
