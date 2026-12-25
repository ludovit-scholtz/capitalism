import { describe, expect, it } from 'vitest'
import { GraphQLError } from '@/lib/graphql'
import { shareTradeErrorMessage } from '../shareTradeError'

const t = (key: string) => key

describe('shareTradeErrorMessage', () => {
  it('translates known codes', () => {
    const error = new GraphQLError('raw', 'SHARES_RESERVED')
    expect(shareTradeErrorMessage(error, t)).toBe('stockExchange.sharesReserved')
  })

  it('keeps the server text for other errors', () => {
    expect(shareTradeErrorMessage(new Error('Not enough cash'), t)).toBe('Not enough cash')
    expect(shareTradeErrorMessage('boom', t)).toBe('stockExchange.actionFailed')
  })
})
