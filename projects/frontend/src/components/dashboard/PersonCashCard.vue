<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'
import { useAuthStore } from '@/stores/auth'
import { formatCurrency } from '@/lib/loanHelpers'

const { t } = useI18n()
const auth = useAuthStore()

// The wallet is kept in USD, and the tax reserve in it cannot be spent.
const taxReserve = computed(() => auth.player?.personalTaxReserve ?? 0)
const spendable = computed(() => Math.max(0, (auth.player?.personalCash ?? 0) - taxReserve.value))
</script>

<template>
  <article class="person-metric-card flex flex-col gap-1.5 p-4 border border-divider rounded-lg bg-card-raised">
    <span class="text-xs text-muted uppercase tracking-wide">{{ t('dashboard.personalCash') }}</span>
    <strong class="text-xl">{{ formatCurrency(spendable) }}</strong>
    <span v-if="taxReserve > 0" class="text-xs text-muted">
      {{ t('dashboard.personalTaxReserved', { amount: formatCurrency(taxReserve) }) }}
    </span>
  </article>
</template>
