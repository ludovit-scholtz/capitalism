<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useAuthStore } from '@/stores/auth'

const { t, locale } = useI18n()
const auth = useAuthStore()

function formatUsd(value: number): string {
  return new Intl.NumberFormat(locale.value, {
    style: 'currency',
    currency: 'USD',
    maximumFractionDigits: 0,
  }).format(value)
}

// The wallet is kept in USD, and the tax reserve in it cannot be spent.
const taxReserve = computed(() => auth.player?.personalTaxReserve ?? 0)
const spendable = computed(() => Math.max(0, (auth.player?.personalCash ?? 0) - taxReserve.value))
</script>

<template>
  <article class="person-metric-card flex flex-col gap-1.5 p-4 border border-divider rounded-lg bg-card-raised">
    <span class="text-xs text-muted uppercase tracking-wide">{{ t('dashboard.personalCash') }}</span>
    <strong class="text-xl">{{ formatUsd(spendable) }}</strong>
    <span v-if="taxReserve >= 0.5" class="text-xs text-muted">
      {{ t('dashboard.personalTaxReserved', { amount: formatUsd(taxReserve) }) }}
    </span>
  </article>
</template>
