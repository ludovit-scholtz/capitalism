<script setup lang="ts">
import { computed } from 'vue'
import { useI18n } from 'vue-i18n'

const props = defineProps<{
  /** Key under `ledger` for the line's name. */
  labelKey: string
  /** The formatted amount, already negative for a cost. */
  amount: string
  /** An emoji shown before the name. */
  icon?: string
  /** Set on a line of income. */
  income?: boolean
  /** Set on a balance sheet line, which is neither income nor cost. */
  plain?: boolean
  category: string
  drillCategory: string | null
}>()

defineEmits<{ toggle: [category: string] }>()

const { t } = useI18n()
const label = computed(() => t(`ledger.${props.labelKey}`))
const active = computed(() => props.drillCategory === props.category)
</script>

<template>
  <div class="statement-row" :class="{ 'cost-row': !income && !plain }">
    <span class="row-label">{{ icon ? `${icon} ${label}` : label }}</span>
    <span :class="plain ? undefined : income ? 'amount-positive' : 'amount-negative'">{{ amount }}</span>
    <button
      class="drill-btn"
      :class="{ active }"
      :aria-label="t('ledger.drillDown') + ': ' + label"
      @click="$emit('toggle', category)"
    >
      {{ active ? '▲' : '▼' }}
    </button>
  </div>
</template>

<style scoped>
.statement-row {
  display: flex;
  align-items: center;
  gap: 0.5rem;
  padding: 0.25rem 0;
}

.cost-row {
  color: var(--color-text-secondary);
}

.row-label {
  flex: 1;
  font-size: 0.9375rem;
}

.drill-btn {
  background: none;
  border: 1px solid var(--color-border);
  border-radius: 0.25rem;
  padding: 0 0.375rem;
  cursor: pointer;
  font-size: 0.75rem;
  color: var(--color-text-secondary);
  transition: all 0.15s;
  margin-left: auto;
}

.drill-btn:hover,
.drill-btn.active {
  background: var(--color-accent);
  color: #fff;
  border-color: var(--color-accent);
}

.amount-positive {
  color: var(--color-success, #22c55e);
}

.amount-negative {
  color: var(--color-danger, #ef4444);
}
</style>
