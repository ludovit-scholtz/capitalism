import { onMounted, ref } from 'vue'
import { gqlRequest } from '@/lib/graphql'

/** The share the server takes off lot purchases for a referred player, 0 for others, null until known. */
export function useReferralPurchaseDiscount() {
  const discountRate = ref<number | null>(null)

  onMounted(async () => {
    try {
      const data = await gqlRequest<{
        myReferralProgram?: { discountRate: number; hasPurchaseDiscount: boolean }
      }>('{ myReferralProgram { discountRate hasPurchaseDiscount } }')
      const program = data.myReferralProgram
      discountRate.value = program?.hasPurchaseDiscount ? program.discountRate : 0
    } catch {
      // It stays unknown: the server decides.
    }
  })

  return discountRate
}
