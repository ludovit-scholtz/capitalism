import { onMounted, ref } from 'vue'
import { gqlRequest } from '@/lib/graphql'

/** The share the server takes off lot purchases for a referred player, or 0. */
export function useReferralPurchaseDiscount() {
  const discountRate = ref(0)

  onMounted(async () => {
    try {
      const data = await gqlRequest<{
        myReferralProgram?: { discountRate: number; hasPurchaseDiscount: boolean }
      }>('{ myReferralProgram { discountRate hasPurchaseDiscount } }')
      const program = data.myReferralProgram
      discountRate.value = program?.hasPurchaseDiscount ? program.discountRate : 0
    } catch {
      // Without it the full price is assumed, which only errs on the side of asking for more money.
    }
  })

  return discountRate
}
