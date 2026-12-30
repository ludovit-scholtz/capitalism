<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import CurrencyAmount from '@/components/numbers/CurrencyAmount.vue'
import type { BankStatementRow } from '@/types'

const props = defineProps<{
  rows: BankStatementRow[]
  currencyCode: string
  totalEntries: number
  totalShown: number
  page: number
  totalPages: number
  hasPreviousPage: boolean
  hasNextPage: boolean
}>()

defineEmits<{
  previousPage: []
  nextPage: []
}>()

const { t, locale } = useI18n()

function formatDate(utc: string): string {
  return new Date(utc).toLocaleDateString(locale.value, {
    year: 'numeric',
    month: 'short',
    day: 'numeric',
    hour: '2-digit',
    minute: '2-digit',
  })
}

function categoryLabel(cat: string): string {
  const map: Record<string, string> = {
    REVENUE: t('bankStatement.category.revenue'),
    PURCHASING_COST: t('bankStatement.category.purchasingCost'),
    LABOR_COST: t('bankStatement.category.laborCost'),
    ENERGY_COST: t('bankStatement.category.energyCost'),
    PROPERTY_PURCHASE: t('bankStatement.category.propertyPurchase'),
    CONSTRUCTION_COST: t('bankStatement.category.constructionCost'),
    UNIT_UPGRADE: t('bankStatement.category.unitUpgrade'),
    MARKETING: t('bankStatement.category.marketing'),
    SHIPPING_COST: t('bankStatement.category.shippingCost'),
    MEDIA_HOUSE_INCOME: t('bankStatement.category.mediaHouseIncome'),
    MEDIA_HOUSE_CONTENT: t('bankStatement.category.mediaHouseContent'),
    TAX: t('bankStatement.category.tax'),
    DIVIDEND: t('bankStatement.category.dividend'),
    RENT_INCOME: t('bankStatement.category.rentIncome'),
    OTHER: t('bankStatement.category.other'),
    LOAN_ORIGINATION: t('bankStatement.category.loanOrigination'),
    LOAN_REPAYMENT_PRINCIPAL: t('bankStatement.category.loanRepayment'),
    LOAN_INTEREST_EXPENSE: t('bankStatement.category.loanInterestExpense'),
    LOAN_INTEREST_INCOME: t('bankStatement.category.loanInterestIncome'),
    LOAN_PENALTY: t('bankStatement.category.loanPenalty'),
    GOODS_SALE: t('bankStatement.category.goodsSale'),
    DEPOSIT_MADE: t('bankStatement.category.depositMade'),
    DEPOSIT_WITHDRAWN: t('bankStatement.category.depositWithdrawn'),
    DEPOSIT_INTEREST_PAID: t('bankStatement.category.depositInterestPaid'),
    DEPOSIT_INTEREST_RECEIVED: t('bankStatement.category.depositInterestReceived'),
    CENTRAL_BANK_BORROW: t('bankStatement.category.centralBankBorrow'),
    CENTRAL_BANK_REPAY: t('bankStatement.category.centralBankRepay'),
    STOCK_PURCHASE: t('bankStatement.category.stockPurchase'),
    STOCK_SALE: t('bankStatement.category.stockSale'),
    FOUNDER_CONTRIBUTION: t('bankStatement.category.founderContribution'),
    IPO_RAISE: t('bankStatement.category.ipoRaise'),
    BANK_ACCOUNT_TRANSFER_IN: t('bankStatement.category.transferIn'),
    BANK_ACCOUNT_TRANSFER_OUT: t('bankStatement.category.transferOut'),
    MERGER_BALANCE: t('bankStatement.category.mergerBalance'),
    MERGER_TAX: t('bankStatement.category.mergerTax'),
    MEDIA_HOUSE_EXPENSE: t('bankStatement.category.mediaHouseExpense'),
    BRAND_QUALITY_RECORD: t('bankStatement.category.brandQuality'),
    PROPERTY_MAINTENANCE: t('bankStatement.category.propertyMaintenance'),
    DISCARDED_RESOURCES: t('bankStatement.category.discardedResources'),
    STOCK_ORDER_RESERVE: t('bankStatement.category.stockOrderReserve'),
    GRID_SURPLUS_INCOME: t('bankStatement.category.gridSurplusIncome'),
    GRID_FINE: t('bankStatement.category.gridFine'),
    FOREX_SWAP_OUT: t('bankStatement.category.forexSwapOut'),
    FOREX_SWAP_IN: t('bankStatement.category.forexSwapIn'),
    FUEL_COST: t('bankStatement.category.fuelCost'),
    BUILDING_ACQUISITION: t('bankStatement.category.buildingAcquisition'),
    BUILDING_SALE: t('bankStatement.category.buildingSale'),
    ENERGY_REVENUE: t('bankStatement.category.energyRevenue'),
    SPOT_MARKET_ENERGY_COST: t('bankStatement.category.spotEnergyCost'),
    SPOILAGE_LOSS: t('bankStatement.category.spoilageLoss'),
    GOVERNMENT_CONTRACT_REVENUE: t('bankStatement.category.governmentContractRevenue'),
    SUPPLY_CONTRACT_REVENUE: t('bankStatement.category.supplyContractRevenue'),
    SUPPLY_CONTRACT_PAYMENT: t('bankStatement.category.supplyContractPayment'),
    SUPPLY_CONTRACT_PENALTY: t('bankStatement.category.supplyContractPenalty'),
    CAMPAIGN_REWARD: t('bankStatement.category.campaignReward'),
  }

  return map[cat] ?? cat
}

function isInterestCategory(cat: string): boolean {
  return cat === 'DEPOSIT_INTEREST_RECEIVED' || cat === 'DEPOSIT_INTEREST_PAID'
}

// Money in or money out under the same or paired categories, so the amount's sign decides.
const SIGNED_BY_AMOUNT = [
  'DIVIDEND',
  'LOAN_ORIGINATION',
  'BANK_ACCOUNT_TRANSFER_IN',
  'BANK_ACCOUNT_TRANSFER_OUT',
  'MERGER_BALANCE',
  'FOUNDER_CONTRIBUTION',
]

function categoryIcon(cat: string, amount: number): string {
  if (SIGNED_BY_AMOUNT.includes(cat)) {
    return amount >= 0 ? '+' : '−'
  }
  if (isInterestCategory(cat)) {
    return '💰'
  }
  if (['REVENUE', 'MEDIA_HOUSE_INCOME', 'RENT_INCOME', 'DEPOSIT_INTEREST_RECEIVED', 'LOAN_INTEREST_INCOME', 'STOCK_SALE', 'GOODS_SALE', 'IPO_RAISE'].includes(cat)) {
    return '+'
  }

  if (
    [
      'PURCHASING_COST',
      'LABOR_COST',
      'ENERGY_COST',
      'PROPERTY_PURCHASE',
      'CONSTRUCTION_COST',
      'UNIT_UPGRADE',
      'MARKETING',
      'SHIPPING_COST',
      'TAX',
      'MERGER_TAX',
      'LOAN_INTEREST_EXPENSE',
      'LOAN_PENALTY',
      'DEPOSIT_MADE',
      'MEDIA_HOUSE_CONTENT',
      'STOCK_PURCHASE',
    ].includes(cat)
  ) {
    return '−'
  }

  return amount >= 0 ? '+' : '−'
}
</script>

<template>
  <div class="overflow-x-auto border border-divider rounded-xl">
    <table class="statement-table w-full border-collapse text-sm" aria-label="Bank statement transactions">
      <thead>
        <tr>
          <th class="text-left px-3 py-2.5 text-xs font-semibold text-muted uppercase tracking-wide border-b border-divider bg-card whitespace-nowrap hidden sm:table-cell">
            {{ t('bankStatement.columns.date') }}
          </th>
          <th class="text-left px-3 py-2.5 text-xs font-semibold text-muted uppercase tracking-wide border-b border-divider bg-card whitespace-nowrap hidden sm:table-cell">
            {{ t('bankStatement.columns.tick') }}
          </th>
          <th class="statement-sticky-col text-left px-3 py-2.5 text-xs font-semibold text-muted uppercase tracking-wide border-b border-divider bg-card">
            {{ t('bankStatement.columns.description') }}
          </th>
          <th class="text-left px-3 py-2.5 text-xs font-semibold text-muted uppercase tracking-wide border-b border-divider bg-card">
            {{ t('bankStatement.columns.category') }}
          </th>
          <th class="text-right px-3 py-2.5 text-xs font-semibold text-muted uppercase tracking-wide border-b border-divider bg-card">
            {{ t('bankStatement.columns.debit') }}
          </th>
          <th class="text-right px-3 py-2.5 text-xs font-semibold text-muted uppercase tracking-wide border-b border-divider bg-card">
            {{ t('bankStatement.columns.credit') }}
          </th>
          <th class="text-right px-3 py-2.5 text-xs font-semibold text-muted uppercase tracking-wide border-b border-divider bg-card whitespace-nowrap">
            {{ t('bankStatement.columns.balance') }}
          </th>
        </tr>
      </thead>
      <tbody>
        <tr v-if="rows.length === 0">
          <td colspan="7" class="text-center text-muted italic py-8 px-4">
            {{ t('bankStatement.noTransactions') }}
          </td>
        </tr>
        <tr
          v-for="row in rows"
          :key="row.id"
          class="statement-row transition-colors hover:bg-card-raised last:[&>td]:border-b-0"
          :class="isInterestCategory(row.category) ? 'bg-emerald-500/10 ring-1 ring-emerald-500/20' : row.amount >= 0 ? 'bg-emerald-500/5' : 'bg-red-400/5'"
        >
          <td class="border-b border-divider px-3 py-2.5 text-xs text-muted whitespace-nowrap align-middle hidden sm:table-cell">
            {{ formatDate(row.recordedAtUtc) }}
          </td>
          <td class="border-b border-divider px-3 py-2.5 text-xs text-muted tabular-nums align-middle hidden sm:table-cell">
            {{ row.recordedAtTick }}
          </td>
          <td class="statement-sticky-col border-b border-divider px-3 py-2.5 align-middle max-w-[280px]">
            <div class="text-body font-medium">{{ row.description || '—' }}</div>
            <div v-if="row.buildingName" class="description-sub text-xs text-muted mt-0.5">🏭 {{ row.buildingName }}</div>
          </td>
          <td class="border-b border-divider px-3 py-2.5 align-middle">
            <span
              class="inline-flex items-center gap-1 text-xs font-semibold bg-card-raised border border-divider rounded px-1.5 py-0.5 whitespace-nowrap"
              :class="isInterestCategory(row.category) ? 'text-good border-emerald-500/30 bg-emerald-500/10' : 'text-muted'"
            >
              {{ categoryLabel(row.category) }}
            </span>
          </td>
          <td class="debit-cell border-b border-divider px-3 py-2.5 text-right text-bad font-semibold align-middle">
            <CurrencyAmount v-if="row.amount < 0" :amount="Math.abs(row.amount)" :currency="currencyCode" />
            <span v-else class="empty-cell-dash text-muted">—</span>
          </td>
          <td class="credit-cell border-b border-divider px-3 py-2.5 text-right text-good font-semibold align-middle">
            <CurrencyAmount v-if="row.amount >= 0" :amount="row.amount" :currency="currencyCode" />
            <span v-else class="empty-cell-dash text-muted">—</span>
          </td>
          <td class="border-b border-divider px-3 py-2.5 text-right whitespace-nowrap font-bold tabular-nums align-middle" :class="row.runningBalance >= 0 ? 'text-good' : 'text-bad'">
            <CurrencyAmount :amount="row.runningBalance" :currency="currencyCode" />
            <span class="text-xs text-muted ml-0.5">{{ categoryIcon(row.category, row.amount) }}</span>
          </td>
        </tr>
      </tbody>
    </table>
  </div>

  <div class="flex flex-col gap-3 mt-4 sm:flex-row sm:items-center sm:justify-between text-sm text-muted">
    <span>{{ t('bankStatement.showingFirst', { count: totalShown, total: totalEntries }) }}</span>
    <div class="flex items-center gap-3">
      <span>{{ t('bankStatement.pageSummary', { page: props.page, total: totalPages }) }}</span>
      <button
        class="rounded-lg border border-divider bg-card-raised px-3 py-2 font-semibold text-body transition-colors hover:border-brand/50 hover:text-brand disabled:cursor-not-allowed disabled:opacity-50"
        :disabled="!hasPreviousPage"
        @click="$emit('previousPage')"
      >
        {{ t('bankStatement.previousPage') }}
      </button>
      <button
        class="rounded-lg border border-divider bg-card-raised px-3 py-2 font-semibold text-body transition-colors hover:border-brand/50 hover:text-brand disabled:cursor-not-allowed disabled:opacity-50"
        :disabled="!hasNextPage"
        @click="$emit('nextPage')"
      >
        {{ t('bankStatement.nextPage') }}
      </button>
    </div>
  </div>
</template>

<style scoped>
.statement-sticky-col {
  position: sticky;
  left: 0;
  z-index: 1;
  background: var(--color-surface);
}

thead .statement-sticky-col {
  z-index: 2;
}
</style>
